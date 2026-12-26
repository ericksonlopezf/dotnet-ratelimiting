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
/// Controls request rates across distributed application instances using a Redis-backed token bucket algorithm.
/// </summary>
/// <remarks>
/// Executes an atomic Lua script over Redis hashes to continuously replenish tokens and compute quotas in a single round-trip.
/// When constructed without a custom <see cref="TimeProvider"/>, timestamps are derived directly from <c>REDIS TIME</c>
/// inside Lua to eliminate distributed client clock skew across nodes.
/// </remarks>
public sealed class RedisTokenBucketRateLimiter : IAsyncRollbackableRateLimiter, IAsyncDisposable
{
    private const long _ticksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000L;
    private const long _maxSafeDurationUs = 315_537_897_599_999_999L;
    private const long _minUnixTimeMs = -62_135_596_800_000L;
    private const long _maxUnixTimeMs = 253_402_300_799_999L;

    private readonly ResilientRedisConnectionProvider _connectionProvider;
    private readonly ILogger<RedisTokenBucketRateLimiter> _logger;
    private readonly string _keyPrefix;
    private readonly int _tokenLimit;
    private readonly int _tokensPerPeriod;
    private readonly TimeSpan _replenishmentPeriod;
    private readonly int _database;
    private readonly TimeProvider _timeProvider;
    private readonly bool _useServerTime;

    // Atomic Lua script using authoritative Redis server clock (redis.call('TIME')).
    // KEYS[1] = rate limit key
    // ARGV[1] = fallback current timestamp (microseconds)
    // ARGV[2] = max tokens (capacity)
    // ARGV[3] = tokens replenished per period
    // ARGV[4] = replenishment period duration (microseconds)
    // ARGV[5] = requested permits
    // Returns: { allowed (0/1), remaining_tokens, retry_after_us, reset_time_us }
    private const string _tokenBucketServerTimeLua = """
        local key = KEYS[1]
        local st = redis.call('TIME')
        local now = (tonumber(st[1]) * 1000000) + tonumber(st[2])
        local max_tokens = tonumber(ARGV[2])
        local tokens_per_period = tonumber(ARGV[3])
        local period_us = tonumber(ARGV[4])
        local requested = tonumber(ARGV[5])

        if period_us <= 0 then period_us = 1 end
        if tokens_per_period <= 0 then tokens_per_period = 1 end

        local max_safe_us = 315537897599999999
        local max_ttl_ms = 315537897599000

        local data = redis.call('HMGET', key, 'tokens', 'last_updated')
        local tokens = tonumber(data[1])
        local last_updated = tonumber(data[2])
        local existed = (tokens ~= nil and last_updated ~= nil)

        local fill_rate = tokens_per_period / period_us
        if fill_rate <= 0 then fill_rate = 0.000001 end

        if not existed then
            tokens = max_tokens
            last_updated = now
        else
            local elapsed = now - last_updated
            if elapsed > 0 then
                local generated = elapsed * fill_rate
                tokens = math.min(max_tokens, tokens + generated)
                last_updated = now
            end
        end

        local allowed = 0
        local remaining = 0
        local retry_after_us = 0

        if tokens >= requested then
            allowed = 1
            tokens = tokens - requested
            remaining = math.floor(tokens)
        else
            allowed = 0
            remaining = math.floor(tokens)
            if requested > max_tokens then
                local full_refill_us = math.min(max_safe_us, (max_tokens / tokens_per_period) * period_us)
                retry_after_us = math.min(max_safe_us, math.ceil(full_refill_us))
            else
                local needed = requested - tokens
                retry_after_us = math.min(max_safe_us, math.ceil(needed / fill_rate))
            end
        end

        if allowed == 1 or existed then
            local full_refill_us = math.min(max_ttl_ms * 1000, (max_tokens / tokens_per_period) * period_us)
            local ttl_ms = math.min(max_ttl_ms, math.max(60000, math.ceil(full_refill_us / 1000) * 2))
            redis.call('HSET', key, 'tokens', string.format('%.17g', tokens), 'last_updated', string.format('%.0f', last_updated))
            redis.call('PEXPIRE', key, ttl_ms)
        end

        local refill_to_full_us = 0
        if max_tokens > tokens then
            refill_to_full_us = math.min(max_safe_us, math.ceil((max_tokens - tokens) / fill_rate))
        end
        local reset_offset_us = math.max(period_us, math.max(retry_after_us, refill_to_full_us))
        local reset_time_us = now + reset_offset_us

        return { allowed, remaining, retry_after_us, reset_time_us }
        """;

