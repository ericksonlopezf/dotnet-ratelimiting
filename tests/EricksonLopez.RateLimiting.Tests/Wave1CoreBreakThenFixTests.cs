// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class Wave1CoreBreakThenFixTests
{
    [Fact]
    public async Task SlidingWindow_NonDivisibleWindowTicks_NeverShrinksEffectiveWindowDuration()
    {
        // CASE-009 / RATELIMIT-MATH-002: 11 ticks / 6 segments previously truncated to 1 tick/segment (6-tick window = -45.45%)
        var tp = new FakeTimeProvider(new DateTimeOffset(1_000, TimeSpan.Zero));
        var sw = new SlidingWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromTicks(11), SegmentsPerWindow = 6 },
            tp);

        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();

        tp.Advance(TimeSpan.FromTicks(6));
        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse("6 ticks < 11-tick configured window");

        tp.Advance(TimeSpan.FromTicks(4)); // total 10 ticks < 11 ticks
        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse("10 ticks < 11-tick configured window");

        tp.Advance(TimeSpan.FromTicks(1)); // total 11 ticks == configured window
        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue("11 elapsed ticks equals the configured window");
    }

    [Fact]
    public async Task TokenBucket_MultiDayWindow_ReturnsTrueMathematicalRetryAfterWithout24HourTruncation()
    {
        // CASE-017 / RATELIMIT-MATH-007
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var tb = new TokenBucketRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromDays(7) },
            tp);

        (await tb.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();
        var rejected = (await tb.AcquireAsync("k", 1)).Value;

        rejected.IsAcquired.Should().BeFalse();
        rejected.RetryAfter.Should().Be(TimeSpan.FromDays(7));
    }

    [Fact]
    public void DateTimeMath_AddSecondsSaturating_HandlesNaNAndInfinityDeterministically()
    {
        var baseTime = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        DateTimeMath.AddSecondsSaturating(baseTime, double.NaN).Should().Be(baseTime);
        DateTimeMath.AddSecondsSaturating(baseTime, double.NegativeInfinity).Should().Be(baseTime);
        DateTimeMath.AddSecondsSaturating(baseTime, -50.0).Should().Be(baseTime);
        DateTimeMath.AddSecondsSaturating(baseTime, double.PositiveInfinity).Should().Be(DateTimeOffset.MaxValue);
        DateTimeMath.AddSecondsSaturating(baseTime, 1e20).Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public void TokenBucket_SubUlpHighFrequencyArrivals_NeverAbsorbRefilledTokens()
    {
        // CASE-016 / RATELIMIT-MATH-006: At capacity = int.MaxValue, binary exponent at int.MaxValue - 2 is 30 -> 0.5 ULP = 2^-23 = 1.19209e-7.
        // At ticksPerToken = 10_000_000L (1.0e-7 tokens/tick < 0.5 ULP), IEEE-754 double rounded 100% of single-tick deltas to 0.0!
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        const long ticksPerToken = 10_000_000L;
        var partition = new TokenBucketPartition(int.MaxValue, TimeSpan.FromTicks((long)int.MaxValue * ticksPerToken), t0);
        partition.TryAcquire(2, t0).IsAcquired.Should().BeTrue();

        var cur = t0;
        for (int i = 0; i < 10_000_000; i++)
        {
            cur = cur.AddTicks(1);
            partition.TryAcquire(int.MaxValue, cur);
        }

        var probe = partition.TryAcquire(int.MaxValue - 1, cur);
        probe.IsAcquired.Should().BeTrue("10,000,000 single-tick steps at 10,000,000 ticks/token must refill 1 full token via exact Int128 arithmetic");
    }

    [Fact]
    public async Task WeightedRejection_AcrossAllInMemoryLimiters_PreservesTrueRemainingPermits()
    {
        // CASE-018 / RATELIMIT-ARCH-004
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var opts = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(10), SegmentsPerWindow = 5 };

        var fw = new FixedWindowRateLimiter(opts, tp);
        var sw = new SlidingWindowRateLimiter(opts, tp);
        var tb = new TokenBucketRateLimiter(opts, tp);
        var cc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 10 });

        await fw.AcquireAsync("k", 6);
        await sw.AcquireAsync("k", 6);
        await tb.AcquireAsync("k", 6);
        using var ccHold = (await cc.AcquireAsync("k", 6)).Value;

        (await fw.AcquireAsync("k", 5)).Value.RemainingPermits.Should().Be(4);
        (await sw.AcquireAsync("k", 5)).Value.RemainingPermits.Should().Be(4);
        (await tb.AcquireAsync("k", 5)).Value.RemainingPermits.Should().Be(4);
        (await cc.AcquireAsync("k", 5)).Value.RemainingPermits.Should().Be(4);
    }

    [Fact]
    public async Task OptionsMutationAfterConstruction_DoesNotCorruptActiveLimiterMetadata()
    {
        // CASE-023 / RATELIMIT-ARCH-003
        var ccOpts = new ConcurrencyRateLimiterOptions { PermitLimit = 10 };
        var cc = new ConcurrencyRateLimiter(ccOpts);
        using var l1 = (await cc.AcquireAsync("k", 1)).Value;

        ccOpts.PermitLimit = 2; // Mutate caller's POCO after construction

        using var l2 = (await cc.AcquireAsync("k", 1)).Value;
        l2.Limit.Should().Be(10);
        l2.RemainingPermits.Should().BeLessThanOrEqualTo(l2.Limit!.Value);
    }

    [Fact]
    public async Task CompositeRateLimiter_CrossWindowAndCrossSegmentRollback_DoesNotCorruptOrLosePermits()
    {
        // CASE-006 (RATELIMIT-COMP-002) & CASE-014 (RATELIMIT-COMP-003)
        var tpFw = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(990));
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(1) }, tpFw);
        var fwGate = new CallbackRateLimiter(async () =>
        {
            tpFw.Advance(TimeSpan.FromMilliseconds(20)); // Crosses into window 1
            await fw.AcquireAsync("k", 3); // Legitimate 3 permits in window 1
            return Result<RateLimitLease>.Success(RateLimitLease.Rejected(TimeSpan.FromSeconds(1), null, 1));
        });
        var compFw = new CompositeRateLimiter(fw, fwGate);
        (await compFw.AcquireAsync("k", 5)).Value.IsAcquired.Should().BeFalse();

        // Only 2 permits remain in window 1 (5 - 3 = 2); requesting 5 MUST be rejected!
        (await fw.AcquireAsync("k", 5)).Value.IsAcquired.Should().BeFalse("stale window-0 rollback must never refund into window 1");
        (await fw.AcquireAsync("k", 2)).Value.IsAcquired.Should().BeTrue();

        // Now test SlidingWindow cross-segment rollback (CASE-014):
        var tpSw = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 9, 990, TimeSpan.Zero));
        var sw = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6 }, tpSw);
        var swGate = new CallbackRateLimiter(async () =>
        {
            tpSw.Advance(TimeSpan.FromMilliseconds(20)); // Advances to segment 1 (t = 10.010s, still inside 60s window!)
            await sw.AcquireAsync("k", 1); // Rejected because 5 permits from seg 0 are still active, advancing _lastSegmentIndex to seg 1
            return Result<RateLimitLease>.Success(RateLimitLease.Rejected(TimeSpan.FromSeconds(1), null, 1));
        });
        var compSw = new CompositeRateLimiter(sw, swGate);
        (await compSw.AcquireAsync("k", 5)).Value.IsAcquired.Should().BeFalse();

        // All 5 permits from seg 0 must have been refunded back into seg 0!
        (await sw.AcquireAsync("k", 5)).Value.IsAcquired.Should().BeTrue("segment-0 permits must be refunded into segment 0 even after _lastSegmentIndex rotated to segment 1");
    }

    [Fact]
    public async Task CompositeRateLimiter_ChildDisposeException_StillReleasesDownstreamConcurrencySlot()
    {
        // CASE-026 / RATELIMIT-COMP-004
        var throwingDisposerLimiter = new CallbackRateLimiter(() =>
            Task.FromResult(Result<RateLimitLease>.Success(
                RateLimitLease.Successful(1, null, () => throw new InvalidOperationException("Boom in child 0 Dispose"), 2))));
        var cc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });

        var comp = new CompositeRateLimiter(throwingDisposerLimiter, cc);
        var acquired = (await comp.AcquireAsync("k", 1)).Value;
        acquired.IsAcquired.Should().BeTrue();

        Action disposeAct = () => acquired.Dispose();
        disposeAct.Should().Throw<AggregateException>();

        // ConcurrencyRateLimiter slot MUST have been released despite child 0 throwing!
        using var reacquired = (await cc.AcquireAsync("k", 1)).Value;
        reacquired.IsAcquired.Should().BeTrue("child 1 concurrency slot must not leak when child 0 Dispose throws");
    }

    [Fact]
    public async Task MaxPartitionsSaturation_NovelKeyFlood_MaintainsHighThroughputViaCooldown()
    {
        // RATELIMIT-CONC-001: 5,000 active keys + 4,000 novel keys across 16 threads must complete quickly without O(N^2) collapse
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), MaxPartitions = 5_000 }, tp);
        for (int i = 0; i < 5_000; i++)
        {
            await fw.AcquireAsync($"active-{i}", 1);
        }

        var sw = Stopwatch.StartNew();
        var tasks = new Task[16];
        for (int t = 0; t < tasks.Length; t++)
        {
            int tid = t;
            tasks[t] = Task.Run(async () =>
            {
                for (int j = 0; j < 250; j++)
                {
                    var lease = (await fw.AcquireAsync($"attacker-{tid}-{j}", 1)).Value;
                    lease.IsAcquired.Should().BeFalse();
                }
            });
        }

        await Task.WhenAll(tasks);
        sw.Stop();
        sw.ElapsedMilliseconds.Should().BeLessThan(500, "prune cooldown must prevent O(MaxPartitions) linear sweep on every novel key");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub for RateLimitLease.")]
    private sealed class CallbackRateLimiter(Func<Task<Result<RateLimitLease>>> callback) : IRateLimiter
    {
        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default) =>
            callback();
    }
}
