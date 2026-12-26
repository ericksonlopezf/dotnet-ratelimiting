# Changelog

All notable changes to `EricksonLopez.RateLimiting` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.0.0] - 2026-12-26
### Breaking Changes

- **BC-000: Dependency Upgrade to `EricksonLopez.Result` `4.0.0` (`SEMVER-DEP-001`)**
  - **Component**: `IRateLimiter` (`src/EricksonLopez.RateLimiting/IRateLimiter.cs:28`, `Directory.Packages.props:9`), `EricksonLopez.RateLimiting`, `EricksonLopez.RateLimiting.AspNetCore`, `EricksonLopez.RateLimiting.Redis`
  - **Previous State**: Packages `1.0.0` depended on `EricksonLopez.Result` `3.0.0`.
  - **Current State**: Packages `2.0.0` require `EricksonLopez.Result >= 4.0.0` (which exposes `Result<T>` and `Error` across `IRateLimiter.AcquireAsync`, `IAsyncRollbackableRateLimiter.AcquireWithRollbackAsync`, and `RateLimitingMiddlewareOptions.OnRedisFailure` / `OnInfrastructureFailure`).
  - **Impact**: Binary and compile-time breaking change: consumers referencing `EricksonLopez.Result` `3.x` encounter NuGet dependency conflicts or API mismatches when upgrading to `EricksonLopez.RateLimiting` `2.0.0`.
  - **Migration**: Upgrade consumer `EricksonLopez.Result` pins to `4.0.0` and migrate `Result<T>` / `Error` usage to `4.0.0` contracts. See [`docs/migration-v2.md`](docs/migration-v2.md).
    ```csharp
    // Before: EricksonLopez.Result 3.0.0 in consumer Directory.Packages.props
    // <PackageVersion Include="EricksonLopez.Result" Version="3.0.0" />
    using EricksonLopez.RateLimiting;
    using EricksonLopez.Result;

    Result<RateLimitLease> result = await limiter.AcquireAsync("tenant-1", 1, ct);

    // After: EricksonLopez.Result 4.0.0 aligned with net10.0
    // <PackageVersion Include="EricksonLopez.Result" Version="4.0.0" />
    using EricksonLopez.RateLimiting;
    using EricksonLopez.Result;

    Result<RateLimitLease> result = await limiter.AcquireAsync("tenant-1", 1, ct);
    ```

- **BC-001: Strict Precondition & Upper-Bound Validation Across Options, Builders, Registry, and DI Extensions (`RL-API-001`)**
  - **Component**: `RateLimiterOptions.SegmentsPerWindow` (`src/EricksonLopez.RateLimiting/RateLimiterOptions.cs:56-64`), `RedisRateLimiterOptions`, `RateLimiterPolicyBuilder`, `RateLimiterPolicyRegistry`, `RateLimitingServiceCollectionExtensions`
  - **Previous State**: `RateLimiterOptions.SegmentsPerWindow` had no upper bound (allowing `int.MaxValue` to trigger `OutOfMemoryException` during ring-buffer allocation), and policy registration / DI extensions did not eagerly reject null/whitespace policy names or unvalidated Redis option bounds.
  - **Current State**: `RateLimiterOptions.SegmentsPerWindow` enforces `ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10_000)` (`1 <= SegmentsPerWindow <= 10,000`), `RateLimiterPolicyBuilder` and `RateLimiterPolicyRegistry` throw `ArgumentException` on null/whitespace policy names, and `RedisRateLimiterOptions` validates `MaxPermits`, `WindowDuration`, and `KeyPrefix` eagerly at registration time.
  - **Impact**: Callers configuring `SegmentsPerWindow > 10_000` or registering policies with empty/whitespace names will now receive `ArgumentOutOfRangeException` or `ArgumentException` at startup.
  - **Migration**: Keep `SegmentsPerWindow` between `1` and `10,000` and supply non-empty policy names.
    ```csharp
    // Before: Permitted unbounded SegmentsPerWindow allowing OOM
    using EricksonLopez.RateLimiting;

    var options = new RateLimiterOptions { SegmentsPerWindow = int.MaxValue };

    // After: Enforces 1 <= SegmentsPerWindow <= 10,000
    using EricksonLopez.RateLimiting;

    var options = new RateLimiterOptions { SegmentsPerWindow = 60 };
    ```

