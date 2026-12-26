# Architecture Guide — `EricksonLopez.RateLimiting`

> **Architectural Archetype**: Archetype II — Cross-Cutting State, Perimeter Protection, Resilience & Data  
> **Target Framework**: .NET 10 LTS (`net10.0`)  
> **Core Invariants**: Zero-Allocation Sync Fast Path (`ISynchronousRateLimiter`), Value-Type Leases (`RateLimitLease`), Epoch-Scoped Rollback (`IAsyncRollbackableRateLimiter`), Atomic Single-Round-Trip Redis Lua, Deterministic Fail-Open / Fail-Closed Degradation.

---

## 1. System Overview & Core Purpose

`EricksonLopez.RateLimiting` delivers high-throughput, allocation-conscious rate limiting and defensive lockout protection across .NET 10 microservices. It protects API gateways and domain endpoints against bursts, sustained overload, concurrency exhaustion, and brute-force credential stuffing using in-memory algorithms, ASP.NET Core middleware, and distributed Redis Lua engines.

---

## 2. Package Layering & Port Contracts

- **`EricksonLopez.RateLimiting` (CoreLibrary)**: Defines `IRateLimiter`, `ISynchronousRateLimiter`, `IAsyncRollbackableRateLimiter`, `IDefensiveLockoutStore`, `RateLimitLease`, `RateLimitRollbackToken`, `LockoutStatus`, `ClientIpNormalizer`, `RateLimitingMetrics`, `RateLimitingErrorCodes`, all in-memory algorithms (`FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter`, `CompositeRateLimiter`), `InMemoryDefensiveLockoutStore`, and the policy subsystem (`IRateLimiterPolicy`, `RateLimiterPolicy`, `IRateLimiterPolicyRegistry`, `RateLimiterPolicyRegistry`, `RateLimiterPolicyBuilder`).
- **`EricksonLopez.RateLimiting.AspNetCore` (Infrastructure)**: Provides `RateLimitingMiddleware`, `DefensiveLockoutMiddleware`, `RateLimitingMiddlewareOptions`, `PartitionKeyCompatibilityMode`, `RateLimitingHeaders`, `EnableRateLimitingAttribute`, `DisableRateLimitingAttribute`, `RateLimitingAspNetCoreExtensions`, and `EndpointRateLimitingExtensions`.
- **`EricksonLopez.RateLimiting.Redis` (Infrastructure)**: Provides `RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`, `RedisDefensiveLockoutStore`, `RedisRateLimiterOptions`, `RedisTokenBucketRateLimiterOptions`, `RedisDefensiveLockoutOptions`, and `RateLimitingRedisServiceCollectionExtensions`.

---

## 3. Runtime Lifecycles (Bootstrap, Execution, Teardown)

1. **Bootstrap**: Applications register algorithms (`AddFixedWindowRateLimiter`, `AddSlidingWindowRateLimiter`, `AddTokenBucketRateLimiter`, `AddConcurrencyRateLimiter`, `AddCompositeRateLimiter`, `AddInMemoryDefensiveLockout`, `AddRedisRateLimiting`, `AddRedisTokenBucketRateLimiting`, `AddRedisDefensiveLockout`) and HTTP middleware (`AddHttpRateLimiting`, `AddRateLimiting`, `AddDefensiveLockout`, `UseDefensiveLockout`, `UseHttpRateLimiting`). Redis providers use lazy asynchronous initialization via `ResilientRedisConnectionProvider` so DI container build never blocks synchronously.
2. **Execution**: Incoming requests flow through `DefensiveLockoutMiddleware` (checking normalized IP and SHA-256 `Device-Token` lockouts) and `RateLimitingMiddleware` (evaluating excluded paths, endpoint metadata, `PartitionKeyResolver`, synchronous `TryAcquire` or async `AcquireAsync`, headers, and rejection/failure callbacks).
3. **Teardown**: `using var lease` deterministically releases concurrency slots via `OneShotDisposer`, `CompositeRateLimiter` rolls back upstream quotas on downstream rejections via `RollbackAsync`, and Redis stores/limiters dispose their owned connection providers via `IAsyncDisposable.DisposeAsync()`.

---

## 4. Invariant Enforcement & Failure Model

- **Zero-Allocation Sync Fast Path**: `RateLimitLease` is an immutable `readonly record struct` and `ISynchronousRateLimiter.TryAcquire` executes without allocating a `Task<Result<RateLimitLease>>` wrapper.
- **Railway-Oriented Infrastructure Resilience**: Redis errors (`RedisException`, `TimeoutException`, `SocketException`, `ObjectDisposedException`, `InvalidCastException`) return `Result<T>.Failure(Error)` with `RateLimitingErrorCodes.ConnectionFailedCode` instead of crashing the request pipeline.
- **Exact `Int128` Arithmetic & Partition Bounds**: Time-windowed partitions use `Int128` rational math, saturating `DateTimeOffset` bounds, and atomic `TryRetireIfIdle` pruning capped by `MaxPartitions` (`10,000` default) and `MaxTrackedKeys` (`50,000` default per isolated `ip:` / `dev:` pool).

