# NuGet Packages, Public API Surface & Compatibility Matrix

## 1. Overview & Ecosystem Architecture

`EricksonLopez.RateLimiting` is partitioned into three decoupled NuGet packages adhering to strict single responsibility, zero circular dependencies, and complete Native AOT compatibility.

```mermaid
flowchart TD
    Core["EricksonLopez.RateLimiting (Tier 0 Core)"]
    AspNetCore["EricksonLopez.RateLimiting.AspNetCore (Tier 1 HTTP)"]
    Redis["EricksonLopez.RateLimiting.Redis (Tier 1 Distributed)"]

    ResultPkg["EricksonLopez.Result (External)"] --> Core
    MSLogging["Microsoft.Extensions.Logging.Abstractions"] --> Core
    MSDI["Microsoft.Extensions.DependencyInjection.Abstractions"] --> Core

    Core --> AspNetCore
    Core --> Redis

    StackExchangeRedis["StackExchange.Redis"] --> Redis
    MSOptions["Microsoft.Extensions.Options"] --> Redis
    AspNetCoreApp["Microsoft.AspNetCore.App (FrameworkReference)"] --> AspNetCore
```

---

## 2. Published Package Matrix

| Package Identifier | Target Framework | Packable | Current Version | Output Artifacts |
|---|---|:---:|:---:|---|
| **`EricksonLopez.RateLimiting`** | `net10.0` | ✅ `true` | `2.0.0` | `.nupkg`, `.snupkg` |
| **`EricksonLopez.RateLimiting.AspNetCore`** | `net10.0` | ✅ `true` | `2.0.0` | `.nupkg`, `.snupkg` |
| **`EricksonLopez.RateLimiting.Redis`** | `net10.0` | ✅ `true` | `2.0.0` | `.nupkg`, `.snupkg` |

---

## 3. Central Package Management (CPM) Reference

All external dependency versions are centrally governed in [`Directory.Packages.props`](../Directory.Packages.props) with `<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>`:

| Dependency Package | Centrally Pinned Version | Consuming Projects | Purpose |
|---|:---:|---|---|
| `Microsoft.SourceLink.GitHub` | `10.0.401` | Global (`Directory.Build.props`) | Git commit SourceLink embedding |
| `EricksonLopez.Result` | `4.0.0` | Core, Redis | Railway-oriented error handling |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | `10.0.12` | Core, Redis | DI service registration abstractions |
| `Microsoft.Extensions.DependencyInjection` | `10.0.12` | Tests, Samples | DI container implementation |
| `Microsoft.Extensions.Logging.Abstractions` | `10.0.12` | Core, Redis | High-performance logging interfaces |
| `Microsoft.Extensions.Logging` | `10.0.12` | Samples | Logging implementation |
| `Microsoft.Extensions.Options` | `10.0.12` | Core, Redis | Strongly typed options pattern |
| `Microsoft.Extensions.TimeProvider.Testing` | `10.10.0` | Tests | `FakeTimeProvider` testability |
| `StackExchange.Redis` | `3.3.1` | Redis | Distributed Redis Lua script execution |
| `System.Threading.RateLimiting` | `10.0.12` | Benchmarks | BCL baseline comparison |
| `Microsoft.NET.Test.Sdk` | `18.10.1` | Tests | Test runner host |
| `Testcontainers.Redis` | `4.15.0` | Tests | Live Docker Redis integration tests |
| `xunit` | `2.9.3` | Tests | Unit & adversarial testing framework |
| `xunit.runner.visualstudio` | `4.0.0` | Tests | Test runner adapter |
| `AwesomeAssertions` | `9.6.0` | Tests | Fluent assertions library |
| `NSubstitute` | `6.2.0` | Tests | Mocking framework |
| `coverlet.collector` | `10.0.1` | Tests | Cross-platform code coverage collection |
| `BenchmarkDotNet` | `0.15.8` | Benchmarks | Memory and latency micro-benchmarking |

---

## 4. Public API Surface Reference (v2.0.0 — 43 Public Types)

For complete signatures, 5-column parameter tables, exception contracts, and compilable examples, see [`docs/api-reference.md`](api-reference.md) and [`docs/showcase/api-inventory.md`](showcase/api-inventory.md).

