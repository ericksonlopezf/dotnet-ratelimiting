// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class Wave3RedisLockoutBreakThenFixTests
{
    [Fact]
    public async Task BuildColocatedKeys_BijectivelySeparatesLiteralPercentEncodedBracesFromRawBraces()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        var capturedLockKeys = new List<string>();
        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo =>
            {
                var keys = callInfo.ArgAt<RedisKey[]>(1);
                capturedLockKeys.Add(keys[0].ToString());
                return Task.FromResult(RedisResult.Create(new RedisValue[] { 0, 0, 0 }));
            });

        var store = new RedisDefensiveLockoutStore(
            multiplexer,
            Options.Create(new DefensiveLockoutOptions()),
            Options.Create(new RedisDefensiveLockoutOptions()),
            NullLogger<RedisDefensiveLockoutStore>.Instance);

        await store.CheckLockoutAsync("dev:{spoof}token");
        await store.CheckLockoutAsync("dev:%7Bspoof%7Dtoken");

        capturedLockKeys[0].Should().Be("rl:lockout:{dev:%7Bspoof%7Dtoken}:locked");
        capturedLockKeys[1].Should().NotBe(capturedLockKeys[0], "literal %7B/%7D must be percent-escaped to %257B/%257D to prevent hash-tag key collisions");
    }

    [Theory]
    [InlineData("rl:{global}:")]
    [InlineData("rl:bad}:")]
    public void RedisDefensiveLockoutOptions_KeyPrefixWithBraces_ThrowsArgumentException(string invalidPrefix)
    {
        var opts = new RedisDefensiveLockoutOptions();
        var act = () => opts.KeyPrefix = invalidPrefix;
        act.Should().Throw<ArgumentException>("hash-tag braces in KeyPrefix hijack Redis Cluster slot colocation");
    }

    [Fact]
    public async Task ResetAsync_WhenRedisReturnsMalformedPayloadCausingInvalidCastException_ReturnsFailureInsteadOfThrowing()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(database);

        database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Throws(new InvalidCastException("Corrupted RESP frame"));

        var store = new RedisDefensiveLockoutStore(
            multiplexer,
            Options.Create(new DefensiveLockoutOptions()),
            Options.Create(new RedisDefensiveLockoutOptions()),
            NullLogger<RedisDefensiveLockoutStore>.Instance);

        var result = await store.ResetAsync("ip:203.0.113.10");
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RateLimitingErrorCodes.ConnectionFailedCode);
    }

    [Fact]
    public async Task RedisDefensiveLockoutStore_DefaultClock_UsesRedisServerTimeInLua()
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
                return Task.FromResult(RedisResult.Create(new RedisValue[] { 0, 0, 1 }));
            });

        var store = new RedisDefensiveLockoutStore(
            multiplexer,
            Options.Create(new DefensiveLockoutOptions()),
            Options.Create(new RedisDefensiveLockoutOptions()),
            NullLogger<RedisDefensiveLockoutStore>.Instance);

        await store.CheckLockoutAsync("ip:198.51.100.1");
        await store.RecordFailureAsync("ip:198.51.100.1");

        capturedScripts[0].Should().Contain("redis.call('TIME')");
        capturedScripts[1].Should().Contain("redis.call('TIME')");
    }
}
