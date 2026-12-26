// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Controls request rates using an in-memory discrete fixed time window algorithm.
/// </summary>
/// <remarks>
/// Partitions reset their accumulated permit count when each consecutive fixed time window elapses.
/// This type is thread-safe.
/// </remarks>
public sealed class FixedWindowRateLimiter : ISynchronousRateLimiter, IAsyncRollbackableRateLimiter, IRollbackableRateLimiter
{
    private readonly ConcurrentDictionary<string, FixedWindowPartition> _partitions = new(StringComparer.Ordinal);
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly int _maxPartitions;
    private readonly TimeProvider _timeProvider;
    private long _lastSaturatedPruneUtcTicks = long.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="FixedWindowRateLimiter"/> class with the specified options and time provider.
    /// </summary>
    /// <param name="options">The configuration options for the rate limiter, or <see langword="null"/> to use default options.</param>
    /// <param name="timeProvider">The time provider used for time-based window calculations, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    public FixedWindowRateLimiter(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)
    {
        var resolved = options ?? new RateLimiterOptions();
        _permitLimit = resolved.PermitLimit;
        _window = resolved.Window;
        _maxPartitions = resolved.MaxPartitions;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool TryAcquire(string key, int permits, out RateLimitLease lease)
    {
        lease = AcquireCore(key, permits, CancellationToken.None, out _);
        return lease.IsAcquired;
    }

    /// <inheritdoc />
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease is an intentional zero-allocation readonly record struct contract.")]
    public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)
    {
        var lease = AcquireCore(key, permits, cancellationToken, out _);
        return Task.FromResult(Result<RateLimitLease>.Success(lease));
    }

    /// <inheritdoc />
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default)
    {
        var lease = AcquireCore(key, permits, cancellationToken, out var windowIndex);
        var token = lease.IsAcquired ? new RateLimitRollbackToken(key, permits, windowIndex) : default;
        return new ValueTask<Result<(RateLimitLease, RateLimitRollbackToken)>>(
            Result<(RateLimitLease, RateLimitRollbackToken)>.Success((lease, token)));
    }

    /// <inheritdoc />
    public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(token.Key) && token.Permits > 0 && _partitions.TryGetValue(token.Key, out var partition))
        {
            partition.Refund(token.Permits, token.EpochIndex);
        }

        return ValueTask.CompletedTask;
    }

    void IRollbackableRateLimiter.RollbackPermits(string key, int permits)
    {
        if (_partitions.TryGetValue(key, out var partition))
        {
            partition.Refund(permits);
        }
    }

    private RateLimitLease AcquireCore(string key, int permits, CancellationToken cancellationToken, out long acquiredWindowIndex)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();
        var now = _timeProvider.GetUtcNow();
        acquiredWindowIndex = 0L;

        while (true)
        {
            if (!_partitions.TryGetValue(key, out var partition))
            {
                if (permits > _permitLimit)
                {
                    RateLimitingMetrics.RecordElapsed("fixed_window", "rejected", startTimestamp);
                    var currentIdx = Math.Max(0L, now.UtcTicks / _window.Ticks);
                    var nextTicks = DateTimeMath.MultiplyTicksSaturating(currentIdx + 1, _window.Ticks);
                    var windowEnd = new DateTimeOffset(nextTicks, TimeSpan.Zero);
                    var retryAfter = TimeSpan.FromTicks(Math.Max(1L, nextTicks - now.UtcTicks));
                    return RateLimitLease.Rejected(retryAfter, windowEnd, _permitLimit, _permitLimit);
                }

                lock (_partitions)
                {
                    if (!_partitions.TryGetValue(key, out partition))
                    {
                        if (now.UtcTicks == _lastSaturatedPruneUtcTicks)
                        {
                            RateLimitingMetrics.RecordElapsed("fixed_window", "rejected", startTimestamp);
                            var rejectReset = DateTimeMath.AddTicksSaturating(now, _window.Ticks);
                            return RateLimitLease.Rejected(_window, rejectReset, _permitLimit, 0);
                        }

                        if (_partitions.Count >= _maxPartitions)
                        {
                            PruneIdlePartitions(now);
                            if (_partitions.Count >= _maxPartitions)
                            {
                                _lastSaturatedPruneUtcTicks = now.UtcTicks;
                                RateLimitingMetrics.RecordElapsed("fixed_window", "rejected", startTimestamp);
                                var rejectReset = DateTimeMath.AddTicksSaturating(now, _window.Ticks);
                                return RateLimitLease.Rejected(_window, rejectReset, _permitLimit, 0);
                            }
                        }

                        partition = new FixedWindowPartition(_permitLimit, _window, now);
                        _partitions[key] = partition;
                    }
                }
            }

            var (lease, windowIndex) = partition.TryAcquireWithEpoch(permits, now);
            if (lease.Limit is null)
            {
                ((ICollection<KeyValuePair<string, FixedWindowPartition>>)_partitions)
                    .Remove(new KeyValuePair<string, FixedWindowPartition>(key, partition));
                continue;
            }

            acquiredWindowIndex = windowIndex;
            RateLimitingMetrics.RecordElapsed("fixed_window", lease.IsAcquired ? "acquired" : "rejected", startTimestamp);
            return lease;
        }
    }

    private void PruneIdlePartitions(DateTimeOffset now)
    {
        foreach (var pair in _partitions)
        {
            if (pair.Value.TryRetireIfIdle(now))
            {
                ((ICollection<KeyValuePair<string, FixedWindowPartition>>)_partitions).Remove(pair);
            }
        }
    }
}
