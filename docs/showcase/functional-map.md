# Functional Map & Invariant Architecture — `EricksonLopez.RateLimiting`

**Architectural Archetype**: **Archetype II — Cross-Cutting State, Perimeter Protection, Resilience & Data**

This document models the exact end-to-end execution flows, formal invariant axes, and per-transition type contracts across `EricksonLopez.RateLimiting`, `EricksonLopez.RateLimiting.AspNetCore`, and `EricksonLopez.RateLimiting.Redis`, grounded strictly in the Phase 1 AST inventory.

---

## 1. Five Formal Invariant Axes

### (a) Caller Preconditions
- **Partition Keys**: `AcquireAsync`, `AcquireWithRollbackAsync`, and `TryAcquire` reject `null` keys via `ArgumentNullException.ThrowIfNull(key)`. `IDefensiveLockoutStore` methods (`CheckLockoutAsync`, `RecordFailureAsync`, `ResetAsync`) and policy registry methods (`Register`, `GetPolicy`) reject `null`, empty, or white-space keys/names via `ArgumentException.ThrowIfNullOrWhiteSpace`.
- **Permit & Option Bounds**: `permits >= 1` (`ArgumentOutOfRangeException`). `RateLimiterOptions` enforces `PermitLimit >= 1`, `Window > TimeSpan.Zero`, `1 <= SegmentsPerWindow <= 10_000`, and `MaxPartitions >= 1`. `RedisRateLimiterOptions` caps `MaxPermits <= 100_000` (`MaxSupportedPermits`) and `Database` in `[0, 15]`.
- **Cancellation**: Every async entry point invokes `cancellationToken.ThrowIfCancellationRequested()` prior to acquiring locks or dispatching Redis commands.
- **Endpoint Metadata**: `RateLimitingMiddleware` throws `InvalidOperationException` if an endpoint specifies `IEnableRateLimitingMetadata` whose `PolicyName` is missing from `IRateLimiterPolicyRegistry`.

### (b) Atomicity & Consistency Boundary
- **In-Memory Partition Atomicity**:
  - `FixedWindowPartition`, `SlidingWindowPartition`, and `TokenBucketPartition` serialize state transitions per partition key under `System.Threading.Lock`, using `Int128` rational arithmetic and overflow-safe comparisons (`permits <= limit && count <= limit - permits`).
  - `ConcurrencyPartition` executes lock-free `Interlocked.CompareExchange` loops for permit acquisition and `OneShotDisposer` (`Interlocked.Exchange`) for single-release disposal.
  - Dictionary eviction checks `TryRetireIfIdle(now)` / `TryRetire()` under lock before removing a partition so concurrent threads observing a retired partition retry against the live dictionary entry, eliminating $2\times$ `PermitLimit` over-admission races.
- **Distributed Redis Atomicity**:
  - `RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`, and `RedisDefensiveLockoutStore` execute pre-authored Lua scripts (`EVAL` via `ScriptEvaluateAsync`) in a single network round-trip. Redis single-threaded script execution guarantees atomic prune-count-mutate-TTL transitions across horizontally scaled pods.
  - `RedisDefensiveLockoutStore` colocates `:locked` and `:failures` keys on the same Redis Cluster hash slot using bijective `%` / `{` / `}` percent-escaped `{sanitized}` hash tags.
- **Composite Conjunction & Epoch-Scoped Rollback**:
  - `CompositeRateLimiter` evaluates child limiters sequentially (`0 .. n-1`). Upon rejection, failure `Result`, or exception at stage $k$, previously acquired stages $(k-1 \dots 0)$ are disposed and compensated in reverse order via `IAsyncRollbackableRateLimiter.RollbackAsync(RateLimitRollbackToken)` (scoped to the exact `EpochIndex` or `OperationId` so window transitions are never corrupted).

### (c) Failure Model (`Result<T>` / `Error` vs. Guard Exceptions)
- **Guard Exceptions (Programming / Configuration Errors)**: Invalid arguments (`ArgumentNullException`, `ArgumentOutOfRangeException`, `ArgumentException`), cancelled tokens (`OperationCanceledException`), disposed connection providers (`ObjectDisposedException`), and unregistered endpoint policies (`InvalidOperationException`) throw deterministically.
- **Expected Operational Failures (`Result<T>` / `Error`)**: Distributed store faults (`RedisException`, `TimeoutException`, `SocketException`, `ObjectDisposedException`, `InvalidCastException`) are caught inside Redis adapters and returned as `Result<RateLimitLease>.Failure(Error)` or `Result<LockoutStatus>.Failure(Error)` with code `RateLimitingErrorCodes.ConnectionFailedCode` (`"RateLimit.Redis.ConnectionFailed"`).
- **HTTP Edge Degradation**:
  - `RateLimitingMiddleware` invokes `OnInfrastructureFailure ?? OnRedisFailure` when `AcquireAsync` returns `IsFailure`. If the callback writes no body and keeps `StatusCode < 400`, `FailClosed = false` (default) passes through to `_next`; `FailClosed = true` returns HTTP `503 Service Unavailable` with `JsonEncodedText.Encode` sanitized payload.
  - `DefensiveLockoutMiddleware` mirrors this contract via `DefensiveLockoutOptions.FailClosedOnStoreError`.

