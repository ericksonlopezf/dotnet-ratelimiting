// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class TokenBucketE2ETests
{
    private static readonly DateTimeOffset _initialTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    #region Tier 1: Feature Coverage

    [Fact]
    public async Task TokenBucket_AcquireSingleToken_ConsumesTokenAndReportsRemaining()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(10) // 1 token per second
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-nominal";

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
    public async Task TokenBucket_BatchTokensAcquisition_DeductsFromCapacity()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromSeconds(20) // 1 token per second
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-batch";

        // Act
        var res1 = await limiter.AcquireAsync(key, permits: 8);
        var res2 = await limiter.AcquireAsync(key, permits: 5);

        // Assert
        res1.Value.IsAcquired.Should().BeTrue();
        res1.Value.RemainingPermits.Should().Be(12);

        res2.Value.IsAcquired.Should().BeTrue();
        res2.Value.RemainingPermits.Should().Be(7);
    }

    [Fact]
    public async Task TokenBucket_CapacityExhaustion_RejectsWhenTokensInsufficient()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(10) // 0.5 tokens/sec
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-exhaust";

        // Consume all 5 tokens
        await limiter.AcquireAsync(key, permits: 5);

        // Act: attempt to acquire 1 token without advancing time
        var rejected = await limiter.AcquireAsync(key, permits: 1);

        // Assert
        rejected.Value.IsAcquired.Should().BeFalse();
        rejected.Value.RemainingPermits.Should().Be(0);
        rejected.Value.RetryAfter.Should().NotBeNull();
        rejected.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task TokenBucket_ContinuousReplenishmentOverTime_RestoresTokensGradually()
    {
        // Arrange: 10 capacity, 10s window = 1 token/second
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-refill";

        // Consume 10 tokens
        await limiter.AcquireAsync(key, permits: 10);
        (await limiter.AcquireAsync(key, permits: 1)).Value.IsAcquired.Should().BeFalse();

        // Advance 3 seconds: should refill exactly 3 tokens
        fakeTime.Advance(TimeSpan.FromSeconds(3));

        // Act: acquire 3 tokens
        var refilledAcquire = await limiter.AcquireAsync(key, permits: 3);

        // Assert
        refilledAcquire.Value.IsAcquired.Should().BeTrue();
        refilledAcquire.Value.RemainingPermits.Should().Be(0);
    }

    [Fact]
    public async Task TokenBucket_RefillCappedAtCapacity_DoesNotExceedPermitLimit()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-cap";

        // Advance time by 1 hour (far beyond the 10s window)
        fakeTime.Advance(TimeSpan.FromHours(1));

        // Act: acquire 1 token
        var result = await limiter.AcquireAsync(key, permits: 1);

        // Assert: remaining should be capped at 4 (Capacity 5 - 1 = 4), not artificially inflated
        result.Value.IsAcquired.Should().BeTrue();
        result.Value.RemainingPermits.Should().Be(4);
    }

    [Fact]
    public async Task TokenBucket_PartitionIsolation_TracksDistinctBucketsForDifferentKeys()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 4,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string client1 = "e2e-tb-client-1";
        const string client2 = "e2e-tb-client-2";

        // Consume all tokens for client 1
        await limiter.AcquireAsync(client1, permits: 4);
        var c1Reject = await limiter.AcquireAsync(client1, permits: 1);

        // Act: client 2 should still have full quota
        var c2Acquire = await limiter.AcquireAsync(client2, permits: 4);

        // Assert
        c1Reject.Value.IsAcquired.Should().BeFalse();
        c2Acquire.Value.IsAcquired.Should().BeTrue();
        c2Acquire.Value.RemainingPermits.Should().Be(0);
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task TokenBucket_ZeroOrNegativePermits_ThrowsArgumentOutOfRangeException(int invalidPermits)
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new TokenBucketRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-tb-invalid", invalidPermits);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task TokenBucket_NullPartitionKey_ThrowsArgumentNullException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new TokenBucketRateLimiter(options);

        // Act & Assert
        var act = () => limiter.AcquireAsync(null!, permits: 1);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task TokenBucket_RequestExceedingBucketCapacity_RejectsImmediately()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-oversized";

        // Act: request 10 tokens when capacity is 5
        var result = await limiter.AcquireAsync(key, permits: 10);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().NotBeNull();
        result.Value.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task TokenBucket_ClockJumpBackward_DoesNotCorruptTokenBalance()
    {
        // Arrange: Use custom ControllableTimeProvider to simulate clock rollback
        var customTime = new ControllableTimeProvider { UtcNow = _initialTime };
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, customTime);
        const string key = "e2e-tb-rollback";

        // Advance 5s and consume 5 tokens
        customTime.UtcNow = _initialTime.AddSeconds(5);
        var r1 = await limiter.AcquireAsync(key, permits: 5);
        r1.Value.IsAcquired.Should().BeTrue();

        // Clock jumps backward by 2s
        customTime.UtcNow = _initialTime.AddSeconds(3);

        // Act: acquire should not crash and tokens must remain consistent
        var r2 = await limiter.AcquireAsync(key, permits: 3);

        // Assert
        r2.IsSuccess.Should().BeTrue();
        r2.Value.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task TokenBucket_MicrosecondTimeDelta_ReplenishesWithHighPrecision()
    {
        // Arrange: 1000 tokens per 1 second = 1 token per millisecond
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 1000,
            Window = TimeSpan.FromSeconds(1)
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);
        const string key = "e2e-tb-precision";

        // Consume all 1000 tokens
        await limiter.AcquireAsync(key, permits: 1000);

        // Advance 250 milliseconds (0.25s) -> should refill ~250 tokens
        fakeTime.Advance(TimeSpan.FromMilliseconds(250));

        // Act: acquire 200 tokens
        var res = await limiter.AcquireAsync(key, permits: 200);

        // Assert
        res.Value.IsAcquired.Should().BeTrue();
        res.Value.RemainingPermits.Should().BeGreaterThanOrEqualTo(40);
    }

    [Fact]
    public async Task TokenBucket_MaxPartitionsThreshold_RejectsUnseenKeysWhenFull()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(_initialTime);
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(10),
            MaxPartitions = 2
        };
        var limiter = new TokenBucketRateLimiter(options, fakeTime);

        // Fill partitions: key1 and key2 consume some tokens so they are not idle
        await limiter.AcquireAsync("tb-key-1", permits: 5);
        await limiter.AcquireAsync("tb-key-2", permits: 5);

        // Act: attempt key3
        var result = await limiter.AcquireAsync("tb-key-3", permits: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeFalse();
        result.Value.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task TokenBucket_PreCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        var options = new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
        var limiter = new TokenBucketRateLimiter(options);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var act = () => limiter.AcquireAsync("e2e-tb-cancelled", permits: 1, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    #endregion

    private sealed class ControllableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = _initialTime;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
