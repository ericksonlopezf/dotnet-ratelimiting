// Copyright © Erickson Lopez. MIT License.
using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Provides a distributed, Redis-backed implementation of <see cref="IDefensiveLockoutStore"/> using atomic Lua scripts and bounded <c>PEXPIRE</c> TTLs.
/// </summary>
/// <remarks>
/// Tracks failed authentication bursts in a sliding Redis sorted-set window (<c>:failures</c>) and enforces active
/// lockouts via a dedicated Redis hash key (<c>:locked</c>), colocated on the same Redis Cluster hash slot via bijectively
/// escaped hash tags and synchronized via <c>REDIS TIME</c> by default.
/// </remarks>
public sealed class RedisDefensiveLockoutStore : IDefensiveLockoutStore, IAsyncDisposable
{
    private const long _maxSafeDurationMs = 315_537_897_599_999L;

    private readonly ResilientRedisConnectionProvider _connectionProvider;
    private readonly int _maxFailedAttempts;
    private readonly TimeSpan _failureWindow;
    private readonly TimeSpan _lockoutDuration;
    private readonly string _keyPrefix;
    private readonly int _database;
    private readonly ILogger<RedisDefensiveLockoutStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly bool _useServerTime;

    // Server-time CheckLockout Lua script using authoritative redis.call('TIME').
    private const string _checkLockoutServerTimeLua = """
        local lock_key = KEYS[1]
        local fail_key = KEYS[2]
        local st = redis.call('TIME')
        local now_ms = (tonumber(st[1]) * 1000) + math.floor(tonumber(st[2]) / 1000)
        local window_ms = math.max(1, tonumber(ARGV[2]))

        local lock_data = redis.call('HMGET', lock_key, 'until', 'count')
        local locked_until = tonumber(lock_data[1])
        local lock_count = tonumber(lock_data[2]) or 0

        if locked_until ~= nil then
            if locked_until > now_ms then
                return { 1, locked_until - now_ms, lock_count }
            end
            redis.call('DEL', lock_key)
        end

        redis.call('ZREMRANGEBYSCORE', fail_key, '-inf', now_ms - window_ms)
        local current_failures = redis.call('ZCARD', fail_key)
        return { 0, 0, current_failures }
        """;

    // Client-time CheckLockout Lua script for deterministic TimeProvider injection.
    private const string _checkLockoutClientTimeLua = """
        local lock_key = KEYS[1]
        local fail_key = KEYS[2]
        local now_ms = tonumber(ARGV[1])
        local window_ms = math.max(1, tonumber(ARGV[2]))

        local lock_data = redis.call('HMGET', lock_key, 'until', 'count')
        local locked_until = tonumber(lock_data[1])
        local lock_count = tonumber(lock_data[2]) or 0

        if locked_until ~= nil then
            if locked_until > now_ms then
                return { 1, locked_until - now_ms, lock_count }
            end
            redis.call('DEL', lock_key)
        end

        redis.call('ZREMRANGEBYSCORE', fail_key, '-inf', now_ms - window_ms)
        local current_failures = redis.call('ZCARD', fail_key)
        return { 0, 0, current_failures }
        """;

    // Server-time RecordFailure Lua script using authoritative redis.call('TIME').
    private const string _recordFailureServerTimeLua = """
        local lock_key = KEYS[1]
        local fail_key = KEYS[2]
        local st = redis.call('TIME')
        local now_ms = (tonumber(st[1]) * 1000) + math.floor(tonumber(st[2]) / 1000)
        local window_ms = math.max(1, tonumber(ARGV[2]))
        local lockout_ms = math.max(1, tonumber(ARGV[3]))
        local max_attempts = math.max(1, tonumber(ARGV[4]))
        local event_id = ARGV[5]

        local lock_data = redis.call('HMGET', lock_key, 'until', 'count')
        local locked_until = tonumber(lock_data[1])
        local lock_count = tonumber(lock_data[2]) or 0

        if locked_until ~= nil then
            if locked_until > now_ms then
                lock_count = lock_count + 1
                local remaining_ms = math.max(1, locked_until - now_ms)
                redis.call('HSET', lock_key, 'count', string.format('%.0f', lock_count))
                redis.call('PEXPIRE', lock_key, remaining_ms)
                return { 1, remaining_ms, lock_count }
            end
            redis.call('DEL', lock_key)
        end

        redis.call('ZREMRANGEBYSCORE', fail_key, '-inf', now_ms - window_ms)
        redis.call('ZADD', fail_key, now_ms, string.format('%.0f', now_ms) .. ':' .. event_id)
        redis.call('PEXPIRE', fail_key, window_ms)

        local failures = redis.call('ZCARD', fail_key)
        if failures >= max_attempts then
            local until_ms = now_ms + lockout_ms
            redis.call('HSET', lock_key, 'until', string.format('%.0f', until_ms), 'count', string.format('%.0f', failures))
            redis.call('PEXPIRE', lock_key, lockout_ms)
            redis.call('DEL', fail_key)
            return { 1, lockout_ms, failures }
        end

        return { 0, 0, failures }
        """;

