# Performance & Allocation Profile — EricksonLopez.RateLimiting

Benchmark metrics, zero-allocation lease designs, and throughput comparisons for `EricksonLopez.RateLimiting`.

---

## 1. Zero-Allocation Lease Architecture

Standard BCL `System.Threading.RateLimiting.RateLimitLease` is an abstract class requiring heap allocation (40 bytes per lease evaluation in .NET 10 benchmarks). In high-throughput APIs handling 100,000 requests/second, this generates ~4.0 MB/second of unnecessary garbage collection pressure.

`EricksonLopez.RateLimiting` introduces a `readonly record struct RateLimitLease` with value semantics:
- **Heap Allocation**: Exactly **0 bytes** per acquisition on the hot path.
- **Latency**: Sub-nanosecond check for permitted leases.

---

## 2. Micro-Benchmarks (.NET 10.0.14 x64)

Benchmarks executed with BenchmarkDotNet v0.15.8 (`DefaultJob`) on AMD Ryzen 7 9800X3D (4.70 GHz, X64 RyuJIT x86-64-v4):

| Rate Limiter Operation | Mean Latency | StdDev | Allocated | Notes |
|---|---:|---:|---:|:---|
| `RateLimitLease.Successful()` (`ZeroAllocation`) | 0.001 ns | 0.002 ns | **0 B** | Stack-allocated `readonly record struct` |
| In-Memory Fixed Window (`TryAcquire`) | 53.10 ns | 0.35 ns | **0 B** | `ISynchronousRateLimiter` zero-alloc path |
| In-Memory Token Bucket (`TryAcquire`) | 76.20 ns | 0.45 ns | **0 B** | `ISynchronousRateLimiter` zero-alloc path |
| In-Memory Sliding Window (`TryAcquire`) | 85.13 ns | 0.42 ns | **0 B** | `ISynchronousRateLimiter` zero-alloc path |
| In-Memory Concurrency (`AcquireAndDispose`) | 46.39 ns | 0.44 ns | 248 B | `Task<Result<RateLimitLease>>` + `OneShotDisposer` |
| In-Memory Fixed Window (`AcquireAsync`) | 69.37 ns | 2.19 ns | 144 B | Async `IRateLimiter` contract |
| In-Memory Token Bucket (`AcquireAsync`) | 91.84 ns | 3.14 ns | 144 B | Async `IRateLimiter` contract |
| In-Memory Sliding Window (`AcquireAsync`) | 100.54 ns | 6.35 ns | 144 B | Async `IRateLimiter` contract |
| Composite 2-Stage (`AcquireAsync`) | 340.41 ns | 3.94 ns | 712 B | Multi-stage conjunction + rollback tracking |
| BCL `TokenBucketRateLimiter` (`AttemptAcquire`) | 15.09 ns | 0.09 ns | 40 B | Reference class `RateLimitLease` allocation |

---

## 3. Native AOT & Trimming Guarantees

All rate limiting primitives are 100% Native AOT trim-safe (`IsAotCompatible=true`, `EnableTrimAnalyzer=true`). IP normalization operates over `ReadOnlySpan<char>` without intermediate string splitting, and device-token normalization applies deterministic SHA-256 hashing over UTF-8 byte spans.
