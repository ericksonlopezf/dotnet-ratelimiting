# High-Throughput Hot-Path Allocation Profile & Benchmark Analysis

> **Execution Environment:**
> - **OS:** Windows 11 (X64 RyuJIT x86-64-v4)
> - **CPU:** AMD Ryzen 7 9800X3D (8 cores, 8 threads, 4.70 GHz)
> - **Runtime:** .NET 10.0.14 (10.0.1426.52326, Pure `.NET 10 LTS` / `net10.0`)
> - **Benchmark Framework:** BenchmarkDotNet v0.15.8 (`DefaultJob`) with `[MemoryDiagnoser]`
> - **Baseline Reference:** `benchmarks/results/baseline.json`

---

## 1. Architectural Allocation Profile (Zero-Allocation Contract)

In high-throughput microservices handling hundreds of thousands of requests per second, heap allocations inside rate limiter checks trigger frequent Gen0/Gen1 Garbage Collection pauses, degrading tail latency (p99/p99.9).

`EricksonLopez.RateLimiting` guarantees **0 bytes allocated** on the lease return path by designing `RateLimitLease` as a `readonly record struct`:

```csharp
public readonly record struct RateLimitLease(
    bool IsAcquired,
    int RemainingPermits,
    TimeSpan? RetryAfter = null,
    DateTimeOffset? ResetTime = null,
    Action? DisposeAction = null,
    int? Limit = null) : IDisposable
```

Passed entirely via CPU registers and stack frames, it ensures zero heap allocation per request check. The optional `DisposeAction` allows `ConcurrencyRateLimiter` to release concurrency slots deterministically without requiring heap-allocated state machines. The `Limit` property carries policy quota metadata for `X-RateLimit-Limit` header reporting without runtime lookups.

In contrast, standard alternatives (e.g. `System.Threading.RateLimiting` in BCL and `RedisRateLimiting`) allocate reference-type classes (`RateLimitLease` class instances) on each request, inducing continuous Gen 0 churn.

---

## 2. Empirical Benchmark Telemetry

The following measurements reflect the latest `DefaultJob` empirical verification run validated against CI regression ceilings (`115–155 ns` / `0 B` on `TryAcquire` and `RateLimitLease`) in `benchmarks/results/baseline.json` by `scripts/verify-benchmark-gate.ps1`:

| Benchmark Method | Target Algorithm | Mean Latency | Heap Allocated | Zero-Alloc Invariant |
|---|---|:---:|:---:|:---:|
| `EricksonLopez_RateLimitLease_Struct_ZeroAllocation` | Struct Lease Instantiation & Deconstruction | **0.001 ns** | **0 B** | **VERIFIED (0 B)** |
| `EricksonLopez_FixedWindow_TryAcquire` | Fixed Window Zero-Alloc Sync Fast Path | **53.10 ns** | **0 B** | **VERIFIED (0 B)** |
| `EricksonLopez_TokenBucket_TryAcquire` | Token Bucket Zero-Alloc Sync Fast Path | **76.20 ns** | **0 B** | **VERIFIED (0 B)** |
| `EricksonLopez_SlidingWindow_TryAcquire` | Sliding Window Zero-Alloc Sync Fast Path | **85.13 ns** | **0 B** | **VERIFIED (0 B)** |
| `EricksonLopez_FixedWindow_AcquireAsync` | Fixed Window Async Contract | **69.37 ns** | 144 B | Evaluated |
| `EricksonLopez_SlidingWindow_AcquireAsync` | Segmented Sliding Window Ring-Buffer | **100.54 ns** | 144 B | Evaluated |
| `EricksonLopez_TokenBucket_AcquireAsync` | Continuous Token Replenishment | **91.84 ns** | 144 B | Evaluated |
| `BCL_TokenBucket_AttemptAcquire` | `System.Threading.RateLimiting.TokenBucketRateLimiter` | 15.09 ns | 40 B | BCL Baseline |

---

## 3. Automated Benchmark Regression Quality Gate

The continuous integration pipeline enforces automated benchmark regression validation on every pull request targeting `main` or `develop` via `.github/workflows/benchmark-regression-gate.yml`:

```
┌────────────────────────────────────────────────────────────────────────┐
│               AUTOMATED BENCHMARK REGRESSION QUALITY GATE              │
├────────────────────────────────┬───────────────────────────────────────┤
│ Metric                         │ Strict Invariant                      │
├────────────────────────────────┼───────────────────────────────────────┤
│ 1. Heap Allocation Invariant   │ 0 B allocated on ZeroAllocPattern     │
│                                │ (Bind|Map|Tap|ZeroAlloc|*_TState|     │
│                                │  *_TryAcquire|*_ZeroAllocation)       │
├────────────────────────────────┼───────────────────────────────────────┤
│ 2. Maximum Latency Regression  │ Mean latency must not regress > 5.0%   │
│                                │ compared to baseline.json             │
└────────────────────────────────┴───────────────────────────────────────┘
```

---

## 4. Verification Suite & Local Reproducibility

The benchmark project is located in:
📂 [`benchmarks/EricksonLopez.RateLimiting.Benchmarks`](../../benchmarks/EricksonLopez.RateLimiting.Benchmarks)

To run the complete benchmark suite locally:
```bash
dotnet run --project benchmarks/EricksonLopez.RateLimiting.Benchmarks/EricksonLopez.RateLimiting.Benchmarks.csproj --configuration Release --framework net10.0 -- --filter "*" --job short --exporters json --memory --artifacts ./benchmarks/pr-results
```

To assert results against the regression quality gate:
```powershell
pwsh ./scripts/verify-benchmark-gate.ps1 -ReportDir ./benchmarks/pr-results -BaselinePath ./benchmarks/results/baseline.json -MaxLatencyRegressionPercent 5.0
```
