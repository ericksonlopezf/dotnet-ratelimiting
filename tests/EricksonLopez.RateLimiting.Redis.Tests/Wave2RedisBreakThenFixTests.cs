// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class Wave2RedisBreakThenFixTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    [Fact]
    public async Task CompositeRateLimiter_WithRedisSlidingWindow_AndRejectingDownstream_RollsBackRedisZSetPermits()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var zset = new Dictionary<string, long>(StringComparer.Ordinal);
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var script = callInfo.ArgAt<string>(0);
                var argv = callInfo.ArgAt<RedisValue[]>(2);

                if (script.Contains("ZREM", StringComparison.Ordinal) && !script.Contains("ZREMRANGEBYSCORE", StringComparison.Ordinal))
                {
                    var rollbackId = (string)argv[0]!;
                    var rollbackCount = (int)argv[1];
                    for (var i = 1; i <= rollbackCount; i++)
                    {
                        zset.Remove($"{rollbackId}:{i}");
                    }

                    return Task.FromResult(RedisResult.Create((RedisValue)1L));
                }

                var windowStart = (long)argv[0];
                var now = (long)argv[1];
                var maxPermits = (int)argv[2];
                var windowUs = (long)argv[3];
                var requested = (int)argv[4];
                var requestId = (string)argv[5]!;

                var expired = new List<string>();
                foreach (var kvp in zset)
                {
                    if (kvp.Value <= windowStart)
                    {
                        expired.Add(kvp.Key);
                    }
                }

                foreach (var member in expired)
                {
                    zset.Remove(member);
                }

                var remaining = maxPermits - zset.Count;
                if (remaining >= requested)
                {
                    for (var i = 1; i <= requested; i++)
                    {
                        zset[$"{requestId}:{i}"] = now;
                    }

                    return Task.FromResult(RedisResult.Create(
                        new RedisValue[] { 1, remaining - requested, 0, now + windowUs }));
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 0, Math.Max(0, remaining), windowUs, now + windowUs }));
            });

        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var redisLimiter = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions { MaxPermits = 5, WindowDuration = TimeSpan.FromMinutes(1) }),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance,
            clock);

        var downstreamLimiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) },
            clock);

        var composite = new CompositeRateLimiter([redisLimiter, downstreamLimiter]);

        var first = await composite.AcquireAsync("tenant-sw", 1);
        first.IsSuccess.Should().BeTrue();
        first.Value.IsAcquired.Should().BeTrue();
        zset.Count.Should().Be(1);

        // Downstream rejects the next 4 composite attempts; Redis ZSET permits must be rolled back every time!
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var rejected = await composite.AcquireAsync("tenant-sw", 1);
            rejected.IsSuccess.Should().BeTrue();
            rejected.Value.IsAcquired.Should().BeFalse();
        }

        zset.Count.Should().Be(1, "rejected composite attempts must roll back acquired Redis ZSET entries via IAsyncRollbackableRateLimiter");
    }

    [Fact]
    public async Task CompositeRateLimiter_WithRedisTokenBucket_AndRejectingDownstream_RollsBackRedisTokens()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var tokensInRedis = 5.0;
        var initialized = false;

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                if (argv.Length == 2)
                {
                    var maxCap = (double)(int)argv[0];
                    var refund = (double)(int)argv[1];
                    if (initialized)
                    {
                        tokensInRedis = Math.Min(maxCap, tokensInRedis + refund);
                    }

                    return Task.FromResult(RedisResult.Create((RedisValue)1L));
                }

                var now = (long)argv[0];
                var maxTokens = (double)(int)argv[1];
                var periodUs = (long)argv[3];
                var requested = (double)(int)argv[4];
                if (!initialized)
                {
                    tokensInRedis = maxTokens;
                    initialized = true;
                }

                if (tokensInRedis >= requested)
                {
                    tokensInRedis -= requested;
                    return Task.FromResult(RedisResult.Create(
                        new RedisValue[] { 1, (int)Math.Floor(tokensInRedis), 0, now + periodUs }));
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 0, (int)Math.Floor(tokensInRedis), periodUs, now + periodUs }));
            });

        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var redisTb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions
            {
                TokenLimit = 5,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1)
            }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            clock);

        var downstreamLimiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) },
            clock);

        var composite = new CompositeRateLimiter([redisTb, downstreamLimiter]);

        var first = await composite.AcquireAsync("tenant-tb", 1);
        first.Value.IsAcquired.Should().BeTrue();
        tokensInRedis.Should().Be(4.0);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var rejected = await composite.AcquireAsync("tenant-tb", 1);
            rejected.Value.IsAcquired.Should().BeFalse();
        }

        tokensInRedis.Should().Be(4.0, "rejected composite attempts must restore tokens in Redis TokenBucket via IAsyncRollbackableRateLimiter");
    }

    [Fact]
    public async Task RedisTokenBucket_LuaScript_PreservesFullTimestampPrecision_ClampsTtlBeforeHSet_AndComputesCoherentResetTime()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var capturedScript = string.Empty;
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                capturedScript = callInfo.ArgAt<string>(0);
                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 99, 0, 1_800_000_000_000_000L }));
            });

        var limiter = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions()),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        _ = await limiter.AcquireAsync("lua-precision", 1);

        capturedScript.Should().NotContain("tostring(last_updated)", "Lua 5.1 tostring uses %.14g and truncates 16-digit microsecond timestamps");
        capturedScript.Should().Contain("string.format('%.0f', last_updated)");

        var clampIdx = capturedScript.IndexOf("ttl_ms = math.min(", StringComparison.Ordinal);
        var hsetIdx = capturedScript.IndexOf("redis.call('HSET'", StringComparison.Ordinal);
        clampIdx.Should().BeGreaterThanOrEqualTo(0, "ttl_ms must be upper-bounded with math.min");
        hsetIdx.Should().BeGreaterThan(clampIdx, "ttl_ms must be computed and bounded prior to mutating state via HSET");

        capturedScript.Should().NotContain("return { allowed, remaining, retry_after_us, now + period_us }",
            "reset_time_us must account for full refill / retry_after_us so ResetTime is never earlier than RetryAfter");
        capturedScript.Should().Contain("reset_time_us");
    }

    [Fact]
    public async Task RedisLimiters_DefaultClock_UsesRedisServerTime_WhileCustomTimeProvider_UsesInjectedClock()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var capturedScripts = new List<string>();
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                capturedScripts.Add(callInfo.ArgAt<string>(0));
                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 9, 0, 1_800_000_000_000_000L }));
            });

        var defaultSw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions()),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        var defaultTb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions()),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        var customClock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var customSw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions()),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance,
            customClock);
        var customTb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions()),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            customClock);

        _ = await defaultSw.AcquireAsync("k1", 1);
        _ = await defaultTb.AcquireAsync("k2", 1);
        _ = await customSw.AcquireAsync("k3", 1);
        _ = await customTb.AcquireAsync("k4", 1);

        capturedScripts[0].Should().Contain("redis.call('TIME')", "default SlidingWindow must use Redis server clock to prevent multi-node clock skew");
        capturedScripts[1].Should().Contain("redis.call('TIME')", "default TokenBucket must use Redis server clock to prevent multi-node clock skew");
        capturedScripts[2].Should().NotContain("redis.call('TIME')", "custom TimeProvider SlidingWindow must use injected deterministic timestamp");
        capturedScripts[3].Should().NotContain("redis.call('TIME')", "custom TimeProvider TokenBucket must use injected deterministic timestamp");
    }

    [Fact]
    public async Task RedisLimiters_EnforceMaxSupportedPermits_AndFastRejectOversizedPermitsWithoutRedisRoundTrip()
    {
        var swOpts = new RedisRateLimiterOptions();
        var setExcessive = () => swOpts.MaxPermits = 100_001;
        setExcessive.Should().Throw<ArgumentOutOfRangeException>("ZSET-per-permit sliding window must cap MaxPermits to prevent O(N) Lua blocking");

        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var sw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions { MaxPermits = 10, WindowDuration = TimeSpan.FromSeconds(30) }),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        var tb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions { TokenLimit = 10, TokensPerPeriod = 2, ReplenishmentPeriod = TimeSpan.FromSeconds(5) }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        var swRejected = await sw.AcquireAsync("oversized", permits: 11);
        swRejected.IsSuccess.Should().BeTrue();
        swRejected.Value.IsAcquired.Should().BeFalse();
        swRejected.Value.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));

        var tbRejected = await tb.AcquireAsync("oversized", permits: 11);
        tbRejected.IsSuccess.Should().BeTrue();
        tbRejected.Value.IsAcquired.Should().BeFalse();
        tbRejected.Value.RetryAfter.Should().Be(TimeSpan.FromSeconds(25));

        await database.DidNotReceive().ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>());
    }

    [Fact]
    public async Task RedisLimiters_WeightedRejection_PreservesRemainingPermits_AndOptionsAreSnapshottedAtConstruction()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 3, 5_000_000L, nowUs + 60_000_000L }));

        var swOpts = new RedisRateLimiterOptions { MaxPermits = 10 };
        var tbOpts = new RedisTokenBucketRateLimiterOptions { TokenLimit = 10 };

        var sw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(swOpts),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        var tb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(tbOpts),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        // Mutate options post-construction
        swOpts.MaxPermits = 99;
        tbOpts.TokenLimit = 99;

        var swRes = await sw.AcquireAsync("weighted-sw", permits: 5);
        swRes.Value.IsAcquired.Should().BeFalse();
        swRes.Value.RemainingPermits.Should().Be(3, "Lua remaining permits must not be zeroed out on weighted rejection");
        swRes.Value.Limit.Should().Be(10, "constructor must snapshot options immutably");

        var tbRes = await tb.AcquireAsync("weighted-tb", permits: 5);
        tbRes.Value.IsAcquired.Should().BeFalse();
        tbRes.Value.RemainingPermits.Should().Be(3, "Lua remaining tokens must not be zeroed out on weighted rejection");
        tbRes.Value.Limit.Should().Be(10, "constructor must snapshot options immutably");
    }
}
