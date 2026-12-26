// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.RateLimiting;

internal sealed class FixedWindowPartition
{
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private int _count;
    private long _lastWindowIndex;
    private bool _retired;
    private readonly Lock _lock = new();

    public FixedWindowPartition(int permitLimit, TimeSpan window, DateTimeOffset startTime)
    {
        _permitLimit = permitLimit;
        _window = window;
        _lastWindowIndex = startTime.UtcTicks / window.Ticks;
    }

    public RateLimitLease TryAcquire(int permits, DateTimeOffset now) =>
        TryAcquireWithEpoch(permits, now).Lease;

    public (RateLimitLease Lease, long WindowIndex) TryAcquireWithEpoch(int permits, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_retired)
            {
                return (default, 0L);
            }

            var currentWindowIndex = Math.Max(_lastWindowIndex, now.UtcTicks / _window.Ticks);
            if (currentWindowIndex > _lastWindowIndex)
            {
                _count = 0;
                _lastWindowIndex = currentWindowIndex;
            }

            var nextWindowTicks = DateTimeMath.MultiplyTicksSaturating(_lastWindowIndex + 1, _window.Ticks);
            var windowEnd = new DateTimeOffset(nextWindowTicks, TimeSpan.Zero);

            if (permits <= _permitLimit && _count <= _permitLimit - permits)
            {
                _count += permits;
                var remaining = _permitLimit - _count;
                return (RateLimitLease.Successful(remaining, windowEnd, null, _permitLimit), _lastWindowIndex);
            }

            var available = Math.Max(0, _permitLimit - _count);
            var retryAfterTicks = Math.Max(1L, nextWindowTicks - now.UtcTicks);
            var retryAfter = TimeSpan.FromTicks(retryAfterTicks);
            return (RateLimitLease.Rejected(retryAfter, windowEnd, _permitLimit, available), _lastWindowIndex);
        }
    }

    public void Refund(int permits)
    {
        lock (_lock)
        {
            if (!_retired)
            {
                _count = Math.Max(0, _count - permits);
            }
        }
    }

    public void Refund(int permits, long acquiredWindowIndex)
    {
        lock (_lock)
        {
            if (!_retired && acquiredWindowIndex == _lastWindowIndex)
            {
                _count = Math.Max(0, _count - permits);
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
            return (now.UtcTicks / _window.Ticks) > (_lastWindowIndex + 1);
        }
    }
}
