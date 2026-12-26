// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class SlidingWindowE2ETests
{
    private static readonly DateTimeOffset _initialTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    #region Tier 1: Feature Coverage

    [Fact]
    public async Task SlidingWindow_AcquireWithinPermitLimit_SucceedsAndReportsAccurateRemaining()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-nominal";

        // Act
        var result = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var lease = result.Value;
        lease.IsAcquired.Should().BeTrue();
        lease.RemainingPermits.Should().Be(9);
        lease.Limit.Should().Be(10);
        lease.RetryAfter.Should().BeNull();
    }

    [Fact]
    public async Task SlidingWindow_BatchPermitsAcquisition_DeductsFromRemaining()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-batch";

        // Act
        var res1 = await limiter.AcquireAsync(key, permits: 4);
        var res2 = await limiter.AcquireAsync(key, permits: 3);

        // Assert
        res1.Value.IsAcquired.Should().BeTrue();
        res1.Value.RemainingPermits.Should().Be(6);

        res2.Value.IsAcquired.Should().BeTrue();
        res2.Value.RemainingPermits.Should().Be(3);
    }

    [Fact]
    public async Task SlidingWindow_SegmentAdvance_SmoothlyEvictsOldSegmentPermits()
    {
        // Arrange: 6 segments of 10s each = 60s window, limit 6 permits
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 6,
            Window = TimeSpan.FromSeconds(60),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-evict";

        // Use 2 permits in segment 0 (t = 0s)
        await limiter.AcquireAsync(key, permits: 2);

        // Advance 20s to segment 2, use 4 permits (saturating 6 total)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        await limiter.AcquireAsync(key, permits: 4);

        // At t = 20s, capacity is exhausted
        var rejected = await limiter.AcquireAsync(key, permits: 1);
        rejected.Value.IsAcquired.Should().BeFalse();

        // Advance past segment 0's window lifespan (advance 45s to t = 65s)
        // Segment 0 (which had 2 permits) has now rolled out of the 60s sliding window
        fakeTime.Advance(TimeSpan.FromSeconds(45));

        // Act: should now have 2 permits freed from segment 0
        var freedAcquire = await limiter.AcquireAsync(key, permits: 2);

        // Assert
        freedAcquire.Value.IsAcquired.Should().BeTrue();
        freedAcquire.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task SlidingWindow_MitigatesBoundaryBurst_ThrottlesAcrossWindowBoundary()
    {
        // Arrange: In Fixed Window, acquiring full limit at the end of window 1 allows acquiring full limit again
        // immediately at the start of window 2 (a 2x burst). Sliding Window must prevent this!
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(60),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-boundary-burst";

        // Advance to t = 50s (last segment of the 60s window) and consume all 5 permits
        fakeTime.Advance(TimeSpan.FromSeconds(50));
        var burst1 = await limiter.AcquireAsync(key, permits: 5);
        burst1.Value.IsAcquired.Should().BeTrue();

        // Advance 15s to t = 65s (which is in a new window under fixed window, but still within 60s of t = 50s)
        fakeTime.Advance(TimeSpan.FromSeconds(15));

        // Act: attempt to acquire again
        var burst2 = await limiter.AcquireAsync(key, permits: 1);

        // Assert: must be rejected because the permits consumed at t=50s are still in the sliding 60s window!
        burst2.Value.IsAcquired.Should().BeFalse();
        burst2.Value.RetryAfter.Should().NotBeNull();
        burst2.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task SlidingWindow_ExhaustedCapacity_CalculatesSegmentRolloutRetryAfter()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 4,
            Window = TimeSpan.FromSeconds(40),
            SegmentsPerWindow = 4 // 10s per segment
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-retry-calc";

        // Acquire 4 permits at t = 0
        await limiter.AcquireAsync(key, permits: 4);

        // Advance 5s (mid segment 0)
        fakeTime.Advance(TimeSpan.FromSeconds(5));

        // Act: try acquiring 1 permit
        var rejected = await limiter.AcquireAsync(key, permits: 1);

        // Assert: Earliest segment rolls out after 40s from t=0, so at t=5, retry-after must be ~35s
        rejected.Value.IsAcquired.Should().BeFalse();
        rejected.Value.RetryAfter.Should().NotBeNull();
        rejected.Value.RetryAfter!.Value.Should().BeCloseTo(TimeSpan.FromSeconds(35), precision: TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task SlidingWindow_PartitionIsolation_MaintainsSeparateRingBuffersForDifferentKeys()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 3,
            Window = TimeSpan.FromSeconds(30),
            SegmentsPerWindow = 3
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string tenantAlpha = "e2e-sw-tenant-alpha";
        const string tenantBeta = "e2e-sw-tenant-beta";

        // Act: saturate tenant Alpha
        await limiter.AcquireAsync(tenantAlpha, permits: 3);
        var alphaReject = await limiter.AcquireAsync(tenantAlpha, permits: 1);

        // Act: acquire tenant Beta
        var betaAcquire = await limiter.AcquireAsync(tenantBeta, permits: 3);

        // Assert
        alphaReject.Value.IsAcquired.Should().BeFalse();
        betaAcquire.Value.IsAcquired.Should().BeTrue();
        betaAcquire.Value.RemainingPermits.Should().Be(0);
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SlidingWindow_ZeroOrNegativePermits_ThrowsArgumentOutOfRangeException(int invalidPermits)
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) };
        var limiter = new SlidingWindowRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-sw-invalid-permits", invalidPermits);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task SlidingWindow_NullPartitionKey_ThrowsArgumentNullException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) };
        var limiter = new SlidingWindowRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync(null!, permits: 1);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task SlidingWindow_RequestExceedingTotalLimit_RejectsImmediately()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(60),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-oversized";

        // Act: request 6 permits when limit is 5
        var result = await limiter.AcquireAsync(key, permits: 6);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().NotBeNull();
        result.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task SlidingWindow_ExactSegmentIntervalBoundary_AdvancesAccurately()
    {
        // Arrange: 10s segments
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(50),
            SegmentsPerWindow = 5
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);
        const string key = "e2e-sw-exact-segment";

        // Acquire at t = 0
        await limiter.AcquireAsync(key, permits: 1);

        // Advance by exactly one segment (10s)
        fakeTime.Advance(TimeSpan.FromSeconds(10));

        // Act: Acquire in next segment
        var res = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        res.Value.IsAcquired.Should().BeTrue();
        res.Value.RemainingPermits.Should().Be(3);
    }

    [Fact]
    public async Task SlidingWindow_MaxPartitionsThreshold_RejectsUnseenKeysWhenFull()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(5),
            SegmentsPerWindow = 5,
            MaxPartitions = 2
        };
        var limiter = new SlidingWindowRateLimiter(options, fakeTime);

        // Fill partitions with active keys
        await limiter.AcquireAsync("active-sw-1", permits: 1);
        await limiter.AcquireAsync("active-sw-2", permits: 1);

        // Act: third key
        var result = await limiter.AcquireAsync("rejected-sw-3", permits: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task SlidingWindow_ClockJumpBackward_MaintainsMonotonicSafetyWithoutCrash()
    {
        // Arrange: simulate clock rollback (e.g. NTP backwards step) using a non-clamping TimeProvider
        var customTime = new ControllableTimeProvider { UtcNow = _initialTime };
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(60),
            SegmentsPerWindow = 6
        };
        var limiter = new SlidingWindowRateLimiter(options, customTime);
        const string key = "e2e-sw-clock-rollback";

        // Forward 30s and acquire
        customTime.UtcNow = _initialTime.AddSeconds(30);
        var res1 = await limiter.AcquireAsync(key, permits: 2);
        res1.Value.IsAcquired.Should().BeTrue();

        // Clock jumps backward by 15s
        customTime.UtcNow = _initialTime.AddSeconds(15);

        // Act: acquiring after rollback must not crash and must not allow over-admission
        var res2 = await limiter.AcquireAsync(key, permits: 2);

        // Assert
        res2.IsSuccess.Should().BeTrue();
        res2.Value.IsAcquired.Should().BeTrue();
        res2.Value.RemainingPermits.Should().Be(1);
    }

    private sealed class ControllableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = _initialTime;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Fact]
    public async Task SlidingWindow_PreCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) };
        var limiter = new SlidingWindowRateLimiter(options);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-sw-cancelled", permits: 1, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    #endregion
}
