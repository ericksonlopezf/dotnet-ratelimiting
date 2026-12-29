# Migration Guide: `v1.0.0` → `v2.0.0` (`EricksonLopez.RateLimiting`)

This guide consolidates all breaking changes, dependency upgrades, behavioral refinements, and rolling migration steps when upgrading from NuGet `1.0.0` (`EricksonLopez.RateLimiting`, `EricksonLopez.RateLimiting.AspNetCore`, `EricksonLopez.RateLimiting.Redis`) to `2.0.0`.

---

## 1. Summary of Breaking Dimensions (SemVer 2.0.0)

| ID | Category | Change Summary | Action Required |
|---|---|---|---|
| **BC-000** | **Dependency Bump** | `EricksonLopez.Result` upgraded from `3.0.0` to **`4.0.0`**. `Result<T>` and `Error` appear on public interfaces (`IRateLimiter`, `RateLimitingMiddlewareOptions`). | Upgrade direct `EricksonLopez.Result` references in consuming projects to `4.0.0`. |
| **BC-001** | **Options & Precondition Bounds** | `RateLimiterOptions.SegmentsPerWindow` enforces `1 <= SegmentsPerWindow <= 10,000`; `RedisRateLimiterOptions.MaxPermits` enforces `<= 100,000` (`MaxSupportedPermits`); policy builders reject null/whitespace names eagerly. | Validate configuration values stay within documented bounds. |
| **BC-002** | **Composite Atomic Rollback** | `CompositeRateLimiter` rolls back permits via `IAsyncRollbackableRateLimiter` / `RateLimitRollbackToken` across both in-memory and Redis limiters on downstream stage rejection. | Custom limiters supporting rollback can implement `IAsyncRollbackableRateLimiter`; existing `IRateLimiter` callers need no changes. |
| **BC-003** | **HTTP Rejection Payload & Headers** | `RateLimitingMiddleware` JSON-encodes rejection bodies (`JsonEncodedText.Encode`), clamps `Retry-After` to `[1, int.MaxValue]`, and guards `!context.Response.HasStarted`. | Parse 429 JSON responses with `System.Text.Json`; expect minimum `Retry-After: 1`. |
| **BC-004** | **Redis TTL, `TIME`, & Cold-Key Behavior** | Redis Lua scripts default to `redis.call('TIME')`, preserve microsecond precision (`string.format('%.0f', ...)`), clamp `ttl_ms >= 1`, clamp `RemainingPermits >= 0`, and skip cold-key Redis writes on rejection. | Expect `RemainingPermits >= 0` on rejected multi-permit calls and authoritative Redis server time by default. |
| **BC-005** | **Saturating `DateTimeOffset` Math** | `ResetTime` calculations saturate to `DateTimeOffset.MaxValue` instead of throwing `ArgumentOutOfRangeException`. | Update boundary assertions checking upper-bound timestamps to expect `DateTimeOffset.MaxValue`. |
| **BC-006** | **Synchronized Partition Eviction** | Concurrent eviction uses `TryRetireIfIdle` atomically under partition locks so concurrent requests never double-admit up to $2\times$ `PermitLimit`. | Ensure `MaxPartitions` (`10,000` default) covers peak active keys. |
| **BC-007** | **Default Partition Key Strategy & Policy Scoping** | `RateLimitingMiddlewareOptions.KeyCompatibilityMode` defaults to `PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp` (authenticated claims + percent-escaping + `ClientIpNormalizer`); `ScopePartitionKeyToPolicyName` is opt-in (`false` by default). | During rolling multi-pod upgrades (`1.0.0` + `2.0.0` sharing Redis), set `KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly` temporarily until all pods run `2.0.0`. |
| **BC-008** | **Pure `.NET 10 LTS` (`net10.0`) Runtime Floor** | All 3 packages exclusively target `net10.0` (`LangVersion=14.0`, `System.Threading.Lock`, `Guid.CreateVersion7`, `MeterVersion = "2.0.0"`), retiring `net8.0` and `net9.0` multi-targeting. | Target `.NET 10.0 LTS` (`net10.0`) in consuming projects. |
| **BC-009** | **Isolated Redis Connection Provider** | `AddRedisRateLimiting(configure)` and `AddRedisTokenBucketRateLimiting(configure)` no longer implicitly register `IConnectionMultiplexer` in DI when none is pre-registered. | Register `IConnectionMultiplexer` explicitly or pass it to the `connectionMultiplexer` overload if your app resolves it from DI. |