### (d) Temporal Semantics
- **Clock Source**: All in-memory limiters and stores accept `TimeProvider` (defaulting to `TimeProvider.System`). Distributed Redis limiters and `RedisDefensiveLockoutStore` default to `redis.call('TIME')` on the Redis server when `TimeProvider` is `null` to eliminate multi-pod clock skew, and switch to deterministic client-time Lua scripts when an explicit `TimeProvider` is supplied.
- **Saturating Arithmetic**: `DateTimeMath` clamps `ResetTime` and `LockedUntil` additions to `DateTimeOffset.MaxValue`, preventing overflow exceptions near upper timestamp bounds.
- **TTL & Precision**: Redis Lua scripts format microsecond/millisecond timestamps with `string.format('%.0f', ...)` to avoid Lua 5.1 `%.14g` rounding drift and enforce `PEXPIRE >= 1 ms` (`ttl_ms = math.max(1, ...)`).
- **HTTP `Retry-After`**: Clamped to `[1, int.MaxValue]` seconds (`Math.Ceiling`), never emitting `0` or negative values.

### (e) Safety & Liveness Guarantees Under Concurrency or Partitions
- **Bounded Memory Ceilings**: `RateLimiterOptions.MaxPartitions` (default `10,000`), `ConcurrencyRateLimiterOptions.MaxPartitions` (default `10,000`), and `DefensiveLockoutOptions.MaxTrackedKeys` (default `50,000` per isolated `ip:` / `dev:` pool) bound memory growth under high-cardinality attacks. `InMemoryDefensiveLockoutStore` isolates `ip:*` and `dev:*` pools and performs 3-pass eviction (expired -> unlocked -> soonest-expiring locked) so device-token floods cannot evict active IP lockouts.
- **Liveness Under Network Partition**: `ResilientRedisConnectionProvider` lazily initializes connections asynchronously under a `SemaphoreSlim` gate without blocking DI container activation, and supports `abortConnect=false` so transient Redis outages degrade deterministically in Fail-Open mode without deadlocking threads.
- **Zero Unbounded Queues**: `ConcurrencyRateLimiter` rejects saturated requests immediately (`RetryAfter = 50ms`) instead of queuing unbounded continuations.

---

## 2. End-to-End Archetype II Transition Pipeline

```mermaid
flowchart LR
    S1["1. Entry and Context Resolution"] --> S2["2. Interception and Lockout Guard"]
    S2 --> S3["3. Lease and Rollback Acquisition"]
    S3 --> S4["4. Partition or Redis Lua Storage"]
    S4 --> S5["5. Telemetry, Headers, and Result"]
    S5 --> S6["6. Release, Rollback, and Pruning"]
```

### Transition Contract Matrix (Stages 1 to 6)

