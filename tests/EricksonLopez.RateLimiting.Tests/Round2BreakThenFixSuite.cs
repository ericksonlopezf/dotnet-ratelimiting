// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting.Policies;
using EricksonLopez.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class Round2BreakThenFixSuite
{
    private static readonly DateTimeOffset _baseTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FixedWindow_ConcurrentBurstOfDistinctKeys_StrictlyEnforcesMaxPartitions()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var limiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromHours(1), MaxPartitions = 5 },
            fakeTime);

        var admittedKeys = await RunConcurrentDistinctKeyBurstAsync(limiter, distinctKeyCount: 64);
        admittedKeys.Should().BeLessThanOrEqualTo(5);
    }

    [Fact]
    public async Task SlidingWindow_ConcurrentBurstOfDistinctKeys_StrictlyEnforcesMaxPartitions()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var limiter = new SlidingWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 6, MaxPartitions = 5 },
            fakeTime);

        var admittedKeys = await RunConcurrentDistinctKeyBurstAsync(limiter, distinctKeyCount: 64);
        admittedKeys.Should().BeLessThanOrEqualTo(5);
    }

    [Fact]
    public async Task TokenBucket_ConcurrentBurstOfDistinctKeys_StrictlyEnforcesMaxPartitions()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var limiter = new TokenBucketRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromHours(1), MaxPartitions = 5 },
            fakeTime);

        // With PermitLimit = 1 and 1-hour window, any admitted key drains its token to 0 (non-idle).
        var admittedKeys = await RunConcurrentDistinctKeyBurstAsync(limiter, distinctKeyCount: 64);
        admittedKeys.Should().BeLessThanOrEqualTo(5);
    }

    [Fact]
    public async Task Concurrency_ConcurrentBurstOfDistinctKeys_StrictlyEnforcesMaxPartitions()
    {
        var limiter = new ConcurrencyRateLimiter(
            new ConcurrencyRateLimiterOptions { PermitLimit = 10, MaxPartitions = 5 });

        var heldLeases = new ConcurrentBag<RateLimitLease>();
        try
        {
            using var startGate = new ManualResetEventSlim(false);
            var tasks = Enumerable.Range(0, 64).Select(i => Task.Run(async () =>
            {
                startGate.Wait();
                var res = await limiter.AcquireAsync($"conc-distinct-{i}", 1);
                if (res.IsSuccess && res.Value.IsAcquired)
                {
                    heldLeases.Add(res.Value);
                    return 1;
                }

                return 0;
            })).ToArray();

            startGate.Set();
            var counts = await Task.WhenAll(tasks);
            counts.Sum().Should().BeLessThanOrEqualTo(5);
        }
        finally
        {
            foreach (var lease in heldLeases)
            {
                lease.Dispose();
            }
        }
    }

    [Fact]
    public async Task FixedWindow_PruneIdlePartitionsRace_NeverEvictsReactivatedPartitionToAdmitOverQuota()
    {
        var currentTicks = _baseTime.UtcTicks;
        var window = TimeSpan.FromSeconds(10);
        var timeProvider = new AtomicMutableTimeProvider(currentTicks);
        var limiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = window, MaxPartitions = 16 },
            timeProvider);

        for (var round = 0; round < 25; round++)
        {
            // Fill 16 partitions ("victim" + 15 decoys)
            _ = await limiter.AcquireAsync("victim", 1);
            for (var d = 0; d < 15; d++)
            {
                _ = await limiter.AcquireAsync($"decoy-{round}-{d}", 1);
            }

            // Advance 3 full windows so all 16 partitions are idle
            timeProvider.Advance(TimeSpan.FromSeconds(30));

            var victimAdmitted = 0;
            using var gate = new ManualResetEventSlim(false);

            var evictorTask = Task.Run(async () =>
            {
                gate.Wait();
                _ = await limiter.AcquireAsync($"evictor-{round}", 1);
            });

            var victimTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                gate.Wait();
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var res = await limiter.AcquireAsync("victim", 1);
                    if (res.Value.IsAcquired)
                    {
                        Interlocked.Increment(ref victimAdmitted);
                    }
                }
            })).ToArray();

            gate.Set();
            await evictorTask;
            await Task.WhenAll(victimTasks);

            victimAdmitted.Should().BeLessThanOrEqualTo(
                1,
                $"FixedWindow admitted {victimAdmitted} permits on 'victim' in round {round} within a single window (PermitLimit = 1)");
        }
    }

    [Fact]
    public async Task AllTimeWindowLimiters_TimeSpanMaxValue_AndNearDateTimeOffsetMaxValue_SaturateSafely()
    {
        var nearMaxTime = new FakeTimeProvider(DateTimeOffset.MaxValue.AddSeconds(-5));

        var maxWinOptions = new RateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.MaxValue,
            SegmentsPerWindow = 6,
            MaxPartitions = 1
        };

        var limiters = new IRateLimiter[]
        {
            new FixedWindowRateLimiter(maxWinOptions, nearMaxTime),
            new SlidingWindowRateLimiter(maxWinOptions, nearMaxTime),
            new TokenBucketRateLimiter(maxWinOptions, nearMaxTime)
        };

        foreach (var limiter in limiters)
        {
            // 1. First acquire succeeds and saturates ResetTime safely
            var r1 = await limiter.AcquireAsync("extreme-k1", 2);
            r1.IsSuccess.Should().BeTrue();
            r1.Value.IsAcquired.Should().BeTrue();
            r1.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);

            // 2. Exhausted partition rejection saturates ResetTime and RetryAfter safely
            var r2 = await limiter.AcquireAsync("extreme-k1", 1);
            r2.IsSuccess.Should().BeTrue();
            r2.Value.IsAcquired.Should().BeFalse();
            r2.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
            r2.Value.RetryAfter.Should().NotBeNull();
            r2.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);

            // 3. MaxPartitions overflow rejection (now.Add(_options.Window)) saturates safely
            var r3 = await limiter.AcquireAsync("extreme-k2-overflow", 1);
            r3.IsSuccess.Should().BeTrue();
            r3.Value.IsAcquired.Should().BeFalse();
            r3.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
        }
    }

    [Fact]
    public async Task TokenBucket_WindowExceeding24Hours_PreservesFullDrainResetTimeAndCapsRetryAfterSafelyNearMaxValue()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var limiter = new TokenBucketRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromDays(7) },
            fakeTime);

        var r1 = await limiter.AcquireAsync("weekly-quota", 1);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.ResetTime.Should().BeCloseTo(_baseTime.AddDays(7), TimeSpan.FromSeconds(1));

        var rejected = await limiter.AcquireAsync("weekly-quota", 1);
        rejected.Value.IsAcquired.Should().BeFalse();
        rejected.Value.RetryAfter.Should().Be(TimeSpan.FromDays(7));

        var nearMaxTime = new FakeTimeProvider(DateTimeOffset.MaxValue.AddMinutes(-1));
        var nearMaxLimiter = new TokenBucketRateLimiter(
            new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromDays(7) },
            nearMaxTime);
        _ = await nearMaxLimiter.AcquireAsync("near-max", 1);
        var nearMaxRejected = await nearMaxLimiter.AcquireAsync("near-max", 1);
        nearMaxRejected.Value.IsAcquired.Should().BeFalse();
        nearMaxRejected.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task SlidingWindow_WindowTicksSmallerThanSegmentsPerWindow_DoesNotInflateWindowDuration()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var limiter = new SlidingWindowRateLimiter(
            new RateLimiterOptions
            {
                PermitLimit = 1,
                Window = TimeSpan.FromTicks(3),
                SegmentsPerWindow = 10
            },
            fakeTime);

        var r1 = await limiter.AcquireAsync("subtick", 1);
        r1.Value.IsAcquired.Should().BeTrue();

        // Advance 4 ticks (> 3-tick configured Window). Must admit!
        fakeTime.Advance(TimeSpan.FromTicks(4));

        var r2 = await limiter.AcquireAsync("subtick", 1);
        r2.Value.IsAcquired.Should().BeTrue("4 elapsed ticks exceeds the configured 3-tick window");
    }

    [Fact]
    public void RateLimiterOptions_SegmentsPerWindowExceedingUpperBound_ThrowsArgumentOutOfRangeException()
    {
        var options = new RateLimiterOptions();
        var act = () => options.SegmentsPerWindow = 100_000;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task CompositeRateLimiter_WhenDownstreamRejects_RollsBackAllUpstreamInMemoryQuotaLimiters()
    {
        var fakeTime = new FakeTimeProvider(_baseTime);
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(5) }, fakeTime);
        var sw = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(5), SegmentsPerWindow = 5 }, fakeTime);
        var tb = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(5) }, fakeTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });

        // Deliberately place quota limiters BEFORE concurrency limiter
        var composite = new CompositeRateLimiter(fw, sw, tb, conc);

        // Request 1 succeeds and holds the single concurrency slot (1 of 2 quota permits consumed)
        var first = await composite.AcquireAsync("tenant-rollback", 1);
        first.Value.IsAcquired.Should().BeTrue();

        // Request 2 fails at Concurrency (4th child) — upstream fw, sw, tb MUST roll back their 1 permit!
        var rejected = await composite.AcquireAsync("tenant-rollback", 1);
        rejected.Value.IsAcquired.Should().BeFalse();

        // Disposing the admitted first lease releases ONLY the concurrency slot (must NOT refund quota!)
        first.Value.Dispose();

        // Request 3 must succeed (consuming the 2nd of 2 quota permits)
        using var secondAdmitted = (await composite.AcquireAsync("tenant-rollback", 1)).Value;
        secondAdmitted.IsAcquired.Should().BeTrue();
        secondAdmitted.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public void CompositeRateLimiter_ConstructorWithNullElement_ThrowsArgumentException()
    {
        var fw = new FixedWindowRateLimiter();
        var act = () => new CompositeRateLimiter(new IRateLimiter[] { fw, null! });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task CompositeRateLimiter_AcquireAsyncWithNullKey_ThrowsArgumentNullExceptionBeforeInvokingChild()
    {
        var childInvoked = false;
        var spy = new SpyRateLimiter(() => childInvoked = true);
        var composite = new CompositeRateLimiter(spy);

        var act = () => composite.AcquireAsync(null!, 1);
        await act.Should().ThrowAsync<ArgumentNullException>();
        childInvoked.Should().BeFalse();
    }

    [Fact]
    public void ServiceCollectionExtensions_NullServices_ThrowsArgumentNullExceptionWithoutInvokingConfigure()
    {
        IServiceCollection nullServices = null!;
        var invoked = false;

        Action a1 = () => nullServices.AddSlidingWindowRateLimiter(_ => invoked = true);
        Action a2 = () => nullServices.AddTokenBucketRateLimiter(_ => invoked = true);
        Action a3 = () => nullServices.AddFixedWindowRateLimiter(_ => invoked = true);
        Action a4 = () => nullServices.AddConcurrencyRateLimiter(_ => invoked = true);
        Action a5 = () => nullServices.AddCompositeRateLimiter(new FixedWindowRateLimiter());

        a1.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        a2.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        a3.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        a4.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        a5.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        invoked.Should().BeFalse();
    }

    [Fact]
    public void PolicyBuilder_WhitespacePolicyName_ThrowsBeforeInvokingConfigure()
    {
        var builder = new RateLimiterPolicyBuilder();
        var invoked = false;

        Action a1 = () => builder.AddFixedWindow("   ", _ => invoked = true);
        Action a2 = () => builder.AddSlidingWindow("   ", _ => invoked = true);
        Action a3 = () => builder.AddTokenBucket("   ", _ => invoked = true);
        Action a4 = () => builder.AddConcurrency("   ", _ => invoked = true);
        Action a5 = () => builder.AddComposite("   ", new FixedWindowRateLimiter());

        a1.Should().Throw<ArgumentException>();
        a2.Should().Throw<ArgumentException>();
        a3.Should().Throw<ArgumentException>();
        a4.Should().Throw<ArgumentException>();
        a5.Should().Throw<ArgumentException>();
        invoked.Should().BeFalse();
    }

    private static async Task<int> RunConcurrentDistinctKeyBurstAsync(IRateLimiter limiter, int distinctKeyCount)
    {
        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, distinctKeyCount).Select(i => Task.Run(async () =>
        {
            startGate.Wait();
            var res = await limiter.AcquireAsync($"distinct-key-{i}", 1);
            return res.IsSuccess && res.Value.IsAcquired ? 1 : 0;
        })).ToArray();

        startGate.Set();
        var results = await Task.WhenAll(tasks);
        return results.Sum();
    }

    [Fact]
    public void DateTimeMath_SaturatingOperations_KillAllMutants()
    {
        DateTimeMath.MultiplyTicksSaturating(5, 100).Should().Be(500);
        DateTimeMath.MultiplyTicksSaturating(long.MaxValue, long.MaxValue).Should().Be(DateTimeOffset.MaxValue.UtcTicks);

        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeMath.AddTicksSaturating(t0, TimeSpan.FromSeconds(30).Ticks).Should().Be(t0.AddSeconds(30));
        DateTimeMath.AddTicksSaturating(t0, long.MaxValue).Should().Be(DateTimeOffset.MaxValue);

        DateTimeMath.AddSecondsSaturating(t0, -5.0).Should().Be(t0);
        DateTimeMath.AddSecondsSaturating(t0, 0.0).Should().Be(t0);
        DateTimeMath.AddSecondsSaturating(t0, 12.5).Should().Be(t0.AddSeconds(12.5));
        DateTimeMath.AddSecondsSaturating(t0, double.MaxValue).Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public void TimeBasedPartitions_RetiredIdleRefundAndBoundary_KillAllMutants()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        // 1. FixedWindowPartition: active -> pre-idle boundary -> over-refund clamp -> idle retire -> idempotent retire -> retired reject
        var fw = new FixedWindowPartition(5, TimeSpan.FromSeconds(10), t0);
        var fwLease = fw.TryAcquire(3, t0);
        fwLease.IsAcquired.Should().BeTrue();
        fwLease.RemainingPermits.Should().Be(2);
        fw.Refund(10); // clamps at 0 consumed permits (not -7!)
        var fwFull = fw.TryAcquire(5, t0);
        fwFull.IsAcquired.Should().BeTrue();
        fwFull.RemainingPermits.Should().Be(0);
        var fwRej = fw.TryAcquire(1, t0);
        fwRej.IsAcquired.Should().BeFalse();

        // At t0 + 10s (lastWindowIndex + 1): NOT idle yet
        fw.TryRetireIfIdle(t0.AddSeconds(10)).Should().BeFalse();
        // At t0 + 20s (lastWindowIndex + 2): idle -> retires
        fw.TryRetireIfIdle(t0.AddSeconds(20)).Should().BeTrue();
        // Second call returns _retired = true
        fw.TryRetireIfIdle(t0).Should().BeTrue();
        // TryAcquire on retired partition returns default (Limit == 0)
        fw.TryAcquire(1, t0.AddSeconds(20)).Limit.Should().BeNull();

        // 2. SlidingWindowPartition: active segment Refund + permits == limit boundary + retirement lifecycle
        var sw = new SlidingWindowPartition(10, TimeSpan.FromSeconds(30), 3, t0);
        var swBase = new DateTimeOffset(0, TimeSpan.Zero);
        var swZero = new SlidingWindowPartition(10, TimeSpan.FromSeconds(30), 3, swBase);
        swZero.TryAcquire(4, swBase).IsAcquired.Should().BeTrue(); // seg 0 = 4
        swZero.TryAcquire(4, swBase.AddSeconds(10)).IsAcquired.Should().BeTrue(); // seg 1 = 4, lastSeg = 1
        // Refund 3 permits from active segment (seg 1 -> 1), leaving 4 + 1 = 5 consumed total!
        swZero.Refund(3);
        var swAfterRefund = swZero.TryAcquire(5, swBase.AddSeconds(10));
        swAfterRefund.IsAcquired.Should().BeTrue();
        swAfterRefund.RemainingPermits.Should().Be(0);
        // Over-refund clamps active segment at 0
        var swWrap = new SlidingWindowPartition(10, TimeSpan.FromSeconds(30), 3, swBase);
        swWrap.Refund(5);
        swWrap.TryAcquire(10, swBase).IsAcquired.Should().BeTrue();

        // Exact permits == _permitLimit rejection when Seg 0 holds all 10 permits and clock is at Seg 1 (t0 + 10s):
        // Seg 0 expires at t0 + 30s -> RetryAfter MUST be 20s (not 30s fallback!)
        sw.TryAcquire(10, t0).IsAcquired.Should().BeTrue();
        var swEqLimitRej = sw.TryAcquire(10, t0.AddSeconds(10));
        swEqLimitRej.IsAcquired.Should().BeFalse();
        swEqLimitRej.RetryAfter.Should().Be(TimeSpan.FromSeconds(20));

        // SlidingWindow retirement boundary: lastSegmentIndex is now 1 (t0 + 10s).
        // At segment 4 (t0 + 40s, diff == 3 == Length): NOT idle
        sw.TryRetireIfIdle(t0.AddSeconds(40)).Should().BeFalse();
        // At segment 5 (t0 + 50s, diff == 4 > Length): idle -> retires
        sw.TryRetireIfIdle(t0.AddSeconds(50)).Should().BeTrue();
        sw.TryRetireIfIdle(t0).Should().BeTrue();
        sw.TryAcquire(1, t0.AddSeconds(50)).Limit.Should().BeNull();

        // 3. TokenBucketPartition: Refund cap at _capacity + retirement arithmetic with rate != 1 + retired lifecycle
        // capacity = 10, window = 5s -> refillRate = 2.0 tokens/sec
        var tb = new TokenBucketPartition(10, TimeSpan.FromSeconds(5), t0);
        tb.TryAcquire(10, t0).IsAcquired.Should().BeTrue(); // 0 tokens left
        tb.Refund(4); // 4 tokens
        tb.Refund(100); // clamps at capacity 10 (not 104!)
        var tbDrained = tb.TryAcquire(10, t0);
        tbDrained.IsAcquired.Should().BeTrue();
        tbDrained.RemainingPermits.Should().Be(0);

        // At t0 + 2s: 0 + 2 * 2.0 = 4 tokens < 10 (whereas 2 / 2.0 = 1 < 10, and at t0 + 5s: 5 * 2.0 = 10 >= 10 whereas 5 / 2.0 = 2.5 < 10!)
        tb.TryRetireIfIdle(t0.AddSeconds(2)).Should().BeFalse();
        tb.TryRetireIfIdle(t0.AddSeconds(5)).Should().BeTrue();
        tb.TryRetireIfIdle(t0).Should().BeTrue();
        tb.TryAcquire(1, t0.AddSeconds(5)).Limit.Should().BeNull();
    }

    [Fact]
    public async Task RetiredPartitionReplacement_NestedCompositeRollback_AndGuardPrecedence_KillAllMutants()
    {
        var t0 = _baseTime;
        var fakeTime = new FakeTimeProvider(t0);
        var opts = new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromSeconds(10), SegmentsPerWindow = 2, MaxPartitions = 1 };

        // 1. Pre-seeded retired partition in FixedWindowRateLimiter, SlidingWindowRateLimiter, TokenBucketRateLimiter is evicted & replaced
        var fwLimiter = new FixedWindowRateLimiter(opts, fakeTime);
        SeedRetiredPartition(fwLimiter, "_partitions", new FixedWindowPartition(2, opts.Window, t0), p => p.TryRetireIfIdle(t0.AddMinutes(5)));
        (await fwLimiter.AcquireAsync("stale-key", 1)).Value.IsAcquired.Should().BeTrue();

        var swLimiter = new SlidingWindowRateLimiter(opts, fakeTime);
        SeedRetiredPartition(swLimiter, "_partitions", new SlidingWindowPartition(2, opts.Window, 2, t0), p => p.TryRetireIfIdle(t0.AddMinutes(5)));
        (await swLimiter.AcquireAsync("stale-key", 1)).Value.IsAcquired.Should().BeTrue();

        var tbLimiter = new TokenBucketRateLimiter(opts, fakeTime);
        SeedRetiredPartition(tbLimiter, "_partitions", new TokenBucketPartition(2, opts.Window, t0), p => p.TryRetireIfIdle(t0.AddMinutes(5)));
        (await tbLimiter.AcquireAsync("stale-key", 1)).Value.IsAcquired.Should().BeTrue();

        // 1b. Cold-key concurrent creation burst exercises MaxPartitions lock branches
        for (var round = 0; round < 5; round++)
        {
            var raceOpts = new RateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(1), MaxPartitions = 1 };
            IRateLimiter[] raceLimiters =
            [
                new FixedWindowRateLimiter(raceOpts, fakeTime),
                new SlidingWindowRateLimiter(raceOpts, fakeTime),
                new TokenBucketRateLimiter(raceOpts, fakeTime)
            ];
            foreach (var rl in raceLimiters)
            {
                Parallel.For(0, 8, _ => rl.AcquireAsync("cold-race-key", 1).GetAwaiter().GetResult());
                (await rl.AcquireAsync("second-key-rejected-at-max-1", 1)).Value.IsAcquired.Should().BeFalse();
            }
        }

        // 2. Nested CompositeRateLimiter exercises CompositeRateLimiter.RollbackPermits when outer sibling rejects
        var innerFw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var innerTb = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var innerComposite = new CompositeRateLimiter(innerFw, innerTb);
        var exhaustedOuter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        (await exhaustedOuter.AcquireAsync("nested-k", 1)).Value.IsAcquired.Should().BeTrue();

        var outerComposite = new CompositeRateLimiter(innerComposite, exhaustedOuter);
        var outerRej = await outerComposite.AcquireAsync("nested-k", 2);
        outerRej.Value.IsAcquired.Should().BeFalse();

        // Both innerFw and innerTb must still have all 2 permits available!
        (await innerFw.AcquireAsync("nested-k", 2)).Value.IsAcquired.Should().BeTrue();
        (await innerTb.AcquireAsync("nested-k", 2)).Value.IsAcquired.Should().BeTrue();

        // 3. Guard-clause precedence tests
        IRateLimiter[] coreLimiters =
        [
            new ConcurrencyRateLimiter(),
            new FixedWindowRateLimiter(),
            new SlidingWindowRateLimiter(),
            new TokenBucketRateLimiter()
        ];
        foreach (var lim in coreLimiters)
        {
            var nullKeyZeroPermits = async () => await lim.AcquireAsync(null!, 0);
            await nullKeyZeroPermits.Should().ThrowAsync<ArgumentNullException>();
        }

        var lenientComposite = new CompositeRateLimiter(new SpyRateLimiter(() => { }));
        var compCanceledNullKey = async () => await lenientComposite.AcquireAsync(null!, 1, new CancellationToken(canceled: true));
        await compCanceledNullKey.Should().ThrowAsync<OperationCanceledException>();

        var compZeroPermits = async () => await lenientComposite.AcquireAsync("k", 0);
        await compZeroPermits.Should().ThrowAsync<ArgumentOutOfRangeException>();

        Action nullElementComp = () => _ = new CompositeRateLimiter(new IRateLimiter[] { null! });
        nullElementComp.Should().Throw<ArgumentException>()
            .WithMessage("*Child rate limiters cannot contain null elements.*");

        var policyBuilder = new Policies.RateLimiterPolicyBuilder();
        Action wsCompNullArr = () => policyBuilder.AddComposite("   ", (IRateLimiter[])null!);
        wsCompNullArr.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("policyName");

        IServiceCollection nullServices = null!;
        Action nullSvcCompNullArr = () => nullServices.AddCompositeRateLimiter((IRateLimiter[])null!);
        nullSvcCompNullArr.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
    }

    private static void SeedRetiredPartition<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields)] TLimiter, TPartition>(
        TLimiter limiter,
        string fieldName,
        TPartition partition,
        Func<TPartition, bool> retire)
        where TLimiter : notnull
        where TPartition : notnull
    {
        retire(partition).Should().BeTrue();
        var dictField = typeof(TLimiter).GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<string, TPartition>)dictField.GetValue(limiter)!;
        dict["stale-key"] = partition;
    }

    private sealed class AtomicMutableTimeProvider : TimeProvider
    {
        private long _utcTicks;

        public AtomicMutableTimeProvider(long initialUtcTicks) => _utcTicks = initialUtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan delta) => Interlocked.Add(ref _utcTicks, delta.Ticks);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub for RateLimitLease.")]
    private sealed class SpyRateLimiter : IRateLimiter
    {
        private readonly Action _onCall;

        public SpyRateLimiter(Action onCall) => _onCall = onCall;

        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)
        {
            _onCall();
            return Task.FromResult(Result<RateLimitLease>.Success(RateLimitLease.Successful(1)));
        }
    }
}
