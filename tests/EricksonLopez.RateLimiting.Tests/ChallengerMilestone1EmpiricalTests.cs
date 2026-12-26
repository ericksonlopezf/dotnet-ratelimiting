// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class ChallengerMilestone1EmpiricalTests
{
    private readonly FakeTimeProvider _timeProvider;

    public ChallengerMilestone1EmpiricalTests()
    {
        _timeProvider = new FakeTimeProvider();
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Invariant1_TokenBucket_BoundarySaturation_TokensNeverExceedCapacity()
    {
        const int capacity = 50;
        var options = new RateLimiterOptions
        {
            PermitLimit = capacity,
            Window = TimeSpan.FromSeconds(10) // 5 tokens / second
        };
        var limiter = new TokenBucketRateLimiter(options, _timeProvider);

        // Initial state: full capacity
        var initialLease = await limiter.AcquireAsync("tb-key", 1);
        initialLease.Value.IsAcquired.Should().BeTrue();
        initialLease.Value.RemainingPermits.Should().Be(capacity - 1);

        // Advance time by a huge duration (1 million seconds -> delta t -> infinity)
        _timeProvider.Advance(TimeSpan.FromSeconds(1_000_000));

        // Attempt to acquire full capacity (50)
        // If tokens exceeded capacity (e.g. 5,000,000), acquiring 50 would leave 4,999,950
        // Because of Math.Min(_capacity, ...), remaining permits MUST be 0!
        var saturatedLease = await limiter.AcquireAsync("tb-key", capacity);
        saturatedLease.Value.IsAcquired.Should().BeTrue();
        saturatedLease.Value.RemainingPermits.Should().Be(0);

        // Now bucket is completely empty. Immediate next acquire must be REJECTED!
        var overLease = await limiter.AcquireAsync("tb-key", 1);
        overLease.Value.IsAcquired.Should().BeFalse();
        overLease.Value.RemainingPermits.Should().Be(0);
        overLease.Value.RetryAfter.Should().NotBeNull();
        overLease.Value.RetryAfter!.Value.TotalSeconds.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Invariant1_TokenBucket_FractionalReplenishment_PreservesTokenConservation()
    {
        const int capacity = 10;
        var options = new RateLimiterOptions
        {
            PermitLimit = capacity,
            Window = TimeSpan.FromSeconds(10) // 1 token per 1.0 second (0.001 token / ms)
        };
        var limiter = new TokenBucketRateLimiter(options, _timeProvider);

        // Drain entire bucket
        var drain = await limiter.AcquireAsync("tb-fractional", 10);
        drain.Value.IsAcquired.Should().BeTrue();
        drain.Value.RemainingPermits.Should().Be(0);

        // Sub-second advances:
        // +300ms -> 0.3 tokens
        _timeProvider.Advance(TimeSpan.FromMilliseconds(300));
        var r1 = await limiter.AcquireAsync("tb-fractional", 1);
        r1.Value.IsAcquired.Should().BeFalse("0.3 tokens < 1 permit requested");

        // +400ms -> total 0.7 tokens
        _timeProvider.Advance(TimeSpan.FromMilliseconds(400));
        var r2 = await limiter.AcquireAsync("tb-fractional", 1);
        r2.Value.IsAcquired.Should().BeFalse("0.7 tokens < 1 permit requested");

        // +300ms -> total 1.0 tokens!
        _timeProvider.Advance(TimeSpan.FromMilliseconds(300));
        var r3 = await limiter.AcquireAsync("tb-fractional", 1);
        r3.Value.IsAcquired.Should().BeTrue("1.0 token accumulated is sufficient for 1 permit");
        r3.Value.RemainingPermits.Should().Be(0);

        // Immediately after consuming 1 token, bucket is back to 0.0 tokens
        var r4 = await limiter.AcquireAsync("tb-fractional", 1);
        r4.Value.IsAcquired.Should().BeFalse("Bucket drained back to 0 tokens");
    }

    [Fact]
    public async Task Invariant1_TokenBucket_ClockRollback_DoesNotDropTokensBelowZero()
    {
        const int capacity = 10;
        var options = new RateLimiterOptions
        {
            PermitLimit = capacity,
            Window = TimeSpan.FromSeconds(10)
        };
        var initialTime = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new MutableTimeProvider { UtcNow = initialTime };
        var limiter = new TokenBucketRateLimiter(options, timeProvider);

        // Consume 5 tokens
        var r1 = await limiter.AcquireAsync("tb-rollback", 5);
        r1.Value.IsAcquired.Should().BeTrue();
        r1.Value.RemainingPermits.Should().Be(5);

        // System clock jumps backward by 1 hour (NTP correction / DST)
        timeProvider.UtcNow = initialTime.AddHours(-1);

        // When elapsedSeconds <= 0, bucket should not refill, but critically it must NOT lose tokens or crash!
        var r2 = await limiter.AcquireAsync("tb-rollback", 5);
        r2.Value.IsAcquired.Should().BeTrue();
        r2.Value.RemainingPermits.Should().Be(0);

        // Exhausted
        var r3 = await limiter.AcquireAsync("tb-rollback", 1);
        r3.Value.IsAcquired.Should().BeFalse();
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Fact]
    public async Task Invariant2_FixedWindow_SingleDiscreteWindow_NeverAdmitsBeyondLimit()
    {
        const int limit = 25;
        var options = new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromSeconds(60)
        };
        var limiter = new FixedWindowRateLimiter(options, _timeProvider);

        int totalAdmitted = 0;
        int[] batchRequests = [5, 7, 3, 4, 6, 2, 8, 1, 10];

        foreach (var req in batchRequests)
        {
            var res = await limiter.AcquireAsync("fw-test", req);
            if (res.Value.IsAcquired)
            {
                totalAdmitted += req;
                totalAdmitted.Should().BeLessThanOrEqualTo(limit, "Discrete window count c must never exceed L");
            }
            else
            {
                (totalAdmitted + req).Should().BeGreaterThan(limit, "Rejection must only happen when req would exceed limit");
            }
        }

        totalAdmitted.Should().Be(25, "Exactly 25 permits (5 + 7 + 3 + 4 + 6 = 25) should have been admitted");

        // Verify boundary reset: at window end - 1ms, still rejected
        _timeProvider.Advance(TimeSpan.FromMilliseconds(59_999));
        var rejectedLease = await limiter.AcquireAsync("fw-test", 1);
        rejectedLease.Value.IsAcquired.Should().BeFalse();

        // Cross boundary by 2ms (total 60.001s elapsed): counter resets to 0
        _timeProvider.Advance(TimeSpan.FromMilliseconds(2));
        var resetLease = await limiter.AcquireAsync("fw-test", limit);
        resetLease.Value.IsAcquired.Should().BeTrue("Window reset must restore full quota of L permits");
        resetLease.Value.RemainingPermits.Should().Be(0);

        // Immediate subsequent request rejected
        var overLease = await limiter.AcquireAsync("fw-test", 1);
        overLease.Value.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task Invariant3_SlidingWindow_RollingSumAcrossSegments_NeverExceedsLimit()
    {
        const int limit = 60;
        const int segments = 6;
        var options = new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromSeconds(60),
            SegmentsPerWindow = segments // 10s per segment
        };
        var limiter = new SlidingWindowRateLimiter(options, _timeProvider);

        // Distribute across first 3 segments (0s, 10s, 20s)
        // Segment 0 (t = 0s): admit 20
        var s0 = await limiter.AcquireAsync("sw-test", 20);
        s0.Value.IsAcquired.Should().BeTrue();

        // Segment 1 (t = 10s): admit 20
        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        var s1 = await limiter.AcquireAsync("sw-test", 20);
        s1.Value.IsAcquired.Should().BeTrue();

        // Segment 2 (t = 20s): admit 20
        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        var s2 = await limiter.AcquireAsync("sw-test", 20);
        s2.Value.IsAcquired.Should().BeTrue();

        // Total active rolling sum is now 20 + 20 + 20 = 60 (at limit).
        // Segment 3 (t = 30s): attempt to acquire 1 permit -> must be rejected!
        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        var s3 = await limiter.AcquireAsync("sw-test", 1);
        s3.Value.IsAcquired.Should().BeFalse("Rolling sum across 6 segments is currently at capacity 60");

        // Advance to t = 61s: Segment 0 (20 permits) has rolled out!
        // Remaining active sum is Segment 1 (20) + Segment 2 (20) = 40.
        // Available permits = 60 - 40 = 20.
        _timeProvider.Advance(TimeSpan.FromSeconds(31)); // from 30s to 61s
        var s4 = await limiter.AcquireAsync("sw-test", 20);
        s4.Value.IsAcquired.Should().BeTrue("20 permits were freed when Segment 0 rolled out");
        s4.Value.RemainingPermits.Should().Be(0);

        // 21st permit must be rejected
        var s5 = await limiter.AcquireAsync("sw-test", 1);
        s5.Value.IsAcquired.Should().BeFalse();
    }

    [Fact]
    public async Task Invariant4_ConcurrencyLimiter_HighConcurrencyCAS_NeverExceedsCapacity()
    {
        const int concurrencyLimit = 8;
        var limiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = concurrencyLimit
        });

        int activeCount = 0;
        int maxObservedActive = 0;
        int totalAcquired = 0;
        int totalRejected = 0;
        const int concurrentWorkers = 16;
        const int iterationsPerWorker = 100;

        using var barrier = new Barrier(concurrentWorkers);

        var tasks = Enumerable.Range(0, concurrentWorkers).Select(_ => Task.Factory.StartNew(async () =>
        {
            barrier.SignalAndWait(5000);

            for (int i = 0; i < iterationsPerWorker; i++)
            {
                var leaseResult = await limiter.AcquireAsync("hot-partition", 1);
                if (leaseResult.Value.IsAcquired)
                {
                    Interlocked.Increment(ref totalAcquired);
                    var current = Interlocked.Increment(ref activeCount);
                    try
                    {
                        // Update maximum concurrent active slots observed
                        int prevMax;
                        do
                        {
                            prevMax = Volatile.Read(ref maxObservedActive);
                            if (current <= prevMax) break;
                        } while (Interlocked.CompareExchange(ref maxObservedActive, current, prevMax) != prevMax);

                        // Invariant assertion: active concurrency must never exceed limit
                        current.Should().BeLessThanOrEqualTo(concurrencyLimit,
                            $"Active slots ({current}) must never exceed permit limit ({concurrencyLimit})");

                        if (i == 0 && Volatile.Read(ref totalRejected) == 0)
                        {
                            SpinWait.SpinUntil(() => Volatile.Read(ref totalRejected) > 0, 5000);
                        }
                        else
                        {
                            Thread.SpinWait(500);
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref activeCount);
                        leaseResult.Value.Dispose();
                    }
                }
                else
                {
                    Interlocked.Increment(ref totalRejected);
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();

        await Task.WhenAll(tasks);

        maxObservedActive.Should().BeLessThanOrEqualTo(concurrencyLimit);
        activeCount.Should().Be(0, "All acquired leases must be returned upon disposal");
        totalAcquired.Should().BeGreaterThan(0);
        totalRejected.Should().BeGreaterThan(0, "Saturated partition should reject under heavy contention");

        // Verify limiter state is clean: full capacity of 8 can be acquired immediately
        var probe = await limiter.AcquireAsync("hot-partition", concurrencyLimit);
        probe.Value.IsAcquired.Should().BeTrue("Limiter should be fully idle after all tasks complete");
        probe.Value.Dispose();
    }

    [Fact]
    public async Task Invariant4_ConcurrencyLimiter_MultiThreadedDisposal_IsStrictlyIdempotent()
    {
        const int concurrencyLimit = 5;
        var limiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = concurrencyLimit
        });

        // Acquire 1 lease
        var lease = (await limiter.AcquireAsync("idempotent-test", 1)).Value;
        lease.IsAcquired.Should().BeTrue();

        // Concurrently invoke Dispose() 100 times across 10 threads
        var disposeTasks = Enumerable.Range(0, 10).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                lease.Dispose();
            }
        }));

        await Task.WhenAll(disposeTasks);

        // If disposal was NOT idempotent, multiple releases would have artificially inflated available slots.
        // Saturated test: acquiring full limit (5) must succeed.
        var fullAcquire = await limiter.AcquireAsync("idempotent-test", concurrencyLimit);
        fullAcquire.Value.IsAcquired.Should().BeTrue();

        // 6th permit must be rejected! (If over-released, it might have allowed > 5 permits)
        var overAcquire = await limiter.AcquireAsync("idempotent-test", 1);
        overAcquire.Value.IsAcquired.Should().BeFalse(
            "Limiter must not allow more than PermitLimit even after 100 concurrent lease disposals");

        fullAcquire.Value.Dispose();
    }

    [Fact]
    public async Task Invariant5_CompositeLimiter_RejectionRollback_FreesPrecedingLeasesImmediately()
    {
        // Setup:
        // Child 1: Concurrency Limiter (limit = 2)
        // Child 2: Concurrency Limiter (limit = 1)
        // Child 3: Fixed Window (limit = 1, will reject on 2nd attempt)
        var child1 = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 });
        var child2 = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });
        var child3 = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) }, _timeProvider);

        var composite = new CompositeRateLimiter(child1, child2, child3);

        // Attempt 1: All 3 succeed
        var r1 = await composite.AcquireAsync("comp-test", 1);
        r1.Value.IsAcquired.Should().BeTrue();

        // Attempt 2:
        // child1 has 1 left -> succeeds
        // child2 has 0 left (limit 1 was acquired in r1 and not disposed) -> REJECTS!
        // child1's lease MUST be rolled back immediately!
        var r2 = await composite.AcquireAsync("comp-test", 1);
        r2.Value.IsAcquired.Should().BeFalse("Child 2 is at capacity 1");

        // Verify child1 did NOT leak a slot from r2's failed attempt:
        // Currently r1 is still holding 1 slot on child1. So child1 should have exactly 1 slot left.
        var child1Probe = await child1.AcquireAsync("comp-test", 1);
        child1Probe.Value.IsAcquired.Should().BeTrue("Child 1's remaining slot must be intact");

        // Now child1 is saturated (2/2). Another acquire on child1 must fail.
        var child1Saturated = await child1.AcquireAsync("comp-test", 1);
        child1Saturated.Value.IsAcquired.Should().BeFalse();

        // Clean up
        child1Probe.Value.Dispose();
        r1.Value.Dispose(); // Releases child1 and child2

        // After disposing r1, child2 should be completely free again
        var child2Probe = await child2.AcquireAsync("comp-test", 1);
        child2Probe.Value.IsAcquired.Should().BeTrue("Child 2 must be fully released after composite lease disposal");
        child2Probe.Value.Dispose();
    }

    [Fact]
    public async Task Invariant5_CompositeLimiter_ExceptionDuringChain_RollsBackAllPrecedingLeases()
    {
        var child1 = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });
        var faultLimiter = new FaultyRateLimiter(); // Throws InvalidOperationException on acquire
        var composite = new CompositeRateLimiter(child1, faultLimiter);

        // Attempt acquire: child1 succeeds, then faultLimiter throws
        Func<Task> act = async () => await composite.AcquireAsync("fault-test", 1);
        await act.Should().ThrowAsync<InvalidOperationException>();

        // Verify child1's slot was rolled back despite unhandled exception!
        var probe = await child1.AcquireAsync("fault-test", 1);
        probe.Value.IsAcquired.Should().BeTrue(
            "Concurrency slot must be rolled back via try/catch/Rollback block when child throws");
        probe.Value.Dispose();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub for RateLimitLease.")]
    private sealed class FaultyRateLimiter : IRateLimiter
    {
        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Simulated hardware/network failure during acquisition");
        }
    }
}