### 4.1. `EricksonLopez.RateLimiting` (Core — 25 Public Types)

| Type (`EricksonLopez.RateLimiting` / `.Policies`) | Kind | Key Public Contract (v2.0.0) |
|---|---|---|
| `IRateLimiter` | Interface | `Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)` |
| `ISynchronousRateLimiter` | Interface (`: IRateLimiter`) | `bool TryAcquire(string key, int permits, out RateLimitLease lease)` (`0 B` sync fast path) |
| `IAsyncRollbackableRateLimiter` | Interface (`: IRateLimiter`) | `ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(...)`; `ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default)` |
| `RateLimitLease` | `readonly record struct : IDisposable` | Primary ctor `(bool IsAcquired, int RemainingPermits, TimeSpan? RetryAfter = null, DateTimeOffset? ResetTime = null, Action? DisposeAction = null, int? Limit = null)`, 2 additional ctors, 2 `Deconstruct` overloads, 4 `Successful(...)` overloads, 2 `Rejected(...)` overloads (`3-arg` & `4-arg` with `remainingPermits`), `Dispose()` |
| `RateLimitRollbackToken` | `readonly record struct` | `(string Key, int Permits, long EpochIndex, string? OperationId = null)` |
| `RateLimitingErrorCodes` | Static class | `ConnectionFailedCode = "RateLimit.Redis.ConnectionFailed"` |
| `RateLimiterOptions` | Sealed class | `PermitLimit` (`100`), `Window` (`1m`), `SegmentsPerWindow` (`6`, `1..10_000`), `MaxPartitions` (`10_000`) |
| `ConcurrencyRateLimiterOptions` | Sealed class | `PermitLimit` (`10`), `MaxPartitions` (`10_000`) |
| `FixedWindowRateLimiter` | Sealed class | Implements `ISynchronousRateLimiter`, `IAsyncRollbackableRateLimiter`; ctor `(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)` |
| `SlidingWindowRateLimiter` | Sealed class | Implements `ISynchronousRateLimiter`, `IAsyncRollbackableRateLimiter`; ctor `(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)` |
| `TokenBucketRateLimiter` | Sealed class | Implements `ISynchronousRateLimiter`, `IAsyncRollbackableRateLimiter`; ctor `(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)` |
| `ConcurrencyRateLimiter` | Sealed class | Implements `ISynchronousRateLimiter`; ctor `(ConcurrencyRateLimiterOptions? options = null)` |
| `CompositeRateLimiter` | Sealed class | Implements `IRateLimiter`, `IAsyncRollbackableRateLimiter`; `IReadOnlyList<IRateLimiter> Limiters`; ctors `(IEnumerable<IRateLimiter>)`, `(params IRateLimiter[])` |
| `ClientIpNormalizer` | Static class | `UnknownAddress = "unknown"`; `Normalize(IPAddress? address, string fallback = UnknownAddress)`; `Normalize(string? endpointOrPeer, string fallback = UnknownAddress)` |
| `DefensiveLockoutOptions` | Sealed class | `Enabled` (`true`), `MaxFailedAttempts` (`10`), `FailureWindow` (`5m`), `LockoutDuration` (`15m`), `ExcludedPathPrefixes` (`["/health"]`), `FailClosedOnStoreError` (`false`), `MonitoredPathSegments` (`["/auth/"]`), `DeviceTokenHeaderName` (`"Device-Token"`), `MaxDeviceTokenLength` (`256`), `MaxTrackedKeys` (`50_000` per pool) |
| `LockoutStatus` | `readonly record struct` | `(bool IsLockedOut, TimeSpan RetryAfter, long FailureCount)`; `Allowed(long failureCount = 0)`, `Locked(TimeSpan retryAfter, long failureCount)` |
| `IDefensiveLockoutStore` | Interface | `CheckLockoutAsync`, `RecordFailureAsync`, `ResetAsync` |
| `InMemoryDefensiveLockoutStore` | Sealed class | Implements `IDefensiveLockoutStore`; ctor `(DefensiveLockoutOptions? options = null, TimeProvider? timeProvider = null)` |
| `RateLimitingMetrics` | Static class | `MeterName = "EricksonLopez.RateLimiting"`, `MeterVersion = "2.0.0"`, `RequestsTotal`, `LeaseDuration`, `StartTimestamp()`, `RecordElapsed(...)`, `RecordRequest(...)` |
| `RateLimitingServiceCollectionExtensions` | Static class | `AddSlidingWindowRateLimiter`, `AddTokenBucketRateLimiter`, `AddFixedWindowRateLimiter`, `AddConcurrencyRateLimiter` (all `Action<...>? configure = null`), `AddCompositeRateLimiter(params IRateLimiter[])`, `AddInMemoryDefensiveLockout(Action<DefensiveLockoutOptions>? configure = null)` |
| `IRateLimiterPolicy` | Interface | `string Name { get; }`, `IRateLimiter Limiter { get; }` |
| `RateLimiterPolicy` | Sealed class (`: IRateLimiterPolicy`) | `RateLimiterPolicy(string name, IRateLimiter limiter)` |
| `IRateLimiterPolicyRegistry` | Interface | `IRateLimiter? DefaultLimiter { get; set; }`, `void Register(string name, IRateLimiter limiter)`, `IRateLimiter? GetPolicy(string name)` |
| `RateLimiterPolicyRegistry` | Sealed class (`: IRateLimiterPolicyRegistry`) | Case-insensitive `ConcurrentDictionary` registry with `Volatile` `DefaultLimiter` |
| `RateLimiterPolicyBuilder` | Sealed class | `AddFixedWindow`, `AddSlidingWindow`, `AddTokenBucket`, `AddConcurrency`, `AddComposite`, `AddPolicy`, `SetDefaultPolicy(IRateLimiter)`, `SetDefaultPolicy(string)`, `Build()` |

