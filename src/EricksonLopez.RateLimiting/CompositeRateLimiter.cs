// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Evaluates multiple child rate limiters in sequential order using conjunction logic.
/// </summary>
/// <remarks>
/// <para>
/// All child limiters must grant a lease for the overall acquisition to succeed.
/// If any child limiter rejects or fails, previously acquired leases in the chain are rolled back
/// in reverse order using epoch-scoped compensation (<see cref="IAsyncRollbackableRateLimiter"/>) and
/// exception-isolated lease disposal.
/// </para>
/// </remarks>
public sealed class CompositeRateLimiter : IRateLimiter, IAsyncRollbackableRateLimiter, IRollbackableRateLimiter
{
    private readonly IRateLimiter[] _limiters;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeRateLimiter"/> class with the specified child limiters.
    /// </summary>
    /// <param name="limiters">The ordered sequence of child rate limiters to evaluate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="limiters"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="limiters"/> contains no elements or contains a <see langword="null"/> element.</exception>
    public CompositeRateLimiter(IEnumerable<IRateLimiter> limiters)
    {
        ArgumentNullException.ThrowIfNull(limiters);

        var list = new List<IRateLimiter>();
        foreach (var limiter in limiters)
        {
            if (limiter is null)
            {
                throw new ArgumentException("Child rate limiters cannot contain null elements.", nameof(limiters));
            }

            list.Add(limiter);
        }

        if (list.Count == 0)
        {
            throw new ArgumentException("At least one child rate limiter must be specified.", nameof(limiters));
        }

        _limiters = list.ToArray();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeRateLimiter"/> class with child limiters provided as an array.
    /// </summary>
    /// <param name="limiters">The array of child rate limiters to evaluate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="limiters"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="limiters"/> contains no elements or contains a <see langword="null"/> element.</exception>
    public CompositeRateLimiter(params IRateLimiter[] limiters)
        : this((IEnumerable<IRateLimiter>)limiters)
    {
    }

    /// <summary>
    /// Gets the ordered collection of child rate limiters evaluated by this instance.
    /// </summary>
    public IReadOnlyList<IRateLimiter> Limiters => _limiters;

    /// <inheritdoc/>
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease is an intentional zero-allocation readonly record struct contract.")]
    public async Task<Result<RateLimitLease>> AcquireAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default)
    {
        var result = await AcquireInternalAsync(key, permits, captureOuterRollback: false, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<RateLimitLease>.Success(result.Value.Lease)
            : Result<RateLimitLease>.Failure(result.Error);
    }

    /// <inheritdoc />
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default) =>
        new(AcquireInternalAsync(key, permits, captureOuterRollback: true, cancellationToken));

