# Technical API Reference — `EricksonLopez.RateLimiting`

Authoritative Microsoft Learn style reference for the public API surface across `EricksonLopez.RateLimiting`, `EricksonLopez.RateLimiting.AspNetCore`, and `EricksonLopez.RateLimiting.Redis`.

---

## `EricksonLopez.RateLimiting.IRateLimiter.AcquireAsync`

### 1. Signature
```csharp
Task<Result<RateLimitLease>> AcquireAsync(
    string key,
    int permits = 1,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `key` | `string` | Partition identifier used to isolate rate-limit quotas. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `permits` | `int` | Number of permits to acquire atomically. | Must be `>= 1` (throws `ArgumentOutOfRangeException`). | `1` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked before acquisition and propagated to Redis I/O. | Throws `OperationCanceledException` if canceled before completion. | `default` |

### 3. Returns
`Task<Result<RateLimitLease>>`: Returns `Result.Success(lease)` when evaluation completes (`lease.IsAcquired` indicates whether permits were granted), or `Result.Failure(Error)` on distributed transport failure.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException` (`key` is `null`), `ArgumentOutOfRangeException` (`permits < 1`), `OperationCanceledException` (token cancelled).
- Expected operational failures: Redis network/timeout/serialization faults return `Result.Failure(Error)` with `RateLimitingErrorCodes.ConnectionFailedCode`.

### 5. Remarks
All implementations are thread-safe. In-memory limiters complete synchronously via `Task.FromResult`. Dispose returned `RateLimitLease` values whenever using `ConcurrencyRateLimiter` or `CompositeRateLimiter`.

### 6. Basic Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

IRateLimiter limiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10 });
var result = await limiter.AcquireAsync("client:192.0.2.10", permits: 1);
if (result.IsSuccess && result.Value.IsAcquired)
{
    Console.WriteLine($"Remaining: {result.Value.RemainingPermits}");
}
```

### 7. Advanced Example
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
IRateLimiter limiter = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50, SegmentsPerWindow = 6 });
var result = await limiter.AcquireAsync("tenant:acme", permits: 5, cts.Token);

if (result.IsFailure)
{
    Console.WriteLine($"Degraded: {result.Error.Code}");
    return;
}

using var lease = result.Value;
Console.WriteLine(lease.IsAcquired ? "Allowed" : $"Retry after {lease.RetryAfter}");
```

### 8. Best Practices
- Always wrap acquired leases in `using var lease = result.Value;` so concurrency slots are never leaked.

### 9. Performance Profile
$O(1)$ per-partition lookup in-memory (`144 B` async `Task<Result<RateLimitLease>>` state machine); single-round-trip atomic Lua `EVAL` in Redis.

### 10. Common Errors
- Passing `permits <= 0` throws `ArgumentOutOfRangeException`.

### 11. When to Use
Any asynchronous boundary (`IRateLimiter` DI injection, Redis limiters, ASP.NET Core handlers).

### 12. When NOT to Use
Latency-critical synchronous in-memory loops where `ISynchronousRateLimiter.TryAcquire` eliminates `Task` allocation.

---

## `EricksonLopez.RateLimiting.ISynchronousRateLimiter.TryAcquire`

### 1. Signature
```csharp
bool TryAcquire(string key, int permits, out RateLimitLease lease);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `key` | `string` | Partition identifier used to isolate rate-limit quotas. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `permits` | `int` | Number of permits requested synchronously. | Must be `>= 1` (throws `ArgumentOutOfRangeException`). | None (Required) |
| `lease` | `out RateLimitLease` | Output parameter receiving the evaluated `RateLimitLease` value type. | Assigned on return (`IsAcquired` indicates grant/reject; dispose concurrency leases via `using (lease)`). | Output parameter |

### 3. Returns
`bool`: `true` if `lease.IsAcquired` is `true`; otherwise `false`.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException` (`key` is `null`), `ArgumentOutOfRangeException` (`permits < 1`).
- Never produces `Result.Failure` because all implementations are local CPU-bound in-memory engines.

### 5. Remarks
Implemented by `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, and `ConcurrencyRateLimiter`. `RateLimitingMiddleware` automatically dispatches to `TryAcquire` whenever the active `IRateLimiter` implements `ISynchronousRateLimiter`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.RateLimiting;

ISynchronousRateLimiter limiter = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 20 });
if (limiter.TryAcquire("tenant:alpha", 1, out var lease))
{
    Console.WriteLine($"Granted. Remaining={lease.RemainingPermits}");
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.RateLimiting;

ISynchronousRateLimiter concurrency = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 4 });
if (concurrency.TryAcquire("worker:pdf", 1, out var lease))
{
    using (lease)
    {
        // Execute bounded synchronous or async work while holding the concurrency slot
    }
}
```

### 8. Best Practices
- Prefer `TryAcquire` over `AcquireAsync` when holding a direct reference to an in-memory limiter in hot loops.

### 9. Performance Profile
`0 B` managed heap allocation in steady state (`53–85 ns` per check on `FixedWindowRateLimiter`, `TokenBucketRateLimiter`, and `SlidingWindowRateLimiter`).

### 10. Common Errors
- Neglecting `using (lease)` when calling `TryAcquire` on `ConcurrencyRateLimiter`.

### 11. When to Use
High-throughput in-memory throttling paths where zero heap allocation is required.

### 12. When NOT to Use
Distributed Redis rate limiters or `CompositeRateLimiter` chains that involve asynchronous I/O.

---

## `EricksonLopez.RateLimiting.IAsyncRollbackableRateLimiter.AcquireWithRollbackAsync`

