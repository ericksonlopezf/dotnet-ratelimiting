// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class CompositeLimiterE2ETests
{
    private static readonly DateTimeOffset _initialTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    #region Tier 1: Feature Coverage

    [Fact]
    public async Task CompositeLimiter_AllChildrenAdmit_GrantsCompositeLease()
    {
        // Arrange: Fixed Window (Limit: 5) + Concurrency (Limit: 3)
        var fakeTime = new FakeTimeProvider(_initialTime);
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 3 });
        var composite = new CompositeRateLimiter(fw, conc);
        const string key = "e2e-comp-all-admit";

        // Act
        using var lease = (await composite.AcquireAsync(key, permits: 1)).Value;

        // Assert
        lease.IsAcquired.Should().BeTrue();
        lease.RemainingPermits.Should().Be(2); // min(4, 2) = 2
        lease.Limit.Should().Be(3); // min(5, 3) = 3
        lease.RetryAfter.Should().BeNull();
    }

    [Fact]
    public async Task CompositeLimiter_FirstLimiterRejects_RejectsOverallImmediately()
    {
        // Arrange: Limiter 1 (Fixed Window, Limit 1) + Limiter 2 (Concurrency, Limit 5)
        var fakeTime = new FakeTimeProvider(_initialTime);
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 5 });
        var composite = new CompositeRateLimiter(fw, conc);
        const string key = "e2e-comp-first-reject";

        // Exhaust first limiter
        await composite.AcquireAsync(key, permits: 1);

        // Act: second attempt must be rejected by first limiter
        var rejected = await composite.AcquireAsync(key, permits: 1);

        // Assert
        rejected.IsSuccess.Should().BeTrue();
        rejected.Value.IsAcquired.Should().BeFalse();
        rejected.Value.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task CompositeLimiter_SecondLimiterRejects_AtomicallyRollsBackFirstLimiter()
    {
        // Arrange: Limiter 1 (Concurrency, Limit 5) + Limiter 2 (Fixed Window, Limit 1)
        // Concurrency limiter grants a lease, but Fixed Window is exhausted.
        // The concurrency slot granted by Limiter 1 must be atomically rolled back!
        var fakeTime = new FakeTimeProvider(_initialTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 5 });
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var composite = new CompositeRateLimiter(conc, fw);
        const string key = "e2e-comp-rollback";

        // First call consumes the 1 permit of Fixed Window
        var initialLease = (await composite.AcquireAsync(key, permits: 1)).Value;
        initialLease.IsAcquired.Should().BeTrue();

        // Second call: Concurrency limiter would grant, but Fixed Window rejects!
        var rejectedResult = await composite.AcquireAsync(key, permits: 1);
        rejectedResult.Value.IsAcquired.Should().BeFalse();

        // Verify Rollback: Concurrency limiter must have refunded the slot!
        // To prove this directly via ConcurrencyLimiter: we acquire on `conc` directly.
        // If rollback succeeded, `conc` has 4 slots available (5 - 1 from initialLease = 4).
        using var directConcLease = (await conc.AcquireAsync(key, permits: 4)).Value;
        directConcLease.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task CompositeLimiter_DisposingGrantedLease_DisposesAllConstituentChildLeases()
    {
        // Arrange: Fixed Window + Concurrency Limiter
        var fakeTime = new FakeTimeProvider(_initialTime);
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });
        var composite = new CompositeRateLimiter(fw, conc);
        const string key = "e2e-comp-dispose";

        // Acquire composite lease (holds concurrency slot)
        var lease = (await composite.AcquireAsync(key, permits: 1)).Value;
        lease.IsAcquired.Should().BeTrue();

        // While held, next acquire fails because concurrency slot is 1
        (await composite.AcquireAsync(key, permits: 1)).Value.IsAcquired.Should().BeFalse();

        // Act: Dispose composite lease
        lease.Dispose();

        // Now concurrency slot is released, so next acquire succeeds!
        using var nextLease = (await composite.AcquireAsync(key, permits: 1)).Value;
        nextLease.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task CompositeLimiter_ReportsMinimumRemainingPermitsAndLimit()
    {
        // Arrange: 3 limiters with capacities 10, 5, 20
        var fakeTime = new FakeTimeProvider(_initialTime);
        var l1 = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var l2 = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var l3 = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var composite = new CompositeRateLimiter(l1, l2, l3);
        const string key = "e2e-comp-min-stats";

        // Act: acquire 2 permits
        var result = await composite.AcquireAsync(key, permits: 2);

        // Assert: remaining should be min(8, 3, 18) = 3; limit should be min(10, 5, 20) = 5
        result.Value.IsAcquired.Should().BeTrue();
        result.Value.RemainingPermits.Should().Be(3);
        result.Value.Limit.Should().Be(5);
    }

    [Fact]
    public async Task CompositeLimiter_ThreeLimitersConjunction_EvaluatesStrictConjunction()
    {
        // Arrange: Fixed Window + Sliding Window + Concurrency Limiter
        var fakeTime = new FakeTimeProvider(_initialTime);
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }, fakeTime);
        var sw = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }, fakeTime);
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 });
        var composite = new CompositeRateLimiter(fw, sw, conc);
        const string key = "e2e-comp-trio";

        // Acquire 2 leases
        using var l1 = (await composite.AcquireAsync(key, permits: 1)).Value;
        using var l2 = (await composite.AcquireAsync(key, permits: 1)).Value;

        // Third should fail on concurrency
        var l3 = (await composite.AcquireAsync(key, permits: 1)).Value;

        // Assert
        l1.IsAcquired.Should().BeTrue();
        l2.IsAcquired.Should().BeTrue();
        l3.IsAcquired.Should().BeFalse();
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Fact]
    public void CompositeLimiter_ConstructorNullLimiters_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () => new CompositeRateLimiter((IRateLimiter[])null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void CompositeLimiter_ConstructorEmptyLimiters_ThrowsArgumentException()
    {
        // Act & Assert
        var act = () => new CompositeRateLimiter(Array.Empty<IRateLimiter>());
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task CompositeLimiter_ChildLimiterThrowsException_RollsBackPrecedingLeasesAndPropagates()
    {
        // Arrange: Child 1 (Concurrency, Limit 5), Child 2 (Throws Exception)
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 5 });
        var throwingLimiter = new FaultyRateLimiter(new InvalidOperationException("Simulated child failure"));
        var composite = new CompositeRateLimiter(conc, throwingLimiter);
        const string key = "e2e-comp-exception-rollback";

        // Act & Assert: AcquireAsync must propagate the exception
        var act = () => composite.AcquireAsync(key, permits: 1);
        await act.Should().ThrowAsync<InvalidOperationException>();

        // Verify: Child 1's granted slot must have been rolled back despite the exception!
        // All 5 slots in `conc` must be available
        using var fullConc = (await conc.AcquireAsync(key, permits: 5)).Value;
        fullConc.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task CompositeLimiter_DoubleDisposalOfGrantedLease_IsIdempotent()
    {
        // Arrange
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 });
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) });
        var composite = new CompositeRateLimiter(conc, fw);
        const string key = "e2e-comp-double-dispose";

        var lease = (await composite.AcquireAsync(key, permits: 1)).Value;
        lease.IsAcquired.Should().BeTrue();

        // Act: Dispose twice
        lease.Dispose();
        lease.Dispose();

        // Assert: Exactly 2 slots available (not over-released)
        using var full = (await conc.AcquireAsync(key, permits: 2)).Value;
        full.IsAcquired.Should().BeTrue();

        var over = (await conc.AcquireAsync(key, permits: 1)).Value;
        over.IsAcquired.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CompositeLimiter_ZeroOrNegativePermits_ThrowsOrFails(int invalidPermits)
    {
        // Arrange
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 5 });
        var composite = new CompositeRateLimiter(conc);

        // Act & Assert
        var act = () => composite.AcquireAsync("e2e-comp-invalid", invalidPermits);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task CompositeLimiter_PreCancelledToken_CancelsSafelyWithoutLeaking()
    {
        // Arrange
        var conc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 5 });
        var composite = new CompositeRateLimiter(conc);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var act = () => composite.AcquireAsync("e2e-comp-cancel", permits: 1, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        // Assert: No permits were consumed in conc
        using var full = (await conc.AcquireAsync("e2e-comp-cancel", permits: 5)).Value;
        full.IsAcquired.Should().BeTrue();
    }

    #endregion

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub for RateLimitLease.")]
    private sealed class FaultyRateLimiter : IRateLimiter
    {
        private readonly Exception _exception;

        public FaultyRateLimiter(Exception exception) => _exception = exception;

        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)
        {
            throw _exception;
        }
    }
}
