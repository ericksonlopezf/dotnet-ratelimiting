// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Specifies configuration options for the ASP.NET Core rate limiting middleware.
/// </summary>
public sealed class RateLimitingMiddlewareOptions
{
    private Func<HttpContext, string>? _customPartitionKeyResolver;
    private int _permitCost = 1;
    private IList<string> _excludedPathPrefixes = ["/health"];
    private IList<string> _tenantClaimTypes = ["tenant_id", "tid", "company_id"];
    private IList<string> _userClaimTypes = ["sub", ClaimTypes.NameIdentifier, "uid"];

    /// <summary>
    /// Gets or sets the delegate used to resolve the partition key from an incoming HTTP request.
    /// </summary>
    /// <remarks>
    /// Defaults to post-<c>UseAuthentication()</c> tenant/user claim partitioning (<c>tenant:{tid}:user:{uid}</c>)
    /// with percent-encoded delimiter protection when <see cref="HttpContext.User"/> is authenticated, falling back to
    /// canonicalized socket client IP via <see cref="ClientIpNormalizer"/> (or <c>"anonymous"</c> when no socket address is present).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public Func<HttpContext, string> PartitionKeyResolver
    {
        get => _customPartitionKeyResolver ?? ResolveDefaultPartitionKey;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _customPartitionKeyResolver = value;
        }
    }

    /// <summary>
    /// Gets a case-insensitive dictionary of per-policy partition key resolver overrides indexed by policy name.
    /// </summary>
    /// <remarks>
    /// Enables distinct named policies within the same application to partition traffic by different dimensions
    /// (for example, partitioning <c>"login"</c> by client IP while partitioning <c>"orders"</c> by authenticated tenant/user).
    /// </remarks>
    public IDictionary<string, Func<HttpContext, string>> PolicyPartitionKeyResolvers { get; } =
        new Dictionary<string, Func<HttpContext, string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets a value indicating whether named-policy requests automatically prefix the resolved partition key
    /// with <c>policy:{policyName}:</c> to isolate quotas when multiple policies share a distributed key namespace.
    /// </summary>
    /// <value><see langword="true"/> to prefix partition keys with the policy name; otherwise, <see langword="false"/>. The default value is <see langword="false"/>.</value>
    public bool ScopePartitionKeyToPolicyName { get; set; }

    /// <summary>
    /// Gets or sets the default partition key format compatibility mode used by <see cref="ResolveDefaultPartitionKey"/>.
    /// </summary>
    /// <value>A <see cref="PartitionKeyCompatibilityMode"/> value. The default value is <see cref="PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp"/>.</value>
    public PartitionKeyCompatibilityMode KeyCompatibilityMode { get; set; } =
        PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp;

    /// <summary>
    /// Gets or sets the request path prefixes (such as Kubernetes health and readiness probes) excluded from rate limiting.
    /// </summary>
    /// <value>A non-null list of path prefixes matched via canonicalized segment comparison. The default value is <c>["/health"]</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public IList<string> ExcludedPathPrefixes
    {
        get => _excludedPathPrefixes;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _excludedPathPrefixes = value;
        }
    }

    /// <summary>
    /// Gets or sets the ordered claim types inspected on authenticated principals to extract the tenant partition identifier.
    /// </summary>
    /// <value>A non-null list of claim type names checked in order. The default value is <c>["tenant_id", "tid", "company_id"]</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public IList<string> TenantClaimTypes
    {
        get => _tenantClaimTypes;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _tenantClaimTypes = value;
        }
    }

    /// <summary>
    /// Gets or sets the ordered claim types inspected on authenticated principals to extract the user partition identifier.
    /// </summary>
    /// <value>A non-null list of claim type names checked in order. The default value is <c>["sub", ClaimTypes.NameIdentifier, "uid"]</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public IList<string> UserClaimTypes
    {
        get => _userClaimTypes;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _userClaimTypes = value;
        }
    }

    /// <summary>
    /// Gets or sets the permit cost evaluated per HTTP request.
    /// </summary>
    /// <value>An integer greater than or equal to <c>1</c> permit per request. The default value is <c>1</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int PermitCost
    {
        get => _permitCost;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "PermitCost must be at least 1.");
            }

            _permitCost = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether requests should be rejected with a 503 Service Unavailable status when the rate limiter fails.
    /// </summary>
    /// <value><see langword="true"/> to fail closed with HTTP 503; <see langword="false"/> to fail open. The default value is <see langword="false"/>.</value>
    public bool FailClosed { get; set; }

    /// <summary>
    /// Gets or sets an optional callback invoked when a request is rejected due to rate limiting.
    /// </summary>
    /// <value>An asynchronous rejection callback, or <see langword="null"/> to write the default JSON HTTP 429 response. The default value is <see langword="null"/>.</value>
    public Func<HttpContext, RateLimitLease, CancellationToken, Task>? OnRejected { get; set; }

    /// <summary>
    /// Gets or sets an optional backend-agnostic callback invoked when rate limit evaluation fails due to an infrastructure error.
    /// </summary>
    /// <value>An asynchronous failure callback, or <see langword="null"/>. The default value is <see langword="null"/>.</value>
    /// <remarks>
    /// When <see cref="FailClosed"/> is <see langword="false"/> and the callback only emits diagnostic headers or logs
    /// without starting the HTTP response or setting an error status code, the request automatically proceeds to the next middleware in the pipeline.
    /// </remarks>
    public Func<HttpContext, Error, CancellationToken, Task>? OnInfrastructureFailure { get; set; }

    /// <summary>
    /// Gets or sets an optional callback invoked when rate limit evaluation fails due to a distributed store error.
    /// </summary>
    /// <value>An asynchronous failure callback, or <see langword="null"/>. The default value is <see langword="null"/>.</value>
    /// <remarks>
    /// Retained for source and binary compatibility alongside <see cref="OnInfrastructureFailure"/>.
    /// When <see cref="FailClosed"/> is <see langword="false"/> and the callback only attaches diagnostic headers or logs
    /// without writing a response body or changing <see cref="HttpResponse.StatusCode"/>, the middleware continues to the next middleware in the pipeline.
    /// </remarks>
    public Func<HttpContext, Error, CancellationToken, Task>? OnRedisFailure { get; set; }

    /// <summary>
    /// Resolves a partition key prioritizing authenticated tenant/user claims and falling back to normalized client IP.
    /// </summary>
    /// <param name="context">The HTTP context to inspect.</param>
    /// <returns>The resolved partition key string.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public string ResolveDefaultPartitionKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (KeyCompatibilityMode == PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly)
        {
            return context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
        }

        var principal = context.User;
        if (principal?.Identity?.IsAuthenticated == true)
        {
            var tenantId = FindFirstNonEmptyClaim(principal, _tenantClaimTypes);
            var userId = FindFirstNonEmptyClaim(principal, _userClaimTypes);
            if (userId is null && !string.IsNullOrWhiteSpace(principal.Identity.Name))
            {
                userId = principal.Identity.Name.Trim();
            }

            if (tenantId is not null && userId is not null)
            {
                return $"tenant:{EscapePartitionComponent(tenantId)}:user:{EscapePartitionComponent(userId)}";
            }

            if (tenantId is not null)
            {
                return $"tenant:{EscapePartitionComponent(tenantId)}";
            }

            if (userId is not null)
            {
                return $"user:{EscapePartitionComponent(userId)}";
            }
        }

        return ClientIpNormalizer.Normalize(context.Connection.RemoteIpAddress, fallback: "anonymous");
    }

    internal static string EscapePartitionComponent(string value) =>
        value.AsSpan().IndexOfAny('%', ':') >= 0
            ? value.Replace("%", "%25", StringComparison.Ordinal).Replace(":", "%3A", StringComparison.Ordinal)
            : value;

    private static string? FindFirstNonEmptyClaim(ClaimsPrincipal principal, IList<string> claimTypes)
    {
        for (var i = 0; i < claimTypes.Count; i++)
        {
            var type = claimTypes[i];
            if (!string.IsNullOrWhiteSpace(type))
            {
                var claim = principal.FindFirst(type);
                if (claim is not null && !string.IsNullOrWhiteSpace(claim.Value))
                {
                    return claim.Value.Trim();
                }
            }
        }

        return null;
    }
}
