# Production Cookbook — `EricksonLopez.RateLimiting`

Practical, compilation-safe patterns derived strictly from the public API surface of `EricksonLopez.RateLimiting`, `EricksonLopez.RateLimiting.AspNetCore`, and `EricksonLopez.RateLimiting.Redis`.

---

## Recipe 1: Perimeter Protection Against Credential Stuffing & Brute Force

### Problem
An authentication endpoint (`/api/auth/login`) faces credential-stuffing and brute-force sweeps across rotating `Device-Token` headers and dual-stack IPv4/IPv6 client addresses.

### Solution
Combine `DefensiveLockoutMiddleware` (`AddDefensiveLockout` + `UseDefensiveLockout`) with a `FixedWindowRateLimiter` policy via `AddRateLimiting` so both per-minute request rates and failed `401 Unauthorized` bursts are enforced across independent IP (`ip:*`) and SHA-256-hashed `Device-Token` (`dev:sha256:*`) perimeters.

### Complete Code
```csharp
using System;
using System.Net;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDefensiveLockout(options =>
{
    options.MaxFailedAttempts = 5;
    options.FailureWindow = TimeSpan.FromMinutes(5);
    options.LockoutDuration = TimeSpan.FromMinutes(15);
    options.MonitoredPathSegments = ["/api/auth/"];
    options.ExcludedPathPrefixes = ["/health"];
});

builder.Services.AddRateLimiting(
    policies =>
    {
        policies.AddFixedWindow("login-protection", opt =>
        {
            opt.PermitLimit = 10;
            opt.Window = TimeSpan.FromMinutes(1);
        });
    },
    middleware =>
    {
        middleware.PartitionKeyResolver = context =>
            ClientIpNormalizer.Normalize(context.Connection.RemoteIpAddress);
    });

var app = builder.Build();
app.UseDefensiveLockout();
app.UseHttpRateLimiting();

app.MapPost("/api/auth/login", () => Results.Ok(new { status = "Authenticated" }))
   .RequireDistributedRateLimiting("login-protection");

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }))
   .DisableDistributedRateLimiting();

app.Run();
```

### Explanation
`DefensiveLockoutMiddleware` runs before `RateLimitingMiddleware`, checking normalized client IP (`ClientIpNormalizer.Normalize`) and SHA-256-hashed `Device-Token` perimeters independently against `IDefensiveLockoutStore`. When a request hits `/api/auth/login` and returns `401 Unauthorized`, `RecordFailureAsync` increments the sliding failure window; reaching `MaxFailedAttempts` locks the origin and returns HTTP `429` with `Retry-After`.

### Best Practices
- Register `app.UseDefensiveLockout()` before `app.UseHttpRateLimiting()` so locked attackers are short-circuited without consuming general rate-limit dictionary capacity.
- Exclude Kubernetes readiness probes via `ExcludedPathPrefixes` (`/health`) and `.DisableDistributedRateLimiting()`.

### Common Pitfalls
- Reading unvalidated `X-Forwarded-For` headers directly inside `PartitionKeyResolver` without configuring `ForwardedHeadersMiddleware` allows trivial IP spoofing.

---

## Recipe 2: High Availability with Fail-Open & Diagnostic Headers During Redis Outages

### Problem
In distributed Kubernetes deployments, transient Redis failovers or socket timeouts must not bring down read-heavy product endpoints with unhandled HTTP `500` exceptions.

### Solution
Configure `RateLimitingMiddlewareOptions.FailClosed = false` and attach an `OnInfrastructureFailure` callback that checks `RateLimitingErrorCodes.ConnectionFailedCode` and sets diagnostic headers without writing a response body.

### Complete Code
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRedisRateLimiting(options =>
{
    options.Configuration = "redis.prod.internal:6379,abortConnect=false,connectTimeout=500";
    options.KeyPrefix = "catalog:rl:";
    options.MaxPermits = 100;
    options.WindowDuration = TimeSpan.FromMinutes(1);
});

builder.Services.AddHttpRateLimiting(options =>
{
    options.FailClosed = false;
    options.OnInfrastructureFailure = (context, error, _) =>
    {
        if (error.Code == RateLimitingErrorCodes.ConnectionFailedCode)
        {
            context.Response.Headers["X-RateLimit-Degraded"] = "true";
        }

        return Task.CompletedTask;
    };
});