    // Client-time RecordFailure Lua script for deterministic TimeProvider injection.
    private const string _recordFailureClientTimeLua = """
        local lock_key = KEYS[1]
        local fail_key = KEYS[2]
        local now_ms = tonumber(ARGV[1])
        local window_ms = math.max(1, tonumber(ARGV[2]))
        local lockout_ms = math.max(1, tonumber(ARGV[3]))
        local max_attempts = math.max(1, tonumber(ARGV[4]))
        local event_id = ARGV[5]

        local lock_data = redis.call('HMGET', lock_key, 'until', 'count')
        local locked_until = tonumber(lock_data[1])
        local lock_count = tonumber(lock_data[2]) or 0

        if locked_until ~= nil then
            if locked_until > now_ms then
                lock_count = lock_count + 1
                local remaining_ms = math.max(1, locked_until - now_ms)
                redis.call('HSET', lock_key, 'count', string.format('%.0f', lock_count))
                redis.call('PEXPIRE', lock_key, remaining_ms)
                return { 1, remaining_ms, lock_count }
            end
            redis.call('DEL', lock_key)
        end

        redis.call('ZREMRANGEBYSCORE', fail_key, '-inf', now_ms - window_ms)
        redis.call('ZADD', fail_key, now_ms, string.format('%.0f', now_ms) .. ':' .. event_id)
        redis.call('PEXPIRE', fail_key, window_ms)

        local failures = redis.call('ZCARD', fail_key)
        if failures >= max_attempts then
            local until_ms = now_ms + lockout_ms
            redis.call('HSET', lock_key, 'until', string.format('%.0f', until_ms), 'count', string.format('%.0f', failures))
            redis.call('PEXPIRE', lock_key, lockout_ms)
            redis.call('DEL', fail_key)
            return { 1, lockout_ms, failures }
        end

        return { 0, 0, failures }
        """;

