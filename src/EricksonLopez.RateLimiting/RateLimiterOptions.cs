// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Specifies configuration options for time-windowed rate limiters.
/// </summary>
public sealed class RateLimiterOptions
{
    private int _permitLimit = 100;
    private TimeSpan _window = TimeSpan.FromMinutes(1);
    private int _segmentsPerWindow = 6;
    private int _maxPartitions = 10_000;

    /// <summary>
    /// Gets or sets the maximum number of permitted requests allowed within each time window.
    /// </summary>
    /// <value>A positive integer limit in permits. The default value is <c>100</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int PermitLimit
    {
        get => _permitLimit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _permitLimit = value;
        }
    }

    /// <summary>
    /// Gets or sets the duration of the rate limiting time window.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> specifying the window duration. The default value is <c>TimeSpan.FromMinutes(1)</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan Window
    {
        get => _window;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Window must be greater than zero.");
            }
            _window = value;
        }
    }

    /// <summary>
    /// Gets or sets the number of discrete segments into which each sliding window is divided.
    /// </summary>
    /// <value>An integer between <c>1</c> and <c>10,000</c> segments per window. The default value is <c>6</c>.</value>
    /// <remarks>
    /// This property is used exclusively by <see cref="SlidingWindowRateLimiter"/> to smooth burst
    /// traffic across segment boundaries. It is ignored by <see cref="FixedWindowRateLimiter"/>
    /// and <see cref="TokenBucketRateLimiter"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1 or greater than 10,000.</exception>
    public int SegmentsPerWindow
    {
        get => _segmentsPerWindow;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10_000);
            _segmentsPerWindow = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of partition keys retained concurrently before eviction of idle partitions.
    /// </summary>
    /// <value>A positive integer partition capacity. The default value is <c>10,000</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int MaxPartitions
    {
        get => _maxPartitions;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxPartitions = value;
        }
    }
}
