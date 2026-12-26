// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Controls request rates across distributed application instances using a Redis-backed sliding window algorithm.
/// </summary>
/// <remarks>
/// <para>
/// Algorithm: Sliding window using Redis sorted sets (ZSET).
/// Each request is recorded as a ZSET member with its timestamp as the score.
/// The Lua script atomically removes expired entries, counts current entries,
/// and conditionally adds the new request — all in a single round-trip.
/// </para>
/// <para>
/// When constructed without a custom <see cref="TimeProvider"/>, timestamps are derived directly from
/// <c>REDIS TIME</c> inside Lua to eliminate distributed client clock skew across nodes.
/// This implementation is 100% Native AOT compatible (no JSON, no reflection).
/// </para>
/// </remarks>
public sealed class RedisSlidingWindowRateLimiter : IAsyncRollbackableRateLimiter, IAsyncDisposable
{
    private const long _ticksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000L;
    private const long _maxSafeDurationUs = 315_537_897_599_999_999L;
    private const long _minUnixTimeMs = -62_135_596_800_000L;
    private const long _maxUnixTimeMs = 253_402_300_799_999L;

    private readonly ResilientRedisConnectionProvider _connectionProvider;
    private readonly ILogger<RedisSlidingWindowRateLimiter> _logger;
    private readonly string _keyPrefix;
    private readonly int _maxPermits;
    private readonly TimeSpan _windowDuration;
    private readonly int _database;
    private readonly TimeProvider _timeProvider;
    private readonly bool _useServerTime;

    // Atomic Lua script using authoritative Redis server clock (redis.call('TIME')).
    // KEYS[1] = rate limit key
    // ARGV[1] = fallback window start timestamp (microseconds)
    // ARGV[2] = fallback current timestamp (microseconds)
    // ARGV[3] = max permits
    // ARGV[4] = window duration (microseconds)
    // ARGV[5] = number of permits to acquire
    // ARGV[6] = unique request identifier for member disambiguation and targeted rollback
    // Returns: { allowed (0/1), remaining_permits, retry_after_us, reset_time_us }
    private const string _slidingWindowServerTimeLua = """
        local key = KEYS[1]
        local max_permits = tonumber(ARGV[3])
        local window_us = tonumber(ARGV[4])
        local requested = tonumber(ARGV[5])
        local request_id = ARGV[6]

        if window_us <= 0 then window_us = 1 end

        local st = redis.call('TIME')
        local now = (tonumber(st[1]) * 1000000) + tonumber(st[2])
        local window_start = now - window_us

        redis.call('ZREMRANGEBYSCORE', key, '-inf', window_start)

        local current = redis.call('ZCARD', key)
        local remaining = max_permits - current

        if remaining >= requested then
            local batch = {}
            local b_idx = 1
            for i = 1, requested do
                batch[b_idx] = now
                batch[b_idx + 1] = request_id .. ':' .. i
                b_idx = b_idx + 2
                if b_idx > 256 then
                    redis.call('ZADD', key, unpack(batch))
                    batch = {}
                    b_idx = 1
                end
            end
            if b_idx > 1 then
                redis.call('ZADD', key, unpack(batch))
            end

            local ttl_ms = math.max(1, math.ceil(window_us / 1000))
            redis.call('PEXPIRE', key, ttl_ms)
            remaining = remaining - requested
            return { 1, remaining, 0, now + window_us }
        else
            local retry_after = 0
            if requested > max_permits then
                retry_after = window_us
            elseif current > 0 then
                local needed = requested - remaining
                local target_idx = math.min(needed, current) - 1
                local entry = redis.call('ZRANGE', key, target_idx, target_idx, 'WITHSCORES')
                if #entry >= 2 then
                    retry_after = tonumber(entry[2]) + window_us - now
                    if retry_after < 0 then retry_after = 0 end
                end
            end
            return { 0, math.max(0, remaining), retry_after, now + window_us }
        end
        """;