var app = builder.Build();
app.UseHttpRateLimiting();
app.MapGet("/api/catalog", () => Results.Ok(new { items = new[] { "Item1", "Item2" } }));
app.Run();
```

### Explanation
When Redis fails or times out, `RedisSlidingWindowRateLimiter.AcquireAsync` catches the transport fault and returns `Result<RateLimitLease>.Failure(Error)` with `RateLimitingErrorCodes.ConnectionFailedCode`. `RateLimitingMiddleware` invokes `OnInfrastructureFailure` and, because no response body was written and `FailClosed` is `false`, forwards the request downstream to `_next`.

### Best Practices
- Match `error.Code == RateLimitingErrorCodes.ConnectionFailedCode` instead of hardcoding string literals.
- Configure `abortConnect=false` on the Redis connection string so `ResilientRedisConnectionProvider` never blocks application startup.

### Common Pitfalls
- Writing to `context.Response.Body` or setting `StatusCode >= 400` inside `OnInfrastructureFailure` short-circuits the pipeline even when `FailClosed = false`.

---

## Recipe 3: Hierarchical Multi-Tenant SaaS Partitioning & Rolling v2 Upgrade

### Problem
A multi-tenant SaaS API must isolate quotas by authenticated tenant and user claims without allowing `%` or `:` claim-delimiter injection, while supporting rolling upgrades from v1.0.0 pods.

### Solution
Use `RateLimitingMiddlewareOptions.ResolveDefaultPartitionKey` with `PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp` (or `V1LegacyRemoteIpOnly` during canary rollout) and enable `ScopePartitionKeyToPolicyName` when sharing Redis keyspaces across policies.

### Complete Code
```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRateLimiting(
    policies =>
    {
        policies.AddSlidingWindow("orders", opt =>
        {
            opt.PermitLimit = 200;
            opt.Window = TimeSpan.FromMinutes(1);
            opt.SegmentsPerWindow = 6;
        });
        policies.SetDefaultPolicy("orders");
    },
    middleware =>
    {
        middleware.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp;
        middleware.ScopePartitionKeyToPolicyName = true;
        middleware.TenantClaimTypes = ["tenant_id", "tid"];
        middleware.UserClaimTypes = ["sub", "uid"];
        middleware.PolicyPartitionKeyResolvers["health-probe"] = _ => "internal";
    });

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.UseHttpRateLimiting();
app.MapGet("/api/orders", () => Results.Ok()).RequireDistributedRateLimiting("orders");
app.Run();
```

### Explanation
Placed after `UseAuthentication()`, `ResolveDefaultPartitionKey` reads the configured `TenantClaimTypes` and `UserClaimTypes`, percent-encodes `%` and `:`, and emits `tenant:{tid}:user:{uid}`, falling back to `ClientIpNormalizer.Normalize(RemoteIpAddress)` for unauthenticated callers. With `ScopePartitionKeyToPolicyName = true`, keys are prefixed with `policy:orders:`.

### Best Practices
- Always register `app.UseHttpRateLimiting()` after `app.UseAuthentication()` when partitioning by JWT claims.
- Keep `KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly` during mixed v1/v2 rolling deployments sharing Redis.

### Common Pitfalls
- Registering `UseHttpRateLimiting()` before `UseAuthentication()` leaves `context.User.Identity.IsAuthenticated` as `false`, collapsing all authenticated traffic onto client IP buckets.

---

## Recipe 4: Zero-Allocation Synchronous Fast Path & Bounded Concurrency Protection

### Problem
A high-throughput internal service or report generator must bound concurrent executions without incurring managed heap `Task` wrapper allocations on hot paths.

### Solution
Use `ISynchronousRateLimiter.TryAcquire` on `ConcurrencyRateLimiter` (or in-memory window limiters) and dispose the returned `RateLimitLease` deterministically with `using`.

### Complete Code
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

ISynchronousRateLimiter reportLimiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
{
    PermitLimit = 3,
    MaxPartitions = 10_000
});

var app = builder.Build();

app.MapPost("/api/reports/generate", async (HttpContext context) =>
{
    var key = ClientIpNormalizer.Normalize(context.Connection.RemoteIpAddress);
    if (!reportLimiter.TryAcquire(key, 1, out var lease))
    {
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    using (lease)
    {
        await Task.Delay(50, context.RequestAborted);
        return Results.Ok(new { status = "Generated", remainingSlots = lease.RemainingPermits });
    }
});

app.Run();
```

### Explanation
`ConcurrencyRateLimiter.TryAcquire` executes a lock-free `Interlocked.CompareExchange` loop inside `ConcurrencyPartition` and returns `RateLimitLease` directly on the stack. Disposing `lease` invokes `OneShotDisposer.Dispose()` once, atomically returning the slot even if the handler throws or cancels.

### Best Practices
- Prefer `ISynchronousRateLimiter.TryAcquire` on in-memory hot paths to avoid `Task<Result<RateLimitLease>>` allocations.
- Always wrap acquired concurrency leases in `using (lease)` or `using var lease`.