---

## 5. Native AOT & Trimming

All three packages compile with `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`, avoiding reflection in middleware activation (`app.Use(...)` delegates instead of `UseMiddleware<T>()`) and using span-based parsing in `ClientIpNormalizer` and `PathPrefixMatcher`.

---

## 6. AST-Grounded Mermaid 12 Architecture Diagrams

### 6.1 Package & Component Topology (`flowchart TD`)

```mermaid
flowchart TD
    subgraph Core["EricksonLopez.RateLimiting (CoreLibrary)"]
        Contracts["IRateLimiter, ISynchronousRateLimiter, IAsyncRollbackableRateLimiter"]
        Algorithms["FixedWindowRateLimiter, SlidingWindowRateLimiter, TokenBucketRateLimiter, ConcurrencyRateLimiter, CompositeRateLimiter"]
        LockoutCore["IDefensiveLockoutStore, InMemoryDefensiveLockoutStore, ClientIpNormalizer"]
        Policies["RateLimiterPolicyBuilder, IRateLimiterPolicyRegistry, RateLimiterPolicyRegistry"]
        Metrics["RateLimitingMetrics, RateLimitingErrorCodes"]
    end

    subgraph AspNet["EricksonLopez.RateLimiting.AspNetCore (Infrastructure)"]
        Middleware["RateLimitingMiddleware, DefensiveLockoutMiddleware"]
        MwOptions["RateLimitingMiddlewareOptions, PartitionKeyCompatibilityMode, RateLimitingHeaders"]
        Endpoints["EnableRateLimitingAttribute, DisableRateLimitingAttribute, EndpointRateLimitingExtensions"]
    end

    subgraph Redis["EricksonLopez.RateLimiting.Redis (Infrastructure)"]
        RedisLimiters["RedisSlidingWindowRateLimiter, RedisTokenBucketRateLimiter"]
        RedisLockout["RedisDefensiveLockoutStore"]
        RedisOpts["RedisRateLimiterOptions, RedisTokenBucketRateLimiterOptions, RedisDefensiveLockoutOptions"]
    end

    AspNet --> Core
    Redis --> Core
    Middleware --> Contracts
    Middleware --> Policies
    Middleware --> LockoutCore
    RedisLimiters --> Contracts
    RedisLockout --> LockoutCore
```

### 6.2 End-to-End Request Flow (`flowchart LR`)

```mermaid
flowchart LR
    Req["HTTP Request"] --> LockCheck["DefensiveLockoutMiddleware.InvokeAsync()"]
    LockCheck -- "Locked" --> Http429Lock["HTTP 429 (Retry-After)"]
    LockCheck -- "Allowed" --> RateCheck["RateLimitingMiddleware.InvokeAsync()"]
    RateCheck -- "IDisableRateLimitingMetadata or Excluded" --> Next["Downstream Endpoint"]
    RateCheck -- "Acquire Lease" --> Eval{"ISynchronousRateLimiter or IRateLimiter"}
    Eval -- "Acquired" --> Headers["Write X-RateLimit-Limit, Remaining, Reset"]
    Headers --> Next
    Eval -- "Rejected" --> Hook429["OnRejected or HTTP 429 JSON"]
    Eval -- "Result.IsFailure" --> FailMode{"FailClosed?"}
    FailMode -- "false (Fail-Open)" --> Next
    FailMode -- "true (Fail-Closed)" --> Http503["HTTP 503 Service Unavailable"]
    Next -- "401 on MonitoredPathSegments" --> RecordFail["IDefensiveLockoutStore.RecordFailureAsync()"]
```

### 6.3 Runtime Interaction Sequence (`sequenceDiagram`)

```mermaid
sequenceDiagram
    autonumber
    participant Caller as "Caller or RateLimitingMiddleware"
    participant Comp as "CompositeRateLimiter"
    participant Stage1 as "TokenBucketRateLimiter (Stage 1)"
    participant Stage2 as "RedisSlidingWindowRateLimiter (Stage 2)"

    Caller->>Comp: "AcquireAsync(key, permits, cancellationToken)"
    Comp->>Stage1: "AcquireWithRollbackAsync(key, permits, ct)"
    Stage1-->>Comp: "Result.Success(Lease1, RollbackToken1)"
    Comp->>Stage2: "AcquireWithRollbackAsync(key, permits, ct)"
    alt "Stage 2 rejects or fails"
        Stage2-->>Comp: "Rejected Lease or Result.Failure"
        Comp->>Stage1: "RollbackAsync(RollbackToken1)"
        Comp-->>Caller: "Rejected Lease or Result.Failure"
    else "Stage 2 grants Lease2"
        Stage2-->>Comp: "Result.Success(Lease2, RollbackToken2)"
        Comp-->>Caller: "Result.Success(Combined RateLimitLease)"
        Caller->>Comp: "lease.Dispose()"
    end
```

