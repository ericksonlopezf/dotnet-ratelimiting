// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class RedisMutationKillCoverageTests
{
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task RedisServiceCollectionExtensions_EagerValidationGuardsAndFallbacks_EnforcesAllContracts()
    {
        IServiceCollection nullServices = null!;
        var mockMux = Substitute.For<IConnectionMultiplexer>();
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisRateLimiting(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisRateLimiting((Action<RedisRateLimiterOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisRateLimiting(mockMux));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisRateLimiting((IConnectionMultiplexer)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisTokenBucketRateLimiting(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisTokenBucketRateLimiting((Action<RedisTokenBucketRateLimiterOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisTokenBucketRateLimiting(mockMux));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisTokenBucketRateLimiting((IConnectionMultiplexer)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisDefensiveLockout(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisDefensiveLockout((Action<RedisDefensiveLockoutOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRedisDefensiveLockout(mockMux));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRedisDefensiveLockout((IConnectionMultiplexer)null!));

        // Eager validation executes configure(probe) BEFORE BuildServiceProvider()
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisRateLimiting(o => o.MaxPermits = -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisRateLimiting(mockMux, o => o.MaxPermits = -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisTokenBucketRateLimiting(o => o.TokenLimit = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisTokenBucketRateLimiting(mockMux, o => o.TokenLimit = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisDefensiveLockout(o => o.Database = 99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisDefensiveLockout(_ => { }, l => l.MaxFailedAttempts = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisDefensiveLockout(mockMux, l => l.MaxFailedAttempts = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddRedisDefensiveLockout(mockMux, null, r => r.Database = 99));

        // Separate isolated ServiceCollections verify configure: null branches + pre-registered IConnectionMultiplexer path
        var sSwNull = new ServiceCollection();
        sSwNull.AddLogging();
        sSwNull.AddRedisRateLimiting(mockMux);
        await using (var sp = sSwNull.BuildServiceProvider())
        {
            sp.GetRequiredService<IOptions<RedisRateLimiterOptions>>().Value.MaxPermits.Should().Be(100);
            sp.GetRequiredService<IRateLimiter>().Should().BeOfType<RedisSlidingWindowRateLimiter>();
        }

        var sTbNull = new ServiceCollection();
        sTbNull.AddLogging();
        sTbNull.AddRedisTokenBucketRateLimiting(mockMux);
        await using (var sp = sTbNull.BuildServiceProvider())
        {
            sp.GetRequiredService<IOptions<RedisTokenBucketRateLimiterOptions>>().Value.TokenLimit.Should().Be(100);
            sp.GetRequiredService<IRateLimiter>().Should().BeOfType<RedisTokenBucketRateLimiter>();
        }

        var sLockNull = new ServiceCollection();
        sLockNull.AddLogging();
        sLockNull.AddRedisDefensiveLockout(mockMux);
        await using (var sp = sLockNull.BuildServiceProvider())
        {
            sp.GetRequiredService<DefensiveLockoutOptions>().MaxFailedAttempts.Should().Be(10);
            var db = Substitute.For<IDatabase>();
            mockMux.GetDatabase(0).Returns(db);
            db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
                .Returns(RedisResult.Create(new RedisValue[] { 0, 0, 0 }));
            var store = sp.GetRequiredService<IDefensiveLockoutStore>().Should().BeOfType<RedisDefensiveLockoutStore>().Subject;
            (await store.CheckLockoutAsync("lknull")).IsSuccess.Should().BeTrue();
        }

        // Two-arg overload with configureLockout: null WITHOUT AddLogging() verifies AddOptions<DefensiveLockoutOptions>() directly,
        // plus valid configureLockout verifies line 198 services.Configure(configureLockout)
        var sLock2Arg = new ServiceCollection();
        sLock2Arg.AddRedisDefensiveLockout(r => r.KeyPrefix = "two:");
        await using (var sp = sLock2Arg.BuildServiceProvider())
        {
            sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value.MaxFailedAttempts.Should().Be(10);
            sp.GetRequiredService<DefensiveLockoutOptions>().MaxFailedAttempts.Should().Be(10);
        }

        var sLock2ArgValid = new ServiceCollection();
        sLock2ArgValid.AddLogging();
        sLock2ArgValid.AddRedisDefensiveLockout(r => r.KeyPrefix = "two2:", l => l.MaxFailedAttempts = 4);
        await using (var sp = sLock2ArgValid.BuildServiceProvider())
        {
            sp.GetRequiredService<DefensiveLockoutOptions>().MaxFailedAttempts.Should().Be(4);
            sp.GetRequiredService<IDefensiveLockoutStore>().Should().BeOfType<RedisDefensiveLockoutStore>();
        }

        var sLockOpts = new ServiceCollection();
        sLockOpts.AddLogging();
        sLockOpts.AddRedisDefensiveLockout(mockMux, l => l.MaxFailedAttempts = 7, r => r.Database = 3);
        await using (var sp = sLockOpts.BuildServiceProvider())
        {
            sp.GetRequiredService<DefensiveLockoutOptions>().MaxFailedAttempts.Should().Be(7);
            sp.GetRequiredService<IOptions<RedisDefensiveLockoutOptions>>().Value.Database.Should().Be(3);
        }

        // Pre-registered user multiplexer BEFORE AddRedis* uses that external multiplexer instead of isolated provider
        var sPreSw = new ServiceCollection();
        sPreSw.AddLogging();
        sPreSw.AddSingleton(mockMux);
        sPreSw.AddRedisRateLimiting(o => o.KeyPrefix = "pre:");
        await using (var sp = sPreSw.BuildServiceProvider())
        {
            var db = Substitute.For<IDatabase>();
            mockMux.GetDatabase(0).Returns(db);
            db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
                .Returns(RedisResult.Create(new RedisValue[] { 1, 99, 0, 1725500000000000L }));
            var limiter = sp.GetRequiredService<IRateLimiter>();
            (await limiter.AcquireAsync("k")).Value.IsAcquired.Should().BeTrue();
            await db.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(ks => ks[0].ToString() == "pre:k"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());
        }

        var sPreTb = new ServiceCollection();
        sPreTb.AddLogging();
        var tbMux = Substitute.For<IConnectionMultiplexer>();
        var tbDb = Substitute.For<IDatabase>();
        tbMux.GetDatabase(0).Returns(tbDb);
        tbDb.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 99, 0, 1725500000000000L }));
        sPreTb.AddSingleton(tbMux);
        sPreTb.AddRedisTokenBucketRateLimiting(o => o.KeyPrefix = "pretb:");
        await using (var sp = sPreTb.BuildServiceProvider())
        {
            var limiter = sp.GetRequiredService<IRateLimiter>().Should().BeOfType<RedisTokenBucketRateLimiter>().Subject;
            (await limiter.AcquireAsync("k")).Value.IsAcquired.Should().BeTrue();
            await tbDb.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(ks => ks[0].ToString() == "pretb:k"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());
        }

        var sPreLock = new ServiceCollection();
        sPreLock.AddLogging();
        var lkMux = Substitute.For<IConnectionMultiplexer>();
        var lkDb = Substitute.For<IDatabase>();
        lkMux.GetDatabase(0).Returns(lkDb);
        lkDb.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 0, 0, 0 }));
        sPreLock.AddSingleton(lkMux);
        sPreLock.AddRedisDefensiveLockout(o => o.KeyPrefix = "prelk:");
        await using (var sp = sPreLock.BuildServiceProvider())
        {
            var store = sp.GetRequiredService<IDefensiveLockoutStore>().Should().BeOfType<RedisDefensiveLockoutStore>().Subject;
            (await store.CheckLockoutAsync("k")).IsSuccess.Should().BeTrue();
            await lkDb.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(ks => ks[0].ToString() == "prelk:{k}:locked"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());
        }
    }

    [Fact]
    public async Task RedisOptionsAndConnectionProvider_BoundariesAndDisposal_EnforcesInvariants()
    {
        var swOpts = new RedisRateLimiterOptions { MaxPermits = RedisRateLimiterOptions.MaxSupportedPermits };
        swOpts.MaxPermits.Should().Be(RedisRateLimiterOptions.MaxSupportedPermits);
        var tooMany = () => swOpts.MaxPermits = RedisRateLimiterOptions.MaxSupportedPermits + 1;
        tooMany.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*100000*");

        var lockOpts = new RedisDefensiveLockoutOptions { Database = 15 };
        lockOpts.Database.Should().Be(15);
        var badBraceStart = () => lockOpts.KeyPrefix = "{bad";
        badBraceStart.Should().Throw<ArgumentException>().WithMessage("*Redis Cluster*");
        var badDb = () => lockOpts.Database = 16;
        badDb.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*0 and 15*");

        // ResilientRedisConnectionProvider ownership, idempotent DisposeAsync, and post-dispose ObjectDisposedException
        Assert.Throws<ArgumentNullException>(() => new ResilientRedisConnectionProvider(null!, ownsConnection: true));
        Assert.Throws<ArgumentException>(() => new ResilientRedisConnectionProvider("   "));

        var ownedMux = Substitute.For<IConnectionMultiplexer>();
        ownedMux.GetDatabase(2).Returns(Substitute.For<IDatabase>());
        var ownedProvider = new ResilientRedisConnectionProvider(ownedMux, ownsConnection: true);
        _ = await ownedProvider.GetDatabaseAsync(2, CancellationToken.None);
        await ownedProvider.DisposeAsync();
        await ownedProvider.DisposeAsync(); // idempotent second call
        await ownedMux.Received(1).DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await ownedProvider.GetDatabaseAsync(2, CancellationToken.None));

        var unownedMux = Substitute.For<IConnectionMultiplexer>();
        unownedMux.GetDatabase(0).Returns(Substitute.For<IDatabase>());
        var unownedProvider = new ResilientRedisConnectionProvider(unownedMux, ownsConnection: false);
        _ = await unownedProvider.GetDatabaseAsync(0, CancellationToken.None);
        await unownedProvider.DisposeAsync();
        await unownedMux.DidNotReceive().DisposeAsync();

        var lazyProvider = new ResilientRedisConnectionProvider("127.0.0.1:1,abortConnect=true");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await lazyProvider.GetDatabaseAsync(0, cts.Token));
        await lazyProvider.DisposeAsync();

        // Lazy connectAsync factory: caches connection, verifies double-checked lock, and catches concurrent DisposeAsync
        var connectCalls = 0;
        var createdMux = Substitute.For<IConnectionMultiplexer>();
        createdMux.GetDatabase(1).Returns(Substitute.For<IDatabase>());
        var cachedProvider = new ResilientRedisConnectionProvider(
            "redis-fake:6379",
            _ =>
            {
                Interlocked.Increment(ref connectCalls);
                return Task.FromResult(createdMux);
            });

        var firstTcs = cachedProvider.GetDatabaseAsync(1, CancellationToken.None);
        await firstTcs;
        _ = await cachedProvider.GetDatabaseAsync(1, CancellationToken.None);
        connectCalls.Should().Be(1);
        await cachedProvider.DisposeAsync();
        await createdMux.Received(1).DisposeAsync();

        // Concurrent caller entering ConnectAndGetDatabaseAsync sees existing connection under semaphore lock
        var concConnectCalls = 0;
        var startGate = new TaskCompletionSource<IConnectionMultiplexer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var concMux = Substitute.For<IConnectionMultiplexer>();
        concMux.GetDatabase(0).Returns(Substitute.For<IDatabase>());
        var concProvider = new ResilientRedisConnectionProvider(
            "redis-fake:6379",
            _ =>
            {
                Interlocked.Increment(ref concConnectCalls);
                return startGate.Task;
            });
        var t1 = concProvider.GetDatabaseAsync(0, CancellationToken.None).AsTask();
        var t2 = concProvider.GetDatabaseAsync(0, CancellationToken.None).AsTask();
        startGate.SetResult(concMux);
        await Task.WhenAll(t1, t2);
        concConnectCalls.Should().Be(1);
        await concProvider.DisposeAsync();

        // Contended waiter wakes up after DisposeAsync and hits ObjectDisposedException inside gate (line 82)
        var gateHoldStart = new TaskCompletionSource<IConnectionMultiplexer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateProvider = new ResilientRedisConnectionProvider(
            "redis-fake:6379",
            _ =>
            {
                gateEntered.TrySetResult();
                return gateHoldStart.Task;
            });
        var holderTask = gateProvider.GetDatabaseAsync(0, CancellationToken.None).AsTask();
        await gateEntered.Task;
        var waiterTask = gateProvider.GetDatabaseAsync(0, CancellationToken.None).AsTask();
        await gateProvider.DisposeAsync();
        gateHoldStart.SetResult(Substitute.For<IConnectionMultiplexer>());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => holderTask);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiterTask);

        // Concurrent DisposeAsync while ConnectAsync is in flight disposes leaked connection and throws ObjectDisposedException
        var raceStart = new TaskCompletionSource<IConnectionMultiplexer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightMux = Substitute.For<IConnectionMultiplexer>();
        var raceProvider = new ResilientRedisConnectionProvider("redis-fake:6379", _ => raceStart.Task);
        var raceGetTask = raceProvider.GetDatabaseAsync(0, CancellationToken.None).AsTask();
        await raceProvider.DisposeAsync();
        raceStart.SetResult(inFlightMux);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => raceGetTask);
        await inFlightMux.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task RedisLimiters_FastRejectSaturationAndRollback_CoversBoundariesAndLogging()
    {
        var mux = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        mux.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(db);
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create(new RedisValue[] { 1, 0, 0, 1725500000000000L }));

        // Saturation near DateTimeOffset.MaxValue on fast-rejection + permits == MaxPermits NOT fast-rejected
        var nearMaxTime = new FakeTimeProvider(DateTimeOffset.MaxValue.AddSeconds(-5));
        var swLogger = new CapturingLogger<RedisSlidingWindowRateLimiter>();
        var sw = new RedisSlidingWindowRateLimiter(
            mux,
            Options.Create(new RedisRateLimiterOptions { KeyPrefix = "sw:", MaxPermits = 10, WindowDuration = TimeSpan.FromMinutes(1) }),
            swLogger,
            nearMaxTime);

        var swExactMax = await sw.AcquireAsync("k", 10);
        swExactMax.Value.IsAcquired.Should().BeTrue();
        await db.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(k => k[0].ToString() == "sw:k"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());

        var swFastReject = await sw.AcquireAsync("k", 11);
        swFastReject.Value.IsAcquired.Should().BeFalse();
        swFastReject.Value.ResetTime.Should().BeOnOrAfter(DateTimeOffset.MaxValue.AddMilliseconds(-2));

        // Token bucket fast-reject when periodUs > retryUsFast AND saturation near DateTimeOffset.MaxValue
        var tbLogger = new CapturingLogger<RedisTokenBucketRateLimiter>();
        var tbLargePeriod = new RedisTokenBucketRateLimiter(
            mux,
            Options.Create(new RedisTokenBucketRateLimiterOptions
            {
                KeyPrefix = "tb:",
                TokenLimit = 10,
                TokensPerPeriod = 100,
                ReplenishmentPeriod = TimeSpan.FromSeconds(60)
            }),
            tbLogger,
            nearMaxTime);

        var tbExactMax = await tbLargePeriod.AcquireAsync("k", 10);
        tbExactMax.Value.IsAcquired.Should().BeTrue();

        var tbFastReject = await tbLargePeriod.AcquireAsync("k", 11);
        tbFastReject.Value.IsAcquired.Should().BeFalse();
        tbFastReject.Value.ResetTime.Should().BeOnOrAfter(DateTimeOffset.MaxValue.AddMilliseconds(-2));

        var epochTime = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddSeconds(100));
        var tbEpoch = new RedisTokenBucketRateLimiter(
            mux,
            Options.Create(new RedisTokenBucketRateLimiterOptions
            {
                KeyPrefix = "tb2:",
                TokenLimit = 10,
                TokensPerPeriod = 100,
                ReplenishmentPeriod = TimeSpan.FromSeconds(60)
            }),
            tbLogger,
            epochTime);
        var tbEpochReject = await tbEpoch.AcquireAsync("k", 11);
        tbEpochReject.Value.RetryAfter.Should().Be(TimeSpan.FromSeconds(6));
        tbEpochReject.Value.ResetTime.Should().Be(DateTimeOffset.UnixEpoch.AddSeconds(160));

        // Rollback edge cases: invalid/empty tokens never invoke ScriptEvaluateAsync; valid token passes exact fullKey & logs errors
        db.ClearReceivedCalls();
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(k => k[0].ToString() == "sw:rk"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Throws(new TimeoutException("offline"));
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(k => k[0].ToString() == "tb:rk"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Throws(new TimeoutException("offline"));

        await sw.RollbackAsync(default);
        await sw.RollbackAsync(new RateLimitRollbackToken("rk", 0, 0, "op-1"));
        await sw.RollbackAsync(new RateLimitRollbackToken("rk", -1, 0, "op-1"));
        await sw.RollbackAsync(new RateLimitRollbackToken("rk", 1, 0, ""));
        await db.DidNotReceive().ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());

        await sw.RollbackAsync(new RateLimitRollbackToken("rk", 1, 0, "op-1"));
        await db.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(k => k[0].ToString() == "sw:rk"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());
        swLogger.Entries.Should().Contain(e => e.Message.Contains("rk", StringComparison.Ordinal));

        db.ClearReceivedCalls();
        await tbLargePeriod.RollbackAsync(default);
        await tbLargePeriod.RollbackAsync(new RateLimitRollbackToken("rk", 0, 0, "op-1"));
        await tbLargePeriod.RollbackAsync(new RateLimitRollbackToken("rk", -1, 0, "op-1"));
        await db.DidNotReceive().ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());

        await tbLargePeriod.RollbackAsync(new RateLimitRollbackToken("rk", 1, 0, "op-1"));
        await db.Received(1).ScriptEvaluateAsync(Arg.Any<string>(), Arg.Is<RedisKey[]>(k => k[0].ToString() == "tb:rk"), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>());
        tbLogger.Entries.Should().Contain(e => e.Message.Contains("rk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RedisDefensiveLockoutStore_ServerAndClientClockAndLogging_CoversAllBranches()
    {
        var mux = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        mux.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(db);
        var logger = new CapturingLogger<RedisDefensiveLockoutStore>();

        // Internal constructor null guards
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            new ResilientRedisConnectionProvider(mux, false), null!, new RedisDefensiveLockoutOptions(), logger));
        Assert.Throws<ArgumentNullException>(() => new RedisDefensiveLockoutStore(
            new ResilientRedisConnectionProvider(mux, false), new DefensiveLockoutOptions(), null!, logger));

        var capturedScripts = new List<string>();
        var capturedLockKeys = new List<string>();
        var capturedFailKeys = new List<string>();
        var capturedArgvs = new List<RedisValue[]>();
        var callCount = 0;
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Returns(ci =>
            {
                capturedScripts.Add(ci.ArgAt<string>(0));
                capturedLockKeys.Add(ci.ArgAt<RedisKey[]>(1)[0].ToString());
                capturedFailKeys.Add(ci.ArgAt<RedisKey[]>(1)[1].ToString());
                capturedArgvs.Add(ci.ArgAt<RedisValue[]>(2));
                callCount++;
                return callCount switch
                {
                    1 => RedisResult.Create(new RedisValue[] { 0, 0, 2 }),
                    2 => RedisResult.Create(new RedisValue[] { 0, 0, 1 }),
                    3 => RedisResult.Create(new RedisValue[] { 1, 30000, 5 }),
                    _ => RedisResult.Create(new RedisValue[] { 0, 0, 0 })
                };
            });

        // ServerTime default (timeProvider: null); Assert FailKey, FailureWindow, LockoutDuration, MaxFailedAttempts, EventId
        var serverStore = new RedisDefensiveLockoutStore(
            mux,
            Options.Create(new DefensiveLockoutOptions
            {
                MaxFailedAttempts = 7,
                FailureWindow = TimeSpan.FromSeconds(123),
                LockoutDuration = TimeSpan.FromSeconds(456)
            }),
            Options.Create(new RedisDefensiveLockoutOptions { KeyPrefix = "lk:" }),
            logger,
            timeProvider: null);

        var checkUnlocked = await serverStore.CheckLockoutAsync("%admin");
        checkUnlocked.Value.IsLockedOut.Should().BeFalse();
        checkUnlocked.Value.FailureCount.Should().Be(2);
        capturedLockKeys[0].Should().Be("lk:{%25admin}:locked");
        capturedFailKeys[0].Should().Be("lk:{%25admin}:failures");
        ((long)capturedArgvs[0][1]).Should().Be(123_000L);
        capturedScripts[0].Should().Contain("redis.call('TIME')");

        var recUnlocked = await serverStore.RecordFailureAsync("user-a");
        recUnlocked.Value.IsLockedOut.Should().BeFalse();
        logger.Entries.Should().BeEmpty();
        ((long)capturedArgvs[1][1]).Should().Be(123_000L);
        ((long)capturedArgvs[1][2]).Should().Be(456_000L);
        ((long)capturedArgvs[1][3]).Should().Be(7L);
        ((string)capturedArgvs[1][4]!).Should().HaveLength(32);
        capturedScripts[1].Should().Contain("redis.call('TIME')");

        var recLocked = await serverStore.RecordFailureAsync("user-a");
        recLocked.Value.IsLockedOut.Should().BeTrue();
        logger.Entries.Should().ContainSingle(e => e.Message.Contains("user-a", StringComparison.Ordinal));

        // Disposing public mux-injected store does NOT dispose external multiplexer
        await serverStore.DisposeAsync();
        await mux.DidNotReceive().DisposeAsync();

        // Custom TimeProvider does NOT call redis.call('TIME')
        var clientStore = new RedisDefensiveLockoutStore(
            mux,
            Options.Create(new DefensiveLockoutOptions()),
            Options.Create(new RedisDefensiveLockoutOptions { KeyPrefix = "clk:" }),
            logger,
            new FakeTimeProvider(DateTimeOffset.UtcNow));
        await clientStore.CheckLockoutAsync("k1");
        await clientStore.RecordFailureAsync("k1");
        capturedScripts[3].Should().NotContain("redis.call('TIME')");
        capturedScripts[4].Should().NotContain("redis.call('TIME')");

        // Validation & cancellation guards on CheckLockoutAsync, RecordFailureAsync, ResetAsync
        using var cancelCts = new CancellationTokenSource();
        cancelCts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => clientStore.CheckLockoutAsync("k1", cancelCts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => clientStore.RecordFailureAsync("k1", cancelCts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => clientStore.ResetAsync("k1", cancelCts.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => clientStore.CheckLockoutAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => clientStore.RecordFailureAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => clientStore.ResetAsync("   "));

        // Errors in CheckLockoutAsync, RecordFailureAsync, ResetAsync each log distinctly (3 error entries)
        db.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]>(), Arg.Any<RedisValue[]>(), Arg.Any<CommandFlags>())
            .Throws(new TimeoutException("down"));

        (await clientStore.CheckLockoutAsync("err-key")).IsFailure.Should().BeTrue();
        (await clientStore.RecordFailureAsync("err-key")).IsFailure.Should().BeTrue();
        (await clientStore.ResetAsync("err-key")).IsFailure.Should().BeTrue();
        logger.Entries.Count(e => e.Message.Contains("err-key", StringComparison.Ordinal)).Should().Be(3);
    }
}
