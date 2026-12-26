// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class FixedWindowE2ETests
{
    private static readonly DateTimeOffset _initialTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    #region Tier 1: Feature Coverage

    [Fact]
    public async Task FixedWindow_AcquireSinglePermitWithinLimit_SucceedsAndReportsCorrectState()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-single-permit";

        // Act
        var result = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var lease = result.Value;
        lease.IsAcquired.Should().BeTrue();
        lease.RemainingPermits.Should().Be(4);
        lease.Limit.Should().Be(5);
        lease.RetryAfter.Should().BeNull();
        lease.ResetTime.Should().Be(_initialTime.AddMinutes(1));
    }

    [Fact]
    public async Task FixedWindow_AcquireMultiplePermitsInBatch_DeductsFromRemainingPermits()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(30) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-batch";

        // Act
        var result1 = await limiter.AcquireAsync(key, permits: 4);
        var result2 = await limiter.AcquireAsync(key, permits: 3);

        // Assert
        result1.IsSuccess.Should().BeTrue();
        result1.Value.IsAcquired.Should().BeTrue();
        result1.Value.RemainingPermits.Should().Be(6);

        result2.IsSuccess.Should().BeTrue();
        result2.Value.IsAcquired.Should().BeTrue();
        result2.Value.RemainingPermits.Should().Be(3);
    }

    [Fact]
    public async Task FixedWindow_SaturatingPermitQuota_GrantsFinalPermitAndReachesZeroRemaining()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 3, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-saturate";

        // Act: acquire all 3 permits in separate calls
        var lease1 = (await limiter.AcquireAsync(key, permits: 1)).Value;
        var lease2 = (await limiter.AcquireAsync(key, permits: 1)).Value;
        var lease3 = (await limiter.AcquireAsync(key, permits: 1)).Value;

        // Assert
        lease1.IsAcquired.Should().BeTrue();
        lease1.RemainingPermits.Should().Be(2);

        lease2.IsAcquired.Should().BeTrue();
        lease2.RemainingPermits.Should().Be(1);

        lease3.IsAcquired.Should().BeTrue();
        lease3.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task FixedWindow_ExceedingPermitLimit_RejectsWithPositiveRetryAfter()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-reject";

        // Act
        await limiter.AcquireAsync(key, permits: 2);
        fakeTime.Advance(TimeSpan.FromSeconds(10));
        var rejectedResult = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        rejectedResult.IsSuccess.Should().BeTrue();
        var lease = rejectedResult.Value;
        lease.IsAcquired.Should().BeFalse();
        lease.RemainingPermits.Should().Be(0);
        lease.RetryAfter.Should().NotBeNull();
        lease.RetryAfter!.Value.Should().Be(TimeSpan.FromSeconds(50));
        lease.ResetTime.Should().Be(_initialTime.AddMinutes(1));
    }

    [Fact]
    public async Task FixedWindow_PartitionIsolation_MaintainsSeparateCountersForDifferentKeys()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string tenantA = "e2e-fw-tenant-a";
        const string tenantB = "e2e-fw-tenant-b";

        // Act: saturate tenant A
        await limiter.AcquireAsync(tenantA, permits: 2);
        var tenantARejection = await limiter.AcquireAsync(tenantA, permits: 1);

        // Act: tenant B should still have full quota
        var tenantBAcquisition = await limiter.AcquireAsync(tenantB, permits: 2);

        // Assert
        tenantARejection.Value.IsAcquired.Should().BeFalse();
        tenantBAcquisition.Value.IsAcquired.Should().BeTrue();
        tenantBAcquisition.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task FixedWindow_WindowElapsed_ResetsQuotaFullyToPermitLimit()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 3, Window = TimeSpan.FromSeconds(60) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-window-reset";

        // Saturate window 1
        await limiter.AcquireAsync(key, permits: 3);
        (await limiter.AcquireAsync(key, permits: 1)).Value.IsAcquired.Should().BeFalse();

        // Advance past window duration into window 2
        fakeTime.Advance(TimeSpan.FromSeconds(61));

        // Act: Acquire in new window
        var freshAcquisition = await limiter.AcquireAsync(key, permits: 2);

        // Assert
        freshAcquisition.Value.IsAcquired.Should().BeTrue();
        freshAcquisition.Value.RemainingPermits.Should().Be(1);
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public async Task FixedWindow_ZeroOrNegativePermits_ThrowsArgumentOutOfRangeException(int invalidPermits)
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-fw-invalid-permits", invalidPermits);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task FixedWindow_NullPartitionKey_ThrowsArgumentNullException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync(null!, permits: 1);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task FixedWindow_RequestedPermitsExceedsTotalCapacity_RejectsImmediately()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(30) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-oversized";

        // Act: request 6 permits when limit is 5
        var result = await limiter.AcquireAsync(key, permits: 6);

        // Assert: must be rejected with positive retry-after
        result.IsSuccess.Should().BeTrue();
        var lease = result.Value;
        lease.IsAcquired.Should().BeFalse();
        lease.RemainingPermits.Should().Be(5);
        lease.RetryAfter.Should().NotBeNull();
        lease.RetryAfter!.Value.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task FixedWindow_ExactWindowBoundaryTransition_ResetsCounterAtExactBoundary()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromSeconds(10) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);
        const string key = "e2e-fw-exact-boundary";

        // Saturate current window
        await limiter.AcquireAsync(key, permits: 2);

        // Advance to exactly window boundary (10 seconds)
        fakeTime.Advance(TimeSpan.FromSeconds(10));

        // Act: acquisition at boundary must succeed in new window
        var result = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeTrue();
        result.Value.RemainingPermits.Should().Be(1);
    }

    [Fact]
    public async Task FixedWindow_MaxPartitionsSaturation_RejectsNewPartitionKeysWhenFull()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(10),
            MaxPartitions = 2
        };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);

        // Fill up to MaxPartitions with active partitions
        await limiter.AcquireAsync("active-key-1", permits: 1);
        await limiter.AcquireAsync("active-key-2", permits: 1);

        // Act: attempt to acquire for a third key while previous two are still active in the current window
        var result = await limiter.AcquireAsync("rejected-key-3", permits: 1);

        // Assert: rejected because MaxPartitions is reached and active partitions cannot be pruned
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task FixedWindow_PreCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-fw-cancelled", permits: 1, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task FixedWindow_DisposeLease_IsSafeNoOp()
    {
        // Arrange: Fixed window leases do not hold stateful resources, but Dispose() must be safe and idempotent
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) };
        var limiter = new FixedWindowRateLimiter(options, fakeTime);

        // Act
        var result = await limiter.AcquireAsync("e2e-fw-dispose", permits: 1);
        result.IsSuccess.Should().BeTrue();
        var lease = result.Value;

        // Dispose once and twice
        lease.Dispose();
        lease.Dispose();

        // Counter should still be at 4 remaining
        var nextResult = await limiter.AcquireAsync("e2e-fw-dispose", permits: 1);
        nextResult.Value.RemainingPermits.Should().Be(3);
    }

    #endregion
}
