// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.RateLimiting.Showcase.Support;

public sealed record ShowcaseConfigSnapshot(
    int PermitLimit,
    double WindowSeconds,
    int SegmentsPerWindow,
    int MaxPartitions,
    int ConcurrencyLimit,
    int MiddlewarePermitCost,
    bool FailClosed,
    int LockoutMaxFailedAttempts,
    double LockoutDurationMinutes,
    string RedisSlidingPrefix,
    string RedisTokenBucketPrefix,
    string RedisLockoutPrefix);