- **BC-002: Atomic Child Lease Rollback in `CompositeRateLimiter` via `IRollbackableRateLimiter` (`RL-ALG-002`)**
  - **Component**: `CompositeRateLimiter` (`src/EricksonLopez.RateLimiting/CompositeRateLimiter.cs:54-68`), `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`
  - **Previous State**: When a `CompositeRateLimiter` combining multiple child limiters rejected a request at child limiter $k > 0$, only `IDisposable` concurrency leases from earlier child limiters ($0 \dots k-1$) were released; permits already deducted from earlier `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, or `TokenBucketRateLimiter` instances were permanently lost for the remainder of their window.
  - **Current State**: Introduced `IRollbackableRateLimiter.RollbackPermits(string key, int permits)` implemented across `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, and `CompositeRateLimiter`. When any child limiter rejects a request or throws, `CompositeRateLimiter` rolls back all permits deducted from earlier child limiters in reverse order.
  - **Impact**: Rejected composite requests no longer burn quota in earlier window/token-bucket stages.
  - **Migration**: No code changes required for standard limiters; custom `IRateLimiter` implementations participating in `CompositeRateLimiter` that consume time-window quota should implement `IRollbackableRateLimiter` if rollback is desired.
    ```csharp
    // Before: Child lease permit loss without rollback on later stage rejection
    using EricksonLopez.RateLimiting;

    var composite = new CompositeRateLimiter([limiter1, limiter2]);

    // After: Deducted permits rolled back atomically via IAsyncRollbackableRateLimiter / IRollbackableRateLimiter
    using EricksonLopez.RateLimiting;

    var composite = new CompositeRateLimiter([limiter1, limiter2]);
    ```

- **BC-003: `RateLimitingMiddleware` JSON-Escapes Rejection Payloads, Clamps `Retry-After` to `[1, int.MaxValue]`, and Guards `Response.HasStarted` (`RL-SEC-003`)**
  - **Component**: `RateLimitingMiddleware` (`src/EricksonLopez.RateLimiting.AspNetCore/RateLimitingMiddleware.cs:101-155`)
  - **Previous State**: `RateLimitingMiddleware` formatted error JSON payloads without `JsonEncodedText.Encode`, could emit `0`, negative, or overflowing `Retry-After` header integers, and attempted to mutate headers/status codes even when `context.Response.HasStarted` was `true`.
  - **Current State**: Encodes `code` and `error` fields via `JsonEncodedText.Encode`, clamps `Retry-After` header seconds to `[1, int.MaxValue]`, and checks `!context.Response.HasStarted` before writing headers or body payloads.
  - **Impact**: Special characters in custom error descriptions are now strictly JSON-escaped (`\uXXXX` / `\"`), and sub-second `Retry-After` durations always emit `Retry-After: 1` per RFC 9110.
  - **Migration**: Parse rejection bodies with a standard JSON parser rather than raw substring matching on unescaped characters.
    ```csharp
    // Before: Unescaped JSON rejection payload and unconstrained Retry-After
    using System;

    string retryHeader = response.Headers.RetryAfter.ToString(); // Could emit "0"

    // After: Escapes JSON via JsonEncodedText and clamps Retry-After to [1, int.MaxValue]
    using System.Text.Json;

    using JsonDocument doc = JsonDocument.Parse(responseBody);
    string? code = doc.RootElement.GetProperty("code").GetString();
    ```

