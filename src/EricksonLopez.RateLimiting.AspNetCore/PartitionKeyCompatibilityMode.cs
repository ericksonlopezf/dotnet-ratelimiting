// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Specifies the default partition key resolution strategy used by <see cref="RateLimitingMiddlewareOptions"/>.
/// </summary>
public enum PartitionKeyCompatibilityMode
{
    /// <summary>
    /// Specifies prioritizing authenticated tenant and user claims with delimiter percent-encoding, falling back to canonicalized client IP via <see cref="ClientIpNormalizer"/>.
    /// </summary>
    V2AuthenticatedClaimsAndNormalizedIp = 0,

    /// <summary>
    /// Specifies restoring legacy v1.0 behavior resolving <c>HttpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous"</c> for rolling distributed cluster upgrades.
    /// </summary>
    V1LegacyRemoteIpOnly = 1
}
