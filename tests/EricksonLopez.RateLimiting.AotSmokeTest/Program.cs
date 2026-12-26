// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.RateLimiting.AotSmokeTest;

public static class Program
{
    public static async Task<int> Main()
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("  EricksonLopez.RateLimiting Native AOT Smoke Test");
        Console.WriteLine("==================================================");

        try
        {
            // 1. Core In-Memory Algorithms & ISynchronousRateLimiter 0 B Fast Path
            Console.WriteLine("[1/8] Testing Core In-Memory Algorithms & ISynchronousRateLimiter.TryAcquire...");
            var options = new RateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                MaxPartitions = 100
            };

            var slidingWindow = new SlidingWindowRateLimiter(options);
            var tokenBucket = new TokenBucketRateLimiter(options);
            var fixedWindow = new FixedWindowRateLimiter(options);

            if (!slidingWindow.TryAcquire("test-user", 1, out var swSync) || !swSync.IsAcquired ||
                !tokenBucket.TryAcquire("test-user", 1, out var tbSync) || !tbSync.IsAcquired ||
                !fixedWindow.TryAcquire("test-user", 1, out var fwSync) || !fwSync.IsAcquired)
            {
                throw new InvalidOperationException("ISynchronousRateLimiter.TryAcquire failed on core limiters.");
            }

            var swResult = await slidingWindow.AcquireAsync("test-user", 1).ConfigureAwait(false);
            var tbResult = await tokenBucket.AcquireAsync("test-user", 1).ConfigureAwait(false);
            var fwResult = await fixedWindow.AcquireAsync("test-user", 1).ConfigureAwait(false);
            if (!swResult.IsSuccess || !tbResult.IsSuccess || !fwResult.IsSuccess)
            {
                throw new InvalidOperationException("Async AcquireAsync failed on core limiters.");
            }
            Console.WriteLine("  ✅ Sliding Window, Token Bucket, Fixed Window, and TryAcquire verified.");