- **BC-004: Redis Sliding Window & Token Bucket Lua Scripts Clamp Sub-Millisecond TTLs, Clamp `RemainingPermits >= 0`, and Skip Cold-Key Writes on Rejection (`RL-DIST-002`, `RL-DIST-003`)**
  - **Component**: `RedisSlidingWindowRateLimiter` (`src/EricksonLopez.RateLimiting.Redis/RedisSlidingWindowRateLimiter.cs:85-106`), `RedisTokenBucketRateLimiter` (`src/EricksonLopez.RateLimiting.Redis/RedisTokenBucketRateLimiter.cs`)
  - **Previous State**: Sub-millisecond window configurations truncated `ttl_ms` to `0` (causing `ERR invalid expire time in 'pexpire'` in Redis), multi-permit rejections on partially filled sliding windows returned negative `RemainingPermits`, and rejected multi-permit requests on cold keys still wrote state and `PEXPIRE` entries in Redis.
  - **Current State**: Clamps `ttl_ms = math.max(1, math.ceil(window_us / 1000))`, clamps rejected `RemainingPermits` via `math.max(0, remaining)`, and returns immediately without mutating Redis state when a request is rejected on a cold key.
  - **Impact**: Rejected multi-permit requests on `RedisSlidingWindowRateLimiter` now report `RemainingPermits >= 0` (never negative), and rejected cold-key requests no longer create keys in Redis.
  - **Migration**: Update any assertions expecting negative `RemainingPermits` on rejected multi-permit sliding window leases to expect `>= 0`.
    ```csharp
    // Before: Sub-millisecond window truncated TTL to 0 causing Redis error
    using System;
    using EricksonLopez.RateLimiting.Redis;

    var options = new RedisRateLimiterOptions { WindowDuration = TimeSpan.FromTicks(5000) };

    // After: Clamps TTL to at least 1 ms and clamps RemainingPermits >= 0
    using System;
    using EricksonLopez.RateLimiting.Redis;

    var options = new RedisRateLimiterOptions { WindowDuration = TimeSpan.FromSeconds(1) };
    ```

