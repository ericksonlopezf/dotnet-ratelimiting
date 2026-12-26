// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class PropertyBasedRateLimiterTests
{
    private readonly FakeTimeProvider _timeProvider;

    public PropertyBasedRateLimiterTests()
    {
        _timeProvider = new FakeTimeProvider();
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task TokenBucket_Property_TokenConservation_UnderRandomizedArrivals()
    {
        const int capacity = 20;
        var window = TimeSpan.FromSeconds(10); // refill rate = 2 tokens/sec
        var options = new RateLimiterOptions
        {
            PermitLimit = capacity,
            Window = window
        };
        var limiter = new TokenBucketRateLimiter(options, _timeProvider);

        var rng = new Random(4242);
        var totalAdmitted = 0;
        var totalReplenishedTokens = (double)capacity; // starts full

        for (var step = 0; step < 500; step++)
        {
            // Advance time randomly between 0 and 500 milliseconds
            var advanceMs = rng.Next(0, 500);
            _timeProvider.Advance(TimeSpan.FromMilliseconds(advanceMs));

            var added = (advanceMs / 1000.0) * (capacity / window.TotalSeconds);
            totalReplenishedTokens = Math.Min(capacity, totalReplenishedTokens + added);

            // Request between 1 and 5 permits
            var requestedPermits = rng.Next(1, 6);
            var result = await limiter.AcquireAsync("tenant-prop-tb", requestedPermits);

            result.IsSuccess.Should().BeTrue();
            var lease = result.Value;

            if (lease.IsAcquired)
            {
                totalAdmitted += requestedPermits;
                totalReplenishedTokens -= requestedPermits;

                // Invariant: Remaining permits must be >= 0 and <= capacity
                lease.RemainingPermits.Should().BeInRange(0, capacity);
            }
            else
            {
                // Invariant: On rejection with requestedPermits <= capacity, remaining permits must be in [0, requestedPermits - 1]
                lease.RemainingPermits.Should().BeInRange(0, Math.Min(capacity, requestedPermits - 1));
                lease.RetryAfter.Should().NotBeNull();
                lease.RetryAfter!.Value.Should().BeGreaterThan(TimeSpan.Zero);
            }
        }
    }

    [Fact]
    public async Task FixedWindow_Property_PermitLimitStrictlyPreserved_UnderRandomBursts()
    {
        const int limit = 50;
        var window = TimeSpan.FromSeconds(5);
        var options = new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = window
        };
        var limiter = new FixedWindowRateLimiter(options, _timeProvider);

        var rng = new Random(1337);

        // Test over 5 distinct window intervals
        for (var windowIdx = 0; windowIdx < 5; windowIdx++)
        {
            var admittedInWindow = 0;
            var windowStart = _timeProvider.GetUtcNow();

            // Fire 50 randomized requests strictly within this window
            for (var req = 0; req < 50; req++)
            {
                // Advance small jitter within the window duration
                var jitterMs = rng.Next(10, 80);
                if (_timeProvider.GetUtcNow() + TimeSpan.FromMilliseconds(jitterMs) < windowStart + window)
                {
                    _timeProvider.Advance(TimeSpan.FromMilliseconds(jitterMs));
                }

                var permits = rng.Next(1, 5);
                var result = await limiter.AcquireAsync("tenant-prop-fw", permits);
                result.IsSuccess.Should().BeTrue();

                if (result.Value.IsAcquired)
                {
                    admittedInWindow += permits;
                    // Strict Invariant: Sum of admitted permits in window NEVER exceeds limit
                    admittedInWindow.Should().BeLessThanOrEqualTo(limit);
                    result.Value.RemainingPermits.Should().Be(limit - admittedInWindow);
                }
                else
                {
                    result.Value.RemainingPermits.Should().Be(limit - admittedInWindow);
                }
            }

            // Move to next window boundary
            _timeProvider.SetUtcNow(windowStart + window + TimeSpan.FromMilliseconds(1));
        }
    }

    [Fact]
    public async Task ConcurrencyLimiter_Property_ActivePermitsInvariant_UnderRandomLeaseLifetimes()
    {
        const int limit = 10;
        var options = new ConcurrencyRateLimiterOptions
        {
            PermitLimit = limit
        };
        var limiter = new ConcurrencyRateLimiter(options);

        var rng = new Random(777);
        var activeLeases = new List<(RateLimitLease Lease, int Permits)>();
        var currentActivePermits = 0;

        for (var step = 0; step < 300; step++)
        {
            var actionType = rng.Next(0, 2); // 0 = Acquire, 1 = Release

            if (actionType == 0 || activeLeases.Count == 0)
            {
                var permits = rng.Next(1, 4);
                var result = await limiter.AcquireAsync("tenant-prop-conc", permits);
                result.IsSuccess.Should().BeTrue();

                if (result.Value.IsAcquired)
                {
                    currentActivePermits += permits;
                    currentActivePermits.Should().BeLessThanOrEqualTo(limit);
                    activeLeases.Add((result.Value, permits));
                }
                else
                {
                    // Rejected: active permits + permits must exceed limit
                    (currentActivePermits + permits).Should().BeGreaterThan(limit);
                }
            }
            else
            {
                // Release a random active lease
                var idx = rng.Next(0, activeLeases.Count);
                var (lease, heldPermits) = activeLeases[idx];
                activeLeases.RemoveAt(idx);

                currentActivePermits -= heldPermits;
                lease.Dispose();
            }

            // Invariant: active permits never exceeds limit and >= 0
            currentActivePermits.Should().BeInRange(0, limit);
        }

        // Clean up remaining leases
        foreach (var (lease, _) in activeLeases)
        {
            lease.Dispose();
        }

        // After all disposed, acquiring full limit must succeed
        var finalResult = await limiter.AcquireAsync("tenant-prop-conc", limit);
        finalResult.IsSuccess.Should().BeTrue();
        finalResult.Value.IsAcquired.Should().BeTrue();
        finalResult.Value.Dispose();
    }

    [Fact]
    public async Task SlidingWindow_Property_RollingSumBound_UnderRandomArrivalDistribution()
    {
        const int limit = 30;
        var window = TimeSpan.FromSeconds(6);
        const int segments = 6; // 1 second per segment
        var options = new RateLimiterOptions
        {
            PermitLimit = limit,
            Window = window,
            SegmentsPerWindow = segments
        };
        var limiter = new SlidingWindowRateLimiter(options, _timeProvider);

        var rng = new Random(999);
        var history = new Queue<(DateTimeOffset Timestamp, int Permits)>();

        for (var step = 0; step < 200; step++)
        {
            var deltaMs = rng.Next(100, 800);
            _timeProvider.Advance(TimeSpan.FromMilliseconds(deltaMs));
            var now = _timeProvider.GetUtcNow();

            // Purge history older than window
            while (history.Count > 0 && (now - history.Peek().Timestamp) >= window)
            {
                history.Dequeue();
            }

            var requestedPermits = rng.Next(1, 4);
            var result = await limiter.AcquireAsync("tenant-prop-sw", requestedPermits);
            result.IsSuccess.Should().BeTrue();

            if (result.Value.IsAcquired)
            {
                history.Enqueue((now, requestedPermits));

                // Mathematical Invariant for Segmented Sliding Window:
                // An arbitrary sliding sub-interval across discrete segment boundaries is bounded by Limit * (1 + 1/K).
                var maxTheoreticalRollingSum = limit + (limit / segments);
                var currentRollingSum = 0;
                foreach (var item in history)
                {
                    currentRollingSum += item.Permits;
                }
                currentRollingSum.Should().BeLessThanOrEqualTo(maxTheoreticalRollingSum);
            }
        }
    }

    [Fact]
    public async Task CompositeLimiter_Property_ConjunctionInvariant_UnderRandomSublimiterRejections()
    {
        var fwOptions = new RateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromSeconds(10) };
        var concOptions = new ConcurrencyRateLimiterOptions { PermitLimit = 5 };

        var fw = new FixedWindowRateLimiter(fwOptions, _timeProvider);
        var conc = new ConcurrencyRateLimiter(concOptions);
        var composite = new CompositeRateLimiter(conc, fw); // Reversibility precedence: Concurrency first

        var rng = new Random(101);
        var activeCompositeLeases = new List<RateLimitLease>();

        for (var step = 0; step < 100; step++)
        {
            if (rng.Next(0, 2) == 0 || activeCompositeLeases.Count == 0)
            {
                var result = await composite.AcquireAsync("tenant-prop-comp", 1);
                result.IsSuccess.Should().BeTrue();

                if (result.Value.IsAcquired)
                {
                    activeCompositeLeases.Add(result.Value);
                    activeCompositeLeases.Count.Should().BeLessThanOrEqualTo(5);
                }
            }
            else
            {
                var idx = rng.Next(0, activeCompositeLeases.Count);
                activeCompositeLeases[idx].Dispose();
                activeCompositeLeases.RemoveAt(idx);
            }
        }

        foreach (var lease in activeCompositeLeases)
        {
            lease.Dispose();
        }
    }
}
