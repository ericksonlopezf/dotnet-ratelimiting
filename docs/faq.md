# FAQ — `EricksonLopez.RateLimiting`

- **Q: What happens when Redis is unreachable?**
  **A:** `RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`, and `RedisDefensiveLockoutStore` return `Result.Failure` with code `RateLimitingErrorCodes.ConnectionFailedCode`. In ASP.NET Core, `RateLimitingMiddlewareOptions.FailClosed` (default `false`) and `DefensiveLockoutOptions.FailClosedOnStoreError` (default `false`) decide whether requests fail open (optionally invoking `OnInfrastructureFailure` / `OnRedisFailure`) or reject with HTTP `503 Service Unavailable`.
- **Q: Is `RateLimitLease` allocation-free?**
  **A:** Yes. `RateLimitLease` is an immutable `readonly record struct`. Combined with `ISynchronousRateLimiter.TryAcquire`, in-memory quota evaluation allocates `0 B` on the managed heap.
- **Q: How does `CompositeRateLimiter` avoid burning permits on partial rejections?**
  **A:** `CompositeRateLimiter` uses `IAsyncRollbackableRateLimiter.AcquireWithRollbackAsync` and `RollbackAsync(RateLimitRollbackToken)` to compensate earlier stages in reverse order scoped strictly to the acquisition epoch.
- **Q: How do I migrate from `1.0.0` to `2.0.0`?**
  **A:** See [getting-started.md](getting-started.md), [api-reference.md](api-reference.md), and [migration-v2.md](migration-v2.md).
