// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class ConcurrencyLimiterE2ETests
{
    #region Tier 1: Feature Coverage

    [Fact]
    public async Task ConcurrencyLimiter_AcquireWithinPermitLimit_SucceedsAndTracksActiveSlots()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-nominal";

        // Act
        using var lease = (await limiter.AcquireAsync(key, permits: 1)).Value;

        // Assert
        lease.IsAcquired.Should().BeTrue();
        lease.RemainingPermits.Should().Be(4);
        lease.Limit.Should().Be(5);
        lease.RetryAfter.Should().BeNull();
    }

    [Fact]
    public async Task ConcurrencyLimiter_BatchPermitsAcquisition_AllocatesMultipleSlots()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 10 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-batch";

        // Act
        using var lease1 = (await limiter.AcquireAsync(key, permits: 4)).Value;
        using var lease2 = (await limiter.AcquireAsync(key, permits: 3)).Value;

        // Assert
        lease1.IsAcquired.Should().BeTrue();
        lease1.RemainingPermits.Should().Be(6);

        lease2.IsAcquired.Should().BeTrue();
        lease2.RemainingPermits.Should().Be(3);
    }

    [Fact]
    public async Task ConcurrencyLimiter_ExceedingLimit_RejectsSubsequentRequests()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 2 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-reject";

        // Acquire 2 slots (saturating the limit)
        using var lease1 = (await limiter.AcquireAsync(key, permits: 1)).Value;
        using var lease2 = (await limiter.AcquireAsync(key, permits: 1)).Value;

        // Act: attempt to acquire 3rd slot
        var rejectedResult = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        rejectedResult.IsSuccess.Should().BeTrue();
        var rejectedLease = rejectedResult.Value;
        rejectedLease.IsAcquired.Should().BeFalse();
        rejectedLease.RemainingPermits.Should().Be(0);
        rejectedLease.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(50));
        rejectedLease.Limit.Should().Be(2);
    }

    [Fact]
    public async Task ConcurrencyLimiter_DisposingLease_ReleasesPermitsForSubsequentAcquisition()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 1 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-release";

        // Acquire the single slot
        var lease1 = (await limiter.AcquireAsync(key, permits: 1)).Value;
        lease1.IsAcquired.Should().BeTrue();

        // While held, next acquire fails
        (await limiter.AcquireAsync(key, permits: 1)).Value.IsAcquired.Should().BeFalse();

        // Act: dispose the held lease
        lease1.Dispose();

        // Now subsequent acquire should succeed!
        using var lease2 = (await limiter.AcquireAsync(key, permits: 1)).Value;

        // Assert
        lease2.IsAcquired.Should().BeTrue();
        lease2.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrencyLimiter_PartitionIsolation_MaintainsIndependentConcurrencyLimitsPerKey()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 2 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string serviceA = "e2e-conc-svc-a";
        const string serviceB = "e2e-conc-svc-b";

        // Saturate service A
        using var s1 = (await limiter.AcquireAsync(serviceA, permits: 2)).Value;
        var s2 = (await limiter.AcquireAsync(serviceA, permits: 1)).Value;

        // Act: service B should still be free
        using var b1 = (await limiter.AcquireAsync(serviceB, permits: 2)).Value;

        // Assert
        s1.IsAcquired.Should().BeTrue();
        s2.IsAcquired.Should().BeFalse();
        b1.IsAcquired.Should().BeTrue();
        b1.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrencyLimiter_MultipleDisposalsInParallel_ReleasesAllSlotsCleanly()
    {
        // Arrange: acquire 5 leases, dispose in parallel, verify all 5 are restored
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-parallel-release";

        var leases = new RateLimitLease[5];
        for (var i = 0; i < 5; i++)
        {
            leases[i] = (await limiter.AcquireAsync(key, permits: 1)).Value;
        }

        // Parallel disposal
        Parallel.ForEach(leases, l => l.Dispose());

        // Act: acquire full capacity again
        using var fullLease = (await limiter.AcquireAsync(key, permits: 5)).Value;

        // Assert
        fullLease.IsAcquired.Should().BeTrue();
        fullLease.RemainingPermits.Should().Be(0);
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public async Task ConcurrencyLimiter_ZeroOrNegativePermits_ThrowsArgumentOutOfRangeException(int invalidPermits)
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };
        var limiter = new ConcurrencyRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-conc-invalid", invalidPermits);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task ConcurrencyLimiter_NullPartitionKey_ThrowsArgumentNullException()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };
        var limiter = new ConcurrencyRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync(null!, permits: 1);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ConcurrencyLimiter_RequestExceedingPermitLimit_RejectsImmediately()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 3 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-oversized";

        // Act: request 4 permits when limit is 3
        var result = await limiter.AcquireAsync(key, permits: 4);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(50));
    }

    [Fact]
    public async Task ConcurrencyLimiter_DoubleDisposalOfLease_IsIdempotentAndDoesNotOverRelease()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 2 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-double-dispose";

        var lease = (await limiter.AcquireAsync(key, permits: 1)).Value;
        lease.IsAcquired.Should().BeTrue();

        // Act: Dispose twice
        lease.Dispose();
        lease.Dispose();

        // Assert: Available capacity must be exactly 2, never 3!
        using var acquire1 = (await limiter.AcquireAsync(key, permits: 2)).Value;
        acquire1.IsAcquired.Should().BeTrue();

        var overAcquire = (await limiter.AcquireAsync(key, permits: 1)).Value;
        overAcquire.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrencyLimiter_DisposingRejectedLease_IsSafeNoOp()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 1 };
        var limiter = new ConcurrencyRateLimiter(options);
        const string key = "e2e-conc-dispose-rejected";

        // Saturate slot
        using var activeLease = (await limiter.AcquireAsync(key, permits: 1)).Value;

        // Rejected lease
        var rejectedLease = (await limiter.AcquireAsync(key, permits: 1)).Value;
        rejectedLease.IsAcquired.Should().BeFalse();

        // Act: Disposing rejected lease must be a safe no-op
        rejectedLease.Dispose();

        // Assert: Held slot must STILL be held!
        var stillRejected = (await limiter.AcquireAsync(key, permits: 1)).Value;
        stillRejected.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrencyLimiter_MaxPartitionsThreshold_RetiresIdlePartitionsAndReclaimsSlots()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions
        {
            PermitLimit = 5,
            MaxPartitions = 2
        };
        var limiter = new ConcurrencyRateLimiter(options);

        // Acquire and immediately dispose 2 partitions (they are now idle)
        var l1 = (await limiter.AcquireAsync("idle-conc-1", permits: 1)).Value;
        var l2 = (await limiter.AcquireAsync("idle-conc-2", permits: 1)).Value;
        l1.Dispose();
        l2.Dispose();

        // Act: third key should trigger idle pruning and acquire successfully!
        using var l3 = (await limiter.AcquireAsync("active-conc-3", permits: 1)).Value;

        // Assert
        l3.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task ConcurrencyLimiter_PreCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        var options = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };
        var limiter = new ConcurrencyRateLimiter(options);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-conc-cancelled", permits: 1, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    #endregion
}
