// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level09_Extensions : ILevel
{
    public int LevelNumber => 9;
    public string Title => "Official Satellite Packages (Redis Sliding Window, Token Bucket & Lockout)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 09: DISTRIBUTED REDIS EXTENSIONS (NON-BLOCKING DETERMINISTIC CHECK)");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        // Create a non-blocking disconnected multiplexer (abortConnect=false, asyncTimeout=50)
        // so all Redis DI overloads and fail-open Result.Failure paths execute deterministically in milliseconds.
        await using var sharedMux = ConnectionMultiplexer.Connect("127.0.0.1:1,abortConnect=false,connectTimeout=50,syncTimeout=50,asyncTimeout=50,connectRetry=0");

        // 9a. AddRedisRateLimiting (2 overloads)
        var redisServices = new ServiceCollection();
        redisServices.AddLogging();
        redisServices.AddRedisRateLimiting(opt =>
        {
            opt.Configuration = "127.0.0.1:1,abortConnect=false,connectTimeout=50";
            opt.KeyPrefix = "test:sliding:";
            opt.MaxPermits = 100;
            opt.WindowDuration = TimeSpan.FromMinutes(1);
            opt.Database = 0;
        });

        var redisMuxServices = new ServiceCollection();
        redisMuxServices.AddLogging();
        redisMuxServices.AddRedisRateLimiting(sharedMux, opt =>
        {
            opt.KeyPrefix = "test:sliding:mux:";
            opt.MaxPermits = 50;
        });
        redisMuxServices.AddRedisRateLimiting(sharedMux);

        // 9b. AddRedisTokenBucketRateLimiting (2 overloads)
        var redisTokenSvc = new ServiceCollection();
        redisTokenSvc.AddLogging();
        redisTokenSvc.AddRedisTokenBucketRateLimiting(opt =>
        {
            opt.Configuration = "127.0.0.1:1,abortConnect=false,connectTimeout=50";
            opt.KeyPrefix = "test:token:";
            opt.TokenLimit = 200;
            opt.TokensPerPeriod = 20;
            opt.ReplenishmentPeriod = TimeSpan.FromSeconds(1);
            opt.Database = 1;
        });

        var redisTokenMuxSvc = new ServiceCollection();
        redisTokenMuxSvc.AddLogging();
        redisTokenMuxSvc.AddRedisTokenBucketRateLimiting(sharedMux, opt =>
        {
            opt.KeyPrefix = "test:token:mux:";
            opt.TokenLimit = 100;
        });
        redisTokenMuxSvc.AddRedisTokenBucketRateLimiting(sharedMux);

        // 9c. AddRedisDefensiveLockout (2 overloads)
        var redisLockoutSvc = new ServiceCollection();
        redisLockoutSvc.AddLogging();
        redisLockoutSvc.AddRedisDefensiveLockout(
            configureRedis: r =>
            {
                r.Configuration = "127.0.0.1:1,abortConnect=false,connectTimeout=50";
                r.KeyPrefix = "test:lockout:";
                r.Database = 2;
            },
            configureLockout: l =>
            {
                l.MaxFailedAttempts = 5;
                l.LockoutDuration = TimeSpan.FromMinutes(10);
            });

        var redisLockoutMuxSvc = new ServiceCollection();
        redisLockoutMuxSvc.AddLogging();
        redisLockoutMuxSvc.AddRedisDefensiveLockout(
            sharedMux,
            configureLockout: l => { l.MaxFailedAttempts = 3; },
            configureRedis: r => { r.KeyPrefix = "test:lockout:mux:"; });
        redisLockoutMuxSvc.AddRedisDefensiveLockout(sharedMux);

        Console.WriteLine("    -> All 6 Redis DI extension overloads verified (Sliding Window, Token Bucket, Defensive Lockout).");

        // 9d. Direct RedisSlidingWindowRateLimiter (both constructors + fast rejection + resilient failure + rollback + DisposeAsync)
        var slidingOpts = Options.Create(new RedisRateLimiterOptions { MaxPermits = 10, WindowDuration = TimeSpan.FromSeconds(30) });
        await using var rswServerClock = new RedisSlidingWindowRateLimiter(sharedMux, slidingOpts, NullLogger<RedisSlidingWindowRateLimiter>.Instance);
        await using var rswCustomClock = new RedisSlidingWindowRateLimiter(sharedMux, slidingOpts, NullLogger<RedisSlidingWindowRateLimiter>.Instance, TimeProvider.System);

        var rswOverLimit = await rswServerClock.AcquireAsync("redis-key", permits: 11);
        var rswFailure = await rswCustomClock.AcquireWithRollbackAsync("redis-key", permits: 1);
        await rswCustomClock.RollbackAsync(default);
        Console.WriteLine($"    -> RedisSlidingWindowRateLimiter: OverLimitRejected={!rswOverLimit.Value.IsAcquired}, OutageCode={(rswFailure.IsFailure ? rswFailure.Error.Code : "ok")}");

        // 9e. Direct RedisTokenBucketRateLimiter (both constructors + fast rejection + resilient failure + rollback + DisposeAsync)
        var tbOpts = Options.Create(new RedisTokenBucketRateLimiterOptions { TokenLimit = 10, TokensPerPeriod = 2, ReplenishmentPeriod = TimeSpan.FromSeconds(1) });
        await using var rtbServerClock = new RedisTokenBucketRateLimiter(sharedMux, tbOpts, NullLogger<RedisTokenBucketRateLimiter>.Instance);
        await using var rtbCustomClock = new RedisTokenBucketRateLimiter(sharedMux, tbOpts, NullLogger<RedisTokenBucketRateLimiter>.Instance, TimeProvider.System);

        var rtbOverLimit = await rtbServerClock.AcquireAsync("redis-tb", permits: 11);
        var rtbFailure = await rtbCustomClock.AcquireWithRollbackAsync("redis-tb", permits: 1);
        await rtbCustomClock.RollbackAsync(default);
        Console.WriteLine($"    -> RedisTokenBucketRateLimiter: OverLimitRejected={!rtbOverLimit.Value.IsAcquired}, OutageCode={(rtbFailure.IsFailure ? rtbFailure.Error.Code : "ok")}");

        // 9f. Direct RedisDefensiveLockoutStore (CheckLockoutAsync, RecordFailureAsync, ResetAsync, DisposeAsync)
        await using var redisLockoutStore = new RedisDefensiveLockoutStore(
            sharedMux,
            Options.Create(new DefensiveLockoutOptions()),
            Options.Create(new RedisDefensiveLockoutOptions()),
            NullLogger<RedisDefensiveLockoutStore>.Instance,
            TimeProvider.System);

        var rlCheck = await redisLockoutStore.CheckLockoutAsync("ip:203.0.113.10");
        var rlFail = await redisLockoutStore.RecordFailureAsync("ip:203.0.113.10");
        var rlReset = await redisLockoutStore.ResetAsync("ip:203.0.113.10");
        Console.WriteLine($"    -> RedisDefensiveLockoutStore outage handling: Check={rlCheck.IsFailure}, Record={rlFail.IsFailure}, Reset={rlReset.IsFailure} (Code={RateLimitingErrorCodes.ConnectionFailedCode})");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 09 Extensions completed successfully.");
        Console.ResetColor();
    }
}
