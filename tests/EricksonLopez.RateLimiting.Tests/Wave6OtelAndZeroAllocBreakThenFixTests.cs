// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

[Collection("MetricsCollection")]
public sealed class Wave6OtelAndZeroAllocBreakThenFixTests
{
    [Fact]
    public void RateLimitingMetrics_MeterVersion_IsSynchronizedWithAssemblyVersion()
    {
        var assemblyVersion = typeof(RateLimitingMetrics).Assembly.GetName().Version!;
        var expectedSemVer = $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}";

        RateLimitingMetrics.MeterVersion.Should().Be(expectedSemVer);
        RateLimitingMetrics.Meter.Version.Should().Be(expectedSemVer);
    }

    [Fact]
    public void InMemoryLimiters_ImplementISynchronousRateLimiter_WithZeroSteadyStateHeapAllocation()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 100_000,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        };

        IRateLimiter[] limiters =
        [
            new FixedWindowRateLimiter(options),
            new SlidingWindowRateLimiter(options),
            new TokenBucketRateLimiter(options)
        ];

        foreach (var limiter in limiters)
        {
            limiter.Should().BeAssignableTo<ISynchronousRateLimiter>(
                $"{limiter.GetType().Name} must expose ISynchronousRateLimiter for 0 B hot-path evaluation");

            var syncLimiter = (ISynchronousRateLimiter)limiter;

            // Warm up partition dictionary entry and JIT
            for (var w = 0; w < 16; w++)
            {
                syncLimiter.TryAcquire("warm-key", 1, out _).Should().BeTrue();
            }

            var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            var allAcquired = true;
            for (var i = 0; i < 1_000; i++)
            {
                var acquired = syncLimiter.TryAcquire("warm-key", 1, out var lease);
                allAcquired &= acquired & lease.IsAcquired;
            }

            var afterBytes = GC.GetAllocatedBytesForCurrentThread();
            allAcquired.Should().BeTrue();
            (afterBytes - beforeBytes).Should().Be(0L, $"{limiter.GetType().Name}.TryAcquire must allocate 0 bytes on the managed heap");
        }
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_EmitsOpenTelemetryMetricsOnCheckAndRecordFailure()
    {
        var recorded = new List<(string Type, string Status)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == RateLimitingMetrics.MeterName && instrument.Name == "rate_limit.requests.total")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? type = null;
            string? status = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "limiter.type")
                {
                    type = tag.Value as string;
                }
                else if (tag.Key == "status")
                {
                    status = tag.Value as string;
                }
            }

            if (type == "in_memory_defensive_lockout" && status is not null)
            {
                lock (recorded)
                {
                    recorded.Add((type, status));
                }
            }
        });
        listener.Start();

        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 1 });
        await store.RecordFailureAsync("ip:203.0.113.199");
        await store.CheckLockoutAsync("ip:203.0.113.199");

        lock (recorded)
        {
            recorded.Should().Contain(("in_memory_defensive_lockout", "rejected"));
        }
    }
}
