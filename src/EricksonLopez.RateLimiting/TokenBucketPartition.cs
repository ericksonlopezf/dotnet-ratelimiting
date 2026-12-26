// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.RateLimiting;

internal sealed class TokenBucketPartition
{
    private readonly int _capacity;
    private readonly long _windowTicks;
    private readonly Int128 _maxSubTokens;
    private Int128 _subTokens;
    private long _lastRefillTicks;
    private bool _retired;
    private readonly Lock _lock = new();

    public TokenBucketPartition(int capacity, TimeSpan window, DateTimeOffset startTime)
    {
        _capacity = capacity;
        _windowTicks = Math.Max(1L, window.Ticks);
        _maxSubTokens = (Int128)_capacity * _windowTicks;
        _subTokens = _maxSubTokens;
        _lastRefillTicks = startTime.UtcTicks;
    }

    public RateLimitLease TryAcquire(int permits, DateTimeOffset now) =>
        TryAcquireWithEpoch(permits, now).Lease;

    public (RateLimitLease Lease, long EpochTicks) TryAcquireWithEpoch(int permits, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_retired)
            {
                return (default, 0L);
            }

            var elapsedTicks = now.UtcTicks - _lastRefillTicks;
            if (elapsedTicks > 0)
            {
                var generated = (Int128)elapsedTicks * _capacity;
                _subTokens = generated >= (_maxSubTokens - _subTokens)
                    ? _maxSubTokens
                    : _subTokens + generated;
                _lastRefillTicks = now.UtcTicks;
            }

            var costSub = (Int128)permits * _windowTicks;
            if (permits <= _capacity && costSub <= _subTokens)
            {
                _subTokens -= costSub;
                var remaining = (int)(_subTokens / _windowTicks);
                var missingSub = _maxSubTokens - _subTokens;
                var ticksToFull = (long)Int128.Clamp((missingSub + _capacity - 1) / _capacity, 0, DateTimeOffset.MaxValue.UtcTicks);
                var resetTime = DateTimeMath.AddTicksSaturating(now, ticksToFull);
                return (RateLimitLease.Successful(remaining, resetTime, null, _capacity), _lastRefillTicks);
            }

            var available = (int)(_subTokens / _windowTicks);
            var deficitSub = permits > _capacity ? _maxSubTokens : (costSub - _subTokens);
            var rawWaitTicks = (deficitSub + _capacity - 1) / _capacity;
            var waitTicks = (long)Int128.Clamp(rawWaitTicks, TimeSpan.TicksPerMillisecond, TimeSpan.MaxValue.Ticks);
            var retryAfter = TimeSpan.FromTicks(waitTicks);
            var rejectReset = DateTimeMath.AddTicksSaturating(now, waitTicks);
            return (RateLimitLease.Rejected(retryAfter, rejectReset, _capacity, available), _lastRefillTicks);
        }
    }

    public void Refund(int permits)
    {
        lock (_lock)
        {
            if (!_retired)
            {
                var refundSub = (Int128)permits * _windowTicks;
                _subTokens = refundSub >= (_maxSubTokens - _subTokens)
                    ? _maxSubTokens
                    : _subTokens + refundSub;
            }
        }
    }

    public bool TryRetireIfIdle(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (IsIdle(now))
            {
                _retired = true;
            }

            return _retired;
        }
    }

    public bool IsIdle(DateTimeOffset now)
    {
        lock (_lock)
        {
            var elapsedTicks = Math.Max(0L, now.UtcTicks - _lastRefillTicks);
            var generated = (Int128)elapsedTicks * _capacity;
            return generated >= (_maxSubTokens - _subTokens);
        }
    }
}
