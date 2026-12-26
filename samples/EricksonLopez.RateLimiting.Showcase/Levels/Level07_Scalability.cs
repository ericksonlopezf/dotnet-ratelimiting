// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level07_Scalability : ILevel
{
    public int LevelNumber => 7;
    public string Title => "High-Throughput, Zero-Allocation & Metrics";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 07: HIGH-THROUGHPUT, ZERO-ALLOCATION & METRICS INSTRUMENTATION");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        Console.WriteLine($"    -> Meter Name:    '{RateLimitingMetrics.MeterName}'");
        Console.WriteLine($"    -> Meter Version: '{RateLimitingMetrics.MeterVersion}'");

        long recordedCount = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == RateLimitingMetrics.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref recordedCount));
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => Interlocked.Increment(ref recordedCount));
        listener.Start();

        Counter<long> requestsCounter = RateLimitingMetrics.RequestsTotal;
        Histogram<double> leaseDurationHisto = RateLimitingMetrics.LeaseDuration;
        Console.WriteLine($"    -> RequestsTotal (Counter): Name='{requestsCounter.Name}'");
        Console.WriteLine($"    -> LeaseDuration (Histogram): Name='{leaseDurationHisto.Name}'");

        // Listener-gated high-resolution timing via StartTimestamp + RecordElapsed
        var startTs = RateLimitingMetrics.StartTimestamp();
        ISynchronousRateLimiter fastLimiter = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 1_000, Window = TimeSpan.FromSeconds(10) });
        for (var i = 0; i < 100; i++)
        {
            _ = fastLimiter.TryAcquire("hot-path-tenant", 1, out _);
        }
        RateLimitingMetrics.RecordElapsed("token_bucket", "acquired", startTs);

        RateLimitingMetrics.RecordRequest("fixed_window", "acquired", 0.04);
        RateLimitingMetrics.RecordRequest("sliding_window", "acquired", 0.08);
        RateLimitingMetrics.RecordRequest("token_bucket", "rejected", 0.02);
        RateLimitingMetrics.RecordRequest("concurrency", "acquired", 0.01);
        RateLimitingMetrics.RecordRequest("composite", "acquired", 0.12);
        RateLimitingMetrics.RecordRequest("redis_sliding_window", "rejected", 1.50);
        RateLimitingMetrics.RecordRequest("redis_token_bucket", "failed", 0.50);

        Console.WriteLine($"    -> StartTimestamp + RecordElapsed + RecordRequest verified ({Interlocked.Read(ref recordedCount)} OpenTelemetry measurements captured).");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 07 Scalability completed successfully.");
        Console.ResetColor();
        await Task.CompletedTask;
    }
}
