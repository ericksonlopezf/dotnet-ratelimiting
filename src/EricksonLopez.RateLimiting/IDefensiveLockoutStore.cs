// Copyright © Erickson Lopez. MIT License.
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Defines a thread-safe persistence store for tracking failed authentication bursts and enforcing defensive lockouts across single or distributed application nodes.
/// </summary>
public interface IDefensiveLockoutStore
{
    /// <summary>
    /// Evaluates whether the specified partition key is currently subject to an active defensive lockout.
    /// </summary>
    /// <param name="key">The normalized partition key (for example, <c>ip:203.0.113.10</c> or <c>dev:token</c>).</param>
    /// <param name="cancellationToken">A token used to cancel the asynchronous store operation.</param>
    /// <returns>A result containing the current <see cref="LockoutStatus"/> for <paramref name="key"/>.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentException"><paramref name="key"/> is empty or consists only of white-space characters.</exception>
    /// <exception cref="System.OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically records a failed authentication attempt for the specified key and transitions it to a locked state if the configured threshold is reached.
    /// </summary>
    /// <param name="key">The normalized partition key.</param>
    /// <param name="cancellationToken">A token used to cancel the asynchronous store operation.</param>
    /// <returns>A result containing the updated <see cref="LockoutStatus"/> after recording the failure.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentException"><paramref name="key"/> is empty or consists only of white-space characters.</exception>
    /// <exception cref="System.OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears any recorded failure counters and active lockout state for the specified key.
    /// </summary>
    /// <param name="key">The normalized partition key to reset.</param>
    /// <param name="cancellationToken">A token used to cancel the asynchronous store operation.</param>
    /// <returns>A result indicating whether the reset succeeded.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentException"><paramref name="key"/> is empty or consists only of white-space characters.</exception>
    /// <exception cref="System.OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    Task<global::EricksonLopez.Result.Result> ResetAsync(string key, CancellationToken cancellationToken = default);
}
