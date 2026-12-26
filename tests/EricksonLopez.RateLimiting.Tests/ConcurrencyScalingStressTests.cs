// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class ConcurrencyScalingStressTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    public async Task ThreadScaling_Sweep_1_To_256_Threads_ConcurrencyRateLimiter_MaintainsInvariant(int threadCount)
    {
        const int permitLimit = 8;
        var limiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = permitLimit
        });

        int activeCount = 0;
        int maxSimultaneous = 0;
        int violations = 0;
        int completedRounds = 0;

        var roundsPerThread = threadCount >= 64 ? 5 : 15;
        using var startSignal = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, threadCount).Select(_ => Task.Run(async () =>
        {
            startSignal.Wait();

            for (int round = 0; round < roundsPerThread; round++)
            {
                var result = await limiter.AcquireAsync("tenant-sweep-key", 1);
                if (result.Value.IsAcquired)
                {
                    var cur = Interlocked.Increment(ref activeCount);
                    if (cur > permitLimit)
                    {
                        Interlocked.Increment(ref violations);
                    }

                    int observedMax;
                    do
                    {
                        observedMax = Volatile.Read(ref maxSimultaneous);
                        if (cur <= observedMax) break;
                    } while (Interlocked.CompareExchange(ref maxSimultaneous, cur, observedMax) != observedMax);

                    // Simulated micro-work
                    Thread.SpinWait(10);

                    Interlocked.Decrement(ref activeCount);
                    result.Value.Dispose();
                }

                Interlocked.Increment(ref completedRounds);
            }
        })).ToArray();

        startSignal.Set();
        await Task.WhenAll(tasks);

        violations.Should().Be(0, $"thread count {threadCount} must not exceed permit limit {permitLimit}, observed max: {maxSimultaneous}");
        activeCount.Should().Be(0, "all active leases must be returned after threads complete");
        completedRounds.Should().Be(threadCount * roundsPerThread);

        // Verify limiter remains fully operational with full capacity available
        var probe = await limiter.AcquireAsync("tenant-sweep-key", permitLimit);
        probe.Value.IsAcquired.Should().BeTrue("full capacity should be immediately acquirable after sweep");
        probe.Value.Dispose();
    }

    [Fact]
    public async Task ThreadScaling_FixedWindow_256Threads_NeverExceedsWindowPermits()
    {
        const int limit = 100;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var limiter = new FixedWindowRateLimiter(new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromHours(1)
        }, timeProvider);

        const int taskCount = 256;
        int totalAcquired = 0;
        int totalRejected = 0;

        using var startSignal = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, taskCount).Select(_ => Task.Run(async () =>
        {
            startSignal.Wait();
            var res = await limiter.AcquireAsync("fixed-256-key", 1);
            if (res.Value.IsAcquired)
            {
                Interlocked.Increment(ref totalAcquired);
            }
            else
            {
                Interlocked.Increment(ref totalRejected);
            }
        })).ToArray();

        startSignal.Set();
        await Task.WhenAll(tasks);

        totalAcquired.Should().Be(limit, "exactly the limit must be acquired when 256 threads race on a single window");
        totalRejected.Should().Be(taskCount - limit, "all excess requests beyond limit must be rejected");
    }

    [Fact]
    public async Task ThreadScaling_TokenBucket_256Threads_NeverExceedsBucketCapacity()
    {
        const int capacity = 75;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var limiter = new TokenBucketRateLimiter(new RateLimiterOptions
        {
            PermitLimit = capacity,
            Window = TimeSpan.FromHours(1)
        }, timeProvider);

        const int taskCount = 256;
        int totalAcquired = 0;
        int totalRejected = 0;

        using var startSignal = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, taskCount).Select(_ => Task.Run(async () =>
        {
            startSignal.Wait();
            var res = await limiter.AcquireAsync("tb-256-key", 1);
            if (res.Value.IsAcquired)
            {
                Interlocked.Increment(ref totalAcquired);
            }
            else
            {
                Interlocked.Increment(ref totalRejected);
            }
        })).ToArray();

        startSignal.Set();
        await Task.WhenAll(tasks);

        totalAcquired.Should().Be(capacity, "exactly the initial capacity must be consumed under 256 threads without time advance");
        totalRejected.Should().Be(taskCount - capacity);
    }

    [Fact]
    public async Task ThreadScaling_SlidingWindow_256Threads_NeverExceedsSlidingWindowLimit()
    {
        const int limit = 60;
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var limiter = new SlidingWindowRateLimiter(new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromHours(1),
            SegmentsPerWindow = 6
        }, timeProvider);

        const int taskCount = 256;
        int totalAcquired = 0;
        int totalRejected = 0;

        using var startSignal = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, taskCount).Select(_ => Task.Run(async () =>
        {
            startSignal.Wait();
            var res = await limiter.AcquireAsync("sw-256-key", 1);
            if (res.Value.IsAcquired)
            {
                Interlocked.Increment(ref totalAcquired);
            }
            else
            {
                Interlocked.Increment(ref totalRejected);
            }
        })).ToArray();

        startSignal.Set();
        await Task.WhenAll(tasks);

        totalAcquired.Should().Be(limit, "exactly the sliding window limit must be consumed under 256 threads");
        totalRejected.Should().Be(taskCount - limit);
    }

    [Fact]
    public async Task Linearizability_NonOverlappingIntervals_StrictPrecedenceGuaranteed()
    {
        // In linearizability theory (Herlihy & Wing 1990), if operation op1's response interval finishes
        // strictly before op2's invocation starts (op1 <_H op2), then op2 MUST observe the effects of op1.
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var limiter = new FixedWindowRateLimiter(new RateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromMinutes(1)
        }, timeProvider);

        // Op1: completes and acquires the only permit
        var op1 = await limiter.AcquireAsync("lin-key", 1);
        op1.Value.IsAcquired.Should().BeTrue();
        op1.Value.RemainingPermits.Should().Be(0);

        // Op2: starts strictly after Op1 completed
        var op2 = await limiter.AcquireAsync("lin-key", 1);
        op2.Value.IsAcquired.Should().BeFalse("Op2 begins after Op1 completed, so Op2 must observe Op1's consumed permit");

        // Advance time to next window
        timeProvider.Advance(TimeSpan.FromMinutes(2));

        // Op3: starts strictly after window reset
        var op3 = await limiter.AcquireAsync("lin-key", 1);
        op3.Value.IsAcquired.Should().BeTrue("Op3 begins after window reset, so it must successfully acquire");
    }

    [Fact]
    public async Task DisposalIdempotency_Extreme256ConcurrentDisposals_SinglePermitReleased()
    {
        const int limit = 10;
        var limiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = limit
        });

        // Acquire 1 lease
        var lease = (await limiter.AcquireAsync("idempotency-256", 1)).Value;
        lease.IsAcquired.Should().BeTrue();

        // 256 parallel tasks all invoke Dispose() on the exact same lease struct
        var tasks = Enumerable.Range(0, 256).Select(_ => Task.Run(() =>
        {
            lease.Dispose();
        })).ToArray();

        await Task.WhenAll(tasks);

        // Saturated verification: can we acquire exactly 'limit' permits?
        var fullLease = await limiter.AcquireAsync("idempotency-256", limit);
        fullLease.Value.IsAcquired.Should().BeTrue("full limit must be acquirable");

        // The limit + 1 permit MUST be rejected. If any extra release happened, this would be true!
        var excessLease = await limiter.AcquireAsync("idempotency-256", 1);
        excessLease.Value.IsAcquired.Should().BeFalse("excess permit must be rejected, proving zero over-release");

        fullLease.Value.Dispose();
    }

    [Fact]
    public async Task CancellationSafety_RandomizedCancellations_NeverLeaksConcurrencyPermits()
    {
        const int limit = 5;
        var concurrency = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = limit });
        var fixedWindow = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(1) });
        var composite = new CompositeRateLimiter(concurrency, fixedWindow);

        var random = new Random(42);

        for (int i = 0; i < 500; i++)
        {
            using var cts = new CancellationTokenSource();
            if (random.Next(2) == 0)
            {
                cts.Cancel(); // Pre-canceled token
            }

            try
            {
                var result = await composite.AcquireAsync("cancel-stress", 1, cts.Token);
                if (result.IsSuccess && result.Value.IsAcquired)
                {
                    result.Value.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when canceled
            }
        }

        // Verify that after 500 cycles of random cancellations, concurrency permits are 100% intact
        var verify = await concurrency.AcquireAsync("cancel-stress", limit);
        verify.Value.IsAcquired.Should().BeTrue("all 5 permits must be available, proving zero permit leaks");
        verify.Value.Dispose();
    }

    [Fact]
    public async Task LockContention_MonitorVsCas_StressEvaluation()
    {
        // Validates both monitor-locked and lock-free limiters behave predictably under concurrent contention
        const int iterationsPerThread = 100;
        const int taskCount = 32;

        var fwLimiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromHours(1) });
        var concLimiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 50 });

        var fwAcquired = 0;
        var concAcquired = 0;

        var tasks = Enumerable.Range(0, taskCount).Select(_ => Task.Run(async () =>
        {
            for (int i = 0; i < iterationsPerThread; i++)
            {
                var r1 = await fwLimiter.AcquireAsync("contention-fw", 1);
                if (r1.Value.IsAcquired) Interlocked.Increment(ref fwAcquired);

                var r2 = await concLimiter.AcquireAsync("contention-conc", 1);
                if (r2.Value.IsAcquired)
                {
                    Interlocked.Increment(ref concAcquired);
                    r2.Value.Dispose();
                }
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        fwAcquired.Should().Be(50, "FixedWindow should grant exactly 50 permits");
        concAcquired.Should().BeGreaterThan(0, "Concurrency limiter should process multiple acquire/dispose cycles");
    }
}