### Common Pitfalls
- Forgetting to dispose a `ConcurrencyRateLimiter` lease permanently leaks an in-flight slot until process restart.

---

## Recipe 5: Multi-Tier Composite Policies with Epoch-Scoped Rollback

### Problem
An API tier must enforce both short-term burst control (10 req/sec) and sustained minute quotas (100 req/min) without burning burst permits when the sustained stage rejects.

### Solution
Compose `TokenBucketRateLimiter` and `SlidingWindowRateLimiter` inside `CompositeRateLimiter`, which coordinates `IAsyncRollbackableRateLimiter.AcquireWithRollbackAsync` and `RollbackAsync` in reverse order on downstream rejection.

### Complete Code
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.Policies;

public static class CompositePolicySetup
{
    public static async Task VerifyCompositeRollbackAsync()
    {
        var burst = new TokenBucketRateLimiter(new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(1)
        });

        var sustained = new SlidingWindowRateLimiter(new RateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        });

        var composite = new CompositeRateLimiter(burst, sustained);
        var registry = new RateLimiterPolicyBuilder()
            .AddPolicy("dual-throttle", composite)
            .SetDefaultPolicy("dual-throttle")
            .Build();

        var active = registry.GetPolicy("dual-throttle")!;
        var first = await active.AcquireAsync("tenant:42", permits: 1);
        var second = await active.AcquireAsync("tenant:42", permits: 1);

        // Second call is rejected by 'sustained'; 'burst' permits are rolled back automatically.
        var burstProbe = await burst.AcquireAsync("tenant:42", permits: 1);
        Console.WriteLine($"First={first.Value.IsAcquired}, SecondRejected={!second.Value.IsAcquired}, BurstRemaining={burstProbe.Value.RemainingPermits}");
    }
}
```

### Explanation
`CompositeRateLimiter` captures a `RateLimitRollbackToken` from each `IAsyncRollbackableRateLimiter` child stage. When `sustained` rejects the second request, `CompositeRateLimiter` executes `burst.RollbackAsync(token)` scoped to the exact epoch so `burst` retains its unconsumed permits.

### Best Practices
- Place faster or stricter in-memory limiters before distributed Redis stages inside `CompositeRateLimiter` to minimize Redis round-trips on rejected requests.
- Implement `IAsyncRollbackableRateLimiter` on any custom stateful limiter used inside a composite chain.

### Common Pitfalls
- Implementing only `IRateLimiter` on a custom window limiter inside `CompositeRateLimiter` prevents upstream quota compensation when a downstream stage rejects.

---

## Recipe 6: Distributed Redis Token Bucket & Shared Connection Multiplexer

### Problem
Horizontally scaled API pods need burst-tolerant rate limiting backed by Redis without opening redundant TCP connections per subsystem.

### Solution
Register a shared `IConnectionMultiplexer` with `AddRedisTokenBucketRateLimiting` and optionally `AddRedisDefensiveLockout` so all distributed Redis subsystems share the connection pool cleanly.

### Complete Code
```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var redisMux = ConnectionMultiplexer.Connect("localhost:6379,abortConnect=false,connectTimeout=500");

builder.Services.AddRedisTokenBucketRateLimiting(redisMux, options =>
{
    options.KeyPrefix = "gateway:tb:";
    options.TokenLimit = 100;
    options.TokensPerPeriod = 20;
    options.ReplenishmentPeriod = TimeSpan.FromSeconds(1);
    options.Database = 0;
});

builder.Services.AddRedisDefensiveLockout(
    redisMux,
    configureLockout: l => { l.MaxFailedAttempts = 5; },
    configureRedis: r => { r.KeyPrefix = "gateway:lockout:"; });

builder.Services.AddHttpRateLimiting();

var app = builder.Build();
app.UseDefensiveLockout();
app.UseHttpRateLimiting();
app.MapGet("/api/payments", () => Results.Ok());
app.Run();
```

### Explanation
Passing an existing `IConnectionMultiplexer` registers it without assuming ownership of its disposal inside the limiter, while executing atomic Hash-based Lua scripts (`RedisTokenBucketRateLimiter`) and colocated cluster hash-tagged lockout scripts (`RedisDefensiveLockoutStore`) synchronized by `REDIS TIME`.

### Best Practices
- Keep `RedisDefensiveLockoutOptions.KeyPrefix` free of `{` and `}` characters (enforced by property setter validation) so colocated Redis Cluster hash tags remain valid.
- Omit custom `TimeProvider` in production so Lua scripts use authoritative `redis.call('TIME')` across all pods.

### Common Pitfalls
- Setting `RedisRateLimiterOptions.MaxPermits` above `RedisRateLimiterOptions.MaxSupportedPermits` (`100_000`) throws `ArgumentOutOfRangeException` at registration time.
