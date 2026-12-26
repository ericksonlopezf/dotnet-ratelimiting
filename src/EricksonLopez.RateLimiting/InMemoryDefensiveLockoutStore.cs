// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Provides a thread-safe, bounded, sliding-window in-memory implementation of <see cref="IDefensiveLockoutStore"/> driven by <see cref="TimeProvider"/>.
/// </summary>
/// <remarks>
/// Isolates IP perimeters (<c>ip:*</c>) and device-token perimeters (<c>dev:*</c>) into independent memory budgets so
/// unauthenticated <c>Device-Token</c> header flooding can never evict unlocked or locked IP counters, while enforcing
/// a strict <see cref="DefensiveLockoutOptions.MaxTrackedKeys"/> ceiling per pool against Out-Of-Memory exhaustion.
/// </remarks>
public sealed class InMemoryDefensiveLockoutStore : IDefensiveLockoutStore
{
    private readonly ConcurrentDictionary<string, DefensiveLockoutEntry> _ipEntries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DefensiveLockoutEntry> _deviceEntries = new(StringComparer.Ordinal);
    private readonly Lock _ipEvictionLock = new();
    private readonly Lock _deviceEvictionLock = new();
    private readonly int _maxFailedAttempts;
    private readonly long _failureWindowTicks;
    private readonly long _lockoutDurationTicks;
    private readonly int _maxTrackedKeys;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryDefensiveLockoutStore"/> class.
    /// </summary>
    /// <param name="options">The defensive lockout options, or <see langword="null"/> to use default options.</param>
    /// <param name="timeProvider">The time provider used for window and lockout expiration, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    public InMemoryDefensiveLockoutStore(DefensiveLockoutOptions? options = null, TimeProvider? timeProvider = null)
    {
        var resolved = options ?? new DefensiveLockoutOptions();

        _maxFailedAttempts = resolved.MaxFailedAttempts;
        _failureWindowTicks = Math.Max(1L, resolved.FailureWindow.Ticks);
        _lockoutDurationTicks = Math.Max(1L, resolved.LockoutDuration.Ticks);
        _maxTrackedKeys = resolved.MaxTrackedKeys;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();
        var now = _timeProvider.GetUtcNow();
        var pool = SelectPool(key, out _);

        if (!pool.TryGetValue(key, out var entry))
        {
            RateLimitingMetrics.RecordElapsed("in_memory_defensive_lockout", "acquired", startTimestamp);
            return Task.FromResult(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        }

        entry.EvaluateCheck(now, _failureWindowTicks, out var status, out var shouldRemove);
        if (shouldRemove)
        {
            ((ICollection<KeyValuePair<string, DefensiveLockoutEntry>>)pool)
                .Remove(new KeyValuePair<string, DefensiveLockoutEntry>(key, entry));
        }

        RateLimitingMetrics.RecordElapsed(
            "in_memory_defensive_lockout",
            status.IsLockedOut ? "rejected" : "acquired",
            startTimestamp);
        return Task.FromResult(Result<LockoutStatus>.Success(status));
    }

    /// <inheritdoc />
    public Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();
        var now = _timeProvider.GetUtcNow();
        var pool = SelectPool(key, out var evictionLock);

        while (true)
        {
            if (!pool.TryGetValue(key, out var entry))
            {
                lock (evictionLock)
                {
                    if (!pool.TryGetValue(key, out entry))
                    {
                        if (pool.Count >= _maxTrackedKeys)
                        {
                            PrunePoolEntries(pool, now);
                        }

                        var created = new DefensiveLockoutEntry(_maxFailedAttempts);
                        entry = pool.GetOrAdd(key, created);
                    }
                }
            }

            entry.EvaluateRecordFailure(now, _failureWindowTicks, _lockoutDurationTicks, out var status, out var isRetired);
            if (isRetired)
            {
                ((ICollection<KeyValuePair<string, DefensiveLockoutEntry>>)pool)
                    .Remove(new KeyValuePair<string, DefensiveLockoutEntry>(key, entry));
                continue;
            }

            RateLimitingMetrics.RecordElapsed(
                "in_memory_defensive_lockout",
                status.IsLockedOut ? "rejected" : "acquired",
                startTimestamp);
            return Task.FromResult(Result<LockoutStatus>.Success(status));
        }
    }

    /// <inheritdoc />
    public Task<global::EricksonLopez.Result.Result> ResetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var pool = SelectPool(key, out _);
        if (pool.TryRemove(key, out var entry))
        {
            entry.MarkRetired();
        }

        return Task.FromResult(global::EricksonLopez.Result.Result.Success());
    }

    private ConcurrentDictionary<string, DefensiveLockoutEntry> SelectPool(string key, out Lock evictionLock)
    {
        if (key.StartsWith("dev:", StringComparison.Ordinal))
        {
            evictionLock = _deviceEvictionLock;
            return _deviceEntries;
        }

        evictionLock = _ipEvictionLock;
        return _ipEntries;
    }

    private void PrunePoolEntries(ConcurrentDictionary<string, DefensiveLockoutEntry> pool, DateTimeOffset now)
    {
        var collection = (ICollection<KeyValuePair<string, DefensiveLockoutEntry>>)pool;

        // Pass 1: Reclaim all expired windows and expired lockouts
        foreach (var kvp in pool)
        {
            if (kvp.Value.TryMarkRetiredIfExpired(now, _failureWindowTicks, out _, out _))
            {
                collection.Remove(kvp);
            }
        }

        if (pool.Count < _maxTrackedKeys)
        {
            return;
        }

        var targetEvictions = Math.Max(1, _maxTrackedKeys / 10);

        // Pass 2: Reclaim unlocked entries first so active lockouts remain protected whenever possible
        var evictedUnlocked = 0;
        foreach (var kvp in pool)
        {
            if (kvp.Value.TryMarkRetiredIfUnlocked(now))
            {
                collection.Remove(kvp);
                if (++evictedUnlocked >= targetEvictions)
                {
                    break;
                }
            }
        }

        if (pool.Count < _maxTrackedKeys)
        {
            return;
        }

        // Pass 3: Hard OOM ceiling when 100% of pool capacity is occupied by active locked entries.
        // Evict the soonest-expiring locked entries so dictionary size never exceeds MaxTrackedKeys.
        var lockedCandidates = new List<(KeyValuePair<string, DefensiveLockoutEntry> Pair, long UntilTicks)>(pool.Count);
        foreach (var kvp in pool)
        {
            if (!kvp.Value.TryMarkRetiredIfExpired(now, _failureWindowTicks, out var isLocked, out var untilTicks) && isLocked)
            {
                lockedCandidates.Add((kvp, untilTicks));
            }
        }

        lockedCandidates.Sort(static (a, b) => a.UntilTicks.CompareTo(b.UntilTicks));
        var forcedToEvict = Math.Min(lockedCandidates.Count, targetEvictions);
        for (var i = 0; i < forcedToEvict; i++)
        {
            var pair = lockedCandidates[i].Pair;
            pair.Value.MarkRetired();
            collection.Remove(pair);
        }
    }
}
