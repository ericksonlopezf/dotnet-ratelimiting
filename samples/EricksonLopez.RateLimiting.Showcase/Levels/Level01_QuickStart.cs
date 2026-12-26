// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level01_QuickStart : ILevel
{
    public int LevelNumber => 1;
    public string Title => "Quick Start (Minimal DI & Direct Usage)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 01: QUICK START & MINIMAL CONFIGURATION");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        var quickServices = new ServiceCollection();
        quickServices.AddFixedWindowRateLimiter(options =>
        {
            options.PermitLimit = 10;
            options.Window = TimeSpan.FromMinutes(1);
        });
        await using var quickProvider = quickServices.BuildServiceProvider();
        var quickLimiter = quickProvider.GetRequiredService<IRateLimiter>();
        var quickResult = await quickLimiter.AcquireAsync("quickstart-user", permits: 1);
        Console.WriteLine($"    -> FixedWindow registered via DI: IsAcquired={quickResult.Value.IsAcquired}, Remaining={quickResult.Value.RemainingPermits}");

        // 1b. Direct instantiation without DI (optional null options = use defaults)
        var directFixed = new FixedWindowRateLimiter();
        var directResult = await directFixed.AcquireAsync("direct-key");
        Console.WriteLine($"    -> FixedWindow direct (defaults): IsAcquired={directResult.Value.IsAcquired}, Remaining={directResult.Value.RemainingPermits}");

        // 1c. Result<T> envelope: IsSuccess / IsFailure properties
        Console.WriteLine($"    -> Result<RateLimitLease> envelope: IsSuccess={quickResult.IsSuccess}, IsFailure={quickResult.IsFailure}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 01 Quick Start completed successfully.");
        Console.ResetColor();
    }
}