### 1. Signature
```csharp
ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
    string key,
    int permits = 1,
    CancellationToken cancellationToken = default);

ValueTask RollbackAsync(
    RateLimitRollbackToken token,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `key` | `string` | Partition identifier used to isolate quotas. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `permits` | `int` | Permits requested for epoch-scoped acquisition. | Must be `>= 1` (throws `ArgumentOutOfRangeException`). | `1` |
| `token` | `RateLimitRollbackToken` | Epoch-scoped compensation token returned by `AcquireWithRollbackAsync` (`RollbackAsync` parameter). | `default` or mismatched-epoch tokens safely act as no-ops. | None (Required for `RollbackAsync`) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked prior to execution or rollback. | Throws `OperationCanceledException` when canceled prior to execution. | `default` |

### 3. Returns
`ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>>` for acquisition, and `ValueTask` for epoch-scoped compensation.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException`, `ArgumentOutOfRangeException`, `OperationCanceledException`.
- Redis implementations catch transport exceptions in `AcquireWithRollbackAsync` (`Result.Failure`) and log-suppress transient faults during best-effort `RollbackAsync`.

### 5. Remarks
Implemented by `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `CompositeRateLimiter`, `RedisSlidingWindowRateLimiter`, and `RedisTokenBucketRateLimiter`. Window/segment epoch matching prevents double-refunding across window rollovers.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var limiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5 });
var result = await limiter.AcquireWithRollbackAsync("tenant:1", 2);
if (result.IsSuccess && result.Value.Lease.IsAcquired)
{
    await limiter.RollbackAsync(result.Value.RollbackToken);
}
```

### 7. Advanced Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var stage1 = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(1) });
var stage2 = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromMinutes(1) });
var composite = new CompositeRateLimiter(stage1, stage2);

