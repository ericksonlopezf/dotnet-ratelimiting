// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class RedisDefensiveLockoutStoreTests
{
    private readonly IConnectionMultiplexer _multiplexer = Substitute.For<IConnectionMultiplexer>();
    private readonly IDatabase _database = Substitute.For<IDatabase>();
    private readonly DefensiveLockoutOptions _lockoutOptions = new()
    {
        MaxFailedAttempts = 5,
        FailureWindow = TimeSpan.FromMinutes(5),
        LockoutDuration = TimeSpan.FromMinutes(15)
    };
    private readonly RedisDefensiveLockoutOptions _redisOptions = new()
    {
        KeyPrefix = "rl:lockout:",
        Database = 0
    };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private RedisDefensiveLockoutStore CreateStore(TimeProvider? timeProvider = null)
    {
        _multiplexer.GetDatabase(_redisOptions.Database).Returns(_database);
        return new RedisDefensiveLockoutStore(
            _multiplexer,
            Options.Create(_lockoutOptions),
            Options.Create(_redisOptions),
            NullLogger<RedisDefensiveLockoutStore>.Instance,
            timeProvider);
    }

    private static RedisResult BuildStatusResult(int isLocked, long retryAfterMs, long failures) =>
        RedisResult.Create(
        [
            RedisResult.Create((RedisValue)(long)isLocked),
            RedisResult.Create((RedisValue)retryAfterMs),
            RedisResult.Create((RedisValue)failures),
        ]);

    [Fact]
    public void RedisDefensiveLockoutOptions_GuardsValidateInputs()
    {
        var opts = new RedisDefensiveLockoutOptions();
        opts.Configuration.Should().Be("localhost:6379,abortConnect=false");
        opts.KeyPrefix.Should().Be("rl:lockout:");
        opts.Database.Should().Be(0);

        Assert.Throws<ArgumentException>(() => opts.Configuration = " ");
        Assert.Throws<ArgumentNullException>(() => opts.KeyPrefix = null!);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.Database = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.Database = 16);
    }

    [Fact]
    public void Constructor_NullArguments_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            null!, Options.Create(_lockoutOptions), Options.Create(_redisOptions), NullLogger<RedisDefensiveLockoutStore>.Instance));
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            _multiplexer, null!, Options.Create(_redisOptions), NullLogger<RedisDefensiveLockoutStore>.Instance));
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            _multiplexer, Options.Create(_lockoutOptions), null!, NullLogger<RedisDefensiveLockoutStore>.Instance));
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            _multiplexer, Options.Create(_lockoutOptions), Options.Create(_redisOptions), null!));
    }

    [Fact]
    public async Task CheckLockoutAsync_ColocatesClusterHashTagsAndReturnsParsedStatus()
    {
        var fixedNow = new DateTimeOffset(2026, 11, 22, 14, 0, 0, TimeSpan.Zero);
        var store = CreateStore(new FixedTimeProvider(fixedNow));

        _database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(BuildStatusResult(1, 600_000L, 5L));

        var result = await store.CheckLockoutAsync("dev:{spoof}token");

        result.IsSuccess.Should().BeTrue();
        result.Value.IsLockedOut.Should().BeTrue();
        result.Value.RetryAfter.Should().Be(TimeSpan.FromMinutes(10));
        result.Value.FailureCount.Should().Be(5L);

        await _database.Received(1).ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Is<RedisKey[]>(keys =>
                keys.Length == 2 &&
                keys[0].ToString() == "rl:lockout:{dev:%7Bspoof%7Dtoken}:locked" &&
                keys[1].ToString() == "rl:lockout:{dev:%7Bspoof%7Dtoken}:failures"),
            Arg.Is<RedisValue[]>(vals =>
                vals.Length == 2 &&
                (long)vals[0] == fixedNow.ToUnixTimeMilliseconds() &&
                (long)vals[1] == 300_000L),
            Arg.Any<CommandFlags>());
    }

    [Fact]
    public async Task RecordFailureAsync_PassesWindowAndLockoutTtlParametersToAtomicLuaScript()
    {
        var fixedNow = new DateTimeOffset(2026, 11, 22, 14, 0, 0, TimeSpan.Zero);
        var store = CreateStore(new FixedTimeProvider(fixedNow));

        _database.ScriptEvaluateAsync(
            Arg.Is<string>(s => s.Contains("PEXPIRE") && s.Contains("ZREMRANGEBYSCORE")),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(BuildStatusResult(1, 900_000L, 5L));

        var result = await store.RecordFailureAsync("ip:203.0.113.10");

        result.IsSuccess.Should().BeTrue();
        result.Value.IsLockedOut.Should().BeTrue();
        result.Value.RetryAfter.Should().Be(TimeSpan.FromMinutes(15));
        result.Value.FailureCount.Should().Be(5L);

        await _database.Received(1).ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Is<RedisKey[]>(keys =>
                keys[0].ToString() == "rl:lockout:{ip:203.0.113.10}:locked" &&
                keys[1].ToString() == "rl:lockout:{ip:203.0.113.10}:failures"),
            Arg.Is<RedisValue[]>(vals =>
                vals.Length == 5 &&
                (long)vals[0] == fixedNow.ToUnixTimeMilliseconds() &&
                (long)vals[1] == 300_000L &&
                (long)vals[2] == 900_000L &&
                (long)vals[3] == 5L &&
                !string.IsNullOrEmpty((string)vals[4]!)),
            Arg.Any<CommandFlags>());
    }

    [Fact]
    public async Task ResetAsync_And_FailureHandling_ReturnExpectedResults()
    {
        var store = CreateStore();
        _database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create((RedisValue)1L));

        var resetOk = await store.ResetAsync("ip:203.0.113.10");
        resetOk.IsSuccess.Should().BeTrue();

        _database.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Throws(new RedisException("Cluster unreachable"));

        (await store.CheckLockoutAsync("ip:203.0.113.10")).Error.Code.Should().Be(RateLimitingErrorCodes.ConnectionFailedCode);
        (await store.RecordFailureAsync("ip:203.0.113.10")).Error.Code.Should().Be(RateLimitingErrorCodes.ConnectionFailedCode);
        (await store.ResetAsync("ip:203.0.113.10")).Error.Code.Should().Be(RateLimitingErrorCodes.ConnectionFailedCode);
    }

    [Fact]
    public async Task AddRedisDefensiveLockout_RegistersStoreAndValidatesGuards()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisDefensiveLockout(
            _multiplexer,
            lockoutOpts => lockoutOpts.MaxFailedAttempts = 7,
            redisOpts => redisOpts.KeyPrefix = "sec:lock:");

        await using var sp = services.BuildServiceProvider();
        var store = sp.GetRequiredService<IDefensiveLockoutStore>();
        store.Should().BeOfType<RedisDefensiveLockoutStore>();
        sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value.MaxFailedAttempts.Should().Be(7);
        sp.GetRequiredService<IOptions<RedisDefensiveLockoutOptions>>().Value.KeyPrefix.Should().Be("sec:lock:");

        var services2 = new ServiceCollection();
        services2.AddLogging();
        services2.AddSingleton(_multiplexer);
        services2.AddRedisDefensiveLockout(r => r.KeyPrefix = "cfg:");
        await using var sp2 = services2.BuildServiceProvider();
        sp2.GetRequiredService<IDefensiveLockoutStore>().Should().BeOfType<RedisDefensiveLockoutStore>();

        IServiceCollection nullServices = null!;
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisDefensiveLockout(_ => { }));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisDefensiveLockout(_multiplexer));
        Assert.Throws<ArgumentNullException>(() => services.AddRedisDefensiveLockout((Action<RedisDefensiveLockoutOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => services.AddRedisDefensiveLockout((IConnectionMultiplexer)null!));
    }

    [Fact]
    public async Task DisposeAsync_HonorsConnectionOwnership()
    {
        var ownedMultiplexer = Substitute.For<IConnectionMultiplexer>();
        var ownedStore = new RedisDefensiveLockoutStore(
            ownedMultiplexer,
            _lockoutOptions,
            _redisOptions,
            NullLogger<RedisDefensiveLockoutStore>.Instance,
            ownsConnection: true);

        await ownedStore.DisposeAsync();
        await ownedMultiplexer.Received(1).DisposeAsync();
    }
}
