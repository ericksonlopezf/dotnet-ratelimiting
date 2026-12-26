// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Enforces HTTP rate limits on incoming requests and injects standard rate limit headers into responses.
/// </summary>
public sealed class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly RateLimitingMiddlewareOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next request processing delegate in the HTTP pipeline.</param>
    /// <param name="options">The configuration options accessor for rate limiting behavior.</param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> or <paramref name="options"/> is <see langword="null"/>, or <paramref name="options"/>.<see cref="IOptions{TOptions}.Value"/> is <see langword="null"/>.</exception>
    public RateLimitingMiddleware(
        RequestDelegate next,
        IOptions<RateLimitingMiddlewareOptions> options)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Processes an incoming HTTP request, enforcing rate limits and attaching response headers.
    /// </summary>
    /// <param name="context">The HTTP context for the current request.</param>
    /// <param name="rateLimiter">The optional rate limiter instance resolved from dependency injection.</param>
    /// <param name="policyRegistry">The optional rate limiter policy registry resolved from dependency injection.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous middleware execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The endpoint requires a named rate limiting policy that is not registered in the active <see cref="IRateLimiterPolicyRegistry"/>.</exception>
    public async Task InvokeAsync(
        HttpContext context,
        IRateLimiter? rateLimiter = null,
        IRateLimiterPolicyRegistry? policyRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var effectivePath = context.Request.PathBase.Add(context.Request.Path);
        if (PathPrefixMatcher.IsExcluded(effectivePath, _options.ExcludedPathPrefixes))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        policyRegistry ??= context.RequestServices?.GetService<IRateLimiterPolicyRegistry>();

        string? activePolicyName = null;
        var endpoint = context.GetEndpoint();
        if (endpoint != null)
        {
            if (endpoint.Metadata.GetMetadata<IDisableRateLimitingMetadata>() != null)
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            var enableMeta = endpoint.Metadata.GetMetadata<IEnableRateLimitingMetadata>();
            if (enableMeta != null)
            {
                activePolicyName = enableMeta.PolicyName;
                var policyLimiter = policyRegistry?.GetPolicy(activePolicyName);
                if (policyLimiter == null)
                {
                    throw new InvalidOperationException($"Rate limiting policy '{activePolicyName}' is not registered.");
                }

                rateLimiter = policyLimiter;
            }
        }

        rateLimiter ??= policyRegistry?.DefaultLimiter ?? context.RequestServices?.GetService<IRateLimiter>();
        if (rateLimiter == null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        string key;
        if (activePolicyName is not null &&
            _options.PolicyPartitionKeyResolvers.TryGetValue(activePolicyName, out var policyResolver) &&
            policyResolver is not null)
        {
            key = policyResolver(context);
        }
        else
        {
            key = _options.PartitionKeyResolver(context);
        }

        if (string.IsNullOrEmpty(key))
        {
            key = "anonymous";
        }

        if (activePolicyName is not null && _options.ScopePartitionKeyToPolicyName)
        {
            key = $"policy:{RateLimitingMiddlewareOptions.EscapePartitionComponent(activePolicyName)}:{key}";
        }

        RateLimitLease evaluatedLease;
        if (rateLimiter is ISynchronousRateLimiter syncLimiter)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            _ = syncLimiter.TryAcquire(key, _options.PermitCost, out evaluatedLease);
        }
        else
        {
            var leaseResult = await rateLimiter.AcquireAsync(key, _options.PermitCost, context.RequestAborted).ConfigureAwait(false);

            if (leaseResult.IsFailure)
            {
                var failureCallback = _options.OnInfrastructureFailure ?? _options.OnRedisFailure;
                if (failureCallback != null)
                {
                    var statusBefore = context.Response.StatusCode;
                    var canSeek = context.Response.Body.CanSeek;
                    var lengthBefore = canSeek ? context.Response.Body.Length : 0L;
                    await failureCallback(context, leaseResult.Error, context.RequestAborted).ConfigureAwait(false);
                    var bodyWritten = canSeek && context.Response.Body.Length > lengthBefore;

                    if (context.Response.HasStarted ||
                        bodyWritten ||
                        context.Response.StatusCode != statusBefore ||
                        context.Response.StatusCode >= StatusCodes.Status400BadRequest)
                    {
                        return;
                    }
                }

                if (_options.FailClosed)
                {
                    if (!context.Response.HasStarted)
                    {
                        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        context.Response.ContentType = "application/json";
                        var encodedCode = JsonEncodedText.Encode(leaseResult.Error.Code);
                        var failureJson = $"{{\"code\":\"{encodedCode}\",\"error\":\"Service temporarily unavailable.\"}}";
                        await context.Response.WriteAsync(failureJson, context.RequestAborted).ConfigureAwait(false);
                    }

                    return;
                }

                await _next(context).ConfigureAwait(false);
                return;
            }

            evaluatedLease = leaseResult.Value;
        }

        using var lease = evaluatedLease;
        var response = context.Response;

        if (!response.HasStarted)
        {
            var limitQuota = lease.Limit ?? _options.PermitCost;
            response.Headers[RateLimitingHeaders.Limit] = limitQuota.ToString(CultureInfo.InvariantCulture);
            response.Headers[RateLimitingHeaders.Remaining] = lease.RemainingPermits.ToString(CultureInfo.InvariantCulture);

            if (lease.ResetTime.HasValue)
            {
                response.Headers[RateLimitingHeaders.Reset] = lease.ResetTime.Value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
        }

        if (!lease.IsAcquired)
        {
            var retryAfterSeconds = ComputeRetryAfterSeconds(lease.RetryAfter);

            if (!response.HasStarted)
            {
                response.Headers[RateLimitingHeaders.RetryAfter] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            }

            if (_options.OnRejected != null)
            {
                await _options.OnRejected(context, lease, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            if (!response.HasStarted)
            {
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                response.ContentType = "application/json";

                var json = $"{{\"code\":\"RateLimitExceeded\",\"error\":\"Rate limit exceeded. Please retry after {retryAfterSeconds} seconds.\"}}";
                await response.WriteAsync(json, context.RequestAborted).ConfigureAwait(false);
            }

            return;
        }

        await _next(context).ConfigureAwait(false);
    }

    private static int ComputeRetryAfterSeconds(TimeSpan? retryAfter)
    {
        if (!retryAfter.HasValue)
        {
            return 1;
        }

        return (int)Math.Clamp(Math.Ceiling(retryAfter.Value.TotalSeconds), 1.0, int.MaxValue);
    }
}
