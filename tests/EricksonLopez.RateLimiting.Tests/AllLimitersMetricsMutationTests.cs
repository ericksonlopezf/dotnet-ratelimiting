// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

[Collection("MetricsCollection")]
public sealed class AllLimitersMetricsMutationTests : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string MetricName, long Value, string? LimiterType, string? Status)> _counters = [];
    private readonly List<(string MetricName, double Value, string? LimiterType, string? Status)> _histograms = [];
    private readonly object _sync = new();

    public AllLimitersMetricsMutationTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == RateLimitingMetrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        _listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            ExtractTags(tags, out var limiterType, out var status);
            lock (_sync)
            {
                _counters.Add((instrument.Name, measurement, limiterType, status));
            }
        });

        _listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            ExtractTags(tags, out var limiterType, out var status);
            lock (_sync)
            {
                _histograms.Add((instrument.Name, measurement, limiterType, status));
            }
        });

        _listener.Start();
    }

    [Fact]
    public async Task TokenBucketRateLimiter_AllAcquireAndRejectionPaths_EmitExactLimiterAndStatusMetrics()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var limiter = new TokenBucketRateLimiter(
            new RateLimiterOptions
            {
                PermitLimit = 2,
                Window = TimeSpan.FromMinutes(1),
                MaxPartitions = 1,
            },
            fakeTime);

        // 1. Over-capacity request (permits > _permitLimit) -> rejected
        ClearRecorded();
        (await limiter.AcquireAsync("over-cap", permits: 3)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("token_bucket", "rejected");

        // 2. Normal acquisition -> acquired
        ClearRecorded();
        var rb = await limiter.AcquireWithRollbackAsync("k1", permits: 2);
        rb.Value.Lease.IsAcquired.Should().BeTrue();
        AssertSingleMetric("token_bucket", "acquired");

        // Zero-permit rollback token must not refund permits
        await limiter.RollbackAsync(new RateLimitRollbackToken("k1", 0, rb.Value.RollbackToken.EpochIndex));

        // 3. Depleted bucket rejection -> rejected
        ClearRecorded();
        (await limiter.AcquireAsync("k1", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("token_bucket", "rejected");

        // 4. Saturated partition table (_maxPartitions == 1, active k1 cannot be retired) -> rejected
        ClearRecorded();
        (await limiter.AcquireAsync("k2", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("token_bucket", "rejected");

        // 5. Same-tick saturated prune cooldown rejection -> rejected
        ClearRecorded();
        (await limiter.AcquireAsync("k3", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("token_bucket", "rejected");
    }

    [Fact]
    public async Task SlidingWindowAndFixedWindowRateLimiters_AllAcquireAndSaturationPaths_EmitExactMetrics()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var sliding = new SlidingWindowRateLimiter(
            new RateLimiterOptions
            {
                PermitLimit = 1,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 4,
                MaxPartitions = 1,
            },
            fakeTime);

        ClearRecorded();
        (await sliding.AcquireAsync("over", permits: 2)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("sliding_window", "rejected");

        ClearRecorded();
        (await sliding.AcquireAsync("s1", permits: 1)).Value.IsAcquired.Should().BeTrue();
        AssertSingleMetric("sliding_window", "acquired");

        ClearRecorded();
        (await sliding.AcquireAsync("s1", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("sliding_window", "rejected");

        ClearRecorded();
        (await sliding.AcquireAsync("s2", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("sliding_window", "rejected");

        ClearRecorded();
        (await sliding.AcquireAsync("s3", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("sliding_window", "rejected");

        var fixedLimiter = new FixedWindowRateLimiter(
            new RateLimiterOptions
            {
                PermitLimit = 1,
                Window = TimeSpan.FromMinutes(1),
                MaxPartitions = 1,
            },
            fakeTime);

        ClearRecorded();
        (await fixedLimiter.AcquireAsync("over", permits: 2)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("fixed_window", "rejected");

        ClearRecorded();
        (await fixedLimiter.AcquireAsync("f1", permits: 1)).Value.IsAcquired.Should().BeTrue();
        AssertSingleMetric("fixed_window", "acquired");

        ClearRecorded();
        (await fixedLimiter.AcquireAsync("f2", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("fixed_window", "rejected");

        ClearRecorded();
        (await fixedLimiter.AcquireAsync("f3", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("fixed_window", "rejected");
    }

    [Fact]
    public async Task ConcurrencyRateLimiter_AllAcquireSaturationAndCooldownPaths_EmitExactMetrics()
    {
        var limiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = 1,
            MaxPartitions = 1,
        });

        ClearRecorded();
        (await limiter.AcquireAsync("over", permits: 2)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("concurrency", "rejected");

        ClearRecorded();
        var activeLeaseResult = await limiter.AcquireAsync("c1", permits: 1);
        using var activeLease = activeLeaseResult.Value;
        activeLease.IsAcquired.Should().BeTrue();
        AssertSingleMetric("concurrency", "acquired");

        ClearRecorded();
        (await limiter.AcquireAsync("c1", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("concurrency", "rejected");

        ClearRecorded();
        (await limiter.AcquireAsync("c2", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("concurrency", "rejected");

        ClearRecorded();
        (await limiter.AcquireAsync("c3", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("concurrency", "rejected");
    }

    [Fact]
    public async Task CompositeRateLimiter_AcquiredRejectedAndBothChildFailurePaths_EmitExactMetrics()
    {
        var okChild1 = Substitute.For<IRateLimiter>();
        okChild1.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Success(
                RateLimitLease.Successful(5, new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero), limit: 10)));
        var okChild2 = Substitute.For<IRateLimiter>();
        okChild2.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Success(
                RateLimitLease.Successful(3, new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero), limit: 10)));
        var compositeOk = new CompositeRateLimiter(okChild1, okChild2);

        ClearRecorded();
        var acquired = await compositeOk.AcquireAsync("comp-ok", 1);
        acquired.Value.IsAcquired.Should().BeTrue();
        AssertSingleMetric("composite", "acquired");

        var rejectChild = Substitute.For<IRateLimiter>();
        rejectChild.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Success(
                RateLimitLease.Rejected(TimeSpan.FromSeconds(5), null, limit: 10, remainingPermits: 0)));
        var compositeReject = new CompositeRateLimiter(okChild1, rejectChild);

        ClearRecorded();
        var rejected = await compositeReject.AcquireAsync("comp-rej", 1);
        rejected.Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("composite", "rejected");

        var failPlainChild = Substitute.For<IRateLimiter>();
        failPlainChild.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Unavailable("Store.Down", "Plain child failed")));
        var compositeFailPlain = new CompositeRateLimiter(okChild1, failPlainChild);

        ClearRecorded();
        (await compositeFailPlain.AcquireAsync("comp-fail-plain", 1)).IsFailure.Should().BeTrue();
        AssertSingleMetric("composite", "failed");
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_CheckAndRecordFailure_EmitAcquiredAndRejectedMetrics()
    {
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15),
        });

        ClearRecorded();
        (await store.CheckLockoutAsync("ip:198.51.100.1")).Value.IsLockedOut.Should().BeFalse();
        AssertSingleMetric("in_memory_defensive_lockout", "acquired");

        ClearRecorded();
        (await store.RecordFailureAsync("ip:198.51.100.1")).Value.IsLockedOut.Should().BeFalse();
        AssertSingleMetric("in_memory_defensive_lockout", "acquired");

        ClearRecorded();
        (await store.CheckLockoutAsync("ip:198.51.100.1")).Value.IsLockedOut.Should().BeFalse();
        AssertSingleMetric("in_memory_defensive_lockout", "acquired");

        ClearRecorded();
        (await store.RecordFailureAsync("ip:198.51.100.1")).Value.IsLockedOut.Should().BeTrue();
        AssertSingleMetric("in_memory_defensive_lockout", "rejected");

        ClearRecorded();
        (await store.CheckLockoutAsync("ip:198.51.100.1")).Value.IsLockedOut.Should().BeTrue();
        AssertSingleMetric("in_memory_defensive_lockout", "rejected");
    }

    public void Dispose()
    {
        _listener.Dispose();
    }

    private static void ExtractTags(ReadOnlySpan<KeyValuePair<string, object?>> tags, out string? limiterType, out string? status)
    {
        limiterType = null;
        status = null;
        foreach (var tag in tags)
        {
            if (string.Equals(tag.Key, "limiter.type", StringComparison.Ordinal))
            {
                limiterType = tag.Value as string;
            }
            else if (string.Equals(tag.Key, "status", StringComparison.Ordinal))
            {
                status = tag.Value as string;
            }
        }
    }

    private void ClearRecorded()
    {
        lock (_sync)
        {
            _counters.Clear();
            _histograms.Clear();
        }
    }

    private void AssertSingleMetric(string expectedLimiterType, string expectedStatus)
    {
        lock (_sync)
        {
            _counters.Should().Contain(m =>
                m.MetricName == "rate_limit.requests.total" &&
                m.Value == 1 &&
                m.LimiterType == expectedLimiterType &&
                m.Status == expectedStatus);

            _histograms.Should().Contain(m =>
                m.MetricName == "rate_limit.lease.duration" &&
                m.Value >= 0.0 &&
                m.LimiterType == expectedLimiterType &&
                m.Status == expectedStatus);
        }
    }
}
