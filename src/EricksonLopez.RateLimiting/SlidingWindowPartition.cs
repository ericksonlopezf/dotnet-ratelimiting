// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.RateLimiting;

internal sealed class SlidingWindowPartition
{
    private readonly int[] _segments;
    private readonly long _windowTicks;
    private readonly int _permitLimit;
    private int _currentUsage;
    private long _lastSegmentIndex;
    private bool _retired;
    private readonly Lock _lock = new();

    public SlidingWindowPartition(int permitLimit, TimeSpan window, int segmentsPerWindow, DateTimeOffset startTime)
    {
        _permitLimit = permitLimit;
        _windowTicks = Math.Max(1L, window.Ticks);
        _segments = new int[(int)Math.Min(segmentsPerWindow, _windowTicks)];
        _lastSegmentIndex = GetSegmentIndex(startTime.UtcTicks);
    }

    public RateLimitLease TryAcquire(int permits, DateTimeOffset now) =>
        TryAcquireWithEpoch(permits, now).Lease;

    public (RateLimitLease Lease, long SegmentIndex) TryAcquireWithEpoch(int permits, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_retired)
            {
                return (default, 0L);
            }

            var rawSegmentIndex = GetSegmentIndex(now.UtcTicks);
            var currentSegmentIndex = Math.Max(_lastSegmentIndex, rawSegmentIndex);
            var segmentsToAdvance = currentSegmentIndex - _lastSegmentIndex;

            if (segmentsToAdvance >= _segments.Length)
            {
                Array.Clear(_segments);
                _currentUsage = 0;
            }
            else
            {
                var clearCount = (int)segmentsToAdvance;
                for (var i = 1; i <= clearCount; i++)
                {
                    var indexToClear = RingIndex(_lastSegmentIndex + i);
                    _currentUsage -= _segments[indexToClear];
                    _segments[indexToClear] = 0;
                }
            }

            _lastSegmentIndex = currentSegmentIndex;

            var windowEndTicks = GetSegmentEndTicks(_lastSegmentIndex);
            var windowEnd = new DateTimeOffset(windowEndTicks, TimeSpan.Zero);

            if (permits <= _permitLimit && _currentUsage <= _permitLimit - permits)
            {
                var activeIndex = RingIndex(currentSegmentIndex);
                _segments[activeIndex] += permits;
                _currentUsage += permits;
                var remaining = _permitLimit - _currentUsage;
                return (RateLimitLease.Successful(remaining, windowEnd, null, _permitLimit), currentSegmentIndex);
            }

            var earliestSufficientExpiryTicks = GetSegmentEndTicks(_lastSegmentIndex + _segments.Length - 1);

            if (permits <= _permitLimit)
            {
                var neededPermits = permits - (_permitLimit - _currentUsage);
                var freed = 0;
                for (var offset = 0; offset < _segments.Length; offset++)
                {
                    var segIdx = currentSegmentIndex - _segments.Length + 1 + offset;
                    var arrayIdx = RingIndex(segIdx);
                    freed += _segments[arrayIdx];
                    if (freed >= neededPermits)
                    {
                        earliestSufficientExpiryTicks = GetSegmentEndTicks(segIdx + _segments.Length - 1);
                        break;
                    }
                }
            }

            var available = Math.Max(0, _permitLimit - _currentUsage);
            var retryAfterTicks = Math.Max(1L, earliestSufficientExpiryTicks - now.UtcTicks);
            var retryAfter = TimeSpan.FromTicks(retryAfterTicks);
            var resetTime = new DateTimeOffset(earliestSufficientExpiryTicks, TimeSpan.Zero);
            return (RateLimitLease.Rejected(retryAfter, resetTime, _permitLimit, available), currentSegmentIndex);
        }
    }

    public void Refund(int permits)
    {
        lock (_lock)
        {
            if (!_retired)
            {
                var activeIndex = RingIndex(_lastSegmentIndex);
                var refunded = Math.Min(_segments[activeIndex], permits);
                _segments[activeIndex] -= refunded;
                _currentUsage = Math.Max(0, _currentUsage - refunded);
            }
        }
    }

    public void Refund(int permits, long acquiredSegmentIndex)
    {
        lock (_lock)
        {
            if (_retired)
            {
                return;
            }

            var age = _lastSegmentIndex - acquiredSegmentIndex;
            if (age >= 0 && age < _segments.Length)
            {
                var targetIndex = RingIndex(acquiredSegmentIndex);
                var refunded = Math.Min(_segments[targetIndex], permits);
                _segments[targetIndex] -= refunded;
                _currentUsage = Math.Max(0, _currentUsage - refunded);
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
            var currentSegmentIndex = GetSegmentIndex(now.UtcTicks);
            return (currentSegmentIndex - _lastSegmentIndex) > _segments.Length;
        }
    }

    private long GetSegmentIndex(long utcTicks) =>
        (long)(((Int128)Math.Max(0L, utcTicks) * _segments.Length) / _windowTicks);

    private long GetSegmentEndTicks(long segmentIndex)
    {
        var numerator = ((Int128)(segmentIndex + 1) * _windowTicks) + (_segments.Length - 1);
        var ceilingTicks = numerator / _segments.Length;
        return (long)Int128.Clamp(ceilingTicks, 0, DateTimeOffset.MaxValue.UtcTicks);
    }

    private int RingIndex(long segmentIndex) =>
        (int)(((segmentIndex % _segments.Length) + _segments.Length) % _segments.Length);
}
