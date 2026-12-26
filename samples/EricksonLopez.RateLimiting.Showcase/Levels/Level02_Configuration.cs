// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Redis;
using EricksonLopez.RateLimiting.Showcase.Support;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level02_Configuration : ILevel
{
    public int LevelNumber => 2;
    public string Title => "Complete Configuration & Native AOT Serialization";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 02: COMPLETE CONFIGURATION OPTIONS & NATIVE AOT JSON");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        // 1. RateLimiterOptions
        var fullRateLimiterOptions = new RateLimiterOptions
        {
            PermitLimit = 250,
            Window = TimeSpan.FromMinutes(2),
            SegmentsPerWindow = 12,
            MaxPartitions = 50_000
        };
        Console.WriteLine($"    -> RateLimiterOptions: Limit={fullRateLimiterOptions.PermitLimit}, Window={fullRateLimiterOptions.Window.TotalSeconds}s, Segments={fullRateLimiterOptions.SegmentsPerWindow}, MaxPartitions={fullRateLimiterOptions.MaxPartitions}");

        // 2. ConcurrencyRateLimiterOptions
        var fullConcurrencyOptions = new ConcurrencyRateLimiterOptions
        {
            PermitLimit = 15,
            MaxPartitions = 20_000
        };
        Console.WriteLine($"    -> ConcurrencyRateLimiterOptions: Limit={fullConcurrencyOptions.PermitLimit}, MaxPartitions={fullConcurrencyOptions.MaxPartitions}");

        // 3. RateLimitingMiddlewareOptions (all properties)
        var fullMiddlewareOptions = new RateLimitingMiddlewareOptions
        {
            PermitCost = 2,
            FailClosed = false,
            ScopePartitionKeyToPolicyName = true,
            KeyCompatibilityMode = PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp,
            ExcludedPathPrefixes = new List<string> { "/health", "/metrics" },
            TenantClaimTypes = new List<string> { "tenant_id", "tid" },
            UserClaimTypes = new List<string> { "sub", "uid" },
            PartitionKeyResolver = ctx => ctx.Request.Headers["X-Custom-Client"].ToString(),
            OnInfrastructureFailure = (_, _, _) => Task.CompletedTask
        };
        fullMiddlewareOptions.PolicyPartitionKeyResolvers["login"] = ctx => ClientIpNormalizer.Normalize(ctx.Connection.RemoteIpAddress);
        Console.WriteLine($"    -> RateLimitingMiddlewareOptions: PermitCost={fullMiddlewareOptions.PermitCost}, FailClosed={fullMiddlewareOptions.FailClosed}, ScopeToPolicy={fullMiddlewareOptions.ScopePartitionKeyToPolicyName}, Mode={fullMiddlewareOptions.KeyCompatibilityMode}");

        // 4. DefensiveLockoutOptions (all properties)
        var fullLockoutOptions = new DefensiveLockoutOptions
        {
            Enabled = true,
            MaxFailedAttempts = 5,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15),
            ExcludedPathPrefixes = new List<string> { "/health", "/ready" },
            FailClosedOnStoreError = false,
            MonitoredPathSegments = new List<string> { "/auth/", "/token" },
            DeviceTokenHeaderName = "Device-Token",
            MaxDeviceTokenLength = 256,
            MaxTrackedKeys = 50_000
        };
        Console.WriteLine($"    -> DefensiveLockoutOptions: Enabled={fullLockoutOptions.Enabled}, MaxFailedAttempts={fullLockoutOptions.MaxFailedAttempts}, Lockout={fullLockoutOptions.LockoutDuration.TotalMinutes}m, Header='{fullLockoutOptions.DeviceTokenHeaderName}', MaxTrackedKeys={fullLockoutOptions.MaxTrackedKeys}");

        // 5. RedisRateLimiterOptions
        var fullRedisOptions = new RedisRateLimiterOptions
        {
            Configuration = "localhost:6379,abortConnect=false",
            KeyPrefix = "showcase:rl:",
            WindowDuration = TimeSpan.FromMinutes(1),
            MaxPermits = 500,
            Database = 1
        };
        Console.WriteLine($"    -> RedisRateLimiterOptions: Prefix={fullRedisOptions.KeyPrefix}, MaxPermits={fullRedisOptions.MaxPermits} (Cap={RedisRateLimiterOptions.MaxSupportedPermits}), DB={fullRedisOptions.Database}");

        // 6. RedisTokenBucketRateLimiterOptions
        var fullRedisTokenOptions = new RedisTokenBucketRateLimiterOptions
        {
            Configuration = "localhost:6379,abortConnect=false",
            KeyPrefix = "showcase:tb:",
            TokenLimit = 300,
            TokensPerPeriod = 30,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            Database = 2
        };
        Console.WriteLine($"    -> RedisTokenBucketRateLimiterOptions: TokenLimit={fullRedisTokenOptions.TokenLimit}, TokensPerPeriod={fullRedisTokenOptions.TokensPerPeriod}, ReplenishmentPeriod={fullRedisTokenOptions.ReplenishmentPeriod.TotalSeconds}s, DB={fullRedisTokenOptions.Database}");

        // 7. RedisDefensiveLockoutOptions
        var fullRedisLockoutOptions = new RedisDefensiveLockoutOptions
        {
            Configuration = "localhost:6379,abortConnect=false",
            KeyPrefix = "showcase:lockout:",
            Database = 3
        };
        Console.WriteLine($"    -> RedisDefensiveLockoutOptions: Prefix={fullRedisLockoutOptions.KeyPrefix}, DB={fullRedisLockoutOptions.Database}");

        // 8. Native AOT source-generated JSON serialization via JsonSerializerContext
        var snapshot = new ShowcaseConfigSnapshot(
            fullRateLimiterOptions.PermitLimit,
            fullRateLimiterOptions.Window.TotalSeconds,
            fullRateLimiterOptions.SegmentsPerWindow,
            fullRateLimiterOptions.MaxPartitions,
            fullConcurrencyOptions.PermitLimit,
            fullMiddlewareOptions.PermitCost,
            fullMiddlewareOptions.FailClosed,
            fullLockoutOptions.MaxFailedAttempts,
            fullLockoutOptions.LockoutDuration.TotalMinutes,
            fullRedisOptions.KeyPrefix,
            fullRedisTokenOptions.KeyPrefix,
            fullRedisLockoutOptions.KeyPrefix);

        var json = JsonSerializer.Serialize(snapshot, ShowcaseJsonContext.Default.ShowcaseConfigSnapshot);
        var roundTrip = JsonSerializer.Deserialize(json, ShowcaseJsonContext.Default.ShowcaseConfigSnapshot);
        if (roundTrip is null || roundTrip.PermitLimit != 250)
        {
            throw new InvalidOperationException("Native AOT JsonSerializerContext round-trip failed.");
        }

        Console.WriteLine($"    -> Native AOT JsonSerializerContext serialized ({json.Length} chars): {json}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 02 Configuration completed successfully.");
        Console.ResetColor();
        await Task.CompletedTask;
    }
}
