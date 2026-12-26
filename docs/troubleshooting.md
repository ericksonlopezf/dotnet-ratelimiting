# Troubleshooting & Diagnostics — EricksonLopez.RateLimiting

Operational troubleshooting, diagnostic codes, partition cardinality issues, and Redis network resilience for `EricksonLopez.RateLimiting`.

---

## 1. Common Diagnostics & Mitigation

### HTTP 429 Too Many Requests Handling
- **Symptom**: Ingress clients receive HTTP 429 status code with immediate drops.
- **Root Cause**: The client exceeded the allowed request quota within the active sliding or token bucket window.
- **Resolution**:
  1. Inspect the response `Retry-After` header conforming to RFC 7807/9457 `ProblemDetails`.
  2. Implement client-side exponential backoff jitter.
  3. If legitimate traffic is being rejected, adjust the rate limiting policy's `PermitLimit` / `Window` (or `MaxPermits` / `WindowDuration` in Redis).

---

### Partition Cardinality Exhaustion
- **Symptom**: Memory consumption increases proportionally to unique client IP addresses or user identifiers.
- **Root Cause**: Partition keys with unbound cardinality (e.g. unauthenticated client IP addresses) dynamically allocate in-memory rate limiters.
- **Resolution**:
  1. Configure `MaxPartitions` (e.g. 10,000) on the rate limiter options (`RateLimiterOptions` / `ConcurrencyRateLimiterOptions`).
  2. When the limit is reached, stale partitions are evicted via bounded eviction policy.

---

### Redis Connection Degradation (`FailClosed` vs `FailOpen`)
- **Symptom**: Distributed rate limiting fails during Redis failover or network blips.
- **Root Cause**: Distributed rate limiter cannot communicate with the Redis cluster.
- **Resolution**:
  - Configure `RateLimitingMiddlewareOptions.FailClosed` (and `OnRedisFailure` callback):
    - `FailClosed = false` (fail-open): Allows requests through during Redis downtime (prioritizes availability over strict rate enforcement).
    - `FailClosed = true` (fail-closed): Rejects requests with HTTP 503 during Redis downtime (prioritizes backend protection).
