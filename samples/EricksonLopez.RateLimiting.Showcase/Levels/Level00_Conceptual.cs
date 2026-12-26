// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level00_Conceptual : ILevel
{
    public int LevelNumber => 0;
    public string Title => "Conceptual & Invariant Foundation";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 00: CONCEPTUAL & INVARIANT FOUNDATION");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        Console.WriteLine("    • High-throughput in-memory & distributed rate limiting engine (Archetype II).");
        Console.WriteLine("    • 100% Native AOT compatible: zero reflection, zero runtime code generation.");
        Console.WriteLine("    • Zero-allocation synchronous fast path: ISynchronousRateLimiter.TryAcquire + readonly record struct RateLimitLease.");
        Console.WriteLine("    • Atomic single-round-trip Lua scripts over Redis Sorted Sets (ZSET) and Hashes.");
        Console.WriteLine("    • Operational resilience: Result<RateLimitLease> Fail-Open vs Fail-Closed modes.");

        // Minimal executable contrast: stack-allocated TryAcquire vs Result<RateLimitLease> async envelope
        ISynchronousRateLimiter limiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });
        var syncGranted = limiter.TryAcquire("level00-tenant", 1, out var syncLease);
        var asyncResult = await limiter.AcquireAsync("level00-tenant", 1);
        var exhaustedResult = await limiter.AcquireAsync("level00-tenant", 1);

        if (!syncGranted || !syncLease.IsAcquired || !asyncResult.IsSuccess || !asyncResult.Value.IsAcquired || exhaustedResult.Value.IsAcquired)
        {
            throw new InvalidOperationException("Level 00 invariant violation: expected first 2 permits to succeed and 3rd to be rejected.");
        }

        Console.WriteLine($"    -> Invariant Demo: SyncTryAcquire={syncGranted} (Remaining={syncLease.RemainingPermits}), Async2={asyncResult.Value.IsAcquired} (Remaining={asyncResult.Value.RemainingPermits}), Async3Rejected={!exhaustedResult.Value.IsAcquired}");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 00 Conceptual completed successfully.");
        Console.ResetColor();
    }
}
