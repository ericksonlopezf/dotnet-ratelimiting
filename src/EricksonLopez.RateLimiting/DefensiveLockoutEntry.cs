// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Internal thread-safe sliding-window failure tracker and lockout state container for a single partition key.
/// </summary>
internal sealed class DefensiveLockoutEntry
{
    private const int _maxExactTimestampCapacity = 4096;
    private const int _fallbackSegmentCount = 64;

    private readonly Lock _syncRoot = new();
    private readonly long[]? _exactTimestamps;
    private readonly int[]? _segmentCounts;
    private readonly int _maxFailedAttempts;

    private int _head;
    private int _count;
    private long _lastSegmentIndex = -1;
    private int _segmentedTotal;
    private long _lockedFailureCount;
    private DateTimeOffset _lockedUntil = DateTimeOffset.MinValue;
    private bool _isRetired;

    public DefensiveLockoutEntry(int maxFailedAttempts)
    {
        _maxFailedAttempts = Math.Max(1, maxFailedAttempts);
        if (_maxFailedAttempts <= _maxExactTimestampCapacity)
        {
            _exactTimestamps = new long[_maxFailedAttempts];
        }
        else
        {
            _segmentCounts = new int[_fallbackSegmentCount];
        }
    }

    public void EvaluateCheck(
        DateTimeOffset now,
        long windowTicks,
        out LockoutStatus status,
        out bool shouldRemove)
    {
        lock (_syncRoot)
        {
            if (_isRetired)
            {
                shouldRemove = false;
                status = LockoutStatus.Allowed();
                return;
            }

            if (_lockedUntil > now)
            {
                shouldRemove = false;
                status = LockoutStatus.Locked(_lockedUntil - now, _lockedFailureCount);
                return;
            }

            var activeFailures = PruneAndCountSlidingFailures(now.UtcTicks, windowTicks);
            if (activeFailures == 0)
            {
                _isRetired = true;
                shouldRemove = true;
                status = LockoutStatus.Allowed();
                return;
            }

            shouldRemove = false;
            status = LockoutStatus.Allowed(activeFailures);
        }
    }

    public void EvaluateRecordFailure(
        DateTimeOffset now,
        long windowTicks,
        long lockoutTicks,
        out LockoutStatus status,
        out bool isRetired)
    {
        lock (_syncRoot)
        {
            if (_isRetired)
            {
                isRetired = true;
                status = default;
                return;
            }

            isRetired = false;
            if (_lockedUntil > now)
            {
                _lockedFailureCount++;
                status = LockoutStatus.Locked(_lockedUntil - now, _lockedFailureCount);
                return;
            }

            if (_lockedUntil != DateTimeOffset.MinValue)
            {
                _lockedUntil = DateTimeOffset.MinValue;
                _lockedFailureCount = 0;
            }

            var nowTicks = now.UtcTicks;
            _ = PruneAndCountSlidingFailures(nowTicks, windowTicks);
            var activeFailures = AppendFailureTimestamp(nowTicks, windowTicks);

            if (activeFailures >= _maxFailedAttempts)
            {
                _lockedUntil = DateTimeMath.AddTicksSaturating(now, lockoutTicks);
                _lockedFailureCount = activeFailures;
                ResetWindowBuffer();
                status = LockoutStatus.Locked(TimeSpan.FromTicks(lockoutTicks), _lockedFailureCount);
                return;
            }

            status = LockoutStatus.Allowed(activeFailures);
        }
    }

    public void MarkRetired()
    {
        lock (_syncRoot)
        {
            _isRetired = true;
        }
    }

    public bool TryMarkRetiredIfExpired(
        DateTimeOffset now,
        long windowTicks,
        out bool isActivelyLocked,
        out long lockedUntilTicks)
    {
        lock (_syncRoot)
        {
            if (_isRetired)
            {
                isActivelyLocked = false;
                lockedUntilTicks = 0L;
                return true;
            }

            if (_lockedUntil > now)
            {
                isActivelyLocked = true;
                lockedUntilTicks = _lockedUntil.UtcTicks;
                return false;
            }

            isActivelyLocked = false;
            lockedUntilTicks = 0L;

            if (_lockedUntil != DateTimeOffset.MinValue)
            {
                _isRetired = true;
                return true;
            }

            var activeFailures = PruneAndCountSlidingFailures(now.UtcTicks, windowTicks);
            if (activeFailures == 0)
            {
                _isRetired = true;
                return true;
            }

            return false;
        }
    }

    public bool TryMarkRetiredIfUnlocked(DateTimeOffset now)
    {
        lock (_syncRoot)
        {
            if (_isRetired)
            {
                return true;
            }

            if (_lockedUntil > now)
            {
                return false;
            }

            _isRetired = true;
            return true;
        }
    }

    public bool TryForceRetireForMemoryCap()
    {
        lock (_syncRoot)
        {
            if (_isRetired)
            {
                return false;
            }

            _isRetired = true;
            return true;
        }
    }

    private int PruneAndCountSlidingFailures(long nowTicks, long windowTicks)
    {
        if (_exactTimestamps is not null)
        {
            var cutoff = nowTicks - windowTicks;
            while (_count > 0 && _exactTimestamps[_head] <= cutoff)
            {
                _head = (_head + 1) % _exactTimestamps.Length;
                _count--;
            }

            return _count;
        }

        var segments = _segmentCounts!;
        var segIdx = ComputeSegmentIndex(nowTicks, windowTicks, segments.Length);
        if (segIdx <= _lastSegmentIndex)
        {
            return _segmentedTotal;
        }

        var elapsedSegments = segIdx - _lastSegmentIndex;
        if (elapsedSegments >= segments.Length)
        {
            Array.Clear(segments, 0, segments.Length);
            _segmentedTotal = 0;
        }
        else
        {
            for (var i = 1; i <= elapsedSegments; i++)
            {
                var idx = (int)((_lastSegmentIndex + i) % segments.Length);
                _segmentedTotal -= segments[idx];
                segments[idx] = 0;
            }
        }

        _lastSegmentIndex = segIdx;
        return _segmentedTotal;
    }

    private int AppendFailureTimestamp(long nowTicks, long windowTicks)
    {
        if (_exactTimestamps is not null)
        {
            var tail = (_head + _count) % _exactTimestamps.Length;
            _exactTimestamps[tail] = nowTicks;
            _count++;
            return _count;
        }

        var segments = _segmentCounts!;
        var segIdx = ComputeSegmentIndex(nowTicks, windowTicks, segments.Length);
        if (segIdx < _lastSegmentIndex)
        {
            segIdx = _lastSegmentIndex;
        }

        var slot = (int)(segIdx % segments.Length);
        segments[slot]++;
        _segmentedTotal++;
        return _segmentedTotal;
    }

    private void ResetWindowBuffer()
    {
        _head = 0;
        _count = 0;
        _lastSegmentIndex = -1;
        _segmentedTotal = 0;
    }

    private static long ComputeSegmentIndex(long utcTicks, long windowTicks, int segmentCount) =>
        (long)(((Int128)Math.Max(0L, utcTicks) * segmentCount) / Math.Max(1L, windowTicks));
}
