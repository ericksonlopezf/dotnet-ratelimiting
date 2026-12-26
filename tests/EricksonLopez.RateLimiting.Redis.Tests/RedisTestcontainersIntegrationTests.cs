// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

[Trait("Category", "Integration")]
public sealed class RedisTestcontainersIntegrationTests : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:7-alpine").Build();
    private IConnectionMultiplexer _multiplexer = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _multiplexer = await ConnectionMultiplexer.ConnectAsync(_container.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        if (_multiplexer is not null)
        {
            await _multiplexer.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    [Fact]
    public async Task RedisSlidingWindowRateLimiter_ConcurrentMultiInstanceAgainstLiveDockerRedis_EnforcesExactQuotaAndColdKeySafety()
    {
        var prefix = $"it:sw:{Guid.NewGuid():N}:";
        var opts = Options.Create(new RedisRateLimiterOptions
        {
            KeyPrefix = prefix,
            MaxPermits = 20,
            WindowDuration = TimeSpan.FromSeconds(30)
        });

        await using var nodeA = new RedisSlidingWindowRateLimiter(_multiplexer, opts, NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        await using var nodeB = new RedisSlidingWindowRateLimiter(_multiplexer, opts, NullLogger<RedisSlidingWindowRateLimiter>.Instance);

        var db = _multiplexer.GetDatabase();

        // Cold key multi-permit rejection must not write state to live Redis
        var coldReject = await nodeA.AcquireAsync("cold-key", 21);
        coldReject.IsSuccess.Should().BeTrue();
        coldReject.Value.IsAcquired.Should().BeFalse();
        (await db.KeyExistsAsync($"{prefix}cold-key")).Should().BeFalse();

        // High-contention concurrent burst across two independent limiter instances (>= ProcessorCount * 4 callers)
        var callerCount = Math.Max(64, Environment.ProcessorCount * 4);
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new ConcurrentBag<bool>();

        var tasks = Enumerable.Range(0, callerCount).Select(i => Task.Run(async () =>
        {
            var limiter = i % 2 == 0 ? nodeA : nodeB;
            await barrier.Task;
            var res = await limiter.AcquireAsync("shared-key", 1);
            res.IsSuccess.Should().BeTrue();
            results.Add(res.Value.IsAcquired);
        })).ToArray();

        barrier.SetResult();
        await Task.WhenAll(tasks);

        results.Count(x => x).Should().Be(20);
        results.Count(x => !x).Should().Be(callerCount - 20);

        // Multi-permit rejection against saturated key must clamp RemainingPermits >= 0
        var rejected = await nodeB.AcquireAsync("shared-key", 5);
        rejected.IsSuccess.Should().BeTrue();
        rejected.Value.IsAcquired.Should().BeFalse();
        rejected.Value.RemainingPermits.Should().Be(0);
        rejected.Value.RetryAfter.Should().NotBeNull();
        rejected.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task CompositeRateLimiterWithLiveDockerRedis_DownstreamRejection_RollsBackSlidingWindowAndTokenBucketCleanly()
    {
        var swPrefix = $"it:comp:sw:{Guid.NewGuid():N}:";
        var tbPrefix = $"it:comp:tb:{Guid.NewGuid():N}:";

        await using var redisSw = new RedisSlidingWindowRateLimiter(
            _multiplexer,
            Options.Create(new RedisRateLimiterOptions { KeyPrefix = swPrefix, MaxPermits = 5, WindowDuration = TimeSpan.FromMinutes(1) }),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);

        await using var redisTb = new RedisTokenBucketRateLimiter(
            _multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions { KeyPrefix = tbPrefix, TokenLimit = 5, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromMinutes(1) }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance);

        var gate = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });
        using var held = (await gate.AcquireAsync("tenant-rb", 1)).Value;

        var composite = new CompositeRateLimiter(redisSw, redisTb, gate);

        // Downstream gate is saturated -> composite rejects AND rolls back both Redis limiters
        var rejected = await composite.AcquireAsync("tenant-rb", 3);
        rejected.IsSuccess.Should().BeTrue();
        rejected.Value.IsAcquired.Should().BeFalse();

        held.Dispose();

        // All 5 permits must still be available in both live Redis limiters
        var swAfter = await redisSw.AcquireAsync("tenant-rb", 5);
        swAfter.IsSuccess.Should().BeTrue();
        swAfter.Value.IsAcquired.Should().BeTrue();
        swAfter.Value.RemainingPermits.Should().Be(0);

        var tbAfter = await redisTb.AcquireAsync("tenant-rb", 5);
        tbAfter.IsSuccess.Should().BeTrue();
        tbAfter.Value.IsAcquired.Should().BeTrue();
        tbAfter.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task RedisTokenBucketRateLimiter_AgainstLiveDockerRedis_PreservesMicrosecondPrecisionAndLargePeriodTtl()
    {
        var prefix = $"it:tb:{Guid.NewGuid():N}:";
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 10, 20, 30, TimeSpan.Zero).AddTicks(7890));
        var expectedUs = (fakeTime.GetUtcNow().UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10L;

        await using var limiter = new RedisTokenBucketRateLimiter(
            _multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions
            {
                KeyPrefix = prefix,
                TokenLimit = 10,
                TokensPerPeriod = 10,
                ReplenishmentPeriod = TimeSpan.FromSeconds(10)
            }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            fakeTime);

        var res = await limiter.AcquireAsync("prec-key", 1);
        res.IsSuccess.Should().BeTrue();
        res.Value.IsAcquired.Should().BeTrue();

        var db = _multiplexer.GetDatabase();
        var storedLastUpdated = (string?)await db.HashGetAsync($"{prefix}prec-key", "last_updated");
        storedLastUpdated.Should().Be(expectedUs.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Large ReplenishmentPeriod must clamp PEXPIRE cleanly without Redis invalid expire error
        await using var largeLimiter = new RedisTokenBucketRateLimiter(
            _multiplexer,
            Options.Create(new RedisTokenBucketRateLimiterOptions
            {
                KeyPrefix = $"{prefix}large:",
                TokenLimit = 100,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.MaxValue
            }),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            fakeTime);

        var largeRes = await largeLimiter.AcquireAsync("large-key", 1);
        largeRes.IsSuccess.Should().BeTrue();
        largeRes.Value.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task RedisDefensiveLockoutStore_AgainstLiveDockerRedis_IsolatesHashTagsAndEnforcesLockoutReset()
    {
        var prefix = $"it:lock:{Guid.NewGuid():N}:";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisDefensiveLockout(
            redis =>
            {
                redis.Configuration = _container.GetConnectionString();
                redis.KeyPrefix = prefix;
            },
            lockout =>
            {
                lockout.MaxFailedAttempts = 2;
                lockout.FailureWindow = TimeSpan.FromMinutes(5);
                lockout.LockoutDuration = TimeSpan.FromMinutes(10);
            });

        await using var sp = services.BuildServiceProvider();
        var store = sp.GetRequiredService<IDefensiveLockoutStore>();

        // Bijective escaping must isolate dev:{victim} from dev:%7Bvictim%7D on live Redis Cluster hash tags
        var f1 = await store.RecordFailureAsync("dev:{victim}");
        f1.IsSuccess.Should().BeTrue();
        f1.Value.IsLockedOut.Should().BeFalse();

        var f2 = await store.RecordFailureAsync("dev:%7Bvictim%7D");
        f2.IsSuccess.Should().BeTrue();
        f2.Value.IsLockedOut.Should().BeFalse("escaped brace key must map to its own isolated Redis hash slot");
        f2.Value.FailureCount.Should().Be(1);

        var lockTrigger = await store.RecordFailureAsync("dev:{victim}");
        lockTrigger.IsSuccess.Should().BeTrue();
        lockTrigger.Value.IsLockedOut.Should().BeTrue();

        var reset = await store.ResetAsync("dev:{victim}");
        reset.IsSuccess.Should().BeTrue();

        var checkAfterReset = await store.CheckLockoutAsync("dev:{victim}");
        checkAfterReset.IsSuccess.Should().BeTrue();
        checkAfterReset.Value.IsLockedOut.Should().BeFalse();
    }

    [Fact]
    public async Task ResilientRedisConnectionProvider_DisposeAsync_IsIdempotentUnderConcurrency()
    {
        var provider = new ResilientRedisConnectionProvider(_container.GetConnectionString());
        var db = await provider.GetDatabaseAsync(0, CancellationToken.None);
        db.Should().NotBeNull();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => provider.DisposeAsync().AsTask()));

        Func<Task> afterDispose = async () => await provider.GetDatabaseAsync(0, CancellationToken.None);
        await afterDispose.Should().ThrowAsync<ObjectDisposedException>();
    }
}
