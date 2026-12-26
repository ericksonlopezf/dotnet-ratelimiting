// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Specifies configuration options for the Redis-backed distributed sliding window rate limiter.
/// </summary>
public sealed class RedisRateLimiterOptions
{
    /// <summary>
    /// Specifies the maximum supported <see cref="MaxPermits"/> value for the ZSET-per-permit sliding window limiter.
    /// </summary>
    public const int MaxSupportedPermits = 100_000;

    private string _configuration = "localhost:6379,abortConnect=false";
    private string _keyPrefix = "rl:";
    private TimeSpan _windowDuration = TimeSpan.FromMinutes(1);
    private int _maxPermits = 100;
    private int _database;

    /// <summary>
    /// Gets or sets the connection configuration string used by StackExchange.Redis.
    /// </summary>
    /// <value>A non-empty StackExchange.Redis configuration string. The default value is <c>"localhost:6379,abortConnect=false"</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public string Configuration
    {
        get => _configuration;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _configuration = value;
        }
    }

    /// <summary>
    /// Gets or sets the key prefix applied to Redis keys for namespace isolation.
    /// </summary>
    /// <value>A non-null key prefix string. The default value is <c>"rl:"</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public string KeyPrefix
    {
        get => _keyPrefix;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _keyPrefix = value;
        }
    }

    /// <summary>
    /// Gets or sets the sliding window duration for rate limiting evaluations.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> specifying the sliding window size. The default value is <c>TimeSpan.FromMinutes(1)</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan WindowDuration
    {
        get => _windowDuration;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "WindowDuration must be greater than zero.");
            }

            _windowDuration = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of permits allowed within the sliding window.
    /// </summary>
    /// <value>An integer between <c>1</c> and <see cref="MaxSupportedPermits"/> (<c>100,000</c>) permits. The default value is <c>100</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1 or greater than <see cref="MaxSupportedPermits"/>.</exception>
    public int MaxPermits
    {
        get => _maxPermits;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "MaxPermits must be at least 1.");
            }

            if (value > MaxSupportedPermits)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    $"MaxPermits must not exceed {MaxSupportedPermits}.");
            }

            _maxPermits = value;
        }
    }

    /// <summary>
    /// Gets or sets the target Redis database index.
    /// </summary>
    /// <value>An integer Redis database index between <c>0</c> and <c>15</c>. The default value is <c>0</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 0 or greater than 15.</exception>
    public int Database
    {
        get => _database;
        set
        {
            if (value < 0 || value > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Database index must be between 0 and 15.");
            }

            _database = value;
        }
    }
}