    // KEYS[1] = lock key, KEYS[2] = failure window ZSET key
    private const string _resetLua = """
        redis.call('DEL', KEYS[1], KEYS[2])
        return 1
        """;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisDefensiveLockoutStore"/> class.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="lockoutOptions">The defensive lockout policy options accessor.</param>
    /// <param name="redisOptions">The Redis lockout store options accessor.</param>
    /// <param name="logger">The operational logger.</param>
    /// <param name="timeProvider">The optional time provider, or <see langword="null"/> to use the Redis server clock (<c>TIME</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="lockoutOptions"/>, <paramref name="redisOptions"/>, or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public RedisDefensiveLockoutStore(
        IConnectionMultiplexer connection,
        IOptions<DefensiveLockoutOptions> lockoutOptions,
        IOptions<RedisDefensiveLockoutOptions> redisOptions,
        ILogger<RedisDefensiveLockoutStore> logger,
        TimeProvider? timeProvider = null)
        : this(
            connection ?? throw new ArgumentNullException(nameof(connection)),
            lockoutOptions?.Value ?? throw new ArgumentNullException(nameof(lockoutOptions)),
            redisOptions?.Value ?? throw new ArgumentNullException(nameof(redisOptions)),
            logger ?? throw new ArgumentNullException(nameof(logger)),
            ownsConnection: false,
            timeProvider)
    {
    }

    internal RedisDefensiveLockoutStore(
        IConnectionMultiplexer connection,
        DefensiveLockoutOptions lockoutOptions,
        RedisDefensiveLockoutOptions redisOptions,
        ILogger<RedisDefensiveLockoutStore> logger,
        bool ownsConnection,
        TimeProvider? timeProvider = null)
        : this(
            new ResilientRedisConnectionProvider(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection),
            lockoutOptions,
            redisOptions,
            logger,
            timeProvider)
    {
    }

    internal RedisDefensiveLockoutStore(
        ResilientRedisConnectionProvider connectionProvider,
        DefensiveLockoutOptions lockoutOptions,
        RedisDefensiveLockoutOptions redisOptions,
        ILogger<RedisDefensiveLockoutStore> logger,
        TimeProvider? timeProvider = null)
    {
        _connectionProvider = connectionProvider ?? throw new ArgumentNullException(nameof(connectionProvider));
        ArgumentNullException.ThrowIfNull(lockoutOptions);
        ArgumentNullException.ThrowIfNull(redisOptions);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _maxFailedAttempts = lockoutOptions.MaxFailedAttempts;
        _failureWindow = lockoutOptions.FailureWindow;
        _lockoutDuration = lockoutOptions.LockoutDuration;
        _keyPrefix = redisOptions.KeyPrefix;
        _database = redisOptions.Database;
        _useServerTime = timeProvider is null;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var (lockKey, failKey) = BuildColocatedKeys(key);
            var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            var windowMs = ClampDurationMs(_failureWindow);
            var script = _useServerTime ? _checkLockoutServerTimeLua : _checkLockoutClientTimeLua;

            var rawResult = await db.ScriptEvaluateAsync(
                script,
                keys: [lockKey, failKey],
                values: [nowMs, windowMs]).WaitAsync(cancellationToken).ConfigureAwait(false);

            var status = ParseLockoutStatus((RedisResult[])rawResult!);
            RateLimitingMetrics.RecordElapsed(
                "redis_defensive_lockout",
                status.IsLockedOut ? "rejected" : "acquired",
                startTimestamp);
            return Result<LockoutStatus>.Success(status);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            RateLimitingMetrics.RecordElapsed("redis_defensive_lockout", "failed", startTimestamp);
            Log.LockoutCheckFailed(_logger, key, ex);
            return Result<LockoutStatus>.Failure(RateLimitErrors.ConnectionFailed(ex.Message));
        }
    }

    /// <inheritdoc />
    public async Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var (lockKey, failKey) = BuildColocatedKeys(key);
            var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            var windowMs = ClampDurationMs(_failureWindow);
            var lockoutMs = ClampDurationMs(_lockoutDuration);
            var eventId = Guid.CreateVersion7().ToString("N");
            var script = _useServerTime ? _recordFailureServerTimeLua : _recordFailureClientTimeLua;

            var rawResult = await db.ScriptEvaluateAsync(
                script,
                keys: [lockKey, failKey],
                values:
                [
                    nowMs,
                    windowMs,
                    lockoutMs,
                    _maxFailedAttempts,
                    eventId
                ]).WaitAsync(cancellationToken).ConfigureAwait(false);

            var status = ParseLockoutStatus((RedisResult[])rawResult!);
            if (status.IsLockedOut)
            {
                Log.LockoutTriggered(_logger, key, status.FailureCount, (long)status.RetryAfter.TotalMilliseconds);
            }

            RateLimitingMetrics.RecordElapsed(
                "redis_defensive_lockout",
                status.IsLockedOut ? "rejected" : "acquired",
                startTimestamp);
            return Result<LockoutStatus>.Success(status);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            RateLimitingMetrics.RecordElapsed("redis_defensive_lockout", "failed", startTimestamp);
            Log.LockoutRecordFailed(_logger, key, ex);
            return Result<LockoutStatus>.Failure(RateLimitErrors.ConnectionFailed(ex.Message));
        }
    }

    /// <inheritdoc />
    public async Task<global::EricksonLopez.Result.Result> ResetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var startTimestamp = RateLimitingMetrics.StartTimestamp();

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var (lockKey, failKey) = BuildColocatedKeys(key);

            await db.ScriptEvaluateAsync(
                _resetLua,
                keys: [lockKey, failKey],
                values: []).WaitAsync(cancellationToken).ConfigureAwait(false);

            RateLimitingMetrics.RecordElapsed("redis_defensive_lockout", "acquired", startTimestamp);
            return global::EricksonLopez.Result.Result.Success();
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            RateLimitingMetrics.RecordElapsed("redis_defensive_lockout", "failed", startTimestamp);
            Log.LockoutResetFailed(_logger, key, ex);
            return global::EricksonLopez.Result.Result.Failure(RateLimitErrors.ConnectionFailed(ex.Message));
        }
    }

    /// <summary>
    /// Asynchronously releases the underlying Redis connection provider resources if owned by this store instance.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent. Externally supplied
    /// <see cref="IConnectionMultiplexer"/> instances remain open when this store is disposed.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) disposal operation.</returns>
    public ValueTask DisposeAsync() => _connectionProvider.DisposeAsync();

    private (RedisKey LockKey, RedisKey FailKey) BuildColocatedKeys(string key)
    {
        // Bijectively percent-encode '%', '{', and '}' so Redis Cluster hash-tagging always hashes the full logical key without collision
        var sanitized = key.AsSpan().IndexOfAny('%', '{', '}') >= 0
            ? key.Replace("%", "%25", StringComparison.Ordinal)
                 .Replace("{", "%7B", StringComparison.Ordinal)
                 .Replace("}", "%7D", StringComparison.Ordinal)
            : key;

        return ((RedisKey)$"{_keyPrefix}{{{sanitized}}}:locked", (RedisKey)$"{_keyPrefix}{{{sanitized}}}:failures");
    }

    private static long ClampDurationMs(TimeSpan duration)
    {
        var ms = (long)Math.Ceiling(duration.TotalMilliseconds);
        return Math.Clamp(ms, 1L, _maxSafeDurationMs);
    }

    private static LockoutStatus ParseLockoutStatus(RedisResult[] values)
    {
        var isLocked = (int)values[0] == 1;
        var retryAfterMs = Math.Max(0L, (long)values[1]);
        var failureCount = Math.Max(0L, (long)values[2]);

        return isLocked
            ? LockoutStatus.Locked(TimeSpan.FromMilliseconds(retryAfterMs), failureCount)
            : LockoutStatus.Allowed(failureCount);
    }
}
