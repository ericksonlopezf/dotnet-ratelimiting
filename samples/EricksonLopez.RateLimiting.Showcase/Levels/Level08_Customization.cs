// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.Policies;
using EricksonLopez.RateLimiting.Showcase.Support;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level08_Customization : ILevel
{
    public int LevelNumber => 8;
    public string Title => "Custom Extensibility & Seam Replacement";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 08: CUSTOM EXTENSIBILITY & SEAM REPLACEMENT");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        var customLimiter = new ShowcaseCustomLimiter();

        // 8a. Direct custom IRateLimiter call
        var customAcquired = await customLimiter.AcquireAsync("custom-key", 1);
        Console.WriteLine($"    -> ShowcaseCustomLimiter.AcquireAsync: IsAcquired={customAcquired.Value.IsAcquired}, Remaining={customAcquired.Value.RemainingPermits}");

        // 8b. Custom IAsyncRollbackableRateLimiter seam inside CompositeRateLimiter
        IAsyncRollbackableRateLimiter rollbackableCustom = new ShowcaseRollbackableLimiter(limit: 5);
        var rbAcquire = await rollbackableCustom.AcquireWithRollbackAsync("rb-seam", 2);
        Console.WriteLine($"    -> ShowcaseRollbackableLimiter.AcquireWithRollbackAsync: IsAcquired={rbAcquire.Value.Lease.IsAcquired}, Remaining={rbAcquire.Value.Lease.RemainingPermits}");
        await rollbackableCustom.RollbackAsync(rbAcquire.Value.RollbackToken);

        // 8c. Custom limiter in RateLimiterPolicyBuilder & CompositeRateLimiter
        var customPolicyBuilder = new RateLimiterPolicyBuilder();
        customPolicyBuilder.AddPolicy("custom-impl", customLimiter);
        customPolicyBuilder.SetDefaultPolicy(customLimiter);
        var customRegistry = customPolicyBuilder.Build();
        Console.WriteLine($"    -> Custom limiter in policy: registered={customRegistry.GetPolicy("custom-impl") != null}, default={customRegistry.DefaultLimiter != null}");

        var compositeWithCustom = new CompositeRateLimiter(rollbackableCustom, new FixedWindowRateLimiter());
        var compAcquire = await compositeWithCustom.AcquireAsync("comp-custom", 1);
        Console.WriteLine($"    -> CompositeRateLimiter with custom seams: Limiters={compositeWithCustom.Limiters.Count}, Acquired={compAcquire.Value.IsAcquired}");

        // 8d. Custom IDefensiveLockoutStore registered in DI
        var services = new ServiceCollection();
        services.AddSingleton<IDefensiveLockoutStore>(new ShowcaseDefensiveLockoutStore(threshold: 3));
        await using var provider = services.BuildServiceProvider();
        var customStore = provider.GetRequiredService<IDefensiveLockoutStore>();
        var customLockCheck = await customStore.RecordFailureAsync("ip:203.0.113.99");
        Console.WriteLine($"    -> Custom IDefensiveLockoutStore via DI: FailureCount={customLockCheck.Value.FailureCount}, Locked={customLockCheck.Value.IsLockedOut}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 08 Customization completed successfully.");
        Console.ResetColor();
    }
}