    // Atomic Lua script using deterministic injected TimeProvider timestamp from ARGV[1].
    private const string _tokenBucketClientTimeLua = """
        local key = KEYS[1]
        local now = tonumber(ARGV[1])
        local max_tokens = tonumber(ARGV[2])
        local tokens_per_period = tonumber(ARGV[3])
        local period_us = tonumber(ARGV[4])
        local requested = tonumber(ARGV[5])

        if period_us <= 0 then period_us = 1 end
        if tokens_per_period <= 0 then tokens_per_period = 1 end

        local max_safe_us = 315537897599999999
        local max_ttl_ms = 315537897599000

        local data = redis.call('HMGET', key, 'tokens', 'last_updated')
        local tokens = tonumber(data[1])
        local last_updated = tonumber(data[2])
        local existed = (tokens ~= nil and last_updated ~= nil)

        local fill_rate = tokens_per_period / period_us
        if fill_rate <= 0 then fill_rate = 0.000001 end

        if not existed then
            tokens = max_tokens
            last_updated = now
        else
            local elapsed = now - last_updated
            if elapsed > 0 then
                local generated = elapsed * fill_rate
                tokens = math.min(max_tokens, tokens + generated)
                last_updated = now
            end
        end

        local allowed = 0
        local remaining = 0
        local retry_after_us = 0

        if tokens >= requested then
            allowed = 1
            tokens = tokens - requested
            remaining = math.floor(tokens)
        else
            allowed = 0
            remaining = math.floor(tokens)
            if requested > max_tokens then
                local full_refill_us = math.min(max_safe_us, (max_tokens / tokens_per_period) * period_us)
                retry_after_us = math.min(max_safe_us, math.ceil(full_refill_us))
            else
                local needed = requested - tokens
                retry_after_us = math.min(max_safe_us, math.ceil(needed / fill_rate))
            end
        end

        if allowed == 1 or existed then
            local full_refill_us = math.min(max_ttl_ms * 1000, (max_tokens / tokens_per_period) * period_us)
            local ttl_ms = math.min(max_ttl_ms, math.max(60000, math.ceil(full_refill_us / 1000) * 2))
            redis.call('HSET', key, 'tokens', string.format('%.17g', tokens), 'last_updated', string.format('%.0f', last_updated))
            redis.call('PEXPIRE', key, ttl_ms)
        end

        local refill_to_full_us = 0
        if max_tokens > tokens then
            refill_to_full_us = math.min(max_safe_us, math.ceil((max_tokens - tokens) / fill_rate))
        end
        local reset_offset_us = math.max(period_us, math.max(retry_after_us, refill_to_full_us))
        local reset_time_us = now + reset_offset_us

        return { allowed, remaining, retry_after_us, reset_time_us }
        """;