    // Atomic Lua script using deterministic injected TimeProvider timestamp from ARGV[1]/ARGV[2].
    private const string _slidingWindowClientTimeLua = """
        local key = KEYS[1]
        local window_start = tonumber(ARGV[1])
        local now = tonumber(ARGV[2])
        local max_permits = tonumber(ARGV[3])
        local window_us = tonumber(ARGV[4])
        local requested = tonumber(ARGV[5])
        local request_id = ARGV[6]

        if window_us <= 0 then window_us = 1 end

        redis.call('ZREMRANGEBYSCORE', key, '-inf', window_start)

        local current = redis.call('ZCARD', key)
        local remaining = max_permits - current

        if remaining >= requested then
            local batch = {}
            local b_idx = 1
            for i = 1, requested do
                batch[b_idx] = now
                batch[b_idx + 1] = request_id .. ':' .. i
                b_idx = b_idx + 2
                if b_idx > 256 then
                    redis.call('ZADD', key, unpack(batch))
                    batch = {}
                    b_idx = 1
                end
            end
            if b_idx > 1 then
                redis.call('ZADD', key, unpack(batch))
            end

            local ttl_ms = math.max(1, math.ceil(window_us / 1000))
            redis.call('PEXPIRE', key, ttl_ms)
            remaining = remaining - requested
            return { 1, remaining, 0, now + window_us }
        else
            local retry_after = 0
            if requested > max_permits then
                retry_after = window_us
            elseif current > 0 then
                local needed = requested - remaining
                local target_idx = math.min(needed, current) - 1
                local entry = redis.call('ZRANGE', key, target_idx, target_idx, 'WITHSCORES')
                if #entry >= 2 then
                    retry_after = tonumber(entry[2]) + window_us - now
                    if retry_after < 0 then retry_after = 0 end
                end
            end
            return { 0, math.max(0, remaining), retry_after, now + window_us }
        end
        """;

