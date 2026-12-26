// Copyright © Erickson Lopez. MIT License.
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Provides OpenTelemetry-compatible metrics instrumentation for the rate limiting ecosystem.
/// </summary>
public static class RateLimitingMetrics
{
    /// <summary>
    /// Specifies the name of the meter instrumenting rate limiting operations.
    /// </summary>
    public const string MeterName = "EricksonLopez.RateLimiting";

    /// <summary>
    /// Specifies the version string of the meter, synchronized with the package version.
    /// </summary>
    public const string MeterVersion = "2.0.0";

    internal static readonly Meter Meter = new(MeterName, MeterVersion);

    /// <summary>
    /// Encapsulates the counter tracking total rate limit evaluation attempts.
    /// </summary>
    public static readonly Counter<long> RequestsTotal = Meter.CreateCounter<long>(
        "rate_limit.requests.total",
        unit: "{request}",
        description: "Total number of rate limit permit evaluation attempts.");

    /// <summary>
    /// Encapsulates the histogram tracking latency of rate limit permit acquisition attempts in milliseconds.
    /// </summary>
    public static readonly Histogram<double> LeaseDuration = Meter.CreateHistogram<double>(
        "rate_limit.lease.duration",
        unit: "ms",
        description: "Duration of rate limit permit acquisition attempt.");

    /// <summary>
    /// Records a rate limiter permit evaluation attempt and its duration.
    /// </summary>
    /// <param name="limiterType">The algorithm or classification of the rate limiter.</param>
    /// <param name="status">The outcome status of the evaluation, such as acquired, rejected, or failed.</param>
    /// <param name="durationMs">The elapsed duration of the acquisition attempt in milliseconds.</param>
    public static void RecordRequest(string limiterType, string status, double durationMs)
    {
        var recordCounter = RequestsTotal.Enabled;
        var recordHistogram = LeaseDuration.Enabled;
        if (!recordCounter && !recordHistogram)
        {
            return;
        }

        var typeTag = new KeyValuePair<string, object?>("limiter.type", limiterType);
        var statusTag = new KeyValuePair<string, object?>("status", status);

        if (recordCounter)
        {
            RequestsTotal.Add(1, typeTag, statusTag);
        }

        if (recordHistogram)
        {
            LeaseDuration.Record(durationMs, typeTag, statusTag);
        }
    }

    /// <summary>
    /// Captures a high-resolution monotonic starting timestamp only when <see cref="LeaseDuration"/> has active listeners.
    /// </summary>
    /// <returns>The current <see cref="Stopwatch"/> timestamp, or <c>0</c> when latency recording is disabled.</returns>
    public static long StartTimestamp() =>
        LeaseDuration.Enabled ? Stopwatch.GetTimestamp() : 0L;

    /// <summary>
    /// Records a rate limiter evaluation attempt and, when <paramref name="startTimestamp"/> is non-zero, its elapsed duration.
    /// </summary>
    /// <param name="limiterType">The algorithm or classification of the rate limiter.</param>
    /// <param name="status">The outcome status of the evaluation, such as acquired, rejected, or failed.</param>
    /// <param name="startTimestamp">The timestamp returned by <see cref="StartTimestamp"/>.</param>
    public static void RecordElapsed(string limiterType, string status, long startTimestamp)
    {
        var durationMs = startTimestamp != 0L
            ? Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds
            : 0.0;
        RecordRequest(limiterType, status, durationMs);
    }
}