| Stage | Input Type | Responsible Component | Observable Mutation / Effect | Output Type |
|---|---|---|---|---|
| **1. Application Entry & Context / Tenant Resolution** | `HttpContext` | `PathPrefixMatcher`, `RateLimitingMiddlewareOptions.ResolveDefaultPartitionKey`, `ClientIpNormalizer` | Canonicalizes request path (rejecting traversal bypasses), extracts escaped `tenant:{tid}:user:{uid}` claims or normalizes IPv4/IPv6/gRPC peers (`127.0.0.1` loopback unification, octal rejection), and optionally prefixes `policy:{name}:`. | Normalized `string` partition key (`ip:*`, `dev:sha256:*`, `tenant:*`, or `"anonymous"`) |
| **2. Pipeline Interception & Policy / Lockout Guard** | `HttpContext`, `Endpoint?`, `IDefensiveLockoutStore?` | `DefensiveLockoutMiddleware`, `RateLimitingMiddleware`, `IRateLimiterPolicyRegistry` | `DefensiveLockoutMiddleware` checks `ip:` then hashed `dev:sha256:` against `IDefensiveLockoutStore`; `RateLimitingMiddleware` honors `IDisableRateLimitingMetadata` bypass or resolves `IEnableRateLimitingMetadata.PolicyName` / `DefaultLimiter`. | `LockoutStatus` or resolved `IRateLimiter` |
| **3. Resource / Lease Acquisition** | `string key`, `int permits`, `CancellationToken` | `ISynchronousRateLimiter`, `IRateLimiter`, `IAsyncRollbackableRateLimiter`, `CompositeRateLimiter` | Routes in-memory calls through stack-allocated `TryAcquire` (0 B task overhead) or async `AcquireAsync` / `AcquireWithRollbackAsync` with `RateLimitRollbackToken` capture. | `RateLimitLease` or `Task<Result<RateLimitLease>>` |
| **4. Core Execution & State Storage** | Partition key, `permits`, `now` / `REDIS TIME` | `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter`, `RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter` | Updates ring buffer / `Int128` bucket / atomic CAS counter under `Lock`, or executes single-round-trip Lua ZSET/Hash script with `PEXPIRE` TTL. | `RateLimitLease` (Acquired/Rejected) or `Result.Failure(Error)` |
| **5. Telemetry, Headers & Result Wrapping** | `Result<RateLimitLease>`, `HttpContext` | `RateLimitingMetrics`, `RateLimitingHeaders`, `RateLimitingMiddleware` | Records `rate_limit.requests.total` and listener-gated `rate_limit.lease.duration`; writes `X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, and `Retry-After` (clamped `>= 1s`) when `!Response.HasStarted`; invokes `OnRejected` / `OnInfrastructureFailure`. | HTTP `200`/`429`/`503` response or `Result<RateLimitLease>` |
| **6. Deterministic Release, Rollback & Disposal** | `RateLimitLease`, `RateLimitRollbackToken` | `OneShotDisposer`, `CompositeRateLimiter`, `ResilientRedisConnectionProvider` | `using var lease` invokes `OneShotDisposer.Dispose()` once (`Interlocked.Exchange`); downstream composite rejection invokes `RollbackAsync` in reverse order; idle partitions retire via `TryRetireIfIdle`; Redis providers dispose asynchronously via `DisposeAsync()`. | Freed concurrency slots, compensated quotas, pruned partitions |

---

## 3. Runtime Sequence & State Transitions

```mermaid
sequenceDiagram
    autonumber
    participant Client as "HTTP Client"
    participant Lockout as "DefensiveLockoutMiddleware"
    participant MW as "RateLimitingMiddleware"
    participant Limiter as "IRateLimiter or CompositeRateLimiter"
    participant Store as "Partition Lock or Redis Lua"
    participant Next as "Downstream Endpoint"

    Client->>Lockout: "HTTP Request (RemoteIpAddress, Device-Token)"
    Lockout->>Store: "CheckLockoutAsync(ip and dev keys)"
    alt "LockoutStatus.IsLockedOut is true"
        Store-->>Lockout: "LockoutStatus.Locked(RetryAfter, FailureCount)"
        Lockout-->>Client: "429 Too Many Requests (Retry-After)"
    else "Unlocked"
        Lockout->>MW: "InvokeAsync(HttpContext)"
        MW->>MW: "Resolve policy and PartitionKeyResolver"
        MW->>Limiter: "TryAcquire or AcquireAsync(key, PermitCost)"
        Limiter->>Store: "Acquire lease or EVAL Lua script"
        alt "Result.IsFailure (Redis outage)"
            Store-->>Limiter: "Error (RateLimit.Redis.ConnectionFailed)"
            Limiter-->>MW: "Result.Failure(Error)"
            MW->>MW: "Invoke OnInfrastructureFailure or evaluate FailClosed"
        else "Result.IsSuccess"
            Store-->>Limiter: "RateLimitLease"
            Limiter-->>MW: "Result.Success(RateLimitLease)"
            MW->>MW: "Write X-RateLimit-Limit, Remaining, Reset"
            alt "Lease.IsAcquired is true"
                MW->>Next: "Invoke downstream delegate"
                Next-->>MW: "Response (e.g. 200 OK or 401 Unauthorized)"
                MW->>Limiter: "lease.Dispose() (releases Concurrency slot)"
            else "Lease.IsAcquired is false"
                MW-->>Client: "429 Too Many Requests (Retry-After >= 1)"
            end
        end
        opt "Response StatusCode == 401 on MonitoredPathSegments"
            Lockout->>Store: "RecordFailureAsync(ip and dev keys)"
        end
    end
```

```mermaid
stateDiagram-v2
    [*] --> Unlocked : "No recorded failures"
    Unlocked --> CountingFailures : "RecordFailureAsync (count < MaxFailedAttempts)"
    CountingFailures --> Unlocked : "FailureWindow expires or ResetAsync"
    CountingFailures --> LockedOut : "FailureCount >= MaxFailedAttempts"
    LockedOut --> LockedOut : "CheckLockoutAsync or RecordFailureAsync before LockedUntil"
    LockedOut --> Unlocked : "LockoutDuration expires or ResetAsync"
```