- **BC-005: Saturating `DateTimeOffset` Arithmetic on `ResetTime` Near `DateTimeOffset.MaxValue` (`RL-ALG-003`)**
  - **Component**: `DateTimeMath` (`src/EricksonLopez.RateLimiting/DateTimeMath.cs:11-16`), `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `TokenBucketPartition`
  - **Previous State**: Computing `now.Add(window)` or `now.AddSeconds(secondsToFull)` when `TimeProvider` returned a timestamp near `DateTimeOffset.MaxValue` or when `ReplenishmentPeriod` was very large threw an unhandled `ArgumentOutOfRangeException`.
  - **Current State**: Uses `DateTimeMath.AddTicksSaturating` and `DateTimeMath.AddSecondsSaturating`, clamping `ResetTime` to `DateTimeOffset.MaxValue` instead of throwing.
  - **Impact**: Callers testing with synthetic `TimeProvider` clocks at `DateTimeOffset.MaxValue` or multi-year replenishment windows now receive `ResetTime == DateTimeOffset.MaxValue` instead of `ArgumentOutOfRangeException`.
  - **Migration**: Check `lease.ResetTime == DateTimeOffset.MaxValue` when testing upper-bound clock scenarios.
    ```csharp
    // Before: Overflow arithmetic threw ArgumentOutOfRangeException near DateTimeOffset.MaxValue
    using System;
    using EricksonLopez.RateLimiting;
    using EricksonLopez.Result;

    Result<RateLimitLease> result = await limiter.AcquireAsync("key", 1, ct);

    // After: Saturating arithmetic clamps ResetTime to DateTimeOffset.MaxValue
    using System;
    using EricksonLopez.RateLimiting;
    using EricksonLopez.Result;

    Result<RateLimitLease> result = await limiter.AcquireAsync("key", 1, ct);
    bool atUpperBound = result.IsSuccess && result.Value.ResetTime == DateTimeOffset.MaxValue;
    ```

- **BC-006: Atomic Partition Retirement (`TryRetireIfIdle`) and Synchronized `MaxPartitions` Capacity Eviction (`RL-CONC-002`)**
  - **Component**: `FixedWindowRateLimiter` (`src/EricksonLopez.RateLimiting/FixedWindowRateLimiter.cs:94-99`), `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter`
  - **Previous State**: Concurrent partition eviction could remove an active partition while another thread was acquiring permits on it, allowing a fresh partition to be created for the same key and admitting up to $2\times$ `PermitLimit` during eviction races.
  - **Current State**: Partitions transition atomically to a retired state via `TryRetireIfIdle(now)` under the partition lock before dictionary removal, and threads encountering a retired partition retry acquisition against the live dictionary entry.
  - **Impact**: Strictly enforces `PermitLimit` without $2\times$ over-admission under high-contention eviction pressure, and evicts idle keys once `MaxPartitions` (`10,000` default) is reached.
  - **Migration**: Configure `RateLimiterOptions.MaxPartitions` (or `ConcurrencyRateLimiterOptions.MaxPartitions`) greater than or equal to peak concurrent active partition keys so active tenants are not prematurely evicted under high-cardinality traffic.
    ```csharp
    // Before: Concurrent partition eviction race could admit 2x PermitLimit
    using EricksonLopez.RateLimiting;

    var options = new RateLimiterOptions { PermitLimit = 100, MaxPartitions = 1_000 };

    // After: Atomic partition retirement via TryRetireIfIdle under partition lock
    using EricksonLopez.RateLimiting;

    var options = new RateLimiterOptions { PermitLimit = 100, MaxPartitions = 10_000 };
    ```

- **BC-007: Default Authenticated Partition Key Strategy (`V2AuthenticatedClaimsAndNormalizedIp`), Opt-In Policy Scoping, and Default `/health` Exclusion (`RL-SEC-004`)**
  - **Component**: `RateLimitingMiddlewareOptions` (`src/EricksonLopez.RateLimiting.AspNetCore/RateLimitingMiddlewareOptions.cs:19-79,191-227`), `PartitionKeyCompatibilityMode` (`src/EricksonLopez.RateLimiting.AspNetCore/PartitionKeyCompatibilityMode.cs`)
  - **Previous State**: Default partition keys relied solely on unnormalized `RemoteIpAddress?.ToString()` without authenticated claim isolation or delimiter escaping, and no path prefixes were excluded by default.
  - **Current State**: `RateLimitingMiddlewareOptions.KeyCompatibilityMode` defaults to `PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp` (authenticated claims + percent-escaping + `ClientIpNormalizer`), `ScopePartitionKeyToPolicyName` is opt-in (`false` by default), and `ExcludedPathPrefixes` defaults to `["/health"]`.
  - **Impact**: Default HTTP rate-limit partition keys isolate authenticated user/tenant claims and normalize IPs (producing distinct Redis and in-memory keys compared to `1.0.0`), and `/health` endpoints bypass rate limiting unless `ExcludedPathPrefixes` is cleared.
  - **Migration**: During rolling mixed-fleet upgrades (`1.0.0` + `2.0.0` sharing Redis), set `KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly` temporarily until all replicas run `2.0.0`, and clear `ExcludedPathPrefixes` if `/health` should be rate-limited. See [`docs/migration-v2.md`](docs/migration-v2.md).
    ```csharp
    // Before: Unnormalized IP-only key and no default path exclusions
    using EricksonLopez.RateLimiting.AspNetCore;

    services.AddHttpRateLimiting();

    // After: Restore V1 IP keys during rolling upgrade or clear ExcludedPathPrefixes if needed
    using System;
    using EricksonLopez.RateLimiting.AspNetCore;

    services.AddHttpRateLimiting(options =>
    {
        options.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly;
        options.ExcludedPathPrefixes = Array.Empty<string>();
    });
    ```

- **BC-008: Pure `.NET 10 LTS` (`net10.0`) Runtime Floor, `System.Threading.Lock`, and `RateLimitingMetrics.MeterVersion` `2.0.0`**
  - **Component**: All 3 packages (`Directory.Build.props:26-29`, `src/EricksonLopez.RateLimiting/RateLimitingMetrics.cs:21`)
  - **Previous State**: Multi-targeted `net8.0`, `net9.0`, and `net10.0`, and `RateLimitingMetrics.MeterVersion` was `"1.0.0"`.
  - **Current State**: Consolidated runtime target framework exclusively onto `.NET 10 LTS` (`net10.0`) with C# 14 (`LangVersion = 14.0`), `AnalysisLevel = 10.0-recommended`, native `System.Threading.Lock`, `Convert.ToHexStringLower`, BCL `Guid.CreateVersion7`, and `RateLimitingMetrics.MeterVersion = "2.0.0"`.
  - **Impact**: Compile-time and binary breaking change: projects targeting EOL `net8.0` or `net9.0` fail NuGet restore (`NU1202`), and consumers filtering OpenTelemetry meters by exact `MeterVersion == "1.0.0"` must match `"2.0.0"`.
  - **Migration**: Upgrade consuming projects to `<TargetFramework>net10.0</TargetFramework>` and update any OpenTelemetry meter version filters from `"1.0.0"` to `RateLimitingMetrics.MeterVersion` (`"2.0.0"`).
    ```csharp
    // Before: Multi-targeted net8.0/net9.0 consumer and hard-coded MeterVersion "1.0.0"
    // <TargetFrameworks>net8.0;net9.0;net10.0</TargetFrameworks>
    using EricksonLopez.RateLimiting;

    bool matches = instrument.Meter.Version == "1.0.0";

    // After: Pure net10.0 target framework and RateLimitingMetrics.MeterVersion constant
    // <TargetFramework>net10.0</TargetFramework>
    using EricksonLopez.RateLimiting;

    bool matches = instrument.Meter.Version == RateLimitingMetrics.MeterVersion;
    ```

- **BC-009: Removal of Implicit `IConnectionMultiplexer` DI Singleton Registration in Redis Extensions**
  - **Component**: `RateLimitingRedisServiceCollectionExtensions` (`src/EricksonLopez.RateLimiting.Redis/RateLimitingRedisServiceCollectionExtensions.cs:23-54,100-137`)
  - **Previous State**: `AddRedisRateLimiting(services, configure)` and `AddRedisTokenBucketRateLimiting(services, configure)` implicitly registered a shared `IConnectionMultiplexer` singleton in `IServiceCollection` via `TryAddSingleton` using synchronous `ConnectionMultiplexer.Connect(...)`.
  - **Current State**: When no user-supplied `IConnectionMultiplexer` is already registered in `IServiceCollection`, both methods instantiate an isolated, asynchronously initialized `ResilientRedisConnectionProvider` per limiter without registering `IConnectionMultiplexer` into DI.
  - **Impact**: Configuration/DI breaking change: applications calling `serviceProvider.GetRequiredService<IConnectionMultiplexer>()` after `AddRedisRateLimiting(configure)` without registering their own multiplexer throw `InvalidOperationException`.
  - **Migration**: Register `IConnectionMultiplexer` explicitly in `IServiceCollection` before calling `AddRedisRateLimiting` or pass an existing `IConnectionMultiplexer` instance to the overload accepting `connectionMultiplexer`.
    ```csharp
    // Before: Relied on AddRedisRateLimiting to register IConnectionMultiplexer in DI
    using EricksonLopez.RateLimiting.Redis;
    using StackExchange.Redis;

    services.AddRedisRateLimiting(o => o.Configuration = "localhost:6379");
    // sp.GetRequiredService<IConnectionMultiplexer>() resolved the implicit singleton in v1.0.0

    // After: Register IConnectionMultiplexer explicitly or pass it directly
    using EricksonLopez.RateLimiting.Redis;
    using StackExchange.Redis;

    IConnectionMultiplexer mux = ConnectionMultiplexer.Connect("localhost:6379");
    services.AddSingleton(mux);
    services.AddRedisRateLimiting(mux, o => o.KeyPrefix = "rl:");
    ```

### Fixed
- **Neutralized Composite Permit Leakage & Added Distributed Async Rollback (`RL-ALG-002`, `RATELIMIT-COMP-001..004`)**: Introduced `IAsyncRollbackableRateLimiter` and `RateLimitRollbackToken` across all in-memory and Redis limiters (`RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`) with epoch/segment-matched compensation and exception isolation in `CompositeRateLimiter`.
- **Exact `Int128` Rational Math & True `RemainingPermits` on Rejection (`RATELIMIT-MATH-001..007`, `RATELIMIT-ARCH-004`)**: Eliminated integer tick-division shrinkage in `SlidingWindowPartition`, eliminated IEEE-754 sub-ULP absorption and artificial `86400s` `RetryAfter` capping in `TokenBucketPartition`, hardened `DateTimeMath` against `NaN`/`Infinity`, and preserved exact `RemainingPermits` on weighted rejections.
- **Zero-Allocation `ISynchronousRateLimiter.TryAcquire` Fast Path (`RATELIMIT-PERF-001..004`)**: Added `ISynchronousRateLimiter` implemented across `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, and `ConcurrencyRateLimiter` (`0 B` steady-state heap allocation) and wired into `RateLimitingMiddleware`.
- **Redis Lua 5.1 Precision, `REDIS TIME` Clock Sync & Resilient Isolated Multiplexers (`RATELIMIT-LUA-001..004`, `RATELIMIT-CLOCK-002`, `RATELIMIT-REDIS-001..005`)**: Eliminated Lua 5.1 `%.14g` timestamp truncation via `string.format('%.0f', ...)`, clamped `ttl_ms` prior to `HSET`, defaulted to authoritative `redis.call('TIME')` timestamps, bounded `MaxPermits <= 100,000`, and introduced `ResilientRedisConnectionProvider` eliminating synchronous DI connection crashes and `TryAddSingleton<IConnectionMultiplexer>` cross-subsystem collisions.
- **Defensive Lockout Memory Isolation, Hard OOM Cap & Security Hardening (`RATELIMIT-LOCKOUT-001..008`, `RATELIMIT-SEC-001..003`, `RATELIMIT-IPPATH-001..004`, `RATELIMIT-HTTP-001..004`)**: Isolated `ip:` and `dev:` tracking pools with bounded OOM eviction and true sliding windows in `InMemoryDefensiveLockoutStore`, enforced unconditional SHA-256 hashing of `Device-Token` headers, sanitized HTTP `503` responses (CWE-209), canonicalized paths against dot-segment traversal in `PathPrefixMatcher`, percent-escaped claim delimiters in `ResolveDefaultPartitionKey`, rejected octal IPv4 and non-link-local `%zone` suffixes in `ClientIpNormalizer`, unified `IOptions<T>` across Core/AspNetCore/Redis, and replaced reflection-based `UseMiddleware` registration.
- **Supply Chain, Strong-Naming & Quality Gate Hardening (`RATELIMIT-CICD-001..005`, `RATELIMIT-TEST-001`, `RATELIMIT-OTEL-001`)**: Replaced committed private SNK blob with public-only `PublicSign` key, enabled `NuGetAudit` (`low`/`all`), removed `*Record*` Stryker anti-gaming wildcard, hardened `verify-compliance.ps1`, `verify-mutation-gate.js`, and `verify-benchmark-gate.ps1`, and synchronized `RateLimitingMetrics.MeterVersion` to `"2.0.0"`.

