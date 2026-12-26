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
/// Controls the number of concurrent in-flight operations permitted per partition key.
/// </summary>
/// <remarks>
/// <para>
/// Permit acquisition and release within each <see cref="ConcurrencyPartition"/> use lock-free
/// atomic <see cref="System.Threading.Interlocked.CompareExchange(ref int, int, int)"/> operations,
/// guaranteeing bounded latency under high concurrency without spin-wait queuing.
/// </para>
/// <para>
/// Partition lookup via <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/>
/// uses its own internal locking for structural modifications. Idle partition pruning iterates
/// the full partition set and is throttled via a monotonic cooldown under saturation.
/// </para>
/// <para>
/// Disposing an acquired <see cref="RateLimitLease"/> releases allocated permits back to the
/// partition atomically via a one-shot disposer, preventing double-release.
/// </para>
/// </remarks>
public sealed class ConcurrencyRateLimiter : ISynchronousRateLimiter
{
    private readonly ConcurrentDictionary<string, ConcurrencyPartition> _partitions = new(StringComparer.Ordinal);
    private readonly int _permitLimit;
    private readonly int _maxPartitions;
    private readonly Action _notifyPartitionIdle;
    private long _idleTransitionEpoch;
    private long _lastSaturatedIdleEpoch = -1L;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConcurrencyRateLimiter"/> class using the specified options.
    /// </summary>
    /// <param name="options">The configuration options for the rate limiter, or <see langword="null"/> to use default options.</param>
    public ConcurrencyRateLimiter(ConcurrencyRateLimiterOptions? options = null)
    {
        var resolved = options ?? new ConcurrencyRateLimiterOptions();
        _permitLimit = resolved.PermitLimit;
        _maxPartitions = resolved.MaxPartitions;
        _notifyPartitionIdle = () => Interlocked.Increment(ref _idleTransitionEpoch);
    }

    /// <inheritdoc/>
    public bool TryAcquire(string key, int permits, out RateLimitLease lease)
    {
        lease = AcquireCore(key, permits, CancellationToken.None);
        return lease.IsAcquired;
    }

    /// <inheritdoc/>
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease is an intentional zero-allocation readonly record struct contract.")]
    public Task<Result<RateLimitLease>> AcquireAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<RateLimitLease>.Success(AcquireCore(key, permits, cancellationToken)));

    private RateLimitLease AcquireCore(
        string key,
        int permits,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();

        while (true)
        {
            if (!_partitions.TryGetValue(key, out var partition))
            {
                if (permits > _permitLimit)
                {
                    RateLimitingMetrics.RecordElapsed("concurrency", "rejected", startTimestamp);
                    return RateLimitLease.Rejected(
                        retryAfter: TimeSpan.FromMilliseconds(50),
                        resetTime: null,
                        limit: _permitLimit,
                        remainingPermits: _permitLimit);
                }

                lock (_partitions)
                {
                    if (!_partitions.TryGetValue(key, out partition))
                    {
                        if (_partitions.Count >= _maxPartitions)
                        {
                            var observedEpoch = Volatile.Read(ref _idleTransitionEpoch);
                            if (observedEpoch == _lastSaturatedIdleEpoch)
                            {
                                RateLimitingMetrics.RecordElapsed("concurrency", "rejected", startTimestamp);
                                return RateLimitLease.Rejected(
                                    retryAfter: TimeSpan.FromMilliseconds(50),
                                    resetTime: null,
                                    limit: _permitLimit,
                                    remainingPermits: 0);
                            }

                            PruneIdlePartitions();
                            if (_partitions.Count >= _maxPartitions)
                            {
                                _lastSaturatedIdleEpoch = observedEpoch;
                                RateLimitingMetrics.RecordElapsed("concurrency", "rejected", startTimestamp);
                                return RateLimitLease.Rejected(
                                    retryAfter: TimeSpan.FromMilliseconds(50),
                                    resetTime: null,
                                    limit: _permitLimit,
                                    remainingPermits: 0);
                            }
                        }

                        partition = new ConcurrencyPartition(_permitLimit);
                        _partitions[key] = partition;
                    }
                }
            }

            var result = partition.TryAcquireEx(permits, out var remainingPermits);

            if (result == ConcurrencyAcquireResult.Retired)
            {
                ((ICollection<KeyValuePair<string, ConcurrencyPartition>>)_partitions)
                    .Remove(new KeyValuePair<string, ConcurrencyPartition>(key, partition));
                continue;
            }

            if (result == ConcurrencyAcquireResult.Acquired)
            {
                RateLimitingMetrics.RecordElapsed("concurrency", "acquired", startTimestamp);

                var disposer = new OneShotDisposer(partition, permits, _notifyPartitionIdle);
                return RateLimitLease.Successful(
                    remainingPermits,
                    resetTime: null,
                    disposeAction: disposer.Dispose,
                    limit: _permitLimit);
            }

            RateLimitingMetrics.RecordElapsed("concurrency", "rejected", startTimestamp);

            return RateLimitLease.Rejected(
                retryAfter: TimeSpan.FromMilliseconds(50),
                resetTime: null,
                limit: _permitLimit,
                remainingPermits: remainingPermits);
        }
    }

    private void PruneIdlePartitions()
    {
        foreach (var pair in _partitions)
        {
            if (pair.Value.TryRetire())
            {
                ((ICollection<KeyValuePair<string, ConcurrencyPartition>>)_partitions).Remove(pair);
            }
        }
    }
}
