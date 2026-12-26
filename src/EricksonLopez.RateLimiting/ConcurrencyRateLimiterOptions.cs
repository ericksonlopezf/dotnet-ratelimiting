// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Specifies configuration options for <see cref="ConcurrencyRateLimiter"/>.
/// </summary>
public sealed class ConcurrencyRateLimiterOptions
{
    private int _permitLimit = 10;
    private int _maxPartitions = 10_000;

    /// <summary>
    /// Gets or sets the maximum number of concurrent operations permitted.
    /// </summary>
    /// <value>A positive integer permit limit. The default value is <c>10</c>.</value>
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
