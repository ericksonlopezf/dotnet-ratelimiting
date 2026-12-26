// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level04_AdvancedIntegration : ILevel
{
    public int LevelNumber => 4;
    public string Title => "Advanced Integration (Policy Builder & Endpoint Routing)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 04: ADVANCED INTEGRATION & POLICY BUILDER");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        var policyBuilder = new RateLimiterPolicyBuilder();

        // 4a-4d. All algorithm policies
        policyBuilder.AddFixedWindow("fixed-tier", o => { o.PermitLimit = 20; o.Window = TimeSpan.FromMinutes(1); });
        policyBuilder.AddSlidingWindow("sliding-tier", o => { o.PermitLimit = 50; o.Window = TimeSpan.FromMinutes(1); o.SegmentsPerWindow = 6; });
        policyBuilder.AddTokenBucket("token-tier", o => { o.PermitLimit = 100; o.Window = TimeSpan.FromSeconds(5); });
        policyBuilder.AddConcurrency("concurrency-tier", o => { o.PermitLimit = 4; });

        // 4e. AddPolicy — pre-instantiated limiter
        var directLimiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5 });
        policyBuilder.AddPolicy("custom-direct", directLimiter);

        // 4f. AddComposite — multi-tier conjunction policy registered by name in builder
        var burstForComposite = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(1) });
        var sustainedForComposite = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) });
        policyBuilder.AddComposite("enterprise-composite", burstForComposite, sustainedForComposite);

        // 4g. SetDefaultPolicy(string policyName) — named overload
        policyBuilder.SetDefaultPolicy("fixed-tier");

        var policyRegistry = policyBuilder.Build();
        var retrievedFixed = policyRegistry.GetPolicy("fixed-tier");
        var retrievedSliding = policyRegistry.GetPolicy("sliding-tier");
        var retrievedComposite = policyRegistry.GetPolicy("enterprise-composite");
        var defaultPolicy = policyRegistry.DefaultLimiter;

        Console.WriteLine($"    -> Registry: fixed={retrievedFixed != null}, sliding={retrievedSliding != null}, composite={retrievedComposite != null}, default={defaultPolicy != null}");

        // 4h. SetDefaultPolicy(IRateLimiter limiter) — direct instance overload
        var builder2 = new RateLimiterPolicyBuilder();
        builder2.AddFixedWindow("api-v2", o => { o.PermitLimit = 30; o.Window = TimeSpan.FromMinutes(1); });
        var directDefaultLimiter = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 100 });
        builder2.SetDefaultPolicy(directDefaultLimiter);
        var registry2 = builder2.Build();
        Console.WriteLine($"    -> SetDefaultPolicy(IRateLimiter) overload: DefaultLimiter={registry2.DefaultLimiter != null}");

        // 4i. IRateLimiterPolicy & RateLimiterPolicy types
        var standalonePolicy = new RateLimiterPolicy("standalone", directLimiter);
        IRateLimiterPolicy policyAsInterface = standalonePolicy;
        Console.WriteLine($"    -> RateLimiterPolicy: Name='{standalonePolicy.Name}', Limiter={standalonePolicy.Limiter.GetType().Name}");
        Console.WriteLine($"    -> IRateLimiterPolicy interface: Name='{policyAsInterface.Name}'");

        // 4j. RateLimiterPolicyRegistry — direct usage
        var directRegistry = new RateLimiterPolicyRegistry();
        directRegistry.Register("tier-a", new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50 }));
        directRegistry.Register("tier-b", new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 100 }));
        directRegistry.DefaultLimiter = directRegistry.GetPolicy("tier-a");
        Console.WriteLine($"    -> RateLimiterPolicyRegistry direct: tier-a={directRegistry.GetPolicy("tier-a") != null}, default={directRegistry.DefaultLimiter != null}");

        // 4k. AddRateLimiting
        var aspServices = new ServiceCollection();
        aspServices.AddLogging();
        aspServices.AddRateLimiting(
            configure: b =>
            {
                b.AddFixedWindow("api-standard", o => { o.PermitLimit = 100; o.Window = TimeSpan.FromMinutes(1); });
                b.AddSlidingWindow("api-premium", o => { o.PermitLimit = 500; o.Window = TimeSpan.FromMinutes(1); o.SegmentsPerWindow = 12; });
                b.SetDefaultPolicy("api-standard");
            },
            configureMiddleware: o =>
            {
                o.PermitCost = 1;
                o.FailClosed = false;
                o.ScopePartitionKeyToPolicyName = true;
            });
        Console.WriteLine("    -> AddRateLimiting(builder delegate, configureMiddleware) registered.");

        // 4l. AddHttpRateLimiting
        var mwOnlyServices = new ServiceCollection();
        mwOnlyServices.AddHttpRateLimiting(o => { o.PermitCost = 1; o.FailClosed = true; });
        Console.WriteLine("    -> AddHttpRateLimiting (middleware-only, no policy builder) registered.");

        // 4m-4p. Endpoint metadata & Attributes
        var webAppBuilder = WebApplication.CreateBuilder();
        await using var app = webAppBuilder.Build();

        var ep1 = app.MapGet("/api/tier-fixed", () => "OK");
        EndpointRateLimitingExtensions.RequireRateLimiting(ep1, "fixed-tier");

        var ep2 = app.MapGet("/api/tier-exempt", () => "OK");
        EndpointRateLimitingExtensions.DisableRateLimiting(ep2);

        var enableAttr = new EnableRateLimitingAttribute("fixed-tier");
        var disableAttr = new DisableRateLimitingAttribute();
        IDisableRateLimitingMetadata disableMeta = disableAttr;
        Console.WriteLine($"    -> Attributes: Enable(PolicyName='{enableAttr.PolicyName}'), Disable is IDisableRateLimitingMetadata={disableMeta != null}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 04 Advanced Integration completed successfully.");
        Console.ResetColor();
    }
}