    /// <inheritdoc />
    public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default) =>
        token.CustomRollback is not null ? token.CustomRollback(cancellationToken) : ValueTask.CompletedTask;

    void IRollbackableRateLimiter.RollbackPermits(string key, int permits)
    {
        foreach (var limiter in _limiters)
        {
            if (limiter is IRollbackableRateLimiter rollbackable)
            {
                rollbackable.RollbackPermits(key, permits);
            }
        }
    }

    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    private async Task<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireInternalAsync(
        string key,
        int permits,
        bool captureOuterRollback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();

        var acquiredLeases = new RateLimitLease[_limiters.Length];
        var rollbackTokens = new RateLimitRollbackToken[_limiters.Length];
        var hasAsyncRollback = new bool[_limiters.Length];
        int acquiredCount = 0;
        bool anyDisposable = false;
        int minRemaining = int.MaxValue;
        int? minLimit = null;
        DateTimeOffset? maxResetTime = null;

        try
        {
            for (int i = 0; i < _limiters.Length; i++)
            {
                var limiter = _limiters[i];
                RateLimitLease lease;
                RateLimitRollbackToken childToken = default;
                bool isAsyncRollbackable = limiter is IAsyncRollbackableRateLimiter;

                if (limiter is IAsyncRollbackableRateLimiter asyncRollbackable)
                {
                    var rbResult = await asyncRollbackable.AcquireWithRollbackAsync(key, permits, cancellationToken).ConfigureAwait(false);
                    if (rbResult.IsFailure)
                    {
                        await RollbackAcquiredAsync(key, permits, acquiredLeases, rollbackTokens, hasAsyncRollback, acquiredCount).ConfigureAwait(false);
                        RateLimitingMetrics.RecordElapsed("composite", "failed", startTimestamp);
                        return Result<(RateLimitLease, RateLimitRollbackToken)>.Failure(rbResult.Error);
                    }

                    (lease, childToken) = rbResult.Value;
                }
                else
                {
                    var result = await limiter.AcquireAsync(key, permits, cancellationToken).ConfigureAwait(false);
                    if (result.IsFailure)
                    {
                        await RollbackAcquiredAsync(key, permits, acquiredLeases, rollbackTokens, hasAsyncRollback, acquiredCount).ConfigureAwait(false);
                        RateLimitingMetrics.RecordElapsed("composite", "failed", startTimestamp);
                        return Result<(RateLimitLease, RateLimitRollbackToken)>.Failure(result.Error);
                    }

                    lease = result.Value;
                }

                if (!lease.IsAcquired)
                {
                    await RollbackAcquiredAsync(key, permits, acquiredLeases, rollbackTokens, hasAsyncRollback, acquiredCount).ConfigureAwait(false);
                    RateLimitingMetrics.RecordElapsed("composite", "rejected", startTimestamp);

                    var retryAfter = lease.RetryAfter ?? TimeSpan.FromSeconds(1);
                    var rejectedRemaining = Math.Min(minRemaining, lease.RemainingPermits);
                    var rejectedLease = RateLimitLease.Rejected(retryAfter, lease.ResetTime, lease.Limit ?? minLimit, rejectedRemaining);
                    return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejectedLease, default));
                }

                if (lease.DisposeAction is not null)
                {
                    anyDisposable = true;
                }

                acquiredLeases[acquiredCount] = lease;
                rollbackTokens[acquiredCount] = childToken;
                hasAsyncRollback[acquiredCount] = isAsyncRollbackable;
                acquiredCount++;

                minRemaining = Math.Min(minRemaining, lease.RemainingPermits);

                if (lease.Limit.HasValue)
                {
                    minLimit = minLimit.HasValue ? Math.Min(minLimit.Value, lease.Limit.Value) : lease.Limit.Value;
                }

                if (lease.ResetTime.HasValue)
                {
                    maxResetTime = !maxResetTime.HasValue || lease.ResetTime.Value > maxResetTime.Value ? lease.ResetTime : maxResetTime;
                }
            }
        }
        catch
        {
            await RollbackAcquiredAsync(key, permits, acquiredLeases, rollbackTokens, hasAsyncRollback, acquiredCount).ConfigureAwait(false);
            throw;
        }

        RateLimitingMetrics.RecordElapsed("composite", "acquired", startTimestamp);

        Action? combinedDispose = BuildCombinedDispose(acquiredLeases, acquiredCount, anyDisposable);

        var finalLease = RateLimitLease.Successful(
            minRemaining,
            maxResetTime,
            combinedDispose,
            minLimit);

        RateLimitRollbackToken outerToken = default;
        if (captureOuterRollback)
        {
            var rolledBackFlag = 0;
            outerToken = new RateLimitRollbackToken(key, permits, 0L)
            {
                CustomRollback = async _ =>
                {
                    if (Interlocked.Exchange(ref rolledBackFlag, 1) == 0)
                    {
                        // Compensate quotas only (Concurrency slots are released via finalLease.Dispose() by outer Composite)
                        await RollbackQuotasOnlyAsync(key, permits, rollbackTokens, hasAsyncRollback, acquiredCount).ConfigureAwait(false);
                    }
                }
            };
        }

        return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((finalLease, outerToken));
    }

    private static Action? BuildCombinedDispose(RateLimitLease[] acquiredLeases, int acquiredCount, bool anyDisposable)
    {
        if (!anyDisposable)
        {
            return null;
        }

        var disposedFlag = 0;
        return () =>
        {
            if (Interlocked.Exchange(ref disposedFlag, 1) != 0)
            {
                return;
            }

            List<Exception>? exceptions = null;
            for (int j = acquiredCount - 1; j >= 0; j--)
            {
                try
                {
                    acquiredLeases[j].Dispose();
                }
                catch (Exception ex)
                {
                    exceptions ??= [];
                    exceptions.Add(ex);
                }
            }

            if (exceptions is not null)
            {
                throw new AggregateException(exceptions);
            }
        };
    }

    private async ValueTask RollbackAcquiredAsync(
        string key,
        int permits,
        RateLimitLease[] leases,
        RateLimitRollbackToken[] tokens,
        bool[] hasAsyncRollback,
        int count)
    {
        List<Exception>? exceptions = null;

        for (int i = count - 1; i >= 0; i--)
        {
            try
            {
                leases[i].Dispose();
            }
            catch (Exception ex)
            {
                exceptions ??= [];
                exceptions.Add(ex);
            }

            try
            {
                if (hasAsyncRollback[i] && _limiters[i] is IAsyncRollbackableRateLimiter asyncRb)
                {
                    await asyncRb.RollbackAsync(tokens[i], CancellationToken.None).ConfigureAwait(false);
                }
                else if (_limiters[i] is IRollbackableRateLimiter syncRb)
                {
                    syncRb.RollbackPermits(key, permits);
                }
            }
            catch (Exception ex)
            {
                exceptions ??= [];
                exceptions.Add(ex);
            }
        }

        if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }

    private async ValueTask RollbackQuotasOnlyAsync(
        string key,
        int permits,
        RateLimitRollbackToken[] tokens,
        bool[] hasAsyncRollback,
        int count)
    {
        List<Exception>? exceptions = null;

        for (int i = count - 1; i >= 0; i--)
        {
            try
            {
                if (hasAsyncRollback[i] && _limiters[i] is IAsyncRollbackableRateLimiter asyncRb)
                {
                    await asyncRb.RollbackAsync(tokens[i], CancellationToken.None).ConfigureAwait(false);
                }
                else if (_limiters[i] is IRollbackableRateLimiter syncRb)
                {
                    syncRb.RollbackPermits(key, permits);
                }
            }
            catch (Exception ex)
            {
                exceptions ??= [];
                exceptions.Add(ex);
            }
        }

        if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }
}