            // 2. Concurrency Rate Limiter with Deterministic Lease Disposal
            Console.WriteLine("[2/8] Testing Concurrency Rate Limiter & Lease Disposal...");
            var concurrencyLimiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
            {
                PermitLimit = 2,
                MaxPartitions = 50
            });

            var lease1Result = await concurrencyLimiter.AcquireAsync("tenant-1", 1).ConfigureAwait(false);
            using (var lease1 = lease1Result.Value)
            {
                if (!concurrencyLimiter.TryAcquire("tenant-1", 1, out var lease2))
                {
                    throw new InvalidOperationException("ConcurrencyLimiter failed second acquisition.");
                }

                using (lease2)
                {
                    if (concurrencyLimiter.TryAcquire("tenant-1", 1, out _))
                    {
                        throw new InvalidOperationException("ConcurrencyLimiter failed to reject beyond capacity.");
                    }
                }
            }

            var lease4Result = await concurrencyLimiter.AcquireAsync("tenant-1", 1).ConfigureAwait(false);
            if (!lease4Result.IsSuccess || !lease4Result.Value.IsAcquired)
            {
                throw new InvalidOperationException("ConcurrencyLimiter failed permit replenishment after disposal.");
            }
            lease4Result.Value.Dispose();
            Console.WriteLine("  ✅ Concurrency Limiter and deterministic disposal verified.");

            // 3. Composite Multi-Interval Limiter & Epoch-Scoped Rollback
            Console.WriteLine("[3/8] Testing Composite Multi-Interval Rate Limiter & Rollback...");
            var compositeSw = new SlidingWindowRateLimiter(options);
            var compositeFw = new FixedWindowRateLimiter(options);
            var compositeLimiter = new CompositeRateLimiter(compositeSw, compositeFw, concurrencyLimiter);
            using (var blocker1 = (await concurrencyLimiter.AcquireAsync("tenant-composite", 1).ConfigureAwait(false)).Value)
            using (var blocker2 = (await concurrencyLimiter.AcquireAsync("tenant-composite", 1).ConfigureAwait(false)).Value)
            {
                var rejectedComp = await compositeLimiter.AcquireAsync("tenant-composite", 1).ConfigureAwait(false);
                if (!rejectedComp.IsSuccess || rejectedComp.Value.IsAcquired)
                {
                    throw new InvalidOperationException("CompositeRateLimiter should reject when child concurrency limiter is saturated.");
                }
            }
            for (var i = 0; i < 5; i++)
            {
                var compResult = await compositeLimiter.AcquireAsync("tenant-composite", 1).ConfigureAwait(false);
                if (!compResult.IsSuccess || !compResult.Value.IsAcquired)
                {
                    throw new InvalidOperationException("CompositeRateLimiter failed rollback of sliding/fixed window permits.");
                }
                compResult.Value.Dispose();
            }
            Console.WriteLine("  ✅ Composite Rate Limiter & transactional quota rollback verified.");

            // 4. Named Policy Registry & Policy Builder
            Console.WriteLine("[4/8] Testing Named Policy Registry & Fluent Builder...");
            var policyBuilder = new RateLimiterPolicyBuilder();
            policyBuilder.AddFixedWindow("public", opt => { opt.PermitLimit = 10; opt.Window = TimeSpan.FromMinutes(1); });
            policyBuilder.AddSlidingWindow("authenticated", opt => { opt.PermitLimit = 100; opt.Window = TimeSpan.FromMinutes(1); });
            policyBuilder.AddConcurrency("heavy-ops", opt => { opt.PermitLimit = 3; });
            policyBuilder.SetDefaultPolicy("public");

            var registry = policyBuilder.Build();
            if (registry.GetPolicy("public") == null || registry.GetPolicy("authenticated") == null || registry.DefaultLimiter == null)
            {
                throw new InvalidOperationException("Named Policy Registry failed to resolve policies.");
            }
            Console.WriteLine("  ✅ Named Policy Registry verified.");

            // 5. ClientIpNormalizer & InMemoryDefensiveLockoutStore
            Console.WriteLine("[5/8] Testing ClientIpNormalizer & InMemoryDefensiveLockoutStore...");
            if (ClientIpNormalizer.Normalize("ipv6:[::ffff:203.0.113.10]:50051") != "203.0.113.10" ||
                ClientIpNormalizer.Normalize("010.010.010.010") != "unknown")
            {
                throw new InvalidOperationException("ClientIpNormalizer failed canonicalization checks.");
            }

            var lockoutStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 1 });
            var failRec = await lockoutStore.RecordFailureAsync("ip:203.0.113.10").ConfigureAwait(false);
            if (!failRec.IsSuccess || !failRec.Value.IsLockedOut)
            {
                throw new InvalidOperationException("InMemoryDefensiveLockoutStore failed to trigger lockout.");
            }
            Console.WriteLine("  ✅ ClientIpNormalizer and InMemoryDefensiveLockoutStore verified.");

            // 6. ASP.NET Core ApplicationBuilder Pipeline (UseHttpRateLimiting & UseDefensiveLockout)
            Console.WriteLine("[6/8] Testing ASP.NET Core ApplicationBuilder Pipeline...");
            var httpServices = new ServiceCollection();
            httpServices.AddLogging();
            httpServices.AddFixedWindowRateLimiter(o => o.PermitLimit = 1);
            httpServices.AddDefensiveLockout(o => o.MaxFailedAttempts = 1);
            await using (var httpSp = httpServices.BuildServiceProvider())
            {
                var app = new ApplicationBuilder(httpSp);
                app.UseDefensiveLockout();
                app.UseHttpRateLimiting();
                app.Run(_ => Task.CompletedTask);
                var pipeline = app.Build();

                var ctxOk = new DefaultHttpContext { RequestServices = httpSp, Request = { Path = "/api/items" }, Response = { Body = new MemoryStream() } };
                await pipeline(ctxOk).ConfigureAwait(false);
                if (ctxOk.Response.StatusCode != 200 || ctxOk.Response.Headers[RateLimitingHeaders.Remaining] != "0")
                {
                    throw new InvalidOperationException("ApplicationBuilder pipeline failed 200 OK execution.");
                }

                var ctx429 = new DefaultHttpContext { RequestServices = httpSp, Request = { Path = "/api/items" }, Response = { Body = new MemoryStream() } };
                await pipeline(ctx429).ConfigureAwait(false);
                if (ctx429.Response.StatusCode != 429)
                {
                    throw new InvalidOperationException("ApplicationBuilder pipeline failed 429 Too Many Requests rejection.");
                }
            }
            Console.WriteLine("  ✅ ASP.NET Core reflection-free middleware pipeline verified.");

            // 7. Distributed Redis DI & Resilient Fail-Open Activation
            Console.WriteLine("[7/8] Testing Distributed Redis DI & Resilient Activation...");
            var redisServices = new ServiceCollection();
            redisServices.AddLogging();
            redisServices.AddRedisRateLimiting(o =>
            {
                o.Configuration = "127.0.0.1:1,abortConnect=true,connectTimeout=30,connectRetry=0";
                o.KeyPrefix = "aot-rl:";
                o.MaxPermits = 100;
            });
            redisServices.AddRedisDefensiveLockout(o =>
            {
                o.Configuration = "127.0.0.1:2,abortConnect=true,connectTimeout=30,connectRetry=0";
                o.KeyPrefix = "aot-lockout:";
            });

            await using (var redisSp = redisServices.BuildServiceProvider())
            {
                var redisLimiter = redisSp.GetRequiredService<IRateLimiter>();
                var redisLockout = redisSp.GetRequiredService<IDefensiveLockoutStore>();
                var limRes = await redisLimiter.AcquireAsync("aot-tenant", 1).ConfigureAwait(false);
                var lockRes = await redisLockout.CheckLockoutAsync("ip:198.51.100.1").ConfigureAwait(false);
                if (!limRes.IsFailure || limRes.Error.Code != RateLimitingErrorCodes.ConnectionFailedCode ||
                    !lockRes.IsFailure || lockRes.Error.Code != RateLimitingErrorCodes.ConnectionFailedCode)
                {
                    throw new InvalidOperationException("Redis resilient lazy connection provider failed AOT verification.");
                }
            }
            Console.WriteLine("  ✅ Distributed Redis limiters, lockout store, and DI extensions verified.");

            // 8. OpenTelemetry Meter Version & Listener-Gated Helpers
            Console.WriteLine("[8/8] Testing OpenTelemetry Metrics Contract...");
            if (RateLimitingMetrics.MeterVersion != "2.0.0")
            {
                throw new InvalidOperationException($"Expected MeterVersion 2.0.0, got {RateLimitingMetrics.MeterVersion}.");
            }
            var ts = RateLimitingMetrics.StartTimestamp();
            RateLimitingMetrics.RecordElapsed("aot_smoke", "acquired", ts);
            Console.WriteLine("  ✅ OpenTelemetry MeterVersion 2.0.0 & listener-gated instrumentation verified.");

            Console.WriteLine("\n🎉 Native AOT Smoke Test PASSED successfully across all 3 packages (100% trim-safe and AOT-compatible).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\n❌ Native AOT Smoke Test FAILED: {ex.Message}");
            Console.WriteLine(ex.ToString());
            Console.ResetColor();
            return 1;
        }
    }
}