### 4.2. `EricksonLopez.RateLimiting.AspNetCore` (11 Public Types)

| Type (`EricksonLopez.RateLimiting.AspNetCore`) | Kind | Key Public Contract (v2.0.0) |
|---|---|---|
| `PartitionKeyCompatibilityMode` | Enum | `V2AuthenticatedClaimsAndNormalizedIp = 0`, `V1LegacyRemoteIpOnly = 1` |
| `RateLimitingMiddlewareOptions` | Sealed class | `PartitionKeyResolver`, `PolicyPartitionKeyResolvers`, `ScopePartitionKeyToPolicyName`, `KeyCompatibilityMode`, `ExcludedPathPrefixes`, `TenantClaimTypes`, `UserClaimTypes`, `PermitCost`, `FailClosed`, `OnRejected`, `OnInfrastructureFailure`, `OnRedisFailure` (alias), `ResolveDefaultPartitionKey(HttpContext)` |
| `RateLimitingHeaders` | Static class | `Limit = "X-RateLimit-Limit"`, `Remaining = "X-RateLimit-Remaining"`, `Reset = "X-RateLimit-Reset"`, `RetryAfter = "Retry-After"` |
| `IEnableRateLimitingMetadata` | Interface | `string PolicyName { get; }` |
| `IDisableRateLimitingMetadata` | Interface | Marker metadata interface |
| `EnableRateLimitingAttribute` | Sealed class (`Attribute, IEnableRateLimitingMetadata`) | `EnableRateLimitingAttribute(string policyName)` |
| `DisableRateLimitingAttribute` | Sealed class (`Attribute, IDisableRateLimitingMetadata`) | Endpoint opt-out attribute |
| `EndpointRateLimitingExtensions` | Static class | `RequireRateLimiting`, `DisableRateLimiting`, `RequireDistributedRateLimiting`, `DisableDistributedRateLimiting` |
| `RateLimitingMiddleware` | Sealed class | `InvokeAsync(HttpContext context, IRateLimiter? rateLimiter = null, IRateLimiterPolicyRegistry? policyRegistry = null)` |
| `DefensiveLockoutMiddleware` | Sealed class | `InvokeAsync(HttpContext context, IDefensiveLockoutStore? lockoutStore = null)` |
| `RateLimitingAspNetCoreExtensions` | Static class | `AddHttpRateLimiting(configure = null)`, `AddRateLimiting(configure, configureMiddleware = null)`, `UseHttpRateLimiting()`, `AddDefensiveLockout(configure = null)`, `UseDefensiveLockout()` |

