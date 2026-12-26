// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class ModelBasedRateLimiterTests
{
    private readonly FakeTimeProvider _timeProvider;

    public ModelBasedRateLimiterTests()
    {
        _timeProvider = new FakeTimeProvider();
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero));
    }

    private sealed class TokenBucketReferenceModel
    {
        private readonly int _capacity;
        private readonly long _windowTicks;
        private readonly Int128 _maxSubTokens;
        private Int128 _subTokens;
        private long _lastRefillTicks;

        public TokenBucketReferenceModel(int capacity, TimeSpan window, DateTimeOffset startTime)
        {
            _capacity = capacity;
            _windowTicks = window.Ticks;
            _maxSubTokens = (Int128)capacity * _windowTicks;
            _subTokens = _maxSubTokens;
            _lastRefillTicks = startTime.UtcTicks;
        }

        public (bool Admitted, int RemainingPermits) TryAcquire(int permits, DateTimeOffset now)
        {
            var elapsedTicks = now.UtcTicks - _lastRefillTicks;
            if (elapsedTicks > 0)
            {
                var generated = (Int128)elapsedTicks * _capacity;
                _subTokens = Int128.Min(_maxSubTokens, _subTokens + generated);
                _lastRefillTicks = now.UtcTicks;
            }

            var costSub = (Int128)permits * _windowTicks;
            if (permits <= _capacity && costSub <= _subTokens)
            {
                _subTokens -= costSub;
                return (true, (int)(_subTokens / _windowTicks));
            }

            return (false, (int)(_subTokens / _windowTicks));
        }
    }

    private sealed class FixedWindowReferenceModel
    {
        private readonly int _limit;
        private readonly TimeSpan _window;
        private long _currentWindowIndex;
        private int _count;

        public FixedWindowReferenceModel(int limit, TimeSpan window, DateTimeOffset startTime)
        {
            _limit = limit;
            _window = window;
            _currentWindowIndex = startTime.UtcTicks / window.Ticks;
            _count = 0;
        }

        public (bool Admitted, int RemainingPermits) TryAcquire(int permits, DateTimeOffset now)
        {
            var windowIndex = now.UtcTicks / _window.Ticks;
            if (windowIndex > _currentWindowIndex)
            {
                _currentWindowIndex = windowIndex;
                _count = 0;
            }

            if (_count + permits <= _limit)
            {
                _count += permits;
                return (true, _limit - _count);
            }

            return (false, 0);
        }
    }

    [Fact]
    public async Task TokenBucket_Matches_MathematicalReferenceModel_Across1000Operations()
    {
        const int capacity = 25;
        var window = TimeSpan.FromSeconds(5); // 5 tokens per second
        var startTime = _timeProvider.GetUtcNow();

        var options = new RateLimiterOptions { PermitLimit = capacity, Window = window };
        var realLimiter = new TokenBucketRateLimiter(options, _timeProvider);
        var referenceModel = new TokenBucketReferenceModel(capacity, window, startTime);

        var rng = new Random(12345);

        for (var i = 0; i < 1000; i++)
        {
            // Advance time in discrete millisecond intervals
            var advanceMs = rng.Next(0, 250);
            _timeProvider.Advance(TimeSpan.FromMilliseconds(advanceMs));
            var now = _timeProvider.GetUtcNow();

            var requestedPermits = rng.Next(1, 4);

            var realResult = await realLimiter.AcquireAsync("tenant-model-tb", requestedPermits);
            var (modelAdmitted, modelRemaining) = referenceModel.TryAcquire(requestedPermits, now);

            realResult.IsSuccess.Should().BeTrue();
            var realLease = realResult.Value;

            // Assert 100% decision equivalence between real code and mathematical reference model
            realLease.IsAcquired.Should().Be(modelAdmitted,
                $"step {i}: expected admission {modelAdmitted} but got {realLease.IsAcquired} (requested={requestedPermits})");

            realLease.RemainingPermits.Should().Be(modelRemaining,
                $"step {i}: remaining permits should match exact rational reference model");
        }
    }

    [Fact]
    public async Task FixedWindow_Matches_MathematicalReferenceModel_Across1000Operations()
    {
        const int limit = 100;
        var window = TimeSpan.FromSeconds(10);
        var startTime = _timeProvider.GetUtcNow();

        var options = new RateLimiterOptions { PermitLimit = limit, Window = window };
        var realLimiter = new FixedWindowRateLimiter(options, _timeProvider);
        var referenceModel = new FixedWindowReferenceModel(limit, window, startTime);

        var rng = new Random(54321);

        for (var i = 0; i < 1000; i++)
        {
            var advanceMs = rng.Next(0, 150);
            _timeProvider.Advance(TimeSpan.FromMilliseconds(advanceMs));
            var now = _timeProvider.GetUtcNow();

            var requestedPermits = rng.Next(1, 10);

            var realResult = await realLimiter.AcquireAsync("tenant-model-fw", requestedPermits);
            var (modelAdmitted, modelRemaining) = referenceModel.TryAcquire(requestedPermits, now);

            realResult.IsSuccess.Should().BeTrue();
            var realLease = realResult.Value;

            realLease.IsAcquired.Should().Be(modelAdmitted,
                $"step {i}: expected admission {modelAdmitted} but got {realLease.IsAcquired}");

            if (realLease.IsAcquired)
            {
                realLease.RemainingPermits.Should().Be(modelRemaining);
            }
        }
    }
}
