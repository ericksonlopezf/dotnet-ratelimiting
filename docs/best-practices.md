# Best Practices — `EricksonLopez.RateLimiting`

1. **Bounded In-Memory Partitions**: Always set `MaxPartitions` on `RateLimiterOptions` and `ConcurrencyRateLimiterOptions`.
2. **Explicit Fail-Open / Fail-Closed Posture**: Configure `RateLimitingMiddlewareOptions.FailClosed = true` on security-sensitive endpoints (authentication, token issuance) and `FailClosed = false` with `OnRedisFailure` callbacks on read-heavy catalog endpoints.
3. **Multi-Tenant Isolation**: Configure `RateLimitingMiddlewareOptions.PartitionKeyResolver` (and normalized client IPs via `ClientIpNormalizer`) so noisy tenants cannot exhaust global rate limit buckets.