---

## 2. Step-by-Step Upgrade Checklist

1. **Upgrade `EricksonLopez.Result` (`3.0.0` → `4.0.0`)**
   Ensure `Directory.Packages.props` pins `EricksonLopez.Result` `4.0.0` alongside the `2.0.0` rate limiting packages referenced in your projects:
   ```xml
   <ItemGroup>
     <PackageReference Include="EricksonLopez.Result" />
     <PackageReference Include="EricksonLopez.RateLimiting" />
     <PackageReference Include="EricksonLopez.RateLimiting.AspNetCore" />
     <PackageReference Include="EricksonLopez.RateLimiting.Redis" />
   </ItemGroup>
   ```

2. **Rolling Upgrades Sharing Redis Keys (`PartitionKeyCompatibilityMode`)**
   If `1.0.0` and `2.0.0` pods share the same Redis cluster during a canary/blue-green rollout:
   ```csharp
   using EricksonLopez.RateLimiting.AspNetCore;
   using Microsoft.Extensions.DependencyInjection;

   services.AddRateLimiting(
       policies =>
       {
           policies.AddSlidingWindow("api", o =>
           {
               o.PermitLimit = 100;
               o.Window = TimeSpan.FromMinutes(1);
           });
       },
       middleware =>
       {
           // Step 1 (Canary rollout): match v1.0.0 keys while mixed fleet runs
           middleware.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly;
           middleware.ScopePartitionKeyToPolicyName = false;
       });
   ```
   Once 100% of replicas run `2.0.0`, remove `V1LegacyRemoteIpOnly` (restoring `V2AuthenticatedClaimsAndNormalizedIp`) and optionally enable `ScopePartitionKeyToPolicyName = true` if multiple policies share a single distributed Redis key namespace.

3. **Middleware Registration & Endpoint Policies**
   Ensure DI registration and pipeline activation use canonical `2.0.0` extension methods:
   ```csharp
   using EricksonLopez.RateLimiting.AspNetCore;
   using Microsoft.AspNetCore.Builder;
   using Microsoft.AspNetCore.Http;

   app.UseHttpRateLimiting();
   app.MapGet("/orders", () => Results.Ok()).RequireDistributedRateLimiting("orders-policy");
   ```

4. **Adopt Zero-Allocation Synchronous Fast Path Where Applicable**
   In-memory limiters (`FixedWindowRateLimiter`, `SlidingWindowRateLimiter`, `TokenBucketRateLimiter`, `ConcurrencyRateLimiter`) implement `ISynchronousRateLimiter`:
   ```csharp
   using EricksonLopez.RateLimiting;

   if (limiter is ISynchronousRateLimiter syncLimiter &&
       syncLimiter.TryAcquire("tenant:abc", permits: 1, out var lease))
   {
       using (lease)
       {
           // Fast synchronous path: 0 B heap allocation
       }
   }
   ```

5. **Optional Security Hardening Additions (`2.0.0`)**
   - `AddDefensiveLockout(...)` / `UseDefensiveLockout()` + `InMemoryDefensiveLockoutStore` / `RedisDefensiveLockoutStore` for brute-force IP and SHA-256-hashed `Device-Token` protection.
   - `ClientIpNormalizer` for canonical IPv4/IPv6 normalization (rejecting octal IPv4 and non-link-local zone IDs).
