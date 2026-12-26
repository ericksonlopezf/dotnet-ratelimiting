// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Specifies Redis connection and key-namespace options for <see cref="RedisDefensiveLockoutStore"/>.
/// </summary>
public sealed class RedisDefensiveLockoutOptions
{
    private string _configuration = "localhost:6379,abortConnect=false";
    private string _keyPrefix = "rl:lockout:";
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
    /// Gets or sets the Redis key prefix applied to defensive lockout keys.
    /// </summary>
    /// <value>A non-null prefix string without Redis Cluster hash-tag braces (<c>'{'</c> or <c>'}'</c>). The default value is <c>"rl:lockout:"</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains Redis Cluster hash-tag braces (<c>'{'</c> or <c>'}'</c>).</exception>
    public string KeyPrefix
    {
        get => _keyPrefix;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.AsSpan().IndexOfAny('{', '}') >= 0)
            {
                throw new ArgumentException("KeyPrefix must not contain Redis Cluster hash-tag braces '{' or '}'.", nameof(value));
            }

            _keyPrefix = value;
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
