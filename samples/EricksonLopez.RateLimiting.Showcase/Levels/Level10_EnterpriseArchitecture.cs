// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level10_EnterpriseArchitecture : ILevel
{
    public int LevelNumber => 10;
    public string Title => "Enterprise Reference Architecture (Multi-Layer Pipeline)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 10: ENTERPRISE ARCHITECTURE & COMPOSITE LIMITER PIPELINE");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        var burstTier = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(1) }, TimeProvider.System);
        var sustainedTier = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }, TimeProvider.System);
        var concurrencyTier = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 });

        // 10a. CompositeRateLimiter constructors & Limiters property
        var compositeFromParams = new CompositeRateLimiter(burstTier, sustainedTier, concurrencyTier);
        var compositeFromList = new CompositeRateLimiter(new List<IRateLimiter> { burstTier, sustainedTier, concurrencyTier });
        IReadOnlyList<IRateLimiter> childLimiters = compositeFromParams.Limiters;
        Console.WriteLine($"    -> CompositeRateLimiter: params={compositeFromParams.Limiters.Count}, IEnumerable={compositeFromList.Limiters.Count}, [0]={childLimiters[0].GetType().Name}");

        // 10b. Acquire & dispose composite lease
        var compResult = await compositeFromParams.AcquireAsync("enterprise-client-1", permits: 1);
        Console.WriteLine($"    -> Composite Acquire: IsAcquired={compResult.Value.IsAcquired}, Remaining={compResult.Value.RemainingPermits}");
        compResult.Value.Dispose();

        // 10c. Core + AspNetCore DI extensions
        var compServices = new ServiceCollection();
        compServices.AddCompositeRateLimiter(burstTier, sustainedTier);
        compServices.AddSlidingWindowRateLimiter(o => { o.PermitLimit = 10; });
        compServices.AddTokenBucketRateLimiter(o => { o.PermitLimit = 15; });
        compServices.AddConcurrencyRateLimiter(o => { o.PermitLimit = 3; });
        compServices.AddHttpRateLimiting(o => { o.PermitCost = 1; });
        Console.WriteLine("    -> Core & AspNetCore DI extensions registered cleanly.");

        // 10d. End-to-end simulated Presentation -> Perimeter Lockout -> RateLimitingMiddleware -> Composite Application Tier
        var policyRegistry = new RateLimiterPolicyBuilder()
            .AddPolicy("checkout-composite", compositeFromParams)
            .SetDefaultPolicy("checkout-composite")
            .Build();

        var lockoutStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 3 }, TimeProvider.System);
        var rateMw = new RateLimitingMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            },
            Options.Create(new RateLimitingMiddlewareOptions { ScopePartitionKeyToPolicyName = true }));

        var lockoutMw = new DefensiveLockoutMiddleware(
            ctx => rateMw.InvokeAsync(ctx, compositeFromParams, policyRegistry),
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions()));

        var enterpriseRequest = new DefaultHttpContext();
        enterpriseRequest.Request.Path = "/api/v2/orders";
        enterpriseRequest.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.80");
        await lockoutMw.InvokeAsync(enterpriseRequest, lockoutStore);

        Console.WriteLine($"    -> Enterprise HTTP Pipeline: Status={enterpriseRequest.Response.StatusCode}, X-RateLimit-Limit={enterpriseRequest.Response.Headers[RateLimitingHeaders.Limit]}, X-RateLimit-Remaining={enterpriseRequest.Response.Headers[RateLimitingHeaders.Remaining]}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 10 Enterprise Architecture completed successfully.");
        Console.ResetColor();
    }
}
