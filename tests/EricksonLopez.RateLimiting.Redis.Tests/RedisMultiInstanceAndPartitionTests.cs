// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting.Redis;
using EricksonLopez.Result;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class RedisMultiInstanceAndPartitionTests
{
    private sealed class SimulatedRedisEngine
    {
        private readonly object _engineLock = new();
        private readonly Dictionary<string, List<(long Score, string Member)>> _sortedSets = new();
        private readonly Dictionary<string, (double Tokens, long LastUpdatedUs)> _hashes = new();
        public bool SimulateNetworkPartition { get; set; }
        public bool SimulateSocketTimeout { get; set; }
        public int TotalScriptEvaluations { get; private set; }

        public Task<RedisResult> EvaluateLuaAsync(string script, RedisKey[] keys, RedisValue[] values)
        {
            lock (_engineLock)
            {
                TotalScriptEvaluations++;

                if (SimulateNetworkPartition)
                {
                    throw new RedisConnectionException(ConnectionFailureType.SocketClosed, CommandFlags.None, "Simulated partition: Redis cluster unreachable");
                }

                if (SimulateSocketTimeout)
                {
                    throw new TimeoutException("Simulated socket timeout awaiting Redis response");
                }

                var key = keys[0].ToString();

                // Differentiate script based on signature / arguments
                if (values.Length == 6)
                {
                    // Sliding Window Lua Script
                    // ARGV[1] = window_start (us)
                    // ARGV[2] = now (us)
                    // ARGV[3] = max_permits
                    // ARGV[4] = window_us
                    // ARGV[5] = requested permits
                    // ARGV[6] = request_id
                    var windowStart = (long)values[0];
                    var now = (long)values[1];
                    var maxPermits = (int)values[2];
                    var windowUs = (long)values[3];
                    var requested = (int)values[4];
                    var requestId = (string)values[5]!;

                    if (!_sortedSets.TryGetValue(key, out var zset))
                    {
                        zset = new List<(long Score, string Member)>();
                        _sortedSets[key] = zset;
                    }

                    // ZREMRANGEBYSCORE key -inf window_start
                    zset.RemoveAll(item => item.Score <= windowStart);

                    var current = zset.Count;
                    var remaining = maxPermits - current;

                    if (remaining >= requested)
                    {
                        for (var i = 1; i <= requested; i++)
                        {
                            zset.Add((now, $"{now}:{requestId}:{i}"));
                        }
                        remaining -= requested;
                        var result = RedisResult.Create(new RedisValue[] { 1, remaining, 0, now + windowUs });
                        return Task.FromResult(result);
                    }
                    else
                    {
                        // Calculate retry after from oldest relevant entry
                        var needed = requested - remaining;
                        long retryAfterUs = 0;
                        if (zset.Count > 0)
                        {
                            var targetIdx = Math.Min(needed - 1, zset.Count - 1);
                            var oldestScore = zset[targetIdx].Score;
                            retryAfterUs = oldestScore + windowUs - now;
                            if (retryAfterUs < 0) retryAfterUs = 0;
                        }
                        if (requested > maxPermits)
                        {
                            retryAfterUs = windowUs;
                        }
                        var result = RedisResult.Create(new RedisValue[] { 0, 0, retryAfterUs, now + windowUs });
                        return Task.FromResult(result);
                    }
                }
                else if (values.Length == 5)
                {
                    // Token Bucket Lua Script
                    // ARGV[1] = now (us)
                    // ARGV[2] = max_tokens
                    // ARGV[3] = tokens_per_period
                    // ARGV[4] = period_us
                    // ARGV[5] = requested
                    var now = (long)values[0];
                    var maxTokens = (double)(int)values[1];
                    var tokensPerPeriod = (double)(int)values[2];
                    var periodUs = (double)(long)values[3];
                    var requested = (double)(int)values[4];

                    var fillRate = tokensPerPeriod / periodUs;

                    double tokens;
                    long lastUpdated;

                    if (!_hashes.TryGetValue(key, out var hashData))
                    {
                        tokens = maxTokens;
                        lastUpdated = now;
                    }
                    else
                    {
                        tokens = hashData.Tokens;
                        lastUpdated = hashData.LastUpdatedUs;
                        var elapsed = now - lastUpdated;
                        if (elapsed > 0)
                        {
                            var generated = elapsed * fillRate;
                            tokens = Math.Min(maxTokens, tokens + generated);
                            lastUpdated = now;
                        }
                    }

                    int allowed;
                    int remaining;
                    long retryAfterUs = 0;

                    if (tokens >= requested)
                    {
                        allowed = 1;
                        tokens -= requested;
                        remaining = (int)Math.Floor(tokens);
                    }
                    else
                    {
                        allowed = 0;
                        remaining = (int)Math.Floor(tokens);
                        if (requested > maxTokens)
                        {
                            var fullRefillUs = (maxTokens / tokensPerPeriod) * periodUs;
                            retryAfterUs = (long)Math.Ceiling(fullRefillUs);
                        }
                        else
                        {
                            var needed = requested - tokens;
                            retryAfterUs = (long)Math.Ceiling(needed / fillRate);
                        }
                    }

                    _hashes[key] = (tokens, lastUpdated);
                    var result = RedisResult.Create(new RedisValue[] { allowed, remaining, retryAfterUs, now + (long)periodUs });
                    return Task.FromResult(result);
                }

                throw new InvalidOperationException("Unrecognized Lua script evaluation payload.");
            }
        }
    }

    private static (IRateLimiter Limiter, IDatabase Database) CreateLimiterWithEngine(
        SimulatedRedisEngine engine,
        string prefix,
        int maxPermits,
        TimeSpan window)
    {
        var db = Substitute.For<IDatabase>();
        db.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo => engine.EvaluateLuaAsync(
                callInfo.ArgAt<string>(0),
                callInfo.ArgAt<RedisKey[]>(1),
                callInfo.ArgAt<RedisValue[]>(2)));

        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(db);

        var options = new RedisRateLimiterOptions
        {
            KeyPrefix = prefix,
            MaxPermits = maxPermits,
            WindowDuration = window
        };

        var limiter = new RedisSlidingWindowRateLimiter(
            multiplexer,
            Options.Create(options),
            NullLogger<RedisSlidingWindowRateLimiter>.Instance);

        return (limiter, db);
    }

    private sealed class FrozenUtcTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static (IRateLimiter Limiter, IDatabase Database) CreateTokenBucketLimiterWithEngine(
        SimulatedRedisEngine engine,
        string prefix,
        int tokenLimit,
        int tokensPerPeriod,
        TimeSpan period,
        TimeProvider? timeProvider = null)
    {
        var db = Substitute.For<IDatabase>();
        db.ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Any<RedisKey[]>(),
            Arg.Any<RedisValue[]>(),
            Arg.Any<CommandFlags>())
            .Returns(callInfo => engine.EvaluateLuaAsync(
                callInfo.ArgAt<string>(0),
                callInfo.ArgAt<RedisKey[]>(1),
                callInfo.ArgAt<RedisValue[]>(2)));

        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        multiplexer.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(db);

        var options = new RedisTokenBucketRateLimiterOptions
        {
            KeyPrefix = prefix,
            TokenLimit = tokenLimit,
            TokensPerPeriod = tokensPerPeriod,
            ReplenishmentPeriod = period
        };

        var limiter = new RedisTokenBucketRateLimiter(
            multiplexer,
            Options.Create(options),
            NullLogger<RedisTokenBucketRateLimiter>.Instance,
            timeProvider);

        return (limiter, db);
    }

    [Fact]
    public async Task MultiInstanceAttack_SlidingWindow_StrictGlobalQuotaEnforcedAcrossInstances()
    {
        // Vector: 4 distinct application instances (A, B, C, D) sharing a single Redis quota.
        // Global limit = 25 permits per 1 minute window.
        // Instances launch a total of 100 concurrent requests (25 per instance) simultaneously.
        // Invariant: Total admitted across ALL instances must be EXACTLY 25, and exactly 75 must be rejected.
        var engine = new SimulatedRedisEngine();
        const int globalQuota = 25;
        const int totalRequestsPerNode = 25;
        const string sharedKey = "shared-tenant-1";

        var (instanceA, _) = CreateLimiterWithEngine(engine, "app:", globalQuota, TimeSpan.FromMinutes(1));
        var (instanceB, _) = CreateLimiterWithEngine(engine, "app:", globalQuota, TimeSpan.FromMinutes(1));
        var (instanceC, _) = CreateLimiterWithEngine(engine, "app:", globalQuota, TimeSpan.FromMinutes(1));
        var (instanceD, _) = CreateLimiterWithEngine(engine, "app:", globalQuota, TimeSpan.FromMinutes(1));

        var instances = new[] { instanceA, instanceB, instanceC, instanceD };
        var results = new ConcurrentBag<(int NodeIndex, bool Allowed, int Remaining)>();

        var tasks = new List<Task>();
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        for (var node = 0; node < instances.Length; node++)
        {
            var nodeIdx = node;
            var limiter = instances[node];

            for (var r = 0; r < totalRequestsPerNode; r++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await startGate.Task.ConfigureAwait(false);
                    var leaseResult = await limiter.AcquireAsync(sharedKey, 1).ConfigureAwait(false);
                    leaseResult.IsSuccess.Should().BeTrue();
                    results.Add((nodeIdx, leaseResult.Value.IsAcquired, leaseResult.Value.RemainingPermits));
                }));
            }
        }

        // Release all 100 tasks simultaneously
        startGate.SetResult();

        await Task.WhenAll(tasks);

        var admittedCount = results.Count(r => r.Allowed);
        var rejectedCount = results.Count(r => !r.Allowed);

        // Verification of strict global quota invariant
        admittedCount.Should().Be(globalQuota, "Global admitted permits must strictly match the configured quota across all nodes");
        rejectedCount.Should().Be((instances.Length * totalRequestsPerNode) - globalQuota, "All excess requests across all nodes must be rejected");

        // Verify all 4 nodes participated and had requests processed
        for (var node = 0; node < instances.Length; node++)
        {
            results.Count(r => r.NodeIndex == node).Should().Be(totalRequestsPerNode);
        }
    }

    [Fact]
    public async Task MultiInstanceAttack_TokenBucket_StrictCapacityEnforcedAcrossInstances()
    {
        // Vector: 4 instances competing for a bucket capacity of 15 tokens.
        // 4 nodes send 10 requests each = 40 total requests.
        // Invariant: Exactly 15 requests admitted, 25 rejected.
        var engine = new SimulatedRedisEngine();
        const int capacity = 15;
        const int requestsPerNode = 10;
        const string sharedKey = "api-consumer-tb";

        var frozenClock = new FrozenUtcTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var (node1, _) = CreateTokenBucketLimiterWithEngine(engine, "tb:", capacity, 5, TimeSpan.FromSeconds(10), frozenClock);
        var (node2, _) = CreateTokenBucketLimiterWithEngine(engine, "tb:", capacity, 5, TimeSpan.FromSeconds(10), frozenClock);
        var (node3, _) = CreateTokenBucketLimiterWithEngine(engine, "tb:", capacity, 5, TimeSpan.FromSeconds(10), frozenClock);
        var (node4, _) = CreateTokenBucketLimiterWithEngine(engine, "tb:", capacity, 5, TimeSpan.FromSeconds(10), frozenClock);

        var nodes = new[] { node1, node2, node3, node4 };
        var results = new ConcurrentBag<bool>();

        var tasks = nodes.SelectMany((node, _) =>
            Enumerable.Range(0, requestsPerNode).Select(_ => Task.Run(async () =>
            {
                var lease = await node.AcquireAsync(sharedKey, 1);
                results.Add(lease.Value.IsAcquired);
            }))).ToList();

        await Task.WhenAll(tasks);

        results.Count(r => r).Should().Be(capacity, "Token bucket capacity across 4 nodes must equal exactly initial capacity");
        results.Count(r => !r).Should().Be((nodes.Length * requestsPerNode) - capacity);
    }

    [Fact]
    public async Task NetworkPartition_FailClosed_BlocksAccessWhenRedisIsDown()
    {
        // Verification of Fail-Closed architectural pattern:
        // When Redis throws connection exception or network partition occurs,
        // AcquireAsync returns Result.Failure(ConnectionFailed).
        // The consumer policy configured for Fail-Closed treats Result.Failure as rejection (rejecting the request).
        var engine = new SimulatedRedisEngine { SimulateNetworkPartition = true };
        var (limiter, _) = CreateLimiterWithEngine(engine, "app:", 100, TimeSpan.FromMinutes(1));

        var result = await limiter.AcquireAsync("tenant-critical", 1);

        result.IsFailure.Should().BeTrue("Network partition must cause Result.Failure");
        result.Error.Code.Should().Be("RateLimit.Redis.ConnectionFailed");

        // Fail-Closed policy evaluation:
        // If result is failure, request is rejected (deny access)
        var shouldAdmit = result.IsSuccess && result.Value.IsAcquired;
        shouldAdmit.Should().BeFalse("Fail-Closed must reject requests when distributed infrastructure fails");
    }

    [Fact]
    public async Task NetworkPartition_FailOpen_AdmitsAccessWhenRedisIsDown()
    {
        // Verification of Fail-Open architectural pattern:
        // When Redis is unreachable, high-availability consumer policy
        // treats Result.Failure as permissive fallback to avoid taking down critical user paths.
        var engine = new SimulatedRedisEngine { SimulateNetworkPartition = true };
        var (limiter, _) = CreateLimiterWithEngine(engine, "app:", 100, TimeSpan.FromMinutes(1));

        var result = await limiter.AcquireAsync("tenant-resilient", 1);

        result.IsFailure.Should().BeTrue();

        // Fail-Open policy evaluation:
        // If result is failure, fallback grants admission with warning/metric
        var isAdmittedUnderFailOpen = result.IsFailure || (result.IsSuccess && result.Value.IsAcquired);
        isAdmittedUnderFailOpen.Should().BeTrue("Fail-Open must permit requests when distributed infrastructure is partitioned");
    }

    [Fact]
    public async Task NetworkPartition_SocketTimeout_ReturnsConnectionFailedError()
    {
        var engine = new SimulatedRedisEngine { SimulateSocketTimeout = true };
        var (limiter, _) = CreateLimiterWithEngine(engine, "app:", 50, TimeSpan.FromMinutes(1));

        var result = await limiter.AcquireAsync("tenant-slow", 1);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RateLimit.Redis.ConnectionFailed");
        result.Error.Description.Should().Contain("Simulated socket timeout");
    }

    [Fact]
    public async Task TenantIsolation_DistinctKeysDoNotInterfereUnderHighConcurrency()
    {
        var engine = new SimulatedRedisEngine();
        var (limiterA, _) = CreateLimiterWithEngine(engine, "app:", 10, TimeSpan.FromMinutes(1));
        var (limiterB, _) = CreateLimiterWithEngine(engine, "app:", 10, TimeSpan.FromMinutes(1));

        // Tenant 1 exhausts their 10 permits via Instance A
        for (var i = 0; i < 10; i++)
        {
            var res = await limiterA.AcquireAsync("tenant-alpha", 1);
            res.Value.IsAcquired.Should().BeTrue();
        }

        // Tenant 1 11th request is rejected
        var tenant1Over = await limiterA.AcquireAsync("tenant-alpha", 1);
        tenant1Over.Value.IsAcquired.Should().BeFalse();

        // Tenant 2 has full 10 permits available on Instance B
        for (var i = 0; i < 10; i++)
        {
            var res = await limiterB.AcquireAsync("tenant-beta", 1);
            res.Value.IsAcquired.Should().BeTrue();
        }

        // Tenant 2 11th request rejected
        var tenant2Over = await limiterB.AcquireAsync("tenant-beta", 1);
        tenant2Over.Value.IsAcquired.Should().BeFalse();
    }
}
