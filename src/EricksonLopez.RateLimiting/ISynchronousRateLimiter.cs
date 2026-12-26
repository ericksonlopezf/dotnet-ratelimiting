// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Defines a zero-allocation synchronous fast-path contract for CPU-bound in-memory rate limiters.
/// </summary>
/// <remarks>
/// Enables latency-critical callers and <c>RateLimitingMiddleware</c> to evaluate quotas directly on the stack
/// without allocating a <c>Task&lt;Result&lt;RateLimitLease&gt;&gt;</c> wrapper on the managed heap.
/// </remarks>
public interface ISynchronousRateLimiter : IRateLimiter
{
    /// <summary>
    /// Synchronously evaluates permit availability for the specified partition key without heap task wrapper allocation.
    /// </summary>
    /// <param name="key">The unique identifier for the rate limit partition.</param>
    /// <param name="permits">The number of permits requested; must be greater than or equal to 1.</param>
    /// <param name="lease">When this method returns, contains the evaluated <see cref="RateLimitLease"/> value.</param>
    /// <returns><see langword="true"/> if the requested permits were acquired; otherwise, <see langword="false"/>.</returns>
    bool TryAcquire(string key, int permits, out RateLimitLease lease);
}
