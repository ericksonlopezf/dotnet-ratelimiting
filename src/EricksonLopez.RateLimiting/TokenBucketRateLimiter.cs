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
/// Controls request rates using an in-memory continuous token bucket replenishment algorithm backed by exact 128-bit rational arithmetic.
/// </summary>
/// <remarks>
/// Permits refill continuously over time based on the configured rate limit capacity and window duration without floating-point precision loss.
/// This type is thread-safe.
/// </remarks>
public sealed class TokenBucketRateLimiter : ISynchronousRateLimiter, IAsyncRollbackableRateLimiter, IRollbackableRateLimiter
{
    private readonly ConcurrentDictionary<string, TokenBucketPartition> _partitions = new(StringComparer.Ordinal);
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly int _maxPartitions;
    private readonly TimeProvider _timeProvider;
    private long _lastSaturatedPruneUtcTicks = long.MinValue;
    private long _nextPruneAllowedTimestamp;

    /// <summary>
    /// Initializes a new instance of the <see cref="TokenBucketRateLimiter"/> class with the specified options and time provider.
    /// </summary>
    /// <param name="options">The configuration options for the rate limiter, or <see langword="null"/> to use default options.</param>
    /// <param name="timeProvider">The time provider used for replenishment calculations, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    public TokenBucketRateLimiter(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)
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
        var lease = AcquireCore(key, permits, cancellationToken, out var epochTicks);
        var token = lease.IsAcquired ? new RateLimitRollbackToken(key, permits, epochTicks) : default;
        return new ValueTask<Result<(RateLimitLease, RateLimitRollbackToken)>>(
            Result<(RateLimitLease, RateLimitRollbackToken)>.Success((lease, token)));
    }

    /// <inheritdoc />
    public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(token.Key) && token.Permits > 0 && _partitions.TryGetValue(token.Key, out var partition))
        {
            partition.Refund(token.Permits);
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

    private RateLimitLease AcquireCore(string key, int permits, CancellationToken cancellationToken, out long epochTicks)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();
        var now = _timeProvider.GetUtcNow();
        epochTicks = 0L;

        while (true)
        {
            if (!_partitions.TryGetValue(key, out var partition))
            {
                if (permits > _permitLimit)
                {
                    RateLimitingMetrics.RecordElapsed("token_bucket", "rejected", startTimestamp);
                    var waitTicks = Math.Max(TimeSpan.TicksPerMillisecond, _window.Ticks);
                    var retryAfter = TimeSpan.FromTicks(waitTicks);
                    var reset = DateTimeMath.AddTicksSaturating(now, waitTicks);
                    return RateLimitLease.Rejected(retryAfter, reset, _permitLimit, _permitLimit);
                }

                lock (_partitions)
                {
                    if (!_partitions.TryGetValue(key, out partition))
                    {
                        var nowStopwatch = Stopwatch.GetTimestamp();
                        if (now.UtcTicks == _lastSaturatedPruneUtcTicks && nowStopwatch < _nextPruneAllowedTimestamp)
                        {
                            RateLimitingMetrics.RecordElapsed("token_bucket", "rejected", startTimestamp);
                            var rejectReset = DateTimeMath.AddTicksSaturating(now, _window.Ticks);
                            return RateLimitLease.Rejected(_window, rejectReset, _permitLimit, 0);
                        }

                        if (_partitions.Count >= _maxPartitions)
                        {
                            PruneIdlePartitions(now);
                            if (_partitions.Count >= _maxPartitions)
                            {
                                _lastSaturatedPruneUtcTicks = now.UtcTicks;
                                _nextPruneAllowedTimestamp = nowStopwatch + (Stopwatch.Frequency / 20);
                                RateLimitingMetrics.RecordElapsed("token_bucket", "rejected", startTimestamp);
                                var rejectReset = DateTimeMath.AddTicksSaturating(now, _window.Ticks);
                                return RateLimitLease.Rejected(_window, rejectReset, _permitLimit, 0);
                            }
                        }

                        partition = new TokenBucketPartition(_permitLimit, _window, now);
                        _partitions[key] = partition;
                    }
                }
            }

            var (lease, acquiredTicks) = partition.TryAcquireWithEpoch(permits, now);
            if (lease.Limit is null)
            {
                ((ICollection<KeyValuePair<string, TokenBucketPartition>>)_partitions)
                    .Remove(new KeyValuePair<string, TokenBucketPartition>(key, partition));
                continue;
            }

            epochTicks = acquiredTicks;
            RateLimitingMetrics.RecordElapsed("token_bucket", lease.IsAcquired ? "acquired" : "rejected", startTimestamp);
            return lease;
        }
    }

    private void PruneIdlePartitions(DateTimeOffset now)
    {
        foreach (var pair in _partitions)
        {
            if (pair.Value.TryRetireIfIdle(now))
            {
                ((ICollection<KeyValuePair<string, TokenBucketPartition>>)_partitions).Remove(pair);
            }
        }
    }
}