    // Compensating Lua script removing exact request_id ZSET members upon downstream composite rejection.
    private const string _slidingWindowRollbackLua = """
        local key = KEYS[1]
        local request_id = ARGV[1]
        local count = tonumber(ARGV[2])
        if count == nil or count <= 0 then return 0 end

        local batch = {}
        local b_idx = 1
        for i = 1, count do
            batch[b_idx] = request_id .. ':' .. i
            b_idx = b_idx + 1
            if b_idx > 256 then
                redis.call('ZREM', key, unpack(batch))
                batch = {}
                b_idx = 1
            end
        end
        if b_idx > 1 then
            redis.call('ZREM', key, unpack(batch))
        end
        return 1
        """;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisSlidingWindowRateLimiter"/> class using an externally managed connection multiplexer.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options accessor for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="options"/>, or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public RedisSlidingWindowRateLimiter(
        IConnectionMultiplexer connection,
        IOptions<RedisRateLimiterOptions> options,
        ILogger<RedisSlidingWindowRateLimiter> logger)
        : this(connection, options, logger, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisSlidingWindowRateLimiter"/> class using an externally managed connection multiplexer and a custom time provider.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options accessor for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <param name="timeProvider">The time provider used for window timestamps, or <see langword="null"/> to use the Redis server clock (<c>TIME</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="options"/>, or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public RedisSlidingWindowRateLimiter(
        IConnectionMultiplexer connection,
        IOptions<RedisRateLimiterOptions> options,
        ILogger<RedisSlidingWindowRateLimiter> logger,
        TimeProvider? timeProvider)
        : this(
            new ResilientRedisConnectionProvider(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection: false),
            options?.Value ?? throw new ArgumentNullException(nameof(options)),
            logger ?? throw new ArgumentNullException(nameof(logger)),
            timeProvider)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisSlidingWindowRateLimiter"/> class with connection ownership specification.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <param name="ownsConnection">A value indicating whether this limiter owns the lifetime of the connection multiplexer.</param>
    internal RedisSlidingWindowRateLimiter(
        IConnectionMultiplexer connection,
        RedisRateLimiterOptions options,
        ILogger<RedisSlidingWindowRateLimiter> logger,
        bool ownsConnection)
        : this(
            new ResilientRedisConnectionProvider(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection),
            options ?? throw new ArgumentNullException(nameof(options)),
            logger ?? throw new ArgumentNullException(nameof(logger)),
            timeProvider: null)
    {
    }

    internal RedisSlidingWindowRateLimiter(
        ResilientRedisConnectionProvider connectionProvider,
        RedisRateLimiterOptions resolved,
        ILogger<RedisSlidingWindowRateLimiter> logger,
        TimeProvider? timeProvider)
    {
        _connectionProvider = connectionProvider ?? throw new ArgumentNullException(nameof(connectionProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(resolved);

        _keyPrefix = resolved.KeyPrefix;
        _maxPermits = resolved.MaxPermits;
        _windowDuration = resolved.WindowDuration;
        _database = resolved.Database;
        _useServerTime = timeProvider is null;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease is an intentional zero-allocation readonly record struct contract.")]
    public async Task<Result<RateLimitLease>> AcquireAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default)
    {
        var outcome = await AcquireCoreAsync(key, permits, cancellationToken).ConfigureAwait(false);
        return outcome.IsSuccess
            ? Result<RateLimitLease>.Success(outcome.Value.Lease)
            : Result<RateLimitLease>.Failure(outcome.Error);
    }

    /// <inheritdoc/>
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default) =>
        new(AcquireCoreAsync(key, permits, cancellationToken));

    /// <inheritdoc/>
    public async ValueTask RollbackAsync(
        RateLimitRollbackToken token,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token.Key) || token.Permits <= 0 || string.IsNullOrEmpty(token.OperationId))
        {
            return;
        }

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var fullKey = $"{_keyPrefix}{token.Key}";
            await db.ScriptEvaluateAsync(
                _slidingWindowRollbackLua,
                keys: [(RedisKey)fullKey],
                values:
                [
                    token.OperationId,
                    token.Permits
                ]).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            Log.AcquireFailed(_logger, token.Key, ex);
        }
    }

    /// <summary>
    /// Asynchronously releases the underlying Redis connection provider resources if owned by this rate limiter.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent. Externally supplied
    /// <see cref="IConnectionMultiplexer"/> instances remain open when this rate limiter is disposed.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) disposal operation.</returns>
    public ValueTask DisposeAsync() => _connectionProvider.DisposeAsync();

    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    private async Task<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireCoreAsync(
        string key,
        int permits,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        if (permits < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(permits), "Permits must be at least 1.");
        }

        var startTimestamp = RateLimitingMetrics.StartTimestamp();
        var windowUs = Math.Clamp(_windowDuration.Ticks / _ticksPerMicrosecond, 1L, _maxSafeDurationUs);
        var nowUs = (_timeProvider.GetUtcNow().UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / _ticksPerMicrosecond;

        if (permits > _maxPermits)
        {
            var retryAfterFast = TimeSpan.FromTicks(Math.Clamp(windowUs, 0L, long.MaxValue / _ticksPerMicrosecond) * _ticksPerMicrosecond);
            var resetTimeFast = FromUnixTimeMicrosecondsSaturating(nowUs + windowUs);
            RateLimitingMetrics.RecordElapsed("redis_sliding_window", "rejected", startTimestamp);
            Log.AcquireRejected(_logger, key, (long)retryAfterFast.TotalMilliseconds);
            var rejectedFast = RateLimitLease.Rejected(retryAfterFast, resetTimeFast, limit: _maxPermits, remainingPermits: 0);
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejectedFast, default));
        }

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var fullKey = $"{_keyPrefix}{key}";
            var windowStartUs = nowUs - windowUs;
            var requestId = Guid.CreateVersion7().ToString("N");
            var script = _useServerTime ? _slidingWindowServerTimeLua : _slidingWindowClientTimeLua;

            var result = await db.ScriptEvaluateAsync(
                script,
                keys: [(RedisKey)fullKey],
                values:
                [
                    windowStartUs,
                    nowUs,
                    _maxPermits,
                    windowUs,
                    permits,
                    requestId
                ]).WaitAsync(cancellationToken).ConfigureAwait(false);

            var values = (RedisResult[])result!;
            var allowed = (int)values[0] == 1;
            var remaining = (int)values[1];
            var retryAfterUs = (long)values[2];
            var resetTimeUs = (long)values[3];
            var resetTime = FromUnixTimeMicrosecondsSaturating(resetTimeUs);

            if (allowed)
            {
                RateLimitingMetrics.RecordElapsed("redis_sliding_window", "acquired", startTimestamp);
                Log.AcquireSucceeded(_logger, key, remaining);
                var lease = RateLimitLease.Successful(remaining, resetTime, limit: _maxPermits);
                var rollbackToken = new RateLimitRollbackToken(key, permits, resetTimeUs, requestId);
                return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((lease, rollbackToken));
            }

            var retryAfter = TimeSpan.FromTicks(Math.Clamp(retryAfterUs, 0L, long.MaxValue / _ticksPerMicrosecond) * _ticksPerMicrosecond);
            RateLimitingMetrics.RecordElapsed("redis_sliding_window", "rejected", startTimestamp);
            Log.AcquireRejected(_logger, key, (long)retryAfter.TotalMilliseconds);
            var rejectedLease = RateLimitLease.Rejected(
                retryAfter,
                resetTime,
                limit: _maxPermits,
                remainingPermits: Math.Max(0, remaining));
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejectedLease, default));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            RateLimitingMetrics.RecordElapsed("redis_sliding_window", "failed", startTimestamp);
            Log.AcquireFailed(_logger, key, ex);
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Failure(RateLimitErrors.ConnectionFailed(ex.Message));
        }
    }

    private static DateTimeOffset FromUnixTimeMicrosecondsSaturating(long unixTimeUs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(unixTimeUs / 1000L, _minUnixTimeMs, _maxUnixTimeMs));
}
