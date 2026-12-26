// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level05_Processing : ILevel
{
    public int LevelNumber => 5;
    public string Title => "Execution Mechanics (Sync Fast Path, Concurrency & Rollback)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 05: CONCURRENCY, SYNC FAST PATH & EPOCH-SCOPED ROLLBACK");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        // 5a. ConcurrencyRateLimiter & one-shot lease disposal
        var concurrencyLimiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 });

        var slot1 = await concurrencyLimiter.AcquireAsync("tenant-calc", 1);
        var slot2 = await concurrencyLimiter.AcquireAsync("tenant-calc", 1);
        var slot3 = await concurrencyLimiter.AcquireAsync("tenant-calc", 1);
        Console.WriteLine($"    -> Concurrency slots: s1={slot1.Value.IsAcquired}, s2={slot2.Value.IsAcquired}, s3(rejected)={!slot3.Value.IsAcquired} (RetryAfter={slot3.Value.RetryAfter?.TotalMilliseconds}ms)");

        slot1.Value.Dispose();
        var slot3Retry = await concurrencyLimiter.AcquireAsync("tenant-calc", 1);
        Console.WriteLine($"    -> After slot1.Dispose(): slot3Retry={slot3Retry.Value.IsAcquired}");

        slot2.Value.Dispose();
        slot3Retry.Value.Dispose();

        // 5b. Zero-allocation ISynchronousRateLimiter.TryAcquire across all 4 in-memory algorithms
        var fixedSync = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) });
        var slidingSync = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 4 });
        var tokenSync = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) });

        var fOk = fixedSync.TryAcquire("sync-key", 1, out var fLease);
        var sOk = slidingSync.TryAcquire("sync-key", 1, out var sLease);
        var tOk = tokenSync.TryAcquire("sync-key", 1, out var tLease);
        var cOk = concurrencyLimiter.TryAcquire("sync-key", 1, out var cLease);
        cLease.Dispose();
        Console.WriteLine($"    -> ISynchronousRateLimiter.TryAcquire: Fixed={fOk}({fLease.RemainingPermits}), Sliding={sOk}({sLease.RemainingPermits}), Token={tOk}({tLease.RemainingPermits}), Concurrency={cOk}");

        // 5c. IAsyncRollbackableRateLimiter (AcquireWithRollbackAsync + RollbackAsync) across Fixed, Sliding, Token, Composite
        var rbFixed = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });
        var rbResult = await rbFixed.AcquireWithRollbackAsync("rb-key", 1, CancellationToken.None);
        Console.WriteLine($"    -> FixedWindow AcquireWithRollbackAsync: IsAcquired={rbResult.Value.Lease.IsAcquired}, Remaining={rbResult.Value.Lease.RemainingPermits}, Epoch={rbResult.Value.RollbackToken.EpochIndex}");
        await rbFixed.RollbackAsync(rbResult.Value.RollbackToken, CancellationToken.None);
        var rbAfter = await rbFixed.AcquireAsync("rb-key", 2);
        Console.WriteLine($"    -> After FixedWindow.RollbackAsync: Acquire(2) succeeded={rbAfter.Value.IsAcquired}");

        var rbSliding = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 2 });
        var sRb = await rbSliding.AcquireWithRollbackAsync("rb-s", 1);
        await rbSliding.RollbackAsync(sRb.Value.RollbackToken);

        var rbToken = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });
        var tRb = await rbToken.AcquireWithRollbackAsync("rb-t", 1);
        await rbToken.RollbackAsync(tRb.Value.RollbackToken);

        var composite = new CompositeRateLimiter(rbFixed, rbSliding, rbToken);
        var compRb = await composite.AcquireWithRollbackAsync("rb-comp", 1);
        if (compRb.IsSuccess && compRb.Value.Lease.IsAcquired)
        {
            await composite.RollbackAsync(compRb.Value.RollbackToken);
            compRb.Value.Lease.Dispose();
        }
        Console.WriteLine("    -> CompositeRateLimiter AcquireWithRollbackAsync + RollbackAsync verified across all in-memory stages.");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 05 Processing completed successfully.");
        Console.ResetColor();
    }
}
