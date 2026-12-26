// Copyright © Erickson Lopez. MIT License.
using Microsoft.Extensions.Logging;

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Zero-allocation structured log definitions for <see cref="DefensiveLockoutMiddleware"/>.
/// </summary>
internal static partial class DefensiveLockoutLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Defensive perimeter lockout active for Client IP {ClientIp}. Retry after {RetryAfterSeconds}s.")]
    internal static partial void IpLockedOut(ILogger logger, string clientIp, int retryAfterSeconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Defensive perimeter lockout active for Device Token. Retry after {RetryAfterSeconds}s.")]
    internal static partial void DeviceLockedOut(ILogger logger, int retryAfterSeconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Defensive lockout store operation failed for key '{Key}' ({ErrorCode}: {ErrorDescription}).")]
    internal static partial void StoreEvaluationFailed(ILogger logger, string key, string errorCode, string errorDescription);
}
