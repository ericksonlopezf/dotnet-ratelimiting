// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Represents the current defensive lockout evaluation state for a tracked client or device key.
/// </summary>
/// <remarks>
/// An uninitialized <c>default(LockoutStatus)</c> represents an unlocked state with
/// <see cref="IsLockedOut"/> set to <see langword="false"/>, <see cref="RetryAfter"/> equal to
/// <see cref="TimeSpan.Zero"/>, and <see cref="FailureCount"/> equal to <c>0</c>.
/// </remarks>
/// <param name="IsLockedOut">A value indicating whether the key is currently blocked by an active lockout lease.</param>
/// <param name="RetryAfter">The remaining lockout duration before the key may retry, or <see cref="TimeSpan.Zero"/> when not locked out.</param>
/// <param name="FailureCount">The number of recorded authentication failures within the active observation window or lockout.</param>
public readonly record struct LockoutStatus(
    bool IsLockedOut,
    TimeSpan RetryAfter,
    long FailureCount)
{
    /// <summary>
    /// Creates a <see cref="LockoutStatus"/> representing a non-locked state.
    /// </summary>
    /// <param name="failureCount">The number of recorded failures in the current window.</param>
    /// <returns>An unlocked <see cref="LockoutStatus"/> instance.</returns>
    public static LockoutStatus Allowed(long failureCount = 0) =>
        new(false, TimeSpan.Zero, Math.Max(0L, failureCount));

    /// <summary>
    /// Creates a <see cref="LockoutStatus"/> representing an active lockout state.
    /// </summary>
    /// <param name="retryAfter">The remaining duration until the lockout expires.</param>
    /// <param name="failureCount">The total failure count associated with the lockout.</param>
    /// <returns>A locked <see cref="LockoutStatus"/> instance.</returns>
    public static LockoutStatus Locked(TimeSpan retryAfter, long failureCount) =>
        new(
            true,
            TimeSpan.FromTicks(Math.Max(0L, retryAfter.Ticks)),
            Math.Max(0L, failureCount));
}