## [1.0.0] - 2026-09-22

Initial release of the `EricksonLopez.RateLimiting` ecosystem for .NET.

### Added

#### `EricksonLopez.RateLimiting` (Core)
- **`IRateLimiter` contract**: Core interface `Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)` defining thread-safe permit acquisition.
- **`RateLimitLease` record struct**: Zero-allocation `readonly record struct` carrying `IsAcquired`, `RemainingPermits`, `RetryAfter?`, `ResetTime?`, `DisposeAction?`, and `Limit?`. Implements `IDisposable` with zero heap allocation to release concurrency permits deterministically. Supports tuple deconstruction (`Deconstruct`).
- **`RateLimiterOptions`**: Parameter configuration for discrete window limiters (`PermitLimit`, `Window`, `SegmentsPerWindow`, `MaxPartitions`) with strict precondition validation guards (`ArgumentOutOfRangeException`).
- **Sliding Window limiter** (`SlidingWindowRateLimiter`, `SlidingWindowPartition`): Segmented circular ring-buffer smoothing burst traffic and preventing 2x boundary spikes.
- **Token Bucket limiter** (`TokenBucketRateLimiter`, `TokenBucketPartition`): Continuous replenishment rate limiter using fractional double precision arithmetic based on elapsed seconds.
- **Fixed Window limiter** (`FixedWindowRateLimiter`, `FixedWindowPartition`): High-throughput discrete counter algorithm for calendar-aligned quotas.
- **Concurrency limiter** (`ConcurrencyRateLimiter`, `ConcurrencyRateLimiterOptions`, `ConcurrencyPartition`): Restricts concurrent in-flight executions per partition key via lock-free `Interlocked.CompareExchange`. Rejects immediately when capacity is reached (zero queueing, bounded latency).
- **Composite multi-interval limiter** (`CompositeRateLimiter`): Sequential AND-logic evaluation across child limiters with automatic rollback on rejection and aggregate metadata (`min(RemainingPermits)`, `max(ResetTime)`).
- **Named Policy Registry** (`IRateLimiterPolicyRegistry`, `RateLimiterPolicyRegistry`, `IRateLimiterPolicy`, `RateLimiterPolicy`): Thread-safe `ConcurrentDictionary`-backed registry supporting case-insensitive ordinal lookup and fallback default limiter.
- **Fluent Policy Builder** (`RateLimiterPolicyBuilder`): Fluent configuration API (`AddFixedWindow`, `AddSlidingWindow`, `AddTokenBucket`, `AddConcurrency`, `AddComposite`, `AddPolicy`, `SetDefaultPolicy`) with optional `TimeProvider` injection for deterministic unit testing.
- **OpenTelemetry metrics** (`RateLimitingMetrics`): Native `System.Diagnostics.Metrics.Meter` instrumentation emitting `rate_limit.requests.total` (counter) and `rate_limit.lease.duration` (histogram) with zero heap allocation using `TagList` structs passed by `in` reference.
- **Error Code Constants** (`RateLimitingErrorCodes`): Public static class providing string constants (`ConnectionFailedCode`) for type-safe pattern matching in failure callbacks.
- **Dependency Injection extensions** (`RateLimitingServiceCollectionExtensions`): Extension methods (`AddSlidingWindowRateLimiter`, `AddTokenBucketRateLimiter`, `AddFixedWindowRateLimiter`, `AddConcurrencyRateLimiter`, `AddCompositeRateLimiter`).