var outcome = await composite.AcquireWithRollbackAsync("order-api", 1);
if (outcome.IsSuccess && outcome.Value.Lease.IsAcquired)
{
    await composite.RollbackAsync(outcome.Value.RollbackToken);
    outcome.Value.Lease.Dispose();
}
```

### 8. Best Practices
- Only invoke `RollbackAsync` with the exact `RateLimitRollbackToken` returned by `AcquireWithRollbackAsync`.

### 9. Performance Profile
Stack-allocated `ValueTask` and `RateLimitRollbackToken` value types in-memory; single Lua script evaluation for Redis `ZREM` or `HSET` compensation.

### 10. Common Errors
- Constructing a synthetic `RateLimitRollbackToken` with a mismatched `EpochIndex`, which safely becomes a no-op.

### 11. When to Use
Implementing multi-stage composite rate limiting or custom rollback-capable limiters.

### 12. When NOT to Use
Single-limiter endpoint throttling where standard `AcquireAsync` or `TryAcquire` suffices.

---

## `EricksonLopez.RateLimiting.RateLimitLease`

### 1. Signature
```csharp
public readonly record struct RateLimitLease(
    bool IsAcquired,
    int RemainingPermits,
    TimeSpan? RetryAfter = null,
    DateTimeOffset? ResetTime = null,
    Action? DisposeAction = null,
    int? Limit = null) : IDisposable
{
    public RateLimitLease(bool isAcquired, int remainingPermits, TimeSpan? retryAfter, DateTimeOffset? resetTime);
    public RateLimitLease(bool isAcquired, int remainingPermits, TimeSpan? retryAfter, DateTimeOffset? resetTime, Action? disposeAction);
    public void Dispose();
    public void Deconstruct(out bool isAcquired, out int remainingPermits, out TimeSpan? retryAfter, out DateTimeOffset? resetTime);
    public void Deconstruct(out bool isAcquired, out int remainingPermits, out TimeSpan? retryAfter, out DateTimeOffset? resetTime, out Action? disposeAction);
    public static RateLimitLease Successful(int remainingPermits, DateTimeOffset? resetTime = null);
    public static RateLimitLease Successful(int remainingPermits, DateTimeOffset? resetTime, int? limit);
    public static RateLimitLease Successful(int remainingPermits, DateTimeOffset? resetTime, Action? disposeAction);
    public static RateLimitLease Successful(int remainingPermits, DateTimeOffset? resetTime, Action? disposeAction, int? limit);
    public static RateLimitLease Rejected(TimeSpan retryAfter, DateTimeOffset? resetTime = null, int? limit = null);
    public static RateLimitLease Rejected(TimeSpan retryAfter, DateTimeOffset? resetTime, int? limit, int remainingPermits);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `IsAcquired` / `isAcquired` | `bool` | Indicates whether the requested permits were granted. | `default(RateLimitLease)` has `IsAcquired == false`. | None (Required) |
| `RemainingPermits` / `remainingPermits` | `int` | Permits remaining in the active window or bucket. | Clamped `>= 0` in `Rejected` factory methods. | None (`0` in 3-arg `Rejected`) |
| `RetryAfter` / `retryAfter` | `TimeSpan?` | Suggested backoff duration when the lease is rejected. | `RateLimitingMiddleware` clamps HTTP `Retry-After` seconds to `[1, int.MaxValue]`. | `null` (ctor/Successful); Required (`Rejected`) |
| `ResetTime` / `resetTime` | `DateTimeOffset?` | UTC timestamp when the rate limit counter or bucket resets. | Saturates safely at `DateTimeOffset.MaxValue`. | `null` |
| `DisposeAction` / `disposeAction` | `Action?` | Optional release callback invoked by `Dispose()`. | Concurrency/composite leases wrap one-shot CAS callbacks. | `null` |
| `Limit` / `limit` | `int?` | Policy permit ceiling emitted as `X-RateLimit-Limit`. | Falls back to `RateLimitingMiddlewareOptions.PermitCost` if `null`. | `null` |

### 3. Returns
Immutable `RateLimitLease` value type (`readonly record struct`).

### 4. Exceptions & Failure Contracts
`RateLimitLease` constructors and factories do not throw. `Dispose()` forwards any exception thrown by `DisposeAction` (such as `AggregateException` from `CompositeRateLimiter`).

### 5. Remarks
Modeled as a `readonly record struct` so lease creation and return impose `0 B` heap allocation on the hot path.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.RateLimiting;

using var lease = RateLimitLease.Successful(9, DateTimeOffset.UtcNow.AddMinutes(1), limit: 10);
var (acquired, remaining, retryAfter, resetTime) = lease;
Console.WriteLine($"Acquired={acquired}, Remaining={remaining}, Reset={resetTime}");
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.RateLimiting;

var weightedRejected = RateLimitLease.Rejected(
    retryAfter: TimeSpan.FromSeconds(5),
    resetTime: DateTimeOffset.UtcNow.AddSeconds(30),
    limit: 100,
    remainingPermits: 2);
Console.WriteLine($"Need smaller batch: {weightedRejected.RemainingPermits} permits remain.");
```

### 8. Best Practices
- Prefer `RateLimitLease.Successful(...)` and `RateLimitLease.Rejected(...)` factory methods over `default(RateLimitLease)`.

### 9. Performance Profile
`0 B` heap allocation (`0.001 ns` in micro-benchmarks); passed by value on CPU registers/stack.

### 10. Common Errors
- Returning `default(RateLimitLease)` leaves `IsAcquired = false` and `RetryAfter = null`.

### 11. When to Use
All custom `IRateLimiter` implementations and lease inspection sites.

### 12. When NOT to Use
Do not store `RateLimitLease` in mutable shared fields; treat each lease as scoped to a single operation.

---

## `EricksonLopez.RateLimiting.CompositeRateLimiter`

### 1. Signature
```csharp
public sealed class CompositeRateLimiter : IRateLimiter, IAsyncRollbackableRateLimiter
{
    public CompositeRateLimiter(IEnumerable<IRateLimiter> limiters);
    public CompositeRateLimiter(params IRateLimiter[] limiters);
    public IReadOnlyList<IRateLimiter> Limiters { get; }
    public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default);
    public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(string key, int permits = 1, CancellationToken cancellationToken = default);
    public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `limiters` | `IEnumerable<IRateLimiter>` / `params IRateLimiter[]` | Ordered sequence of child limiters evaluated as a conjunction (`AND`). | Must not be `null` (throws `ArgumentNullException`), empty, or contain `null` elements (throws `ArgumentException`). | None (Required) |
| `key` | `string` | Partition identifier evaluated across child limiters. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `permits` | `int` | Permits requested from every child limiter. | Must be `>= 1` (throws `ArgumentOutOfRangeException`). | `1` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked before and between child stages. | Rolls back earlier acquired child permits if canceled or rejected at a later stage. | `default` |

### 3. Returns
`Task<Result<RateLimitLease>>` aggregating `min(RemainingPermits)`, `min(Limit)`, `max(ResetTime)`, and a reverse-order combined `DisposeAction`.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException` (`limiters` or `key` is `null`), `ArgumentException` (`limiters` is empty or contains `null`), `ArgumentOutOfRangeException` (`permits < 1`).
- Child `Result.Failure` outcomes roll back prior acquired stages in reverse order and propagate the failure `Error`.

### 5. Remarks
Supports nested `CompositeRateLimiter` instances via `IAsyncRollbackableRateLimiter` without double-disposing concurrency slots.

### 6. Basic Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var composite = new CompositeRateLimiter(
    new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(1) }),
    new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromMinutes(1) }));
using var lease = (await composite.AcquireAsync("user:1")).Value;
```

### 7. Advanced Example
```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var stages = new List<IRateLimiter>
{
    new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(5) }),
    new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 })
};
var composite = new CompositeRateLimiter(stages);
var result = await composite.AcquireAsync("tenant:enterprise");
using var lease = result.Value;
```

### 8. Best Practices
- Place cheap in-memory limiters before Redis limiters in the constructor list to short-circuit rejected requests early.

### 9. Performance Profile
Allocates small fixed-size arrays proportional to `Limiters.Count` (`~712 B` for 2-stage composition).

### 10. Common Errors
- Passing an empty array to `new CompositeRateLimiter()` throws `ArgumentException`.

### 11. When to Use
Enforcing multi-interval or burst + sustained + concurrency quotas atomically.

### 12. When NOT to Use
Single-algorithm scenarios where `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, or `ConcurrencyRateLimiter` suffices directly.

---

## `EricksonLopez.RateLimiting.ClientIpNormalizer`

### 1. Signature
```csharp
public static class ClientIpNormalizer
{
    public const string UnknownAddress = "unknown";
    public static string Normalize(IPAddress? address, string fallback = UnknownAddress);
    public static string Normalize(string? endpointOrPeer, string fallback = UnknownAddress);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `address` | `IPAddress?` | Socket remote IP address to canonicalize. | `null` returns `fallback`; maps IPv4-mapped IPv6 and unifies loopbacks to `"127.0.0.1"`. | None (Required for `IPAddress?` overload) |
| `endpointOrPeer` | `string?` | Raw IP, `ip:port`, `[ipv6]:port`, or gRPC `ipv4:` / `ipv6:` peer string. | `null`, empty, unparseable, or leading-zero POSIX octal forms return `fallback`. | None (Required for `string?` overload) |
| `fallback` | `string` | Fallback token returned when input cannot be parsed as a valid IP address. | Must not be `null`, empty, or whitespace (throws `ArgumentNullException` / `ArgumentException`). | `ClientIpNormalizer.UnknownAddress` (`"unknown"`) |

### 3. Returns
`string`: Canonical IPv4 dotted-quad or IPv6 string, `"127.0.0.1"` for any IPv4/IPv6 loopback, or `fallback`.

### 4. Exceptions & Failure Contracts
- Guard exception: `ArgumentException` when `fallback` is `null`, empty, or whitespace.
- Malformed or octal leading-zero IPv4 inputs return `fallback` deterministically without throwing.

### 5. Remarks
Strips transport ports and link-local/site-local `%zone` suffixes, unwraps `::ffff:x.x.x.x` to IPv4, and rejects ambiguous POSIX octal octets (`010.0.0.1`).

### 6. Basic Example
```csharp
using System.Net;
using EricksonLopez.RateLimiting;

var normalized = ClientIpNormalizer.Normalize(IPAddress.Parse("::ffff:203.0.113.5"));
// Returns "203.0.113.5"
```

### 7. Advanced Example
```csharp
using EricksonLopez.RateLimiting;

var grpcIp = ClientIpNormalizer.Normalize("ipv6:[::ffff:198.51.100.42]:50051");
var rejectedOctal = ClientIpNormalizer.Normalize("010.0.0.1", fallback: "invalid");
```

### 8. Best Practices
- Use `ClientIpNormalizer.Normalize` in custom `PartitionKeyResolver` delegates so dual-stack IPv4/IPv6 clients cannot split quotas.

### 9. Performance Profile
Span-based parsing (`ReadOnlySpan<char>`) with stack-allocated byte buffers for scope stripping (`stackalloc byte[16]`).

### 10. Common Errors
- Passing `fallback: ""` throws `ArgumentException`.

### 11. When to Use
Any HTTP or gRPC perimeter key normalization before rate limiting or defensive lockout checks.

### 12. When NOT to Use
Do not pass untrusted `X-Forwarded-For` strings directly without upstream proxy validation.

---

## `EricksonLopez.RateLimiting.IDefensiveLockoutStore` & `InMemoryDefensiveLockoutStore`

### 1. Signature
```csharp
public interface IDefensiveLockoutStore
{
    Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default);
    Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default);
    Task<Result> ResetAsync(string key, CancellationToken cancellationToken = default);
}

public sealed class InMemoryDefensiveLockoutStore : IDefensiveLockoutStore
{
    public InMemoryDefensiveLockoutStore(DefensiveLockoutOptions? options = null, TimeProvider? timeProvider = null);
    public Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default);
    public Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default);
    public Task<Result> ResetAsync(string key, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `options` | `DefensiveLockoutOptions?` | Configures threshold, sliding failure window, lockout duration, and `MaxTrackedKeys` capacity per pool. | Null uses default `DefensiveLockoutOptions`; Pass 3 evicts soonest-expiring locks only at 100% pool saturation. | `null` |
| `timeProvider` | `TimeProvider?` | Optional clock abstraction for deterministic expiration testing. | Uses `TimeProvider.System` when `null`. | `null` |
| `key` | `string` | Partition key (`ip:*` routed to IP pool; all others to device pool). | Must not be `null`, empty, or whitespace (throws `ArgumentNullException` / `ArgumentException`). | None (Required) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked on entry. | Throws `OperationCanceledException` when canceled. | `default` |

### 3. Returns
`Task<Result<LockoutStatus>>` (`CheckLockoutAsync`, `RecordFailureAsync`) or `Task<Result>` (`ResetAsync`).

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentException` (`key` null/whitespace), `OperationCanceledException`.
- `InMemoryDefensiveLockoutStore` always succeeds; `RedisDefensiveLockoutStore` maps Redis faults to `Result.Failure`.

### 5. Remarks
`InMemoryDefensiveLockoutStore` isolates `ip:` and `dev:` keys into separate bounded dictionaries so `Device-Token` flooding cannot evict IP lockouts, and performs 3-pass eviction preserving active locks.

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var store = new InMemoryDefensiveLockoutStore();
var status = await store.RecordFailureAsync("ip:203.0.113.10");
var check = await store.CheckLockoutAsync("ip:203.0.113.10");
await store.ResetAsync("ip:203.0.113.10");
```

### 7. Advanced Example
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

var store = new InMemoryDefensiveLockoutStore(
    new DefensiveLockoutOptions { MaxFailedAttempts = 3, FailureWindow = TimeSpan.FromMinutes(2), LockoutDuration = TimeSpan.FromMinutes(10) },
    TimeProvider.System);
for (var i = 0; i < 3; i++)
{
    var res = await store.RecordFailureAsync("dev:sha256:abc");
    if (res.Value.IsLockedOut)
    {
        Console.WriteLine($"Locked for {res.Value.RetryAfter}");
    }
}
```

### 8. Best Practices
- Prefix IP keys with `"ip:"` and device keys with `"dev:"` to leverage memory pool isolation.

### 9. Performance Profile
$O(1)$ per-key evaluation under per-entry `System.Threading.Lock`; exact circular timestamp buffer up to 4,096 attempts and 64-segment ring fallback above 4,096.

### 10. Common Errors
- Passing an empty string `""` throws `ArgumentException`.

### 11. When to Use
Tracking failed authentication bursts and enforcing temporary IP/device lockouts.

### 12. When NOT to Use
General request throughput throttling; use `IRateLimiter` implementations instead.

---

## `EricksonLopez.RateLimiting.Policies.RateLimiterPolicyBuilder` & `IRateLimiterPolicyRegistry`

### 1. Signature
```csharp
public sealed class RateLimiterPolicyBuilder
{
    public RateLimiterPolicyBuilder AddFixedWindow(string policyName, Action<RateLimiterOptions> configure, TimeProvider? timeProvider = null);
    public RateLimiterPolicyBuilder AddSlidingWindow(string policyName, Action<RateLimiterOptions> configure, TimeProvider? timeProvider = null);
    public RateLimiterPolicyBuilder AddTokenBucket(string policyName, Action<RateLimiterOptions> configure, TimeProvider? timeProvider = null);
    public RateLimiterPolicyBuilder AddConcurrency(string policyName, Action<ConcurrencyRateLimiterOptions> configure);
    public RateLimiterPolicyBuilder AddComposite(string policyName, params IRateLimiter[] limiters);
    public RateLimiterPolicyBuilder AddPolicy(string policyName, IRateLimiter limiter);
    public RateLimiterPolicyBuilder SetDefaultPolicy(IRateLimiter limiter);
    public RateLimiterPolicyBuilder SetDefaultPolicy(string policyName);
    public IRateLimiterPolicyRegistry Build();
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `policyName` | `string` | Unique policy identifier (`StringComparer.OrdinalIgnoreCase` lookup). | Must not be `null`, empty, or whitespace (throws `ArgumentNullException` / `ArgumentException`); `SetDefaultPolicy(string)` requires prior registration (else throws `InvalidOperationException`). | None (Required) |
| `configure` | `Action<RateLimiterOptions>` / `Action<ConcurrencyRateLimiterOptions>` | Configuration callback invoked synchronously to initialize options. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `limiter` | `IRateLimiter` | Pre-constructed limiter instance registered via `AddPolicy` or `SetDefaultPolicy(IRateLimiter)`. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `limiters` | `params IRateLimiter[]` | Child limiters composed via `AddComposite`. | Must not be `null`, empty, or contain `null` elements. | None (Required) |
| `timeProvider` | `TimeProvider?` | Optional clock abstraction injected into window/token-bucket limiters. | Uses `TimeProvider.System` when `null`. | `null` |

### 3. Returns
`RateLimiterPolicyBuilder` for fluent chaining, or `IRateLimiterPolicyRegistry` from `Build()`.

### 4. Exceptions & Failure Contracts
- `ArgumentException` (`policyName` null/whitespace), `ArgumentNullException` (`configure` or `limiter` null), `InvalidOperationException` (`SetDefaultPolicy(string)` when policy not registered).

### 5. Remarks
`RateLimiterPolicyRegistry` uses `ConcurrentDictionary<string, IRateLimiter>` with `StringComparer.OrdinalIgnoreCase` and `Volatile.Read`/`Write` on `DefaultLimiter`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.RateLimiting.Policies;

var registry = new RateLimiterPolicyBuilder()
    .AddFixedWindow("public", o => { o.PermitLimit = 10; o.Window = TimeSpan.FromMinutes(1); })
    .SetDefaultPolicy("public")
    .Build();
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.Policies;

var registry = new RateLimiterPolicyBuilder()
    .AddComposite("checkout",
        new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(1) }),
        new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 2 }))
    .SetDefaultPolicy(new FixedWindowRateLimiter())
    .Build();
```

### 8. Best Practices
- Call `SetDefaultPolicy(...)` when unattributed endpoints should still fall back to a baseline quota.

### 9. Performance Profile
Startup-only allocation; runtime `GetPolicy(name)` is a lock-free `ConcurrentDictionary.TryGetValue` lookup.

### 10. Common Errors
- Calling `SetDefaultPolicy("missing")` before registering `"missing"` throws `InvalidOperationException`.

### 11. When to Use
Configuring tiered API policies (`free`, `pro`, `login`) in ASP.NET Core or application services.

### 12. When NOT to Use
Single global limiter applications where `AddFixedWindowRateLimiter` or `AddRedisRateLimiting` is simpler.

---

## `EricksonLopez.RateLimiting.RateLimitingMetrics`

### 1. Signature
```csharp
public static class RateLimitingMetrics
{
    public const string MeterName = "EricksonLopez.RateLimiting";
    public const string MeterVersion = "2.0.0";
    public static readonly Counter<long> RequestsTotal;
    public static readonly Histogram<double> LeaseDuration;
    public static long StartTimestamp();
    public static void RecordElapsed(string limiterType, string status, long startTimestamp);
    public static void RecordRequest(string limiterType, string status, double durationMs);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `limiterType` | `string` | Bounded tag value for `limiter.type` (`fixed_window`, `sliding_window`, `token_bucket`, `concurrency`, `composite`, `redis_sliding_window`, `redis_token_bucket`, `in_memory_defensive_lockout`, `redis_defensive_lockout`). | Must remain low-cardinality (never pass user partition keys). | None (Required) |
| `status` | `string` | Bounded tag value for `status` (`acquired`, `rejected`, `failed`). | Emitted alongside `limiter.type` via stack `KeyValuePair<string, object?>`. | None (Required) |
| `startTimestamp` | `long` | Monotonic timestamp captured by `StartTimestamp()`. | `0L` disables `Stopwatch.GetElapsedTime` computation and records `0.0` ms. | None (Required for `RecordElapsed`) |
| `durationMs` | `double` | Elapsed evaluation duration in milliseconds. | Recorded only when `LeaseDuration.Enabled` is `true`. | None (Required for `RecordRequest`) |

### 3. Returns
`StartTimestamp()` returns `long` (`0L` if disabled); recording methods return `void`.

### 4. Exceptions & Failure Contracts
No exceptions thrown during recording; returns early when neither instrument has active listeners.

### 5. Remarks
Listener-gated `StartTimestamp()` eliminates `Stopwatch.GetTimestamp()` OS syscall overhead when OpenTelemetry listeners are detached.

### 6. Basic Example
```csharp
using EricksonLopez.RateLimiting;

RateLimitingMetrics.RecordRequest("fixed_window", "acquired", 0.05);
```

### 7. Advanced Example
```csharp
using EricksonLopez.RateLimiting;

var ts = RateLimitingMetrics.StartTimestamp();
// Execute custom rate limit evaluation
RateLimitingMetrics.RecordElapsed("custom_limiter", "acquired", ts);
```

### 8. Best Practices
- Register `RateLimitingMetrics.MeterName` in OpenTelemetry `WithMetrics(m => m.AddMeter(RateLimitingMetrics.MeterName))`.

### 9. Performance Profile
Zero syscalls and zero allocations when no `MeterListener` is attached.

### 10. Common Errors
- Calling `Stopwatch.GetTimestamp()` unconditionally instead of `RateLimitingMetrics.StartTimestamp()`.

### 11. When to Use
Instrumenting custom `IRateLimiter` implementations or exporting metrics to Prometheus/OTLP.

### 12. When NOT to Use
Do not use high-cardinality partition keys as metric tags (only use bounded `limiterType` and `status`).

---

## `EricksonLopez.RateLimiting.AspNetCore.RateLimitingMiddleware` & Extensions

### 1. Signature
```csharp
public sealed class RateLimitingMiddleware
{
    public RateLimitingMiddleware(RequestDelegate next, IOptions<RateLimitingMiddlewareOptions> options);
    public Task InvokeAsync(HttpContext context, IRateLimiter? rateLimiter = null, IRateLimiterPolicyRegistry? policyRegistry = null);
}

public static class RateLimitingAspNetCoreExtensions
{
    public static IServiceCollection AddHttpRateLimiting(this IServiceCollection services, Action<RateLimitingMiddlewareOptions>? configure = null);
    public static IServiceCollection AddRateLimiting(this IServiceCollection services, Action<RateLimiterPolicyBuilder> configure, Action<RateLimitingMiddlewareOptions>? configureMiddleware = null);
    public static IApplicationBuilder UseHttpRateLimiting(this IApplicationBuilder app);
    public static IServiceCollection AddDefensiveLockout(this IServiceCollection services, Action<DefensiveLockoutOptions>? configure = null);
    public static IApplicationBuilder UseDefensiveLockout(this IApplicationBuilder app);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `next` | `RequestDelegate` | Downstream middleware delegate in the ASP.NET Core pipeline. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `options` | `IOptions<RateLimitingMiddlewareOptions>` | Configured middleware options accessor. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `context` | `HttpContext` | Current HTTP request context evaluated for metadata, key resolution, and headers. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `rateLimiter` | `IRateLimiter?` | Optional explicit limiter resolved by DI when no named policy overrides it. | Falls back to `policyRegistry?.DefaultLimiter` when `null`. | `null` |
| `policyRegistry` | `IRateLimiterPolicyRegistry?` | Optional named policy registry for `[EnableRateLimiting]` / `RequireRateLimiting`. | Unregistered endpoint policy names throw `InvalidOperationException`. | `null` |

### 3. Returns
`Task` for `InvokeAsync`, `IServiceCollection` / `IApplicationBuilder` for fluent registration extensions.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` on null `context`, `next`, or `options`; throws `InvalidOperationException` when an endpoint references an unregistered policy name.

### 5. Remarks
`UseHttpRateLimiting()` and `UseDefensiveLockout()` wire middlewares via `app.Use(...)` without reflection (`UseMiddleware<T>`), preserving full Native AOT compatibility.

### 6. Basic Example
```csharp
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFixedWindowRateLimiter();
builder.Services.AddHttpRateLimiting();
var app = builder.Build();
app.UseHttpRateLimiting();
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDefensiveLockout(o => o.MaxFailedAttempts = 5);
builder.Services.AddRateLimiting(
    p => p.AddSlidingWindow("api", o => { o.PermitLimit = 100; o.Window = TimeSpan.FromMinutes(1); }),
    m => { m.ScopePartitionKeyToPolicyName = true; m.FailClosed = false; });

var app = builder.Build();
app.UseDefensiveLockout();
app.UseHttpRateLimiting();
app.MapGet("/api/items", () => Results.Ok()).RequireDistributedRateLimiting("api");
```

### 8. Best Practices
- Call `UseHttpRateLimiting()` after `UseRouting()` / `UseAuthentication()` so endpoint metadata and authenticated claims are available.

### 9. Performance Profile
Zero-allocation synchronous dispatch when `IRateLimiter` implements `ISynchronousRateLimiter`; avoids reflection activation overhead.

### 10. Common Errors
- Applying `.RequireRateLimiting("unknown")` without registering `"unknown"` throws `InvalidOperationException` on request arrival.

### 11. When to Use
All ASP.NET Core Minimal API and MVC applications requiring HTTP rate limiting or defensive lockout.

### 12. When NOT to Use
Non-HTTP background worker services; inject `IRateLimiter` directly instead.

---

## `EricksonLopez.RateLimiting.AspNetCore.DefensiveLockoutMiddleware`

### 1. Signature
```csharp
public sealed class DefensiveLockoutMiddleware
{
    public DefensiveLockoutMiddleware(
        RequestDelegate next,
        ILogger<DefensiveLockoutMiddleware> logger,
        IOptions<DefensiveLockoutOptions>? options = null);

    public Task InvokeAsync(HttpContext context, IDefensiveLockoutStore? lockoutStore = null);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `next` | `RequestDelegate` | Downstream HTTP pipeline delegate. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `logger` | `ILogger<DefensiveLockoutMiddleware>` | Operational logger for lockout triggers and store degradation warnings. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `options` | `IOptions<DefensiveLockoutOptions>?` | Optional lockout threshold and behavior accessor. | Defaults to `new DefensiveLockoutOptions()` when `null`. | `null` |
| `context` | `HttpContext` | Current HTTP context inspected for excluded paths, IP, and device token. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `lockoutStore` | `IDefensiveLockoutStore?` | Optional store (resolved from `context.RequestServices` if omitted). | Passes through cleanly when neither store nor registration exists. | `null` |

### 3. Returns
`Task` completing when the middleware finishes evaluating and executing downstream handlers.

### 4. Exceptions & Failure Contracts
- Guard exception: `ArgumentNullException` (`next`, `logger`, `context`).
- Store failures emit `HTTP 503` if `FailClosedOnStoreError = true`, or fail open when `false`.

### 5. Remarks
Evaluates client IP (`ip:*`) and SHA-256-hashed `Device-Token` (`dev:sha256:*`) perimeters independently so rotating `Device-Token` headers never bypasses an active IP lockout.

### 6. Basic Example
```csharp
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDefensiveLockout();
var app = builder.Build();
app.UseDefensiveLockout();
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDefensiveLockout(o =>
{
    o.MaxFailedAttempts = 5;
    o.FailureWindow = TimeSpan.FromMinutes(5);
    o.LockoutDuration = TimeSpan.FromMinutes(15);
    o.FailClosedOnStoreError = true;
    o.MonitoredPathSegments = ["/auth/", "/oauth/token"];
});
```

### 8. Best Practices
- Place `UseDefensiveLockout()` ahead of authentication and rate-limiting middleware on login/token endpoints.

### 9. Performance Profile
Zero-allocation SHA-256 hashing via `stackalloc byte[512]` and `ArrayPool<byte>` fallback for oversized device tokens.

### 10. Common Errors
- Leaving `MonitoredPathSegments` empty causes every HTTP `401` on non-excluded paths to increment lockout counters.

### 11. When to Use
Protecting `/auth/` or credential endpoints against brute-force and credential-stuffing sweeps.

### 12. When NOT to Use
Replacing general API quota throttling (`RateLimitingMiddleware`).

---

## `EricksonLopez.RateLimiting.Redis` Distributed Limiters, Lockout Store & DI Extensions

### 1. Signature
```csharp
public sealed class RedisSlidingWindowRateLimiter : IAsyncRollbackableRateLimiter, IAsyncDisposable
{
    public RedisSlidingWindowRateLimiter(IConnectionMultiplexer connection, IOptions<RedisRateLimiterOptions> options, ILogger<RedisSlidingWindowRateLimiter> logger);
    public RedisSlidingWindowRateLimiter(IConnectionMultiplexer connection, IOptions<RedisRateLimiterOptions> options, ILogger<RedisSlidingWindowRateLimiter> logger, TimeProvider? timeProvider);
}

public sealed class RedisTokenBucketRateLimiter : IAsyncRollbackableRateLimiter, IAsyncDisposable
{
    public RedisTokenBucketRateLimiter(IConnectionMultiplexer connection, IOptions<RedisTokenBucketRateLimiterOptions> options, ILogger<RedisTokenBucketRateLimiter> logger);
    public RedisTokenBucketRateLimiter(IConnectionMultiplexer connection, IOptions<RedisTokenBucketRateLimiterOptions> options, ILogger<RedisTokenBucketRateLimiter> logger, TimeProvider? timeProvider);
}

public sealed class RedisDefensiveLockoutStore : IDefensiveLockoutStore, IAsyncDisposable
{
    public RedisDefensiveLockoutStore(IConnectionMultiplexer connection, IOptions<DefensiveLockoutOptions> lockoutOptions, IOptions<RedisDefensiveLockoutOptions> redisOptions, ILogger<RedisDefensiveLockoutStore> logger, TimeProvider? timeProvider = null);
}

public static class RateLimitingRedisServiceCollectionExtensions
{
    public static IServiceCollection AddRedisRateLimiting(this IServiceCollection services, Action<RedisRateLimiterOptions> configure);
    public static IServiceCollection AddRedisRateLimiting(this IServiceCollection services, IConnectionMultiplexer connectionMultiplexer, Action<RedisRateLimiterOptions>? configure = null);
    public static IServiceCollection AddRedisTokenBucketRateLimiting(this IServiceCollection services, Action<RedisTokenBucketRateLimiterOptions> configure);
    public static IServiceCollection AddRedisTokenBucketRateLimiting(this IServiceCollection services, IConnectionMultiplexer connectionMultiplexer, Action<RedisTokenBucketRateLimiterOptions>? configure = null);
    public static IServiceCollection AddRedisDefensiveLockout(this IServiceCollection services, Action<RedisDefensiveLockoutOptions> configureRedis, Action<DefensiveLockoutOptions>? configureLockout = null);
    public static IServiceCollection AddRedisDefensiveLockout(this IServiceCollection services, IConnectionMultiplexer connectionMultiplexer, Action<DefensiveLockoutOptions>? configureLockout = null, Action<RedisDefensiveLockoutOptions>? configureRedis = null);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` / `connectionMultiplexer` | `IConnectionMultiplexer` | Active or lazy `StackExchange.Redis` connection multiplexer. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `options` | `IOptions<RedisRateLimiterOptions>` / `IOptions<RedisTokenBucketRateLimiterOptions>` / `IOptions<RedisDefensiveLockoutOptions>` | Options accessor configuring Redis key prefix, limits, windows, and database index. | Must not be `null`; `MaxPermits` in `1..100_000`, `Database` in `0..15`, `KeyPrefix` on `RedisDefensiveLockoutOptions` cannot contain `{` or `}`. | None (Required) |
| `logger` | `ILogger<T>` | Structured logger capturing Redis connectivity and rollback diagnostics. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `timeProvider` | `TimeProvider?` | Optional client clock for deterministic unit testing. | When `null`, Lua scripts use authoritative `redis.call('TIME')` on the Redis server. | `null` |

### 3. Returns
`IRateLimiter` / `IDefensiveLockoutStore` operations return `Task<Result<...>>` or `ValueTask<Result<...>>`; `DisposeAsync()` disposes owned `ResilientRedisConnectionProvider` instances; DI extensions return `IServiceCollection`.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException`, `ArgumentOutOfRangeException` (`MaxPermits > 100_000`, `Database` outside `0..15`), `ArgumentException` (`KeyPrefix` containing `{` or `}` on `RedisDefensiveLockoutOptions`).
- Transport faults (`RedisException`, `TimeoutException`, `SocketException`, `ObjectDisposedException`, `InvalidCastException`) return `Result.Failure(RateLimitErrors.ConnectionFailed(...))`.

### 5. Remarks
Uses `REDIS TIME` by default to eliminate cross-pod clock skew, formats numeric scores with `%.0f` to avoid Lua 5.1 precision loss, and colocates Redis Cluster hash tags `{sanitized}` in `RedisDefensiveLockoutStore`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddRedisRateLimiting(o =>
{
    o.Configuration = "localhost:6379,abortConnect=false";
    o.MaxPermits = 100;
    o.WindowDuration = TimeSpan.FromMinutes(1);
});
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

var services = new ServiceCollection();
services.AddLogging();
var mux = ConnectionMultiplexer.Connect("localhost:6379,abortConnect=false");
services.AddRedisTokenBucketRateLimiting(mux, o => { o.TokenLimit = 300; o.TokensPerPeriod = 30; });
services.AddRedisDefensiveLockout(mux, l => l.MaxFailedAttempts = 5, r => r.KeyPrefix = "prod:lockout:");
```

### 8. Best Practices
- Use `abortConnect=false` in configuration strings so DI activation and startup remain non-blocking during transient Redis unavailability.

### 9. Performance Profile
Single network round-trip per operation (~1–2 ms LAN); zero reflection or JSON serialization on the Redis hot path.

### 10. Common Errors
- Including `{` or `}` in `RedisDefensiveLockoutOptions.KeyPrefix` throws `ArgumentException`.

### 11. When to Use
Multi-pod Kubernetes or distributed deployments requiring shared global quotas or distributed brute-force lockouts.

### 12. When NOT to Use
Single-instance services where in-memory limiters offer sub-100 ns latency with zero network I/O.

---

## Auxiliary Options, Contracts, Metadata & DI Extensions (Full 43-Type Inventory Parity)

All remaining configuration, struct, attribute, error-constant, and dependency-injection types across the three NuGet packages are documented below so all 43 public types are explicitly covered:

- **Options & Configuration Classes**:
  - `EricksonLopez.RateLimiting.RateLimiterOptions` (`PermitLimit = 100`, `Window = 1m`, `SegmentsPerWindow = 6` in `1..10_000`, `MaxPartitions = 10_000`)
  - `EricksonLopez.RateLimiting.ConcurrencyRateLimiterOptions` (`PermitLimit = 10`, `MaxPartitions = 10_000`)
  - `EricksonLopez.RateLimiting.DefensiveLockoutOptions` (`Enabled = true`, `MaxFailedAttempts = 10`, `FailureWindow = 5m`, `LockoutDuration = 15m`, `ExcludedPathPrefixes = ["/health"]`, `FailClosedOnStoreError = false`, `MonitoredPathSegments = ["/auth/"]`, `DeviceTokenHeaderName = "Device-Token"`, `MaxDeviceTokenLength = 256`, `MaxTrackedKeys = 50_000` per isolated pool; Pass 3 evicts soonest-expiring locks only at 100% saturation)
  - `EricksonLopez.RateLimiting.AspNetCore.RateLimitingMiddlewareOptions` (`PartitionKeyResolver`, `PolicyPartitionKeyResolvers`, `ScopePartitionKeyToPolicyName`, `KeyCompatibilityMode`, `ExcludedPathPrefixes`, `TenantClaimTypes`, `UserClaimTypes`, `PermitCost = 1`, `FailClosed = false`, `OnRejected`, `OnInfrastructureFailure`, `OnRedisFailure` compatibility alias, `ResolveDefaultPartitionKey(HttpContext)`)
  - `EricksonLopez.RateLimiting.AspNetCore.PartitionKeyCompatibilityMode` (`V2AuthenticatedClaimsAndNormalizedIp = 0`, `V1LegacyRemoteIpOnly = 1`)
  - `EricksonLopez.RateLimiting.Redis.RedisRateLimiterOptions` (`MaxSupportedPermits = 100_000`, `Configuration`, `KeyPrefix = "rl:"`, `WindowDuration = 1m`, `MaxPermits = 100`, `Database = 0`)
  - `EricksonLopez.RateLimiting.Redis.RedisTokenBucketRateLimiterOptions` (`Configuration`, `KeyPrefix = "rl:tb:"`, `TokenLimit = 100`, `TokensPerPeriod = 10`, `ReplenishmentPeriod = 1s`, `Database = 0`)
  - `EricksonLopez.RateLimiting.Redis.RedisDefensiveLockoutOptions` (`Configuration`, `KeyPrefix = "rl:lockout:"`, `Database = 0`; forbids `{` / `}` braces in `KeyPrefix`)
- **In-Memory Limiters, Policies & Value Types**:
  - `FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter` (`ISynchronousRateLimiter`; first three also implement `IAsyncRollbackableRateLimiter`)
  - `RateLimitRollbackToken(string Key, int Permits, long EpochIndex, string? OperationId = null)` (`readonly record struct`)
  - `LockoutStatus(bool IsLockedOut, TimeSpan RetryAfter, long FailureCount)` (`readonly record struct`; `Allowed(...)`, `Locked(...)`)
  - `RateLimitingErrorCodes` (`ConnectionFailedCode = "RateLimit.Redis.ConnectionFailed"`)
  - `RateLimitingServiceCollectionExtensions` (`AddSlidingWindowRateLimiter`, `AddTokenBucketRateLimiter`, `AddFixedWindowRateLimiter`, `AddConcurrencyRateLimiter`, `AddCompositeRateLimiter`, `AddInMemoryDefensiveLockout`)
  - `IRateLimiterPolicy`, `RateLimiterPolicy`, `IRateLimiterPolicyRegistry`, `RateLimiterPolicyRegistry`
- **ASP.NET Core Endpoint Metadata & Constants**:
  - `RateLimitingHeaders` (`Limit`, `Remaining`, `Reset`, `RetryAfter`)
  - `IEnableRateLimitingMetadata`, `IDisableRateLimitingMetadata`, `EnableRateLimitingAttribute`, `DisableRateLimitingAttribute`
  - `EndpointRateLimitingExtensions` (`RequireRateLimiting`, `DisableRateLimiting`, `RequireDistributedRateLimiting`, `DisableDistributedRateLimiting`)
