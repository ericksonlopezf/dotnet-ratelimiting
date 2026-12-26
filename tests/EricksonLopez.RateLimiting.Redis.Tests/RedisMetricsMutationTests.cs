// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

[Collection("RedisMetricsCollection")]
public sealed class RedisMetricsMutationTests : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string MetricName, long Value, string? LimiterType, string? Status)> _counters = [];
    private readonly List<(string MetricName, double Value, string? LimiterType, string? Status)> _histograms = [];
    private readonly object _sync = new();

    public RedisMetricsMutationTests()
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
    public async Task RedisSlidingWindowRateLimiter_AllAcquireRejectAndFailurePaths_EmitExactMetrics()
    {
        var mux = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        mux.GetDatabase(0).Returns(db);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisRateLimiting(mux, o => o.MaxPermits = 5);
        await using var sp = services.BuildServiceProvider();
        var limiter = sp.GetRequiredService<IRateLimiter>();

        // 1. Fast reject when permits > _maxPermits
        ClearRecorded();
        (await limiter.AcquireAsync("sw-over", permits: 6)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("redis_sliding_window", "rejected");

        // 2. Allowed
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 4, 0, 1725500000000000L }));
        ClearRecorded();
        (await limiter.AcquireAsync("sw-ok", permits: 1)).Value.IsAcquired.Should().BeTrue();
        AssertSingleMetric("redis_sliding_window", "acquired");

        // 3. Denied by script
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 0, 250000L, 1725500000000000L }));
        ClearRecorded();
        (await limiter.AcquireAsync("sw-deny", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("redis_sliding_window", "rejected");

        // 4. TimeoutException -> failed
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .ThrowsAsync(new TimeoutException("Simulated Redis timeout"));
        ClearRecorded();
        (await limiter.AcquireAsync("sw-err", permits: 1)).IsFailure.Should().BeTrue();
        AssertSingleMetric("redis_sliding_window", "failed");
    }

    [Fact]
    public async Task RedisTokenBucketRateLimiter_AllAcquireRejectAndFailurePaths_EmitExactMetrics()
    {
        var mux = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        mux.GetDatabase(0).Returns(db);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisTokenBucketRateLimiting(mux, o =>
        {
            o.TokenLimit = 5;
            o.TokensPerPeriod = 5;
        });
        await using var sp = services.BuildServiceProvider();
        var limiter = sp.GetRequiredService<IRateLimiter>();

        // 1. Fast reject when permits > _tokenLimit
        ClearRecorded();
        (await limiter.AcquireAsync("tb-over", permits: 6)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("redis_token_bucket", "rejected");

        // 2. Allowed
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 4, 0, 1725500000000000L }));
        ClearRecorded();
        (await limiter.AcquireAsync("tb-ok", permits: 1)).Value.IsAcquired.Should().BeTrue();
        AssertSingleMetric("redis_token_bucket", "acquired");

        // 3. Denied by script
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 0, 500000L, 1725500000000000L }));
        ClearRecorded();
        (await limiter.AcquireAsync("tb-deny", permits: 1)).Value.IsAcquired.Should().BeFalse();
        AssertSingleMetric("redis_token_bucket", "rejected");

        // 4. TimeoutException -> failed
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .ThrowsAsync(new TimeoutException("Simulated Redis timeout"));
        ClearRecorded();
        (await limiter.AcquireAsync("tb-err", permits: 1)).IsFailure.Should().BeTrue();
        AssertSingleMetric("redis_token_bucket", "failed");
    }

    [Fact]
    public async Task RedisDefensiveLockoutStore_CheckRecordAndResetAllOutcomes_EmitExactMetricsAndSanitizeClusterTags()
    {
        var mux = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        mux.GetDatabase(0).Returns(db);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisDefensiveLockout(mux, l => l.MaxFailedAttempts = 2, r => r.KeyPrefix = "rl:");
        await using var sp = services.BuildServiceProvider();
        var store = sp.GetRequiredService<IDefensiveLockoutStore>();

        // 1. CheckLockoutAsync: unlocked (acquired), locked (rejected), failure (failed)
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 1, 0 }));
        ClearRecorded();
        (await store.CheckLockoutAsync("plain-key")).Value.IsLockedOut.Should().BeFalse();
        AssertSingleMetric("redis_defensive_lockout", "acquired");

        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 3, 15000 }));
        ClearRecorded();
        (await store.CheckLockoutAsync("key{with}%braces")).Value.IsLockedOut.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "rejected");
        await db.Received(1).ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Is<RedisKey[]>(ks => ks[0].ToString() == "rl:{key%7Bwith%7D%25braces}:locked"),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>());

        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .ThrowsAsync(new TimeoutException("Simulated Redis timeout"));
        ClearRecorded();
        (await store.CheckLockoutAsync("plain-key")).IsFailure.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "failed");

        // 2. RecordFailureAsync: below threshold (acquired), locked (rejected), failure (failed)
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 1, 0 }));
        ClearRecorded();
        (await store.RecordFailureAsync("plain-key")).Value.IsLockedOut.Should().BeFalse();
        AssertSingleMetric("redis_defensive_lockout", "acquired");

        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 2, 30000 }));
        ClearRecorded();
        (await store.RecordFailureAsync("plain-key")).Value.IsLockedOut.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "rejected");

        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .ThrowsAsync(new TimeoutException("Simulated Redis timeout"));
        ClearRecorded();
        (await store.RecordFailureAsync("plain-key")).IsFailure.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "failed");

        // 3. ResetAsync: success (acquired) and failure (failed)
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(1));
        ClearRecorded();
        (await store.ResetAsync("plain-key")).IsSuccess.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "acquired");

        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .ThrowsAsync(new TimeoutException("Simulated Redis timeout"));
        ClearRecorded();
        (await store.ResetAsync("plain-key")).IsFailure.Should().BeTrue();
        AssertSingleMetric("redis_defensive_lockout", "failed");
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
