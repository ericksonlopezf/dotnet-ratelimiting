# Getting Started, FAQ, Migration & Best Practices — `EricksonLopez.RateLimiting`

## Getting Started

`EricksonLopez.RateLimiting` provides zero-allocation `RateLimitLease` structs, functional `Result<RateLimitLease>` outcomes, in-memory algorithms (`FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter`, `CompositeRateLimiter`), and distributed atomic Lua-backed Redis limiters (`RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`).

## FAQ

- **Q: What happens when Redis is unreachable?**
  **A:** By default, `RateLimitingMiddlewareOptions.FailClosed` controls whether infrastructure outages reject requests (`FailClosed = true`) or fail open while invoking `RateLimitingMiddlewareOptions.OnRedisFailure` callbacks.
- **Q: Is `RateLimitLease` allocation-free?**
  **A:** Yes, `RateLimitLease` is a `readonly record struct`.

## Best Practices

1. Configure `MaxPartitions` on in-memory rate limiters to bound memory consumption against high-cardinality partition keys.
2. Always release concurrency leases via `using var lease = result.Value;` (disposing `RateLimitLease`) so acquired slots return atomically.
3. Use `IRateLimiterPolicyRegistry` / `RateLimiterPolicyRegistry` (`AddRateLimiting(...)`) to isolate rate limits by endpoint tier.

## Migration Guide

Replace `System.Threading.RateLimiting` heap-allocating `RateLimitLease` classes with `EricksonLopez.RateLimiting.IRateLimiter` returning `Result<RateLimitLease>` for unified functional error handling and distributed Redis support. For upgrading from `EricksonLopez.RateLimiting` `1.0.0` to `2.0.0`, see [migration-v2.md](migration-v2.md).
