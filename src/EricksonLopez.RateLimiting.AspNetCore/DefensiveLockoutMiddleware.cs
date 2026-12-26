// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Enforces distributed or in-memory defensive lockouts against credential-stuffing and brute-force sweeps.
/// </summary>
/// <remarks>
/// Evaluates normalized Client IP and optional device token headers as independent lockout perimeters so
/// rotating or spoofing <c>Device-Token</c> headers can never bypass an active IP lockout, while excluding
/// configured probe prefixes such as <c>/health</c>, <c>/health/live</c>, and <c>/health/ready</c>.
/// </remarks>
public sealed class DefensiveLockoutMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<DefensiveLockoutMiddleware> _logger;
    private readonly DefensiveLockoutOptions _options;

    /// <summary>
    /// Creates the defensive lockout middleware using <paramref name="options"/> or default <see cref="DefensiveLockoutOptions"/> when omitted.
    /// </summary>
    /// <param name="next">The downstream HTTP request delegate.</param>
    /// <param name="logger">Structured logger recording lockout evaluations and fail-open store degradation.</param>
    /// <param name="options">Optional lockout thresholds and store failure behavior; defaults to <see cref="DefensiveLockoutOptions"/> when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public DefensiveLockoutMiddleware(
        RequestDelegate next,
        ILogger<DefensiveLockoutMiddleware> logger,
        IOptions<DefensiveLockoutOptions>? options = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new DefensiveLockoutOptions();
    }

    /// <summary>
    /// Evaluates incoming HTTP requests against active IP and device lockouts and records failed authentication responses.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <param name="lockoutStore">The optional defensive lockout store resolved from dependency injection.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous middleware execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public async Task InvokeAsync(HttpContext context, IDefensiveLockoutStore? lockoutStore = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var effectivePath = context.Request.PathBase.Add(context.Request.Path);
        if (!_options.Enabled || PathPrefixMatcher.IsExcluded(effectivePath, _options.ExcludedPathPrefixes))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        lockoutStore ??= context.RequestServices?.GetService<IDefensiveLockoutStore>();
        if (lockoutStore is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var normalizedIp = ClientIpNormalizer.Normalize(context.Connection.RemoteIpAddress);
        var ipKey = string.Concat("ip:", normalizedIp);
        var deviceKey = ResolveDeviceKey(context);
        var storeUnavailable = false;

        // Primary perimeter: IP lockout check (strictly independent of Device-Token header)
        var ipCheck = await lockoutStore.CheckLockoutAsync(ipKey, context.RequestAborted).ConfigureAwait(false);
        if (ipCheck.IsFailure)
        {
            storeUnavailable = true;
            DefensiveLockoutLog.StoreEvaluationFailed(_logger, ipKey, ipCheck.Error.Code, ipCheck.Error.Description);
            if (_options.FailClosedOnStoreError)
            {
                await WriteStoreUnavailableResponseAsync(context, ipCheck.Error.Code).ConfigureAwait(false);
                return;
            }
        }
        else if (ipCheck.Value.IsLockedOut)
        {
            var retrySeconds = ComputeRetryAfterSeconds(ipCheck.Value.RetryAfter);
            DefensiveLockoutLog.IpLockedOut(_logger, normalizedIp, retrySeconds);
            await WriteLockoutResponseAsync(context, retrySeconds).ConfigureAwait(false);
            return;
        }

        // Secondary perimeter: Device-Token lockout check (short-circuited if store already failed in fail-open mode)
        if (!storeUnavailable && deviceKey is not null)
        {
            var devCheck = await lockoutStore.CheckLockoutAsync(deviceKey, context.RequestAborted).ConfigureAwait(false);
            if (devCheck.IsFailure)
            {
                storeUnavailable = true;
                DefensiveLockoutLog.StoreEvaluationFailed(_logger, deviceKey, devCheck.Error.Code, devCheck.Error.Description);
                if (_options.FailClosedOnStoreError)
                {
                    await WriteStoreUnavailableResponseAsync(context, devCheck.Error.Code).ConfigureAwait(false);
                    return;
                }
            }
            else if (devCheck.Value.IsLockedOut)
            {
                var retrySeconds = ComputeRetryAfterSeconds(devCheck.Value.RetryAfter);
                DefensiveLockoutLog.DeviceLockedOut(_logger, retrySeconds);
                await WriteLockoutResponseAsync(context, retrySeconds).ConfigureAwait(false);
                return;
            }
        }

        await _next(context).ConfigureAwait(false);

        if (!storeUnavailable && ShouldRecordFailure(context, effectivePath))
        {
            var ipFailure = await lockoutStore.RecordFailureAsync(ipKey, context.RequestAborted).ConfigureAwait(false);
            if (ipFailure.IsFailure)
            {
                DefensiveLockoutLog.StoreEvaluationFailed(_logger, ipKey, ipFailure.Error.Code, ipFailure.Error.Description);
                return;
            }

            if (deviceKey is not null)
            {
                var devFailure = await lockoutStore.RecordFailureAsync(deviceKey, context.RequestAborted).ConfigureAwait(false);
                if (devFailure.IsFailure)
                {
                    DefensiveLockoutLog.StoreEvaluationFailed(_logger, deviceKey, devFailure.Error.Code, devFailure.Error.Description);
                }
            }
        }
    }

    private string? ResolveDeviceKey(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue(_options.DeviceTokenHeaderName, out var values))
        {
            return null;
        }

        var rawToken = values[0];
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }

        var trimmed = rawToken.AsSpan().Trim();
        var maxInputChars = Math.Max(_options.MaxDeviceTokenLength, 4096);
        if (trimmed.Length > maxInputChars)
        {
            trimmed = trimmed.Slice(0, maxInputChars);
        }

        var maxByteCount = Encoding.UTF8.GetMaxByteCount(trimmed.Length);
        byte[]? rented = null;
        Span<byte> utf8Buffer = maxByteCount <= 512
            ? stackalloc byte[512]
            : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(maxByteCount));
        try
        {
            var written = Encoding.UTF8.GetBytes(trimmed, utf8Buffer);
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(utf8Buffer.Slice(0, written), digest);
            var hex = Convert.ToHexStringLower(digest);
            return string.Concat("dev:sha256:", hex);
        }
        finally
        {
            if (rented is not null)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    private bool ShouldRecordFailure(HttpContext context, PathString effectivePath)
    {
        if (context.Response.StatusCode != StatusCodes.Status401Unauthorized)
        {
            return false;
        }

        var segments = _options.MonitoredPathSegments;
        if (segments.Count == 0)
        {
            return true;
        }

        var path = effectivePath.Value ?? string.Empty;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (!string.IsNullOrWhiteSpace(segment) &&
                (path.Contains(segment, StringComparison.OrdinalIgnoreCase) ||
                 (segment.Length > 2 &&
                  segment[0] == '/' &&
                  segment[segment.Length - 1] == '/' &&
                  path.AsSpan().EndsWith(segment.AsSpan(0, segment.Length - 1), StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }

    private static int ComputeRetryAfterSeconds(TimeSpan retryAfter) =>
        (int)Math.Clamp(Math.Ceiling(retryAfter.TotalSeconds), 1.0, int.MaxValue);

    private static async Task WriteLockoutResponseAsync(HttpContext context, int retryAfterSeconds)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var secondsText = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers[RateLimitingHeaders.RetryAfter] = secondsText;
        context.Response.ContentType = "application/problem+json";

        var json =
            $"{{\"type\":\"https://httpstatuses.com/429\",\"title\":\"Too Many Requests\",\"status\":429,\"detail\":\"Origin temporarily restricted due to excessive authentication failures. Retry after {secondsText} seconds.\"}}";
        await context.Response.WriteAsync(json, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task WriteStoreUnavailableResponseAsync(HttpContext context, string code)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = "application/json";
        var encodedCode = JsonEncodedText.Encode(code);
        var json = $"{{\"code\":\"{encodedCode}\",\"error\":\"Service temporarily unavailable.\"}}";
        await context.Response.WriteAsync(json, context.RequestAborted).ConfigureAwait(false);
    }
}
