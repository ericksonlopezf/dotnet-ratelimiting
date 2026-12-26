// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class AdversarialChallengeM1Tests
{
    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private readonly MutableTimeProvider _timeProvider = new();

    [Fact]
    public async Task Challenge_TimeMonotonicity_FixedWindow_LargeBackwardJump_MustNotResetOrCorrupt()
    {
        var limiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) },
            _timeProvider);

        // Consume all permits at T0 (2026-11-01 12:00:00)
        var r1 = await limiter.AcquireAsync("key-fw-mono", 10);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.RemainingPermits.Should().Be(0);

        // Rejection at T0
        var r2 = await limiter.AcquireAsync("key-fw-mono", 1);
        r2.Value.IsAcquired.Should().BeFalse();

        // Clock jumps backward 1 hour
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddHours(-1);

        // Must still be rejected because window index cannot move backward
        var r3 = await limiter.AcquireAsync("key-fw-mono", 1);
        r3.Value.IsAcquired.Should().BeFalse("backward jump of 1 hour must not revive spent quota");

        // Clock jumps backward 1 year
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddDays(-365);

        var r4 = await limiter.AcquireAsync("key-fw-mono", 1);
        r4.Value.IsAcquired.Should().BeFalse("backward jump of 1 year must not revive spent quota");

        // Clock jumps backward to epoch start
        _timeProvider.UtcNow = DateTimeOffset.MinValue.AddHours(1);

        var r5 = await limiter.AcquireAsync("key-fw-mono", 1);
        r5.Value.IsAcquired.Should().BeFalse("backward jump to epoch start must not revive spent quota");
    }

    [Fact]
    public async Task Challenge_TimeMonotonicity_FixedWindow_LargeForwardJump_MustResetCleanly()
    {
        var limiter = new FixedWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) },
            _timeProvider);

        await limiter.AcquireAsync("key-fw-forward", 10);

        // Clock jumps forward 1 year past initial time
        _timeProvider.UtcNow = new DateTimeOffset(2027, 11, 1, 12, 0, 0, TimeSpan.Zero);

        var r = await limiter.AcquireAsync("key-fw-forward", 10);
        r.Value.IsAcquired.Should().BeTrue("forward jump of 1 year must reset window cleanly");
        r.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task Challenge_TimeMonotonicity_SlidingWindow_LargeBackwardAndForwardJumps()
    {
        var limiter = new SlidingWindowRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 },
            _timeProvider);

        // Consume all permits at T0 (2026-11-01 12:00:00)
        var r1 = await limiter.AcquireAsync("key-sw-mono", 10);
        r1.Value.IsAcquired.Should().BeTrue();

        // Clock jumps backward 1 hour
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddHours(-1);

        var r2 = await limiter.AcquireAsync("key-sw-mono", 1);
        r2.Value.IsAcquired.Should().BeFalse("backward jump must not revive spent quota in sliding window");

        // Clock jumps backward 1 year
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddDays(-365);

        var r2b = await limiter.AcquireAsync("key-sw-mono", 1);
        r2b.Value.IsAcquired.Should().BeFalse("backward jump of 1 year must not revive spent quota");

        // Clock jumps forward 1 year past initial T0 (2027-11-01 12:00:00)
        _timeProvider.UtcNow = new DateTimeOffset(2027, 11, 1, 12, 0, 0, TimeSpan.Zero);

        var r3 = await limiter.AcquireAsync("key-sw-mono", 10);
        r3.Value.IsAcquired.Should().BeTrue("forward jump of 1 year must clear all segments");
        r3.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task Challenge_TimeMonotonicity_TokenBucket_LargeBackwardAndForwardJumps()
    {
        var limiter = new TokenBucketRateLimiter(
            new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(10) },
            _timeProvider);

        // Drain bucket at T0 (2026-11-01 12:00:00)
        await limiter.AcquireAsync("key-tb-mono", 10);

        // Clock jumps backward 1 hour (elapsed seconds negative -> skipped refill)
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddHours(-1);

        var r1 = await limiter.AcquireAsync("key-tb-mono", 1);
        r1.Value.IsAcquired.Should().BeFalse("backward clock jump must not refill tokens");

        // Clock jumps forward 1 year past initial T0 (clamped strictly to capacity 10)
        _timeProvider.UtcNow = new DateTimeOffset(2027, 11, 1, 12, 0, 0, TimeSpan.Zero);

        var r2 = await limiter.AcquireAsync("key-tb-mono", 10);
        r2.Value.IsAcquired.Should().BeTrue("forward jump refills up to capacity");

        var r3 = await limiter.AcquireAsync("key-tb-mono", 1);
        r3.Value.IsAcquired.Should().BeFalse("cannot acquire more than capacity even after 1 year");
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_PermitLimitIntMaxValue_CanAcquireAndReject()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = int.MaxValue,
            Window = TimeSpan.FromMinutes(1)
        };
        var limiter = new FixedWindowRateLimiter(options, _timeProvider);

        // Acquire int.MaxValue permits in a single request
        var r1 = await limiter.AcquireAsync("key-max-quota", int.MaxValue);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.RemainingPermits.Should().Be(0);

        // Subsequent acquire of 1 must be rejected without overflow
        var r2 = await limiter.AcquireAsync("key-max-quota", 1);
        r2.Value.IsAcquired.Should().BeFalse();
        r2.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_SlidingWindow_PermitLimitIntMaxValue_NoWrapAround()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = int.MaxValue,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 2
        };
        var limiter = new SlidingWindowRateLimiter(options, _timeProvider);

        // Acquire 1,500,000,000 in segment 0
        var r1 = await limiter.AcquireAsync("key-sw-overflow", 1_500_000_000);
        r1.Value.IsAcquired.Should().BeTrue();

        // Advance to segment 1 (30 seconds)
        _timeProvider.UtcNow = _timeProvider.UtcNow.AddSeconds(30);

        // Attempting to acquire 1,000,000,000 would total 2.5B > int.MaxValue. Must be rejected!
        var r2 = await limiter.AcquireAsync("key-sw-overflow", 1_000_000_000);
        r2.Value.IsAcquired.Should().BeFalse();

        // Attempting to acquire 500,000,000 (total 2.0B <= int.MaxValue) succeeds
        var r3 = await limiter.AcquireAsync("key-sw-overflow", 500_000_000);
        r3.Value.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_TokenBucket_PermitLimitIntMaxValue()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = int.MaxValue,
            Window = TimeSpan.FromHours(1)
        };
        var limiter = new TokenBucketRateLimiter(options, _timeProvider);

        // Acquire int.MaxValue permits
        var r1 = await limiter.AcquireAsync("key-tb-max", int.MaxValue);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.RemainingPermits.Should().Be(0);

        // Subsequent acquire rejected
        var r2 = await limiter.AcquireAsync("key-tb-max", 1);
        r2.Value.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_ConcurrencyLimiter_PermitLimitIntMaxValue()
    {
        var options = new ConcurrencyRateLimiterOptions
        {
            PermitLimit = int.MaxValue
        };
        var limiter = new ConcurrencyRateLimiter(options);

        // Acquire int.MaxValue slots
        var r1 = await limiter.AcquireAsync("key-conc-max", int.MaxValue);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.RemainingPermits.Should().Be(0);

        // Next acquire rejected
        var r2 = await limiter.AcquireAsync("key-conc-max", 1);
        r2.Value.IsAcquired.Should().BeFalse();

        // Release slots
        r1.Value.Dispose();

        // Re-acquire succeeds
        var r3 = await limiter.AcquireAsync("key-conc-max", 1);
        r3.Value.IsAcquired.Should().BeTrue();
        r3.Value.Dispose();
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_WindowTimeSpanMaxValue_FixedWindow_SaturatesResetTimeSafely()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.MaxValue
        };

        var limiter = new FixedWindowRateLimiter(options, _timeProvider);
        var res = await limiter.AcquireAsync("key-fw-winmax", 1);
        res.IsSuccess.Should().BeTrue();
        res.Value.IsAcquired.Should().BeTrue();
        res.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_WindowTimeSpanMaxValue_SlidingWindow_RejectionSaturatesResetTimeSafely()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.MaxValue,
            SegmentsPerWindow = 6
        };

        var limiter = new SlidingWindowRateLimiter(options, _timeProvider);
        // Acquire all 10 permits
        var r1 = await limiter.AcquireAsync("key-sw-winmax", 10);
        r1.Value.IsAcquired.Should().BeTrue();

        // Next acquire rejects and saturates ResetTime safely to DateTimeOffset.MaxValue
        var r2 = await limiter.AcquireAsync("key-sw-winmax", 1);
        r2.IsSuccess.Should().BeTrue();
        r2.Value.IsAcquired.Should().BeFalse();
        r2.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Challenge_ArithmeticLimits_WindowTimeSpanMaxValue_TokenBucket_DrainSaturatesResetTimeSafely()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.MaxValue
        };

        var limiter = new TokenBucketRateLimiter(options, _timeProvider);
        var res = await limiter.AcquireAsync("key-tb-winmax", 10);
        res.IsSuccess.Should().BeTrue();
        res.Value.IsAcquired.Should().BeTrue();
        res.Value.ResetTime.Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public void Challenge_PartitionIdleDetection_IsIdleDoesNotMutateState()
    {
        var now = _timeProvider.GetUtcNow();

        // 1. FixedWindowPartition
        var fw = new FixedWindowPartition(10, TimeSpan.FromSeconds(10), now);
        fw.TryAcquire(5, now);
        // Call IsIdle at now (should be false)
        fw.IsIdle(now).Should().BeFalse();
        // Call IsIdle 30 seconds later (should be true)
        fw.IsIdle(now.AddSeconds(30)).Should().BeTrue();
        // Subsequent acquire at now must still see 5 remaining permits (no reset from IsIdle)
        var fwLease = fw.TryAcquire(1, now);
        fwLease.IsAcquired.Should().BeTrue();
        fwLease.RemainingPermits.Should().Be(4);

        // 2. SlidingWindowPartition
        var sw = new SlidingWindowPartition(10, TimeSpan.FromSeconds(10), 5, now);
        sw.TryAcquire(5, now);
        sw.IsIdle(now).Should().BeFalse();
        sw.IsIdle(now.AddSeconds(30)).Should().BeTrue();
        var swLease = sw.TryAcquire(1, now);
        swLease.IsAcquired.Should().BeTrue();
        swLease.RemainingPermits.Should().Be(4);

        // 3. TokenBucketPartition
        var tb = new TokenBucketPartition(10, TimeSpan.FromSeconds(10), now);
        tb.TryAcquire(5, now);
        // At T0, tokens = 5 < 10, so IsIdle is false
        tb.IsIdle(now).Should().BeFalse();
        // At T+30s, simulated tokens = 10 >= 10, so IsIdle is true
        tb.IsIdle(now.AddSeconds(30)).Should().BeTrue();
        // But internal state at T0 must still be 5 tokens!
        var tbLease = tb.TryAcquire(1, now);
        tbLease.IsAcquired.Should().BeTrue();
        tbLease.RemainingPermits.Should().Be(4);

        // 4. ConcurrencyPartition
        var cp = new ConcurrencyPartition(10);
        cp.TryAcquire(5, out var rem);
        rem.Should().Be(5);
        cp.IsIdle().Should().BeFalse();
        cp.Release(5);
        cp.IsIdle().Should().BeTrue();
    }

    [Fact]
    public void Challenge_PartitionIdleDetection_ConcurrentReadAndAcquire_NoCorruption()
    {
        var now = _timeProvider.GetUtcNow();
        var tb = new TokenBucketPartition(100, TimeSpan.FromSeconds(10), now);

        // Concurrently query IsIdle while acquiring
        Parallel.For(0, 50, _ =>
        {
            for (int i = 0; i < 100; i++)
            {
                tb.IsIdle(now.AddSeconds(i));
                tb.TryAcquire(1, now);
            }
        });

        // Ensure partition remains functional
        var lease = tb.TryAcquire(1, now.AddSeconds(100));
        lease.IsAcquired.Should().BeTrue();
    }
}
