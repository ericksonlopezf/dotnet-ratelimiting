// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Captures the epoch-scoped compensation state required to safely roll back an acquired rate limit quota
/// when a downstream stage in a composite rate limiter rejects or fails.
/// </summary>
/// <remarks>
/// Passing an uninitialized <c>default(RateLimitRollbackToken)</c> (where <see cref="Key"/> is <see langword="null"/>
/// or <see cref="Permits"/> is <c>0</c>) to <see cref="IAsyncRollbackableRateLimiter.RollbackAsync"/> is a safe no-op.
/// </remarks>
/// <param name="Key">The partition key against which permits were acquired.</param>
/// <param name="Permits">The number of permits acquired.</param>
/// <param name="EpochIndex">The algorithm-specific window index, segment index, or timestamp epoch at acquisition time.</param>
/// <param name="OperationId">The optional distributed request identifier used to compensate exact remote entries.</param>
public readonly record struct RateLimitRollbackToken(
    string Key,
    int Permits,
    long EpochIndex,
    string? OperationId = null)
{
    internal Func<CancellationToken, ValueTask>? CustomRollback { get; init; }
}
