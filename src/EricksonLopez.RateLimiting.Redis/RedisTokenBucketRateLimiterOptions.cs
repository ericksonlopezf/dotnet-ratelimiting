// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Specifies configuration options for the distributed Redis token bucket rate limiter.
/// </summary>
public sealed class RedisTokenBucketRateLimiterOptions
{
    private string _configuration = "localhost:6379,abortConnect=false";
    private string _keyPrefix = "rl:tb:";
    private int _tokenLimit = 100;
    private int _tokensPerPeriod = 10;
    private TimeSpan _replenishmentPeriod = TimeSpan.FromSeconds(1);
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
    /// <value>A non-null key prefix string. The default value is <c>"rl:tb:"</c>.</value>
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
    /// Gets or sets the maximum number of tokens the bucket can hold.
    /// </summary>
    /// <value>A positive integer bucket capacity in tokens. The default value is <c>100</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int TokenLimit
    {
        get => _tokenLimit;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "TokenLimit must be at least 1.");
            }

            _tokenLimit = value;
        }
    }

    /// <summary>
    /// Gets or sets the number of tokens restored per replenishment period.
    /// </summary>
    /// <value>A positive integer replenishment quantity in tokens. The default value is <c>10</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int TokensPerPeriod
    {
        get => _tokensPerPeriod;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "TokensPerPeriod must be at least 1.");
            }

            _tokensPerPeriod = value;
        }
    }

    /// <summary>
    /// Gets or sets the duration of each replenishment period.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> specifying the replenishment interval. The default value is <c>TimeSpan.FromSeconds(1)</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan ReplenishmentPeriod
    {
        get => _replenishmentPeriod;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "ReplenishmentPeriod must be greater than zero.");
            }

            _replenishmentPeriod = value;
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