### 6.4 Partition & Composite Lifecycle (`stateDiagram-v2`)

```mermaid
stateDiagram-v2
    [*] --> ActivePartition : "First AcquireAsync or TryAcquire"
    ActivePartition --> ActivePartition : "Permits granted or rejected"
    ActivePartition --> IdlePartition : "Window elapses or concurrency count == 0"
    IdlePartition --> ActivePartition : "New request arrives before eviction"
    IdlePartition --> RetiredPartition : "MaxPartitions reached and TryRetireIfIdle succeeds"
    RetiredPartition --> [*] : "Removed from ConcurrentDictionary"
```

### 6.5 Structural Contract Model (`classDiagram`)

```mermaid
classDiagram
    class IRateLimiter {
        <<interface>>
        +AcquireAsync(key, permits, ct) Task~Result~RateLimitLease~~
    }
    class ISynchronousRateLimiter {
        <<interface>>
        +TryAcquire(key, permits, out lease) bool
    }
    class IAsyncRollbackableRateLimiter {
        <<interface>>
        +AcquireWithRollbackAsync(key, permits, ct) ValueTask~Result~
        +RollbackAsync(token, ct) ValueTask
    }
    class IDefensiveLockoutStore {
        <<interface>>
        +CheckLockoutAsync(key, ct) Task~Result~LockoutStatus~~
        +RecordFailureAsync(key, ct) Task~Result~LockoutStatus~~
        +ResetAsync(key, ct) Task~Result~
    }
    class RateLimitLease {
        <<readonly record struct>>
        +bool IsAcquired
        +int RemainingPermits
        +TimeSpan? RetryAfter
        +DateTimeOffset? ResetTime
        +Action? DisposeAction
        +int? Limit
        +Dispose() void
    }

    ISynchronousRateLimiter --|> IRateLimiter
    IAsyncRollbackableRateLimiter --|> IRateLimiter
    IRateLimiter ..> RateLimitLease : returns
    FixedWindowRateLimiter ..|> ISynchronousRateLimiter
    FixedWindowRateLimiter ..|> IAsyncRollbackableRateLimiter
    SlidingWindowRateLimiter ..|> ISynchronousRateLimiter
    SlidingWindowRateLimiter ..|> IAsyncRollbackableRateLimiter
    TokenBucketRateLimiter ..|> ISynchronousRateLimiter
    TokenBucketRateLimiter ..|> IAsyncRollbackableRateLimiter
    ConcurrencyRateLimiter ..|> ISynchronousRateLimiter
    CompositeRateLimiter ..|> IAsyncRollbackableRateLimiter
    RedisSlidingWindowRateLimiter ..|> IAsyncRollbackableRateLimiter
    RedisTokenBucketRateLimiter ..|> IAsyncRollbackableRateLimiter
    InMemoryDefensiveLockoutStore ..|> IDefensiveLockoutStore
    RedisDefensiveLockoutStore ..|> IDefensiveLockoutStore
```

### 6.6 Error Handling & Degradation Decision Tree (`flowchart TD`)

```mermaid
flowchart TD
    Call["Execute Redis Limiter or Store"] --> Outcome{"Operation Outcome"}
    Outcome -- "Valid Guard Violation" --> ThrowEx["Throw ArgumentException or OperationCanceledException"]
    Outcome -- "Redis or Socket or Timeout Exception" --> WrapErr["Return Result.Failure(RateLimit.Redis.ConnectionFailed)"]
    Outcome -- "Lease Rejected" --> Http429["Emit X-RateLimit-* and Retry-After >= 1s (HTTP 429)"]
    Outcome -- "Lease Acquired" --> Proceed["Invoke Downstream Handler and Dispose Lease"]
    WrapErr --> Callback{"OnInfrastructureFailure or OnRedisFailure set?"}
    Callback -- "Yes and wrote response" --> Stop["Return Callback Response"]
    Callback -- "No or diagnostic-only headers" --> FailClosedCheck{"FailClosed == true?"}
    FailClosedCheck -- "true" --> Http503["Return HTTP 503 JSON"]
    FailClosedCheck -- "false" --> Proceed
```
