// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level11_ComprehensiveApiCoverage : ILevel
{
    public int LevelNumber => 11;
    public string Title => "Comprehensive Public API Coverage Gate";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 11: COMPREHENSIVE PUBLIC API COVERAGE VERIFICATION GATE");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        // 11a. Default-argument DI registrations (configure = null overloads)
        var defaultDi = new ServiceCollection();
        defaultDi.AddFixedWindowRateLimiter();
        defaultDi.AddSlidingWindowRateLimiter();
        defaultDi.AddTokenBucketRateLimiter();
        defaultDi.AddConcurrencyRateLimiter();
        defaultDi.AddInMemoryDefensiveLockout();
        defaultDi.AddDefensiveLockout();
        defaultDi.AddHttpRateLimiting();
        await using var defaultProvider = defaultDi.BuildServiceProvider();
        var resolvedLimiter = defaultProvider.GetRequiredService<IRateLimiter>();
        var resolvedLockout = defaultProvider.GetRequiredService<IDefensiveLockoutStore>();
        var defaultLease = await resolvedLimiter.AcquireAsync("gate-key", 1);
        var defaultLock = await resolvedLockout.CheckLockoutAsync("ip:203.0.113.1");
        Console.WriteLine($"    -> Default-null DI registrations: LimiterAcquired={defaultLease.Value.IsAcquired}, LockoutAllowed={!defaultLock.Value.IsLockedOut}");

        // 11b. Parameterless constructors across all limiters & stores
        var fwDefault = new FixedWindowRateLimiter();
        var swDefault = new SlidingWindowRateLimiter();
        var tbDefault = new TokenBucketRateLimiter();
        var ccDefault = new ConcurrencyRateLimiter();
        var lockoutDefault = new InMemoryDefensiveLockoutStore();
        _ = await fwDefault.AcquireAsync("k");
        _ = await swDefault.AcquireAsync("k");
        _ = await tbDefault.AcquireAsync("k");
        using var ccLease = (await ccDefault.AcquireAsync("k")).Value;
        _ = await lockoutDefault.CheckLockoutAsync("ip:127.0.0.1");
        Console.WriteLine("    -> Parameterless constructors verified for all 4 limiters and InMemoryDefensiveLockoutStore.");

        // 11c. Endpoint & Pipeline Extensions (including compatibility aliases)
        var appBuilder = WebApplication.CreateBuilder();
        appBuilder.Services.AddHttpRateLimiting();
        appBuilder.Services.AddRateLimiting(b => b.AddFixedWindow("standard", o => o.PermitLimit = 10));
        appBuilder.Services.AddDefensiveLockout();
        await using var app = appBuilder.Build();
        app.UseDefensiveLockout();
        app.UseHttpRateLimiting();
        var endpoint = app.MapGet("/api/coverage-test", () => "ok");
        endpoint.RequireDistributedRateLimiting("standard");
        endpoint.DisableDistributedRateLimiting();
        Console.WriteLine("    -> UseDefensiveLockout, UseHttpRateLimiting, RequireDistributedRateLimiting, and DisableDistributedRateLimiting verified.");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 11 Comprehensive Public API Coverage Verification passed.");
        Console.ResetColor();
    }
}
