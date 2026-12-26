// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class Round2RedisBreakThenFixSuite
{
    [Fact]
    public async Task RedisSlidingWindow_SubMillisecondWindow_PreservesMicrosecondsAndEnforcesLimitWithoutBypass()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var zsets = new Dictionary<string, List<(long Score, string Member)>>(StringComparer.Ordinal);
        long capturedWindowUs = -1;

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var keys = callInfo.ArgAt<RedisKey[]>(1);
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                var key = keys[0].ToString();

                var windowStart = (long)argv[0];
                var now = (long)argv[1];
                var maxPermits = (int)argv[2];
                var windowUs = (long)argv[3];
                var requested = (int)argv[4];
                var requestId = (string)argv[5]!;
                capturedWindowUs = windowUs;

                if (!zsets.TryGetValue(key, out var zset))
                {
                    zset = new List<(long Score, string Member)>();
                    zsets[key] = zset;
                }

                zset.RemoveAll(e => e.Score <= windowStart);
                var current = zset.Count;
                var remaining = maxPermits - current;

                if (remaining >= requested)
                {
                    for (var i = 1; i <= requested; i++)
                    {
                        zset.Add((now, $"{now}:{requestId}:{i}"));
                    }

                    // Real Redis PEXPIRE semantics: ttl <= 0 deletes the key immediately!
                    var ttlMs = (long)Math.Ceiling(windowUs / 1000.0);
                    if (ttlMs <= 0)
                    {
                        zsets.Remove(key);
                    }

                    return Task.FromResult(RedisResult.Create(
                        new RedisValue[] { 1, remaining - requested, 0, now + windowUs }));
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 0, 0, Math.Max(1L, windowUs), now + windowUs }));
            });

        var options = new RedisRateLimiterOptions
        {
            MaxPermits = 2,
            WindowDuration = TimeSpan.FromMicroseconds(500) // 0.5 ms
        };

        var fakeClock = new FixedUtcTimeProvider(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var limiter = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(options),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance,
            fakeClock);

        var admitted = 0;
        for (var i = 0; i < 10; i++)
        {
            var res = await limiter.AcquireAsync("sub-ms-tenant", 1);
            if (res.Value.IsAcquired)
            {
                admitted++;
            }
        }

        capturedWindowUs.Should().Be(500L);
        admitted.Should().Be(2, "sub-millisecond window must not pass window_us=0 and trigger PEXPIRE 0 bypass");

        // Advance clock by 501 microseconds (> 500 us window) and confirm sliding expiry admits 2 again
        fakeClock.Advance(TimeSpan.FromMicroseconds(501));
        (await limiter.AcquireAsync("sub-ms-tenant", 1)).Value.IsAcquired.Should().BeTrue();
        (await limiter.AcquireAsync("sub-ms-tenant", 1)).Value.IsAcquired.Should().BeTrue();
        (await limiter.AcquireAsync("sub-ms-tenant", 1)).Value.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task RedisTokenBucket_SubMillisecondReplenishmentPeriod_PassesExactMicrosecondsToLua()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        long capturedPeriodUs = -1;
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                capturedPeriodUs = (long)argv[3];
                var nowUs = (long)argv[0];
                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 4, 0, nowUs + Math.Max(1L, capturedPeriodUs) }));
            });

        var options = new RedisTokenBucketRateLimiterOptions
        {
            TokenLimit = 5,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMicroseconds(500)
        };

        var limiter = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(options),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        var res = await limiter.AcquireAsync("sub-ms-tb", 1);
        res.IsSuccess.Should().BeTrue();
        capturedPeriodUs.Should().Be(500L);
    }

    [Fact]
    public async Task RedisSlidingWindow_LuaScript_AvoidsFullZRangeScan_AndRedisTokenBucket_SkipsWriteOnUninitializedRejection()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        string capturedSwLua = string.Empty;
        string capturedTbLua = string.Empty;

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var script = callInfo.ArgAt<string>(0);
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                if (argv.Length == 6)
                {
                    capturedSwLua = script;
                }
                else
                {
                    capturedTbLua = script;
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 9, 0, 1_800_000_000_000_000L }));
            });

        var sw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions()),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        var tb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions()),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        _ = await sw.AcquireAsync("lua-audit-sw", 1);
        _ = await tb.AcquireAsync("lua-audit-tb", 1);

        // 1. SlidingWindow Lua must NOT perform O(N) ZRANGE 0 -1 full-set scan and must return math.max(0, remaining)
        capturedSwLua.Should().NotContain("0, -1, 'WITHSCORES'");
        capturedSwLua.Should().Contain("unpack(");
        capturedSwLua.Should().Contain("math.max(0, remaining)");

        // 2. TokenBucket Lua must guard HSET/PEXPIRE so brand-new keys rejected (allowed == 0) do not pollute Redis RAM
        capturedTbLua.Should().Contain("existed");
    }

    [Fact]
    public async Task RedisLimiters_ExtremeWindowDuration_SaturatesResetTimeWithoutThrowingArgumentOutOfRangeException()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        long returnedResetUs = long.MaxValue;
        string capturedRequestId = string.Empty;

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                if (argv.Length == 6)
                {
                    capturedRequestId = (string)argv[5]!;
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 9, 0, returnedResetUs }));
            });

        var sw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions { WindowDuration = TimeSpan.MaxValue }),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);

        var tb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions { ReplenishmentPeriod = TimeSpan.MaxValue }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        var maxExpected = DateTimeOffset.FromUnixTimeMilliseconds(253_402_300_799_999L);
        var minExpected = DateTimeOffset.FromUnixTimeMilliseconds(-62_135_596_800_000L);

        var swRes = await sw.AcquireAsync("extreme-sw", 1);
        swRes.IsSuccess.Should().BeTrue();
        swRes.Value.ResetTime.Should().Be(maxExpected);
        capturedRequestId.Length.Should().Be(32);
        capturedRequestId.Should().NotContain("-");

        var tbRes = await tb.AcquireAsync("extreme-tb", 1);
        tbRes.IsSuccess.Should().BeTrue();
        tbRes.Value.ResetTime.Should().Be(maxExpected);

        returnedResetUs = long.MinValue;
        (await sw.AcquireAsync("min-sw", 1)).Value.ResetTime.Should().Be(minExpected);
        (await tb.AcquireAsync("min-tb", 1)).Value.ResetTime.Should().Be(minExpected);

        // Cancellation precedence before null-key check in RedisTokenBucketRateLimiter
        var canceledAct = async () => await tb.AcquireAsync(null!, 1, new System.Threading.CancellationToken(canceled: true));
        await canceledAct.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void RedisOptions_NullOrWhitespaceConfiguration_AndNullKeyPrefix_ThrowArgumentExceptions()
    {
        var swOpts = new RedisRateLimiterOptions();
        Action swNullCfg = () => swOpts.Configuration = null!;
        Action swWsCfg = () => swOpts.Configuration = "   ";
        Action swNullPrefix = () => swOpts.KeyPrefix = null!;
        Action swZeroWindow = () => swOpts.WindowDuration = TimeSpan.Zero;

        swNullCfg.Should().Throw<ArgumentException>();
        swWsCfg.Should().Throw<ArgumentException>();
        swNullPrefix.Should().Throw<ArgumentNullException>();
        swZeroWindow.Should().Throw<ArgumentOutOfRangeException>()
            .WithMessage("*WindowDuration must be greater than zero.*");

        var tbOpts = new RedisTokenBucketRateLimiterOptions();
        Action tbNullCfg = () => tbOpts.Configuration = null!;
        Action tbWsCfg = () => tbOpts.Configuration = "   ";
        Action tbNullPrefix = () => tbOpts.KeyPrefix = null!;

        tbNullCfg.Should().Throw<ArgumentException>();
        tbWsCfg.Should().Throw<ArgumentException>();
        tbNullPrefix.Should().Throw<ArgumentNullException>();

        Microsoft.Extensions.DependencyInjection.IServiceCollection nullServices = null!;
        Action nullSwServices = () => nullServices.AddRedisRateLimiting((Action<RedisRateLimiterOptions>)null!);
        Action nullTbServices = () => nullServices.AddRedisTokenBucketRateLimiting((Action<RedisTokenBucketRateLimiterOptions>)null!);
        nullSwServices.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        nullTbServices.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
    }

    [Fact]
    public async Task RedisLimiters_CustomTimeProviderConstructor_UsesInjectedClockForLuaTimestamps()
    {
        var fixedNow = new DateTimeOffset(2030, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FixedUtcTimeProvider(fixedNow);
        var expectedNowUs = fixedNow.ToUnixTimeMilliseconds() * 1000L;

        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        long capturedSwNowUs = -1;
        long capturedTbNowUs = -1;

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var argv = callInfo.ArgAt<RedisValue[]>(2);
                if (argv.Length == 6)
                {
                    capturedSwNowUs = (long)argv[1];
                }
                else
                {
                    capturedTbNowUs = (long)argv[0];
                }

                return Task.FromResult(RedisResult.Create(
                    new RedisValue[] { 1, 9, 0, expectedNowUs + 60_000_000L }));
            });

        var sw = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(new RedisRateLimiterOptions()),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance,
            timeProvider);
        var tb = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions()),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            timeProvider);

        _ = await sw.AcquireAsync("clock-sw", 1);
        _ = await tb.AcquireAsync("clock-tb", 1);

        capturedSwNowUs.Should().Be(expectedNowUs);
        capturedTbNowUs.Should().Be(expectedNowUs);
    }

    private sealed class FixedUtcTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