### 4.3. `EricksonLopez.RateLimiting.Redis` (7 Public Types)

| Type (`EricksonLopez.RateLimiting.Redis`) | Kind | Key Public Contract (v2.0.0) |
|---|---|---|
| `RedisRateLimiterOptions` | Sealed class | `MaxSupportedPermits = 100_000`, `Configuration`, `KeyPrefix` (`"rl:"`), `WindowDuration` (`1m`), `MaxPermits` (`100`), `Database` (`0..15`) |
| `RedisTokenBucketRateLimiterOptions` | Sealed class | `Configuration`, `KeyPrefix` (`"rl:tb:"`), `TokenLimit` (`100`), `TokensPerPeriod` (`10`), `ReplenishmentPeriod` (`1s`), `Database` (`0..15`) |
| `RedisDefensiveLockoutOptions` | Sealed class | `Configuration`, `KeyPrefix` (`"rl:lockout:"`, rejects `{`/`}`), `Database` (`0..15`) |
| `RedisSlidingWindowRateLimiter` | Sealed class | Implements `IAsyncRollbackableRateLimiter`, `IAsyncDisposable`; ctors `(IConnectionMultiplexer, IOptions<RedisRateLimiterOptions>, ILogger<...>)` and `(..., TimeProvider?)` |
| `RedisTokenBucketRateLimiter` | Sealed class | Implements `IAsyncRollbackableRateLimiter`, `IAsyncDisposable`; ctors `(IConnectionMultiplexer, IOptions<RedisTokenBucketRateLimiterOptions>, ILogger<...>)` and `(..., TimeProvider?)` |
| `RedisDefensiveLockoutStore` | Sealed class | Implements `IDefensiveLockoutStore`, `IAsyncDisposable`; ctor `(IConnectionMultiplexer, IOptions<DefensiveLockoutOptions>, IOptions<RedisDefensiveLockoutOptions>, ILogger<...>, TimeProvider? = null)` |
| `RateLimitingRedisServiceCollectionExtensions` | Static class | `AddRedisRateLimiting` (2 overloads), `AddRedisTokenBucketRateLimiting` (2 overloads), `AddRedisDefensiveLockout` (2 overloads) |

---

## 5. Compatibility Matrix

| Runtime / Platform | `EricksonLopez.RateLimiting` | `EricksonLopez.RateLimiting.AspNetCore` | `EricksonLopez.RateLimiting.Redis` |
|---|:---:|:---:|:---:|
| **.NET 10 (LTS)** | ✅ Fully Supported | ✅ Fully Supported | ✅ Fully Supported |
| **Native AOT** | ✅ 100% Certified | ✅ 100% Certified | ✅ 100% Certified |
| **Assembly Trimming** | ✅ Trim-Safe | ✅ Trim-Safe | ✅ Trim-Safe |
| **Linux (x64, arm64)** | ✅ Supported | ✅ Supported | ✅ Supported |
| **Windows (x64, arm64)** | ✅ Supported | ✅ Supported | ✅ Supported |
| **macOS (x64, arm64)** | ✅ Supported | ✅ Supported | ✅ Supported |

> [!NOTE]
> Native AOT compatibility is certified via continuous automated compilation and execution of `tests/EricksonLopez.RateLimiting.AotSmokeTest` in [`.github/workflows/aot-smoke-test.yml`](../.github/workflows/aot-smoke-test.yml).

---

## 6. Runnable Samples Catalog

The repository provides the comprehensive 12-level progressive showcase application:

1. **[`EricksonLopez.RateLimiting.Showcase`](../samples/EricksonLopez.RateLimiting.Showcase)**: Full 12-level executable reference (`Level00_Conceptual` through `Level11_ComprehensiveApiCoverage`) demonstrating all in-memory algorithms, `ISynchronousRateLimiter`, `CompositeRateLimiter` rollback, named policies, `ClientIpNormalizer`, `DefensiveLockoutMiddleware`, Fail-Open degradation, Redis Lua coordination, and OpenTelemetry metrics.