#### `EricksonLopez.RateLimiting.AspNetCore`
- **`RateLimitingMiddleware`**: ASP.NET Core middleware executing policy evaluation, injecting standard `X-RateLimit-*` response headers (`X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, `Retry-After`), and managing the deterministic `using var lease` lifecycle.
- **`RateLimitingMiddlewareOptions`**: Middleware configuration options for `PartitionKeyResolver`, `PermitCost`, `FailClosed` (503 Service Unavailable), `OnRejected` (custom ProblemDetails RFC 7807), and `OnRedisFailure`.
- **Named Policies & Endpoint Routing**: `[EnableRateLimiting(policyName)]` and `[DisableRateLimiting]` attributes; `.RequireDistributedRateLimiting(policyName)` and `.DisableDistributedRateLimiting()` Minimal API endpoint convention builder extensions.
- **Fluent Middleware DI**: `AddRateLimiting(Action<RateLimiterPolicyBuilder>, Action<RateLimitingMiddlewareOptions>?)` and `UseHttpRateLimiting()` application pipeline builder extensions.

#### `EricksonLopez.RateLimiting.Redis`
- **Redis Sliding Window** (`RedisSlidingWindowRateLimiter`, `RedisRateLimiterOptions`): Distributed sliding window rate limiter executing an atomic Lua script over Redis Sorted Sets (ZSET) in a single round-trip with microsecond-exact `Retry-After` calculation.
- **Redis Token Bucket** (`RedisTokenBucketRateLimiter`, `RedisTokenBucketRateLimiterOptions`): Distributed token bucket executing an atomic Lua script over Redis Hashes with fractional double replenishment and self-pruning `PEXPIRE` TTL.
- **Dependency Injection extensions** (`RateLimitingRedisServiceCollectionExtensions`): Overloads for `AddRedisRateLimiting` and `AddRedisTokenBucketRateLimiting` supporting connection strings or pre-existing `IConnectionMultiplexer` singletons.

#### Security & Hardening
- **Neutralized Redis Sliding Window Collision Bypass (CRITICAL - CWE-362)**: Injected unique cryptographically unforgeable GUID salt (`ARGV[6]`) into the Lua ZSET member constructor, preventing identical-millisecond concurrent requests from collapsing into duplicate members.
- **Neutralized Concurrency Limiter Double-Disposal Exploit (HIGH - CWE-675)**: Wrapped lease disposal in an atomic `OneShotDisposer` with `Interlocked.Exchange(ref _disposed, 1) == 0` preventing active permits from being released multiple times.
- **Neutralized Integer Wrap-Around Quota Bypass (HIGH - CWE-190)**: Replaced naive additions with overflow-safe bounds checks (`permits <= limit && count <= limit - permits`) across `FixedWindowPartition`, `SlidingWindowPartition`, and `ConcurrencyPartition`.
- **Neutralized Memory Exhaustion DoS (HIGH - CWE-770)**: Implemented bounded partition collections via `MaxPartitions` (default: 10,000) and periodic idle partition pruning (`IsIdle`) across all in-memory limiters.
- **Resilient Redis Network Fault Interception (MEDIUM - CWE-703)**: Broadened catch filters in `RedisSlidingWindowRateLimiter` and `RedisTokenBucketRateLimiter` to capture `TimeoutException`, `SocketException`, `ObjectDisposedException`, and `InvalidCastException` gracefully.
- **CancellationToken Enforcement (MEDIUM - CWE-400)**: Enforced early cancellation token evaluation (`cancellationToken.ThrowIfCancellationRequested()`) at method entry points across all `IRateLimiter` implementations.
- **IETF RFC 9651 Quota Reporting (MEDIUM - Standards Compliance)**: Enhanced `RateLimitLease` with `int? Limit` and updated `RateLimitingMiddleware` to format `X-RateLimit-Limit` using the policy quota instead of single-request permit cost.
- **Lua Command Modernization & Zero-Guard (LOW - CWE-369)**: Migrated Redis Token Bucket script from deprecated `HMSET` to `HSET` and clamped arithmetic to eliminate division-by-zero crashes on zero replenishment durations.

#### Quality & Architecture Verification
- **Native AOT & Trimming Compatibility**: Fully certified with `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`. Dedicated Native AOT smoke test project (`EricksonLopez.RateLimiting.AotSmokeTest`) and CI workflow (`aot-smoke-test.yml`).
- **Strong-Named Assemblies**: Signed with official strong naming key (`EricksonLopez.snk`, `PublicKeyToken=f3a287785b2818a1`).
- **Multi-Targeting**: Simultaneous first-class target framework support across `.NET 10` (Modern LTS), `.NET 9` (STS), and `.NET 8` (Enterprise LTS).
- **Adversarial Security Test Suites**: Comprehensive test suites (`AdversarialTests.cs`, `AspNetCoreAdversarialTests.cs`, `RedisAdversarialTests.cs`) simulating Red Team attacks, integer overflow bypasses, and distributed collisions.
- **Mathematical Invariant & Property Tests**: Property-based validation in `InvariantMathematicalTests.cs` verifying the 6 formal rate limiting mathematical invariants.
- **Chaos Engineering & Fault Injection**: Full verification of Fail-Open and Fail-Closed modes under simulated Redis outages, connection drops, and socket resets.
- **Quality Gates & Governance**: Automated weekly dependency monitoring via Dependabot, Codecov integration with 95% target threshold, Stryker mutation testing quality gate, and BenchmarkDotNet regression gating.

[Unreleased]: https://github.com/ericksonlopezf/dotnet-ratelimiting/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/ericksonlopezf/dotnet-ratelimiting/compare/v1.0.0...v2.0.0
[1.0.0]: https://github.com/ericksonlopezf/dotnet-ratelimiting/releases/tag/v1.0.0