    // Compensating Lua script restoring tokens bounded by bucket capacity upon downstream composite rejection.
    private const string _tokenBucketRollbackLua = """
        local key = KEYS[1]
        local max_tokens = tonumber(ARGV[1])
        local refund = tonumber(ARGV[2])
        if refund == nil or refund <= 0 then return 0 end

        local raw = redis.call('HGET', key, 'tokens')
        if raw ~= false and raw ~= nil then
            local current = tonumber(raw)
            if current ~= nil then
                local restored = math.min(max_tokens, current + refund)
                redis.call('HSET', key, 'tokens', string.format('%.17g', restored))
            end
        end
        return 1
        """;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisTokenBucketRateLimiter"/> class using an externally managed Redis connection multiplexer.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options accessor for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="options"/>, or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public RedisTokenBucketRateLimiter(
        IConnectionMultiplexer connection,
        IOptions<RedisTokenBucketRateLimiterOptions> options,
        ILogger<RedisTokenBucketRateLimiter> logger)
        : this(connection, options, logger, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisTokenBucketRateLimiter"/> class using an externally managed Redis connection multiplexer and a custom time provider.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options accessor for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <param name="timeProvider">The time provider used for replenishment timestamps, or <see langword="null"/> to use the Redis server clock (<c>TIME</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="options"/>, or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public RedisTokenBucketRateLimiter(
        IConnectionMultiplexer connection,
        IOptions<RedisTokenBucketRateLimiterOptions> options,
        ILogger<RedisTokenBucketRateLimiter> logger,
        TimeProvider? timeProvider)
        : this(
            new ResilientRedisConnectionProvider(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection: false),
            options?.Value ?? throw new ArgumentNullException(nameof(options)),
            logger ?? throw new ArgumentNullException(nameof(logger)),
            timeProvider)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisTokenBucketRateLimiter"/> class with connection ownership specification.
    /// </summary>
    /// <param name="connection">The Redis connection multiplexer.</param>
    /// <param name="options">The configuration options for the rate limiter.</param>
    /// <param name="logger">The logger used to record operational events.</param>
    /// <param name="ownsConnection">A value indicating whether this limiter owns the lifetime of the connection multiplexer.</param>
    internal RedisTokenBucketRateLimiter(
        IConnectionMultiplexer connection,
        RedisTokenBucketRateLimiterOptions options,
        ILogger<RedisTokenBucketRateLimiter> logger,
        bool ownsConnection)
        : this(
            new ResilientRedisConnectionProvider(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection),
            options ?? throw new ArgumentNullException(nameof(options)),
            logger ?? throw new ArgumentNullException(nameof(logger)),
            timeProvider: null)
    {
    }

    internal RedisTokenBucketRateLimiter(
        ResilientRedisConnectionProvider connectionProvider,
        RedisTokenBucketRateLimiterOptions resolved,
        ILogger<RedisTokenBucketRateLimiter> logger,
        TimeProvider? timeProvider)
    {
        _connectionProvider = connectionProvider ?? throw new ArgumentNullException(nameof(connectionProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(resolved);

        _keyPrefix = resolved.KeyPrefix;
        _tokenLimit = resolved.TokenLimit;
        _tokensPerPeriod = resolved.TokensPerPeriod;
        _replenishmentPeriod = resolved.ReplenishmentPeriod;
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
        if (string.IsNullOrEmpty(token.Key) || token.Permits <= 0)
        {
            return;
        }

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var fullKey = $"{_keyPrefix}{token.Key}";
            await db.ScriptEvaluateAsync(
                _tokenBucketRollbackLua,
                keys: [(RedisKey)fullKey],
                values:
                [
                    _tokenLimit,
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
        var nowUs = (_timeProvider.GetUtcNow().UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / _ticksPerMicrosecond;
        var periodUs = Math.Clamp(_replenishmentPeriod.Ticks / _ticksPerMicrosecond, 1L, _maxSafeDurationUs);

        if (permits > _tokenLimit)
        {
            var fullRefillUs128 = (((Int128)_tokenLimit * periodUs) + _tokensPerPeriod - 1) / _tokensPerPeriod;
            var retryUsFast = (long)Int128.Clamp(fullRefillUs128, 1, long.MaxValue / _ticksPerMicrosecond);
            var retryAfterFast = TimeSpan.FromTicks(retryUsFast * _ticksPerMicrosecond);
            var resetOffsetUs = Math.Max(periodUs, retryUsFast);
            var resetTimeFast = FromUnixTimeMicrosecondsSaturating(nowUs + resetOffsetUs);
            RateLimitingMetrics.RecordElapsed("redis_token_bucket", "rejected", startTimestamp);
            Log.AcquireRejected(_logger, key, (long)retryAfterFast.TotalMilliseconds);
            var rejectedFast = RateLimitLease.Rejected(retryAfterFast, resetTimeFast, limit: _tokenLimit, remainingPermits: 0);
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejectedFast, default));
        }

        try
        {
            var db = await _connectionProvider.GetDatabaseAsync(_database, cancellationToken).ConfigureAwait(false);
            var fullKey = $"{_keyPrefix}{key}";
            var script = _useServerTime ? _tokenBucketServerTimeLua : _tokenBucketClientTimeLua;

            var result = await db.ScriptEvaluateAsync(
                script,
                keys: [(RedisKey)fullKey],
                values:
                [
                    nowUs,
                    _tokenLimit,
                    _tokensPerPeriod,
                    periodUs,
                    permits
                ]).WaitAsync(cancellationToken).ConfigureAwait(false);

            var values = (RedisResult[])result!;
            var allowed = (int)values[0] == 1;
            var remaining = (int)values[1];
            var retryAfterUs = (long)values[2];
            var resetTimeUs = (long)values[3];
            var resetTime = FromUnixTimeMicrosecondsSaturating(resetTimeUs);

            if (allowed)
            {
                RateLimitingMetrics.RecordElapsed("redis_token_bucket", "acquired", startTimestamp);
                Log.AcquireSucceeded(_logger, key, remaining);
                var lease = RateLimitLease.Successful(remaining, resetTime, limit: _tokenLimit);
                var rollbackToken = new RateLimitRollbackToken(key, permits, resetTimeUs);
                return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((lease, rollbackToken));
            }

            var retryAfter = TimeSpan.FromTicks(Math.Clamp(retryAfterUs, 0L, long.MaxValue / _ticksPerMicrosecond) * _ticksPerMicrosecond);
            RateLimitingMetrics.RecordElapsed("redis_token_bucket", "rejected", startTimestamp);
            Log.AcquireRejected(_logger, key, (long)retryAfter.TotalMilliseconds);
            var rejectedLease = RateLimitLease.Rejected(
                retryAfter,
                resetTime,
                limit: _tokenLimit,
                remainingPermits: Math.Max(0, remaining));
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejectedLease, default));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or SocketException or ObjectDisposedException or InvalidCastException)
        {
            RateLimitingMetrics.RecordElapsed("redis_token_bucket", "failed", startTimestamp);
            Log.AcquireFailed(_logger, key, ex);
            return Result<(RateLimitLease, RateLimitRollbackToken)>.Failure(RateLimitErrors.ConnectionFailed(ex.Message));
        }
    }

    private static DateTimeOffset FromUnixTimeMicrosecondsSaturating(long unixTimeUs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(unixTimeUs / 1000L, _minUnixTimeMs, _maxUnixTimeMs));
}
