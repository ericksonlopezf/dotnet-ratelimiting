// Copyright © Erickson Lopez. MIT License.
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Defines a rate limiter capable of epoch-scoped, asynchronous permit compensation when participating in a <see cref="CompositeRateLimiter"/>.
/// </summary>
public interface IAsyncRollbackableRateLimiter : IRateLimiter
{
    /// <summary>
    /// Attempts to acquire permits and returns both the <see cref="RateLimitLease"/> and an epoch-stamped <see cref="RateLimitRollbackToken"/>.
    /// </summary>
    /// <param name="key">The partition identifier.</param>
    /// <param name="permits">The number of permits requested.</param>
    /// <param name="cancellationToken">A token used to cancel the operation prior to completion.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains a <see cref="Result{TValue}"/> wrapping the lease and rollback token.
    /// </returns>
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Compensates previously acquired permits scoped strictly to the acquisition epoch recorded in <paramref name="token"/>.
    /// </summary>
    /// <param name="token">The epoch-scoped rollback token returned by <see cref="AcquireWithRollbackAsync"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the rollback operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) rollback operation.</returns>
    ValueTask RollbackAsync(
        RateLimitRollbackToken token,
        CancellationToken cancellationToken = default);
}
