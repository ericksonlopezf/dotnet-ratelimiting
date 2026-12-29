# EricksonLopez.RateLimiting

High-throughput, distributed, zero-allocation rate limiting engine and ASP.NET Core middleware for modern .NET.

[![CI](https://img.shields.io/github/actions/workflow/status/ericksonlopezf/dotnet-ratelimiting/ci.yml?branch=main&style=for-the-badge&logo=githubactions&logoColor=white&label=CI)](https://github.com/ericksonlopezf/dotnet-ratelimiting/actions)
[![Coverage](https://img.shields.io/codecov/c/github/ericksonlopezf/dotnet-ratelimiting?style=for-the-badge&logo=codecov&logoColor=white)](https://codecov.io/gh/ericksonlopezf/dotnet-ratelimiting)
[![Quality Gate](https://img.shields.io/sonar/quality_gate/ericksonlopezf_dotnet-ratelimiting?server=https%3A%2F%2Fsonarcloud.io&style=for-the-badge&logo=sonarcloud&logoColor=white)](https://sonarcloud.io/summary/new_code?id=ericksonlopezf_dotnet-ratelimiting)
[![Mutation Score](https://img.shields.io/badge/Mutation_Score-%E2%89%A595%25-brightgreen?style=for-the-badge&logo=stryker&logoColor=white)](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/ci-cd-pipeline.md)
[![NuGet](https://img.shields.io/nuget/v/EricksonLopez.RateLimiting?style=for-the-badge&logo=nuget&logoColor=white&color=512BD4)](https://www.nuget.org/packages/EricksonLopez.RateLimiting)
[![NuGet Downloads](https://img.shields.io/nuget/dt/EricksonLopez.RateLimiting?style=for-the-badge&logo=nuget&logoColor=white&color=004880)](https://www.nuget.org/packages/EricksonLopez.RateLimiting)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg?style=for-the-badge)](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0_LTS-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=for-the-badge)](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot)

---

`EricksonLopez.RateLimiting` is a deterministic inbound rate limiting library for `.NET 10 LTS` (`net10.0`) services and HTTP APIs. Built around `IRateLimiter` returning `Task<Result<RateLimitLease>>`, it avoids heap allocations on lease issuance via `readonly record struct RateLimitLease`, enforces explicit Fail-Open or Fail-Closed infrastructure degradation, executes atomic single-round-trip Redis Lua scripts, supports Native AOT without reflection, and emits OpenTelemetry `System.Diagnostics.Metrics` counters.

---

## Table of Contents

- [What Problem It Solves](#-what-problem-it-solves)
- [Key Features](#-key-features)
- [Ecosystem](#-ecosystem)
- [Documentation](#-documentation)
  - [Step-by-Step Interactive Showcase (Samples: Levels 00 to 11)](#-step-by-step-interactive-showcase-samples-levels-00-to-11)
  - [Technical Reference & Architecture Guides](#-technical-reference--architecture-guides)
  - [Architectural Decision Records (ADRs)](#-architectural-decision-records-adrs)
  - [Runnable Demonstrations & Sample Applications](#-runnable-demonstrations--sample-applications)
- [Installation](#-installation)
  - [1. Core In-Memory Engine (Required)](#1-core-in-memory-engine-required)
  - [2. ASP.NET Core Middleware & Endpoint Conventions](#2-aspnet-core-middleware--endpoint-conventions)
  - [3. Distributed Redis Rate Limiting Provider](#3-distributed-redis-rate-limiting-provider)
  - [4. Direct PackageReference (Project File)](#4-direct-packagereference-project-file)
- [Quick Start](#-quick-start)
  - [1. Basic In-Memory Limiter & Direct Acquisition](#1-basic-in-memory-limiter--direct-acquisition)
  - [2. ASP.NET Core Pipeline & Minimal API Protection](#2-aspnet-core-pipeline--minimal-api-protection)
  - [3. Distributed Redis Coordination (Sliding Window & Token Bucket)](#3-distributed-redis-coordination-sliding-window--token-bucket)
  - [4. Zero-Allocation Struct Leases & Pattern Matching](#4-zero-allocation-struct-leases--pattern-matching)
  - [5. Resilient Fail-Open & RFC 7807 Problem Details](#5-resilient-fail-open--rfc-7807-problem-details)
- [Core Use Cases](#-core-use-cases)
  - [Use Case 1: Multi-Tier API Gateway with Named Policies & Endpoint Routing](#use-case-1-multi-tier-api-gateway-with-named-policies--endpoint-routing)
  - [Use Case 2: Multi-Tenant SaaS Isolation & Hierarchical Partitioning](#use-case-2-multi-tenant-saas-isolation--hierarchical-partitioning)
  - [Use Case 3: High-Availability Edge Microservices with Resilient Fail-Open Degradation](#use-case-3-high-availability-edge-microservices-with-resilient-fail-open-degradation)
  - [Use Case 4: Resource-Intensive Worker Throttling with Concurrency Limiter](#use-case-4-resource-intensive-worker-throttling-with-concurrency-limiter)
  - [Use Case 5: Multi-Interval Quota Protection with Composite Limiter](#use-case-5-multi-interval-quota-protection-with-composite-limiter)
  - [Use Case 6: Clean Architecture & CQRS Pipeline Throttling with Cancellation Support](#use-case-6-clean-architecture--cqrs-pipeline-throttling-with-cancellation-support)
- [Configuration & Integrations](#-configuration--integrations)
  - [ASP.NET Core Middleware Options](#aspnet-core-middleware-options)
  - [Standard HTTP Rate Limiting Headers](#standard-http-rate-limiting-headers)
  - [OpenTelemetry Metrics Integration](#opentelemetry-metrics-integration)
  - [Native AOT & Trimming Compatibility](#native-aot--trimming-compatibility)
  - [Distributed Redis Configuration](#distributed-redis-configuration)
  - [Fluent Policy Registry & Endpoint Conventions](#fluent-policy-registry--endpoint-conventions)
- [Testing & Quality](#-testing--quality)
  - [Quality Gates Matrix](#quality-gates-matrix)
  - [Deterministic Unit Testing with TimeProvider & FakeTimeProvider](#deterministic-unit-testing-with-timeprovider--faketimeprovider)
  - [Architecture Fitness Functions (System.Reflection)](#architecture-fitness-functions-systemreflection)
  - [Mutation Testing Certification (Stryker.NET)](#mutation-testing-certification-strykernet)
- [Performance Benchmarks](#-performance-benchmarks)
  - [Primary In-Memory Hot-Path Benchmark](#primary-in-memory-hot-path-benchmark)
  - [Architectural Allocation & Hot-Path Mechanics](#architectural-allocation--hot-path-mechanics)
- [Compatibility & Technical Matrix](#-compatibility--technical-matrix)
  - [Target Framework & Runtime Support](#target-framework--runtime-support)
  - [Error Codes & HTTP Mapping Matrix](#error-codes--http-mapping-matrix)
- [Architecture & Design Principles](#-architecture--design-principles)
  - [Inbound HTTP Middleware Pipeline Flow](#inbound-http-middleware-pipeline-flow)
  - [Partition Key Resolution Hierarchy](#partition-key-resolution-hierarchy)
  - [Resilient Degradation State Machine](#resilient-degradation-state-machine)
  - [Core Architectural Invariants](#core-architectural-invariants)
- [Best Practices & Anti-Patterns](#-best-practices--anti-patterns)
- [Troubleshooting & Common Pitfalls](#-troubleshooting--common-pitfalls)
- [Part of the EricksonLopez Ecosystem](#-part-of-the-ericksonlopez-ecosystem)
- [Contributing](#-contributing)
  - [Prerequisites](#prerequisites)
  - [Local Development Workflow](#local-development-workflow)
  - [Community & Governance Resources](#community--governance-resources)
- [License](#-license)

---

## 🎯 What Problem It Solves

In modern cloud-native architectures running on Kubernetes, rate limiting must be **atomic across distributed pods**, **safe against infrastructure outages**, and **free from garbage collection pauses**. Standard .NET primitives (`System.Threading.RateLimiting` and `Microsoft.AspNetCore.RateLimiting`) and legacy libraries force severe trade-offs in distributed enterprise environments:

### Traditional Pain Points & Flaws

1. **The In-Process Limitation of Standard BCL (`System.Threading.RateLimiting`)**: Standard BCL primitives provide zero distributed coordination out of the box. In Kubernetes clusters running $N$ container pods behind a load balancer, each pod maintains its own isolated in-memory counter. A tenant's allowed quota is multiplied by $N$, enabling quota evasion via simple round-robin traffic distribution.
2. **Hot-Path Heap Allocations and GC Pressure**: In the BCL, `RateLimitLease` is an abstract class requiring heap allocation on Gen 0 for every evaluation. At 50,000+ req/sec at an edge API gateway or ingress middleware, this continuous object churn triggers frequent Gen 0/Gen 1 GC pauses, introducing latency spikes and degrading p99 responsiveness.
3. **Race Conditions and Window Boundary Drift in Distributed Limiters**: Ad-hoc distributed limiters use naive Redis `INCR` + `EXPIRE` commands across multiple network round-trips. This introduces window transition races, key-expiration drift, and 2x burst leaking at interval boundaries.
4. **Brittle Infrastructure and Unhandled Exception Panics**: When Redis clusters experience network blips, failovers, or socket timeouts, conventional distributed libraries throw unhandled `RedisException` or `TimeoutException` instances, causing sudden HTTP 500 server crashes instead of resilient degradation.
5. **Naive IP Throttling**: Simple IP throttling penalizes entire corporate networks, university campuses, or mobile networks sharing NAT gateways or corporate egress proxies, instead of isolating specific authenticated users or tenants.

### How `EricksonLopez.RateLimiting` Solves This

- **Atomic Single Round-Trip Redis Lua Scripting**: Evaluates permits, prunes expired events, and computes mathematically exact `Retry-After` timestamps within a single atomic Lua script over Redis Sorted Sets (`ZSET`) or Hashes (`HSET`), eliminating multi-step race conditions.
- **Zero-Allocation Synchronous Fast Path & Lease Value Type**: `RateLimitLease` is modeled as an immutable `readonly record struct`, and in-memory limiters implement `ISynchronousRateLimiter.TryAcquire` (**0 bytes allocated on the managed heap per check** in `RateLimitingMiddleware` and direct calls; `144 B` `Task<Result<RateLimitLease>>` wrapper when calling async `IRateLimiter.AcquireAsync`).
- **Railway-Oriented Resilience (`Result<RateLimitLease>`)**: Infrastructure faults return typed `Result.Failure(RateLimitErrors.ConnectionFailed)` instead of throwing exceptions, enabling deterministic **Fail-Open** or **Fail-Closed** degradation without crashing processes.
- **Hierarchical Multi-Tenant Partitioning**: Enforces strict post-authentication identity resolution in order: Authenticated Tenant + User Claims (`tenant:{tid}:user:{uid}`) $\to$ Canonicalized Socket IP (`ClientIpNormalizer`) $\to$ `"anonymous"`.
- **Certified Native AOT & Trimming**: Built from the ground up with `<IsAotCompatible>true</IsAotCompatible>` and zero reflection on hot paths.

### Architectural Comparison Profile

| Feature | `EricksonLopez.RateLimiting` | BCL (`System.Threading.RateLimiting`) | `AspNetCoreRateLimit` | `RedisRateLimiting` |
|:---|:---:|:---:|:---:|:---:|
| **Distributed Multi-Pod Coordination** | ✅ Atomic Redis (1 round-trip Lua) | ❌ In-memory only | ⚠️ Non-atomic Redis (INCR+EXPIRE race) | ✅ Redis Lua |
| **Failure Degradation Model** | ✅ Explicit Railway `Result<T>` & Fail-Open | ❌ Unhandled exceptions | ❌ Silent failure / unhandled | ❌ Throws `RedisException` |
| **Hot-Path Allocations** | ✅ **0 bytes** on `ISynchronousRateLimiter.TryAcquire` & `RateLimitingMiddleware` in-memory fast path (`144 B` `Task<Result<RateLimitLease>>` on async `AcquireAsync`) | ⚠️ Heap-allocated `RateLimitLease` class (`40 B` sync) | ⚠️ Multiple allocations | ⚠️ Heap allocation (`RateLimitLease` class) |
| **Native AOT & Trimming** | ✅ 100% Verified & Certified | ✅ Verified | ❌ Incompatible (Reflection/JSON) | ⚠️ Unverified |
| **TimeProvider Testability** | ✅ Injected `TimeProvider` | ✅ Supported | ❌ Untestable (wall clock) | ❌ Untestable |
| **Named Policies & Endpoint Routing** | ✅ Fluent builder + Attributes | ✅ Supported | ⚠️ JSON file-based | ⚠️ Extension wrapper |
| **OpenTelemetry Metrics Built-in** | ✅ `System.Diagnostics.Metrics` | ⚠️ BCL standard only | ❌ None | ❌ None |

---

## ⚡ Key Features

- ⚡ **Zero-Allocation Lease Value Type**: `readonly record struct RateLimitLease` producing **0 B heap allocation** for the lease value itself, with fast-path `ConcurrentDictionary.TryGetValue` lookup and listener-gated telemetry (`0 B` via `ISynchronousRateLimiter.TryAcquire`; `69–101 ns`, `144 B` `Task<Result<RateLimitLease>>` wrapper per `AcquireAsync` call) — see [Performance Benchmarks](#-performance-benchmarks).
- 🔄 **Atomic Single Round-Trip Redis Lua Engine**: Precompiled SHA-1 Lua scripts for Sliding Window and Token Bucket eliminate multi-pod concurrency races.
- 🛡️ **Railway-Oriented Resilience**: Infrastructure failures surface as typed `Result.Failure(Error)` values with configurable Fail-Open or Fail-Closed posture.
- 📦 **Complete Algorithm Suite**:
  - **Sliding Window** (`SlidingWindowRateLimiter`): Segmented circular ring buffer preventing 2x boundary bursts.
  - **Token Bucket** (`TokenBucketRateLimiter`): Fractional microsecond continuous replenishment for burst-tolerant flows.
  - **Fixed Window** (`FixedWindowRateLimiter`): High-throughput discrete quota counter for calendar-aligned intervals.
  - **Concurrency Limiter** (`ConcurrencyRateLimiter`): Lock-free atomic CAS restriction with deterministic `IDisposable` lease release.
  - **Composite Multi-Interval Limiter** (`CompositeRateLimiter`): Cascading AND-logic composition with automatic permit rollback upon downstream rejection. Allocates one fixed-size array per call (see benchmark notes).
- 🏷️ **Named Policies & Minimal API Conventions**: Fluent builder `AddRateLimiting(policies => ...)` with `.RequireRateLimiting("policy")` and attributes.
- ⏱️ **First-Class TimeProvider Injection**: Fully testable and deterministic unit testing via `FakeTimeProvider` without wall-clock sleep delays.
- 📊 **Built-in OpenTelemetry Observability**: Native BCL `System.Diagnostics.Metrics.Meter` emitting `rate_limit.requests.total` and `rate_limit.lease.duration` with zero external dependencies.
- 🌐 **100% Native AOT & Trim-Safe**: Certified under `<IsAotCompatible>true</IsAotCompatible>` with zero reflection or dynamic code emission.

---

## 📦 Ecosystem

The solution is partitioned into three decoupled packages adhering to strict single responsibility and zero circular dependencies:

| Package | Version | Description |
|---|---|---|
| [`EricksonLopez.RateLimiting`](https://www.nuget.org/packages/EricksonLopez.RateLimiting) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.RateLimiting?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.RateLimiting) | Core Tier 0 abstractions, in-memory algorithms (Sliding Window, Token Bucket, Fixed Window, Concurrency, Composite), Named Policy Registry, and OpenTelemetry instrumentation. |
| [`EricksonLopez.RateLimiting.AspNetCore`](https://www.nuget.org/packages/EricksonLopez.RateLimiting.AspNetCore) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.RateLimiting.AspNetCore?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.RateLimiting.AspNetCore) | HTTP Tier 1 middleware, standard `X-RateLimit-*` response headers, endpoint conventions (`RequireDistributedRateLimiting`), and attributes. |
| [`EricksonLopez.RateLimiting.Redis`](https://www.nuget.org/packages/EricksonLopez.RateLimiting.Redis) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.RateLimiting.Redis?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.RateLimiting.Redis) | Distributed Tier 1 Sliding Window (ZSET) and Token Bucket (Hash) limiters backed by StackExchange.Redis using atomic single round-trip Lua scripts. |

---

## 📚 Documentation

> 🌐 **Official Portal & Landing:** [`https://ericksonlopez.dev/libraries/ratelimiting/`](https://ericksonlopez.dev/libraries/ratelimiting/) · [Conceptual Guides](https://ericksonlopez.dev/docs/ratelimiting/) · [API Reference](https://ericksonlopez.dev/api-reference/ratelimiting/)  
> 📂 **GitHub Documentation Hub:** [https://github.com/ericksonlopezf/dotnet-ratelimiting/tree/main/docs](https://github.com/ericksonlopezf/dotnet-ratelimiting/tree/main/docs)

### 🎓 Step-by-Step Interactive Showcase (Samples: Levels 00 to 11)

The official reference showcase is organized into 12 progressive pedagogical levels in [`samples/EricksonLopez.RateLimiting.Showcase`](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/README.md) (`docs/showcase/` hosts `api-inventory.md` and `functional-map.md` with `0` `level-*.md` files, while the 12 executable levels live in `samples/`):

| Level | Topic | Description |
|---|---|---|
| [**Level 00**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level00_Conceptual.cs) | **Conceptual & Invariant Foundation** | Core architectural principles, `ISynchronousRateLimiter.TryAcquire`, zero-allocation struct leases |
| [**Level 01**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level01_QuickStart.cs) | **Quick Start & Minimal Configuration** | In-memory DI registration, direct instantiation, and `Result<T>` envelope handling |
| [**Level 02**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level02_Configuration.cs) | **Complete Configuration & Native AOT** | Full options parameterization (including `DefensiveLockoutOptions`) and `JsonSerializerContext` |
| [**Level 03**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level03_RealWorldUseCases.cs) | **Real-World Partitioning & IP Normalization** | `ClientIpNormalizer`, `ResolveDefaultPartitionKey`, `PartitionKeyCompatibilityMode`, and multi-tenancy |
| [**Level 04**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level04_AdvancedIntegration.cs) | **Advanced Named Policies** | Fluent `RateLimiterPolicyBuilder`, named policy registry, and Minimal API endpoint conventions |
| [**Level 05**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level05_Processing.cs) | **Execution Mechanics & Epoch Rollback** | `ISynchronousRateLimiter`, `ConcurrencyRateLimiter`, and `IAsyncRollbackableRateLimiter` |
| [**Level 06**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level06_ErrorHandling.cs) | **Fault Models & Defensive Lockout** | `DefensiveLockoutMiddleware`, `InMemoryDefensiveLockoutStore`, Fail-Open/Fail-Closed, and `RateLimitLease` |
| [**Level 07**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level07_Scalability.cs) | **High-Throughput & OpenTelemetry Metrics** | `RateLimitingMetrics` (`StartTimestamp`, `RecordElapsed`, `RecordRequest`) with `MeterListener` |
| [**Level 08**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level08_Customization.cs) | **Custom Extensibility & Seam Replacement** | Custom `IRateLimiter`, `IAsyncRollbackableRateLimiter`, and `IDefensiveLockoutStore` seams |
| [**Level 09**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level09_Extensions.cs) | **Distributed Redis Adapters** | `RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`, and `RedisDefensiveLockoutStore` |
| [**Level 10**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level10_EnterpriseArchitecture.cs) | **Enterprise Multi-Layer Pipeline** | Cascading `CompositeRateLimiter` + `DefensiveLockoutMiddleware` + `RateLimitingMiddleware` |
| [**Level 11**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/samples/EricksonLopez.RateLimiting.Showcase/Levels/Level11_ComprehensiveApiCoverage.cs) | **Comprehensive API Coverage Gate** | Full end-to-end verification of default-null DI overloads, aliases, and public surface contracts |

### 📖 Technical Reference & Architecture Guides

- [**Getting Started**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/getting-started.md) — Installation, basic setup, and core concepts.
- [**Quick Start**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/quickstart.md) — Minimal runnable examples for Core, AspNetCore, and Redis.
- [**Architectural Justification**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/architectural-justification.md) — Fundamental invariants, Tier 4 edge protection boundaries, and memory layouts.
- [**System Architecture**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/architecture.md) — Component topology, synchronization primitives, and Mermaid 12 diagrams.
- [**Functional Map & Invariants**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/showcase/functional-map.md) — 5 formal invariant axes and Archetype II transition contracts.
- [**Public API Inventory**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/showcase/api-inventory.md) — Exhaustive AST-extracted 9-column catalog across all 3 `src/` packages.
- [**Official Production Cookbook**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/cookbook.md) — Production recipes for brute-force defense, fail-open, SaaS, and multi-interval quotas.
- [**Technical API Reference**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/api-reference.md) — Microsoft Learn style specifications for public contracts and members.
- [**Best Practices**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/best-practices.md) — Production guidelines for partition bounds, fail-open/closed posture, and tenancy.
- [**Performance Guide**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/performance.md) — Throughput tuning, `ISynchronousRateLimiter`, and GC minimization guidelines.
- [**Hot-Path Allocation Profile**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/benchmarks/hot-path-allocation-profile.md) — Empirical memory profiling, struct leases, and 0 B `TryAcquire` proofs.
- [**NuGet Packages Reference**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/nuget-packages.md) — Complete package matrix, dependency graph, target frameworks, and public API surface.
- [**CI/CD Pipeline & Quality Gates**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/ci-cd-pipeline.md) — Build automation, multi-stage matrix, Stryker mutation gate, and benchmark regression enforcement.
- [**Migration Guide (v1.0.0 to v2.0.0)**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/migration-v2.md) — Rolling upgrade instructions (`PartitionKeyCompatibilityMode`, `EricksonLopez.Result 4.0.0`, bounds, Redis clock/TTL).
- [**Troubleshooting & Diagnostics**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/troubleshooting.md) — Operational diagnostics, partition cardinality, and Redis degradation handling.
- [**FAQ**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/faq.md) — Frequently asked questions on resilience, zero-allocation design, and rollbacks.
- [**Changelog**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/CHANGELOG.md) — Release history and breaking-change notes grounded in repository history.

### 🏛️ Architectural Decision Records (ADRs)

| ADR | Title | Key Decision |
|---|---|---|
| [**ADR-001**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-001-distributed-rate-limiting.md) | Distributed Rate Limiting | Adopt atomic Redis Lua scripting over sorted sets to eliminate multi-pod race conditions. |
| [**ADR-002**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-002-package-existence-justification.md) | Package Existence & Invariant Justification | Autonomous Tier 4 Edge Protection ownership in adherence with Ecosystem Principles 14 & 15. |
| [**ADR-003**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-003-named-rate-limiting-policies-and-endpoint-routing.md) | Named Policies and Endpoint Routing | Fluent policy registry with evaluation precedence: Endpoint Metadata > Default Policy > Container. |
| [**ADR-004**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-004-resilient-degradation-and-middleware-callbacks.md) | Resilient Degradation & Middleware Callbacks | Railway-oriented `Result<RateLimitLease>` with configurable Fail-Open default and `OnRedisFailure` hooks. |
| [**ADR-005**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-005-opentelemetry-metrics-and-observability.md) | OpenTelemetry Metrics and Observability | Zero-allocation `System.Diagnostics.Metrics.Meter` instrumentation emitting requests and lease duration. |
| [**ADR-006**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-006-concurrency-rate-limiting.md) | Concurrency Rate Limiting & Zero-Allocation Lease Disposal | Lock-free CAS loop with deterministic `IDisposable` lease release without heap allocations. |
| [**ADR-007**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-007-composite-and-multi-interval-rate-limiting.md) | Composite and Multi-Interval Rate Limiting | Cascading AND-logic composition with automatic permit rollback upon downstream limiter rejection. |
| [**ADR-008**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-008-distributed-redis-token-bucket.md) | Distributed Redis Token Bucket | Atomic Redis hash-based token bucket supporting continuous fractional microsecond token replenishment. |
| [**ADR-009**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/adr/adr-009-partition-lifecycle-and-security-hardening.md) | Bounded Partition Lifecycle & Security Hardening | Bounded collections via `MaxPartitions`, idle pruning, overflow-safe arithmetic, `OneShotDisposer`, and cryptographic GUID salt. |

### 🧩 Runnable Demonstrations & Sample Applications

Explore complete, runnable sample projects in the official repository:

| Sample Project | Focus Area | Description |
|---|---|---|
| [**EricksonLopez.RateLimiting.Showcase**](https://github.com/ericksonlopezf/dotnet-ratelimiting/tree/main/samples/EricksonLopez.RateLimiting.Showcase) | **Complete 12-Level Reference** | Unified executable demonstration covering all algorithms, named policies, defensive lockout, Fail-Open resilience, Redis Lua coordination, and OpenTelemetry observability (`Level00`–`Level11`). |

---

## 📥 Installation

### 1. Core In-Memory Engine (Required)

Install the core library containing in-memory algorithms, abstractions, policy registry, and OpenTelemetry instrumentation:

```bash
dotnet add package EricksonLopez.RateLimiting
```

### 2. ASP.NET Core Middleware & Endpoint Conventions

Install the HTTP integration package for ASP.NET Core minimal APIs and controller pipelines:

```bash
dotnet add package EricksonLopez.RateLimiting.AspNetCore
```

### 3. Distributed Redis Rate Limiting Provider

Install the distributed Redis provider for Kubernetes and multi-instance cloud deployments:

```bash
dotnet add package EricksonLopez.RateLimiting.Redis
```

### 4. Direct PackageReference (Project File)

```xml
<ItemGroup>
  <PackageReference Include="EricksonLopez.RateLimiting" />
  <PackageReference Include="EricksonLopez.RateLimiting.AspNetCore" />
  <PackageReference Include="EricksonLopez.RateLimiting.Redis" />
</ItemGroup>
```

---

## 🚀 Quick Start

### 1. Basic In-Memory Limiter & Direct Acquisition

Direct usage of `SlidingWindowRateLimiter` or `FixedWindowRateLimiter` without HTTP middleware overhead:

```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;

// 1. Configure options: 100 permits per minute across 6 smoothing segments
var options = new RateLimiterOptions
{
    PermitLimit = 100,
    Window = TimeSpan.FromMinutes(1),
    SegmentsPerWindow = 6
};

// 2. Instantiate limiter (supports optional TimeProvider injection)
var limiter = new SlidingWindowRateLimiter(options);

// 3. Acquire permit atomically for a given partition key
var leaseResult = await limiter.AcquireAsync("tenant-123", permits: 1);

if (leaseResult.IsSuccess)
{
    using var lease = leaseResult.Value;
    if (lease.IsAcquired)
    {
        Console.WriteLine($"Permit granted! Remaining permits: {lease.RemainingPermits}");
    }
    else
    {
        Console.WriteLine($"Quota exceeded. Retry available in {lease.RetryAfter?.TotalSeconds:F0}s");
    }
}
```

---

### 2. ASP.NET Core Pipeline & Minimal API Protection

Protect endpoints declaratively using the high-performance ASP.NET Core middleware:

```csharp
using System;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

// 1. Register sliding window algorithm in DI
builder.Services.AddSlidingWindowRateLimiter(options =>
{
    options.PermitLimit = 60;
    options.Window = TimeSpan.FromMinutes(1);
    options.SegmentsPerWindow = 6;
});

// 2. Configure HTTP rate limiting middleware
builder.Services.AddHttpRateLimiting(options =>
{
    options.PermitCost = 1;
    options.PartitionKeyResolver = context =>
        context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
});

var app = builder.Build();

// 3. Register middleware before endpoints
app.UseHttpRateLimiting();

// Protected endpoint
app.MapGet("/api/data", () => Results.Ok(new { message = "Protected payload" }));

// Unprotected endpoint (exempt from rate limiting; use DisableDistributedRateLimiting when Microsoft.AspNetCore.Builder is imported)
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }))
   .DisableDistributedRateLimiting();

app.Run();
```

---

### 3. Distributed Redis Coordination (Sliding Window & Token Bucket)

Coordinate quotas atomically across horizontally scaled Kubernetes pods using Redis Lua scripts:

```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

// Connect to Redis with atomic sorted-set sliding window
builder.Services.AddRedisRateLimiting(options =>
{
    options.Configuration = "redis.internal.cluster:6379,abortConnect=false";
    options.KeyPrefix = "app:ratelimit:";
    options.MaxPermits = 1000;
    options.WindowDuration = TimeSpan.FromMinutes(1);
});

builder.Services.AddHttpRateLimiting();

var app = builder.Build();
app.UseHttpRateLimiting();

app.MapGet("/api/orders", () => Results.Ok(new { status = "Created" }));

app.Run();
```

---

### 4. Zero-Allocation Struct Leases & Pattern Matching

Evaluate `RateLimitLease` without heap allocations and leverage C# pattern matching on `Result<RateLimitLease>`:

```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.Result;

public static async Task ProcessRequestAsync(IRateLimiter limiter, string userId)
{
    var result = await limiter.AcquireAsync($"user:{userId}", permits: 1);

    // Pattern matching on Railway Result envelope
    switch (result)
    {
        case { IsSuccess: true, Value: { IsAcquired: true } lease }:
            Console.WriteLine($"[ALLOWED] Permits left: {lease.RemainingPermits}");
            break;

        case { IsSuccess: true, Value: { IsAcquired: false } lease }:
            Console.WriteLine($"[THROTTLED] Retry after: {lease.RetryAfter?.TotalSeconds}s");
            break;

        case { IsFailure: true } failure:
            Console.WriteLine($"[DEGRADED] Limiter infrastructure failed: {failure.Error.Description}");
            break;
    }
}
```

---

### 5. Resilient Fail-Open & RFC 7807 Problem Details

Guarantee high availability during Redis outages with deterministic Fail-Open posture and RFC 7807 error formatting:

```csharp
using System;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Http;

builder.Services.AddHttpRateLimiting(options =>
{
    // Fail-Open (default): allow traffic through without 500 crashes if Redis is unreachable
    options.FailClosed = false;

    // Custom 429 response format adhering to RFC 7807 Problem Details
    options.OnRejected = async (context, lease, ct) =>
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/problem+json";

        var retrySeconds = lease.RetryAfter?.TotalSeconds ?? 1;
        var problem = new
        {
            type = "https://tools.ietf.org/html/rfc6585#section-4",
            title = "Too Many Requests",
            status = 429,
            detail = $"Rate limit exceeded. Retry available in {Math.Ceiling(retrySeconds)} seconds.",
            instance = context.Request.Path.ToString()
        };

        await context.Response.WriteAsJsonAsync(problem, ct);
    };

    // Diagnostic callback on infrastructure failure (optional):
    // When FailClosed = false and the callback only emits headers/logs without starting a response,
    // the request proceeds directly to downstream endpoints (_next).
    options.OnInfrastructureFailure = (context, error, _) =>
    {
        context.Response.Headers["X-RateLimit-Degraded"] = "true";
        return Task.CompletedTask;
    };
});
```

---

## 💡 Core Use Cases

### Use Case 1: Multi-Tier API Gateway with Named Policies & Endpoint Routing

An API Gateway serving public consumers, authenticated subscribers, and internal partners. Using `AddRateLimiting(policies => ...)`, platform engineers configure strict quotas for public endpoints (`AddFixedWindow`), smooth burst quotas for subscribers (`AddSlidingWindow`), and high-burst limits for streaming clients (`AddTokenBucket`), applying them cleanly with `.RequireDistributedRateLimiting("policy")` (or `.RequireRateLimiting("policy")` when `Microsoft.AspNetCore.Builder` is not imported).

```csharp
builder.Services.AddRateLimiting(policies =>
{
    policies.AddFixedWindow("public", options =>
    {
        options.PermitLimit = 10;
        options.Window = TimeSpan.FromMinutes(1);
    });

    policies.AddSlidingWindow("authenticated", options =>
    {
        options.PermitLimit = 100;
        options.Window = TimeSpan.FromMinutes(1);
        options.SegmentsPerWindow = 6;
    });

    policies.SetDefaultPolicy("public");
});

app.MapGet("/api/public", () => Results.Ok()).RequireDistributedRateLimiting("public");
app.MapGet("/api/secure", () => Results.Ok()).RequireDistributedRateLimiting("authenticated");
```

### Use Case 2: Multi-Tenant SaaS Isolation & Hierarchical Partitioning

A multi-tenant cloud application where a single enterprise tenant triggers automated batch exports. Under the default `PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp` strategy, `RateLimitingMiddlewareOptions.ResolveDefaultPartitionKey` isolates authenticated traffic via `TenantClaimTypes` (`["tenant_id", "tid", "company_id"]`) and `UserClaimTypes` (`["sub", ClaimTypes.NameIdentifier, "uid"]`) with `%` / `:` escaping before falling back to `ClientIpNormalizer`:

```csharp
builder.Services.AddHttpRateLimiting(options =>
{
    // Built-in default (V2AuthenticatedClaimsAndNormalizedIp) inspects:
    //   1. TenantClaimTypes: "tenant_id", "tid", "company_id"
    //   2. UserClaimTypes:   "sub", ClaimTypes.NameIdentifier, "uid"
    //   3. Fallback:         ClientIpNormalizer.Normalize(RemoteIpAddress, "anonymous")
    options.TenantClaimTypes = ["tenant_id", "tid", "company_id"];
    options.UserClaimTypes = ["sub", System.Security.Claims.ClaimTypes.NameIdentifier, "uid"];

    // Optional override: only read a gateway-injected header when a trusted edge proxy strips client-supplied headers
    options.PolicyPartitionKeyResolvers["gateway-tenant"] = context =>
    {
        if (context.Request.Headers.TryGetValue("X-Tenant-Id", out var tenant) && !string.IsNullOrWhiteSpace(tenant))
        {
            return $"tenant:{tenant}";
        }

        return options.ResolveDefaultPartitionKey(context);
    };
});
```

### Use Case 3: High-Availability Edge Microservices with Resilient Fail-Open Degradation

In mission-critical e-commerce APIs, caching layers must not become a single point of failure. When Redis experiences a transient partition, `FailClosed = false` ensures requests continue uninterrupted by passing through to `_next` without enforcing rate limits. To add observability during degradation, configure the `OnRedisFailure` callback and emit any desired headers or metrics from within it — degradation headers are **not** emitted automatically.

### Use Case 4: Resource-Intensive Worker Throttling with Concurrency Limiter

A message processor or resource-intensive endpoint that must restrict simultaneous active executions to prevent database connection pool exhaustion. `ConcurrencyRateLimiter` enforces a strict ceiling of in-flight operations per partition key via lock-free atomic CAS loops, releasing the slot deterministically when the `RateLimitLease` struct is disposed.

```csharp
var concurrencyLimiter = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
{
    PermitLimit = 5,
    MaxPartitions = 10_000
});

var leaseResult = await concurrencyLimiter.AcquireAsync("heavy-worker");
if (leaseResult.IsSuccess && leaseResult.Value.IsAcquired)
{
    using var lease = leaseResult.Value; // Releases concurrency slot on Dispose
    await PerformHeavyDatabaseMigrationAsync();
}
```

### Use Case 5: Multi-Interval Quota Protection with Composite Limiter

An API requiring simultaneous burst protection (e.g., maximum 10 requests per second) alongside sustained subscription quotas (e.g., maximum 1,000 requests per hour). `CompositeRateLimiter` evaluates limiters sequentially with AND logic, automatically rolling back permits held in previous limiters if any subsequent limiter rejects the request.

```csharp
var burstLimiter = new TokenBucketRateLimiter(new RateLimiterOptions
{
    PermitLimit = 10,
    Window = TimeSpan.FromSeconds(1)
});

var sustainedLimiter = new SlidingWindowRateLimiter(new RateLimiterOptions
{
    PermitLimit = 1000,
    Window = TimeSpan.FromHours(1),
    SegmentsPerWindow = 12
});

var composite = new CompositeRateLimiter(burstLimiter, sustainedLimiter);
var leaseResult = await composite.AcquireAsync("subscriber-42");
```

### Use Case 6: Clean Architecture & CQRS Pipeline Throttling with Cancellation Support

In an application utilizing `EricksonLopez.Mediator` or custom CQRS command pipelines, rate limiting can be applied directly within command handlers using `IRateLimiter` or `IRateLimiterPolicyRegistry`, respecting `CancellationToken`:

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.Result;

public sealed class CreateOrderCommandHandler(IRateLimiter rateLimiter)
{
    public async Task<Result<Guid>> Handle(CreateOrderCommand command, CancellationToken ct)
    {
        var leaseResult = await rateLimiter.AcquireAsync($"order:{command.CustomerId}", permits: 1, ct);
        if (leaseResult.IsFailure)
        {
            return Result<Guid>.Failure(leaseResult.Error);
        }

        using var lease = leaseResult.Value;
        if (!lease.IsAcquired)
        {
            return Result<Guid>.Failure(Error.Failure("RateLimit.LimitExceeded", "Rate limit quota exceeded."));
        }

        // Process order creation safely...
        return Result<Guid>.Success(Guid.NewGuid());
    }
}
```

---

## 🔌 Configuration & Integrations

### ASP.NET Core Middleware Options

```csharp
builder.Services.AddHttpRateLimiting(options =>
{
    options.PermitCost = 1;
    options.FailClosed = false;

    // Custom partition key resolver
    options.PartitionKeyResolver = context =>
        context.User.Identity?.IsAuthenticated == true
            ? $"user:{context.User.FindFirst("sub")?.Value}"
            : $"ip:{context.Connection.RemoteIpAddress}";

    // Custom 429 response callback
    options.OnRejected = async (context, lease, ct) =>
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers[RateLimitingHeaders.RetryAfter] =
            Math.Ceiling(lease.RetryAfter?.TotalSeconds ?? 1).ToString();
        await context.Response.WriteAsync("Quota exceeded. Please retry later.", ct);
    };

    // Infrastructure failure callback (optional).
    // When FailClosed = false and the callback only emits diagnostic headers or logs without writing
    // a response body or setting StatusCode >= 400, the middleware automatically proceeds to _next.
    options.OnInfrastructureFailure = (context, error, _) =>
    {
        context.Response.Headers["X-RateLimit-Degraded"] = "true";
        return Task.CompletedTask;
    };
});
```

### Standard HTTP Rate Limiting Headers

The middleware automatically emits standard rate limit headers defined in `RateLimitingHeaders`:

| Header | Description | Example |
|---|---|---|
| `X-RateLimit-Limit` | Maximum permit quota allocated for the active window. | `100` |
| `X-RateLimit-Remaining` | Number of available permits remaining in the active window. | `42` |
| `X-RateLimit-Reset` | Unix timestamp (in seconds) when the active window resets. | `1772640000` |
| `Retry-After` | Cooldown duration in seconds before the client may retry (emitted on 429). | `15` |
| `X-RateLimit-Degraded` | **Not emitted automatically.** Must be set explicitly inside the `OnRedisFailure` callback when Redis infrastructure is unavailable. | `true` |

### OpenTelemetry Metrics Integration

Metrics are natively integrated via standard BCL `System.Diagnostics.Metrics.Meter` (`RateLimitingMetrics.MeterName`) with zero external dependencies:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(RateLimitingMetrics.MeterName);
        metrics.AddPrometheusExporter(); // Or AddOtlpExporter()
    });
```

#### Instruments Emitted

* **`rate_limit.requests.total`** (`Counter<long>`): Total permit requests.
  * Tag `limiter.type`: `sliding_window`, `token_bucket`, `fixed_window`, `concurrency`, `composite`, `redis_sliding_window`, `redis_token_bucket`.
  * Tag `status`: `acquired`, `rejected`, `failed`.
* **`rate_limit.lease.duration`** (`Histogram<double>`): Duration of acquisition attempt in milliseconds.
  * Tags: `limiter.type`, `status`.

### Native AOT & Trimming Compatibility

`EricksonLopez.RateLimiting` is 100% Native AOT and Trim compatible. Configure your application `.csproj`:

```xml
<PropertyGroup>
  <IsAotCompatible>true</IsAotCompatible>
  <EnableTrimAnalyzer>true</EnableTrimAnalyzer>
</PropertyGroup>
```

### Distributed Redis Configuration

Configure distributed rate limiters using `RedisRateLimiterOptions` and `RedisTokenBucketRateLimiterOptions`:

```csharp
// Distributed Sliding Window (Redis Sorted Set ZSET)
builder.Services.AddRedisRateLimiting(options =>
{
    options.Configuration = "localhost:6379,abortConnect=false,connectTimeout=500";
    options.KeyPrefix = "app:rl:";
    options.MaxPermits = 500;
    options.WindowDuration = TimeSpan.FromMinutes(1);
    options.Database = 0;
});

// Distributed Token Bucket (Redis Hash HSET)
builder.Services.AddRedisTokenBucketRateLimiting(options =>
{
    options.Configuration = "localhost:6379,abortConnect=false,connectTimeout=500";
    options.KeyPrefix = "app:tb:";
    options.TokenLimit = 300;
    options.TokensPerPeriod = 30;
    options.ReplenishmentPeriod = TimeSpan.FromSeconds(1);
    options.Database = 1;
});
```

### Fluent Policy Registry & Endpoint Conventions

Define granular named policies and apply them via Minimal API conventions:

```csharp
builder.Services.AddRateLimiting(policies =>
{
    policies.AddFixedWindow("tier-free", opt => { opt.PermitLimit = 10; opt.Window = TimeSpan.FromMinutes(1); });
    policies.AddSlidingWindow("tier-pro", opt => { opt.PermitLimit = 500; opt.Window = TimeSpan.FromMinutes(1); opt.SegmentsPerWindow = 6; });
    policies.AddTokenBucket("tier-burst", opt => { opt.PermitLimit = 1000; opt.Window = TimeSpan.FromSeconds(30); });
    policies.SetDefaultPolicy("tier-free");
});

app.MapGet("/api/free", () => Results.Ok()).RequireDistributedRateLimiting("tier-free");
app.MapGet("/api/pro", () => Results.Ok()).RequireDistributedRateLimiting("tier-pro");
app.MapGet("/api/unlimited", () => Results.Ok()).DisableDistributedRateLimiting();
```

---

## 🧪 Testing & Quality

The `EricksonLopez.RateLimiting` ecosystem is verified with a zero-tolerance quality harness across line coverage, branch coverage, method coverage, and mutation testing.

### Quality Gates Matrix

| Metric | Target | Verified Status | Result | Compliance |
|:---|:---:|:---:|:---:|:---:|
| **Line Coverage (Core)** | **≥ 95.0%** | **99.42%** (`1,207/1,214`) | Complete domain & rollback logic | **COMPLIANT** |
| **Line Coverage (AspNetCore)** | **≥ 95.0%** | **99.00%** (`399/403`) | Complete middleware verification | **COMPLIANT** |
| **Line Coverage (Redis)** | **≥ 95.0%** | **99.84%** (`640/641`) | Complete Lua & fallback verification | **COMPLIANT** |
| **Branch Coverage** | **≥ 85.0%** | **92.85% – 98.06%** | Core `98.06%`, AspNetCore `96.66%`, Redis `92.85%` | **COMPLIANT** |
| **Mutation Score (Stryker.NET)** | **≥ 95.0%** | **95.41% – 96.36%** | Core `95.41%`, AspNetCore `96.36%`, Redis `95.74%` | **CERTIFIED** |
| **Automated Test Suite** | **100% Pass** | **All Suites PASS** | Pure `net10.0` LTS verification (incl. Testcontainers Redis & Native AOT Smoke) | **COMPLIANT** |

### Deterministic Unit Testing with TimeProvider & FakeTimeProvider

Eliminate flaky tests and eliminate `Task.Delay` sleep overhead by injecting `FakeTimeProvider`:

```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public class RateLimiterTests
{
    [Fact]
    public async Task SlidingWindow_ReplenishesPermits_WhenTimeAdvances()
    {
        var fakeTime = new FakeTimeProvider();
        var options = new RateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        };

        var limiter = new SlidingWindowRateLimiter(options, fakeTime);

        // 1. Consume all permits
        var lease1 = await limiter.AcquireAsync("test-key");
        var lease2 = await limiter.AcquireAsync("test-key");
        Assert.True(lease1.Value.IsAcquired);
        Assert.True(lease2.Value.IsAcquired);

        // 2. Next attempt rejected within same window
        var rejectedLease = await limiter.AcquireAsync("test-key");
        Assert.False(rejectedLease.Value.IsAcquired);

        // 3. Fast-forward time deterministically without wall-clock sleep
        fakeTime.Advance(TimeSpan.FromMinutes(1));

        // 4. Quota replenished
        var leaseAfterReset = await limiter.AcquireAsync("test-key");
        Assert.True(leaseAfterReset.Value.IsAcquired);
    }
}
```

### Architecture Fitness Functions (System.Reflection)

Structural architectural invariants are verified via strong-name compatible `System.Reflection` fitness functions (`ArchitectureRulesTests.cs`) on every continuous integration build:
- Implementation classes (`*Partition`, `*RateLimiter`, `RateLimitingMiddleware`) are strictly `sealed`.
- Zero forbidden coupling: Core Tier 0 does not reference ASP.NET Core or StackExchange.Redis.
- Public APIs strictly adhere to the `One Type Per File` rule and contain zero `[Obsolete]` members.

### Mutation Testing Certification (Stryker.NET)

Mutation testing is executed against all projects via Stryker.NET v5.0.0 with strict thresholds (`high=100`, `low=98`, `break=95`):
- Dedicated profiles: `stryker-core-config.json` (**95.41%**), `stryker-aspnetcore-config.json` (**96.36%**), `stryker-redis-config.json` (**95.74%**).
- Automated regression and gate test suites are enforced in CI via `scripts/verify-mutation-gate.js` and `scripts/verify-benchmark-gate.ps1`.

---

## ⚡ Performance Benchmarks

> **Environment:** .NET 10.0.14 (10.0.1426.52326), X64 RyuJIT x86-64-v4, AMD Ryzen 7 9800X3D 4.70GHz (8C/8T), BenchmarkDotNet v0.15.8 (`DefaultJob`)

### Primary In-Memory Hot-Path Benchmark

| Operation | Mean | Error | StdDev | Median | Allocated | Notes |
|:---|---:|---:|---:|---:|:---:|:---|
| `RateLimitLease.Successful()` | 0.001 ns | 0.003 ns | 0.002 ns | 0.000 ns | **0 B** | Stack-allocated `readonly record struct` |
| `FixedWindow.TryAcquire()` | 53.10 ns | 0.38 ns | 0.35 ns | 53.01 ns | **0 B** | Synchronous `ISynchronousRateLimiter` zero-alloc fast path |
| `TokenBucket.TryAcquire()` | 76.20 ns | 0.48 ns | 0.45 ns | 76.13 ns | **0 B** | Synchronous `ISynchronousRateLimiter` zero-alloc fast path |
| `SlidingWindow.TryAcquire()` | 85.13 ns | 0.47 ns | 0.42 ns | 85.16 ns | **0 B** | Synchronous `ISynchronousRateLimiter` zero-alloc fast path |
| `Concurrency.AcquireAndDispose()` | 46.39 ns | 0.52 ns | 0.44 ns | 46.42 ns | **248 B** | `Task<Result<RateLimitLease>>` + `OneShotDisposer` |
| `FixedWindow.AcquireAsync()` | 69.37 ns | 1.41 ns | 2.19 ns | 69.91 ns | **144 B** | `Task<Result<RateLimitLease>>` async state machine |
| `TokenBucket.AcquireAsync()` | 91.84 ns | 1.82 ns | 3.14 ns | 92.15 ns | **144 B** | `Task<Result<RateLimitLease>>` async state machine |
| `SlidingWindow.AcquireAsync()` | 100.54 ns | 2.17 ns | 6.35 ns | 101.89 ns | **144 B** | `Task<Result<RateLimitLease>>` async state machine |
| `Composite.AcquireAsync()` | 340.41 ns | 4.21 ns | 3.94 ns | 340.67 ns | **712 B** | 2-stage conjunction + rollback lease tracking |

> [!NOTE]
> **Benchmark Sources & Regression Gate (`benchmarks/results/baseline.json`):** The empirical timings above match [`docs/performance.md`](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/performance.md) and [`docs/benchmarks/hot-path-allocation-profile.md`](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/docs/benchmarks/hot-path-allocation-profile.md). Automated CI regression enforcement in [`benchmarks/results/baseline.json`](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/benchmarks/results/baseline.json) pins the exact zero-allocation invariants (`0 B` on `TryAcquire` and `RateLimitLease`) alongside CI latency ceilings (`115–155 ns`).

### Architectural Allocation & Hot-Path Mechanics

1. **Stack-Allocated Struct Leases**: `RateLimitLease` is an immutable `readonly record struct` passed via CPU registers and stack frames (`0 B` for the lease value itself); the `144 B` allocation in `AcquireAsync` is the async `Task<Result<RateLimitLease>>` state machine required by the `IRateLimiter` interface contract.
2. **Fast-Path Partition Lookup & Bounded Cardinality**: Existing partitions are resolved via lock-free `ConcurrentDictionary.TryGetValue` without closure allocations, and new-key creation is bounded by `_partitions.Count >= _maxPartitions` with throttled idle-partition pruning (`TryRetireIfIdle`).
3. **Listener-Gated Telemetry**: `RateLimitingMetrics.StartTimestamp()` gates `Stopwatch.GetTimestamp()` OS syscalls on `LeaseDuration.Enabled`, eliminating ~55 ns of timer overhead when no OpenTelemetry `MeterListener` is attached.
4. **Deterministic Concurrency Disposal**: Concurrency slots and composite rollbacks are released via atomic `Interlocked.Exchange` one-shot gates (`OneShotDisposer` and `IRollbackableRateLimiter`).
5. **Precompiled Lua SHA-1**: Distributed Redis operations execute single-round-trip Lua scripts using Redis server `TIME` for monotonic cross-pod coordination.

---

## 🌐 Compatibility & Technical Matrix

### Target Framework & Runtime Support

| Package | .NET 10.0 LTS (`net10.0`) | Native AOT | Trimmable | Notes |
|:---|:---:|:---:|:---:|:---|
| `EricksonLopez.RateLimiting` | ✅ | ✅ Certified | ✅ Certified | Zero external dependencies; pure BCL + `EricksonLopez.Result` |
| `EricksonLopez.RateLimiting.AspNetCore` | ✅ | ✅ Certified | ✅ Certified | Native ASP.NET Core middleware |
| `EricksonLopez.RateLimiting.Redis` | ✅ | ✅ Certified | ✅ Certified | Backed by StackExchange.Redis Lua scripts |

> **Target Framework & Lifecycle Policy**: Pure `.NET 10` (`net10.0` Modern LTS) runtime floor with zero legacy polyfills and 100% Native AOT & trimming compliance (`IsAotCompatible=true`, `EnableTrimAnalyzer=true`).

### Error Codes & HTTP Mapping Matrix

| Error Code | Error Description | HTTP Status | Remediation / Fallback |
|---|---|:---:|---|
| `RateLimit.LimitExceeded` | Maximum request quota exceeded for active window. | `429 Too Many Requests` | Client must wait for duration specified in `Retry-After` header. |
| `RateLimit.Redis.ConnectionFailed` | Redis backend connection dropped, timed out, returned an unexpected result, or a socket error occurred. | `503 Service Unavailable` *(Fail-Closed)* or `200 OK` *(Fail-Open)* | If `FailClosed = false`, request passes through. Configure `OnInfrastructureFailure` (or compatibility alias `OnRedisFailure`) to emit diagnostics or a custom response. |

---

## 🏛️ Architecture & Design Principles

### Inbound HTTP Middleware Pipeline Flow

```mermaid
flowchart TD
    Req["HTTP Request Inbound"] --> Route["Endpoint Resolution"]
    Route --> MetaCheck{"Endpoint Metadata?"}
    MetaCheck -- "DisableRateLimiting" --> PassThrough["Execute Downstream Endpoint"]
    MetaCheck -- "EnableRateLimiting(policy)" --> ResolvePolicy["Resolve Named Policy"]
    MetaCheck -- "None" --> DefaultPolicy["Resolve Default Policy"]
    ResolvePolicy --> KeyGen["Resolve Partition Key: Tenant, User, or IP"]
    DefaultPolicy --> KeyGen
    KeyGen --> Acquire["IRateLimiter.AcquireAsync()"]
    Acquire --> EvalResult{"Result.IsSuccess?"}
    EvalResult -- "No (Redis Outage)" --> FailMode{"OnInfrastructureFailure or OnRedisFailure?"}
    FailMode -- "Yes: invoke callback" --> InvokeCallback["Invoke Callback(context, error, ct)"]
    InvokeCallback --> Return["Return or Continue if Diagnostic Only"]
    FailMode -- "No" --> FailClosed{"FailClosed?"}
    FailClosed -- "true" --> Return503["Return HTTP 503 Service Unavailable"]
    FailClosed -- "false (Fail-Open)" --> PassThrough
    EvalResult -- "Yes" --> LeaseCheck{"lease.IsAcquired?"}
    LeaseCheck -- "false" --> RejectHook["Invoke OnRejected Hook and Inject Retry-After"]
    RejectHook --> Return429["Return HTTP 429 Too Many Requests"]
    LeaseCheck -- "true" --> SetHeaders["Set X-RateLimit-* Headers"]
    SetHeaders --> PassThrough
    PassThrough --> Resp["HTTP Response Outbound"]
```

### Partition Key Resolution Hierarchy

```mermaid
flowchart TD
    Start["Evaluate Partition Key"] --> CheckAuth{"User.Identity.IsAuthenticated?"}
    CheckAuth -- "Yes" --> CheckClaims{"Tenant and User Claims"}
    CheckClaims -- "Both present" --> BothKey["Key = tenant:{escapedTid}:user:{escapedUid}"]
    CheckClaims -- "Tenant only" --> TenantKey["Key = tenant:{escapedTid}"]
    CheckClaims -- "User only" --> UserKey["Key = user:{escapedUid}"]
    CheckAuth -- "No" --> CheckIP{"RemoteIpAddress available?"}
    CheckClaims -- "Neither claim" --> CheckIP
    CheckIP -- "Yes" --> IPKey["Key = ClientIpNormalizer.Normalize(ip)"]
    CheckIP -- "No" --> AnonKey["Key = anonymous"]
    BothKey --> End["Return Resolved Key"]
    TenantKey --> End
    UserKey --> End
    IPKey --> End
    AnonKey --> End
```

### Resilient Degradation State Machine

```mermaid
stateDiagram-v2
    [*] --> Healthy : "Application Startup"
    Healthy --> Degraded : "Redis Outage or Timeout"
    Degraded --> Healthy : "Redis Connection Restored"
    state Healthy {
        [*] --> AtomicLuaEvaluation
        AtomicLuaEvaluation --> QuotaAllowed : "Permits Available"
        AtomicLuaEvaluation --> QuotaExceeded : "Permits Exhausted -> HTTP 429"
    }
    state Degraded {
        [*] --> FallbackPosture
        FallbackPosture --> FailOpen : "FailClosed = false -> HTTP 200"
        FallbackPosture --> FailClosed : "FailClosed = true -> HTTP 503"
    }
```

### Core Architectural Invariants

1. **Preconditions & Guard Bounds**: Partition keys must be non-null (`ArgumentNullException.ThrowIfNull`), `permits >= 1` (`ArgumentOutOfRangeException`), and `RateLimiterOptions` / `RedisRateLimiterOptions` bounds are validated eagerly (`MaxPermits <= 100,000`, `Database` in `[0, 15]`).
2. **Atomicity & Consistency Boundary**: In-memory algorithms enforce per-partition atomicity under `System.Threading.Lock` (`Int128` arithmetic) or lock-free CAS (`ConcurrencyRateLimiter` + `OneShotDisposer`); distributed Redis limiters (`RedisSlidingWindowRateLimiter`, `RedisTokenBucketRateLimiter`, `RedisDefensiveLockoutStore`) execute single-round-trip Lua scripts (`EVAL` over `ZSET` / `HSET`) guaranteeing atomic prune-count-mutate-TTL transitions on the connected Redis primary (`CompositeRateLimiter` compensates prior stages in reverse order via `IAsyncRollbackableRateLimiter.RollbackAsync`, scoped by `EpochIndex` / `OperationId`).
3. **Failure Model (`Result<RateLimitLease>` vs. Guard Exceptions)**: Invalid arguments, cancelled `CancellationToken`s, and unregistered endpoint policy names throw explicitly; transient Redis outages (`RedisException`, `TimeoutException`, `SocketException`, `ObjectDisposedException`, `InvalidCastException`) return `Result<RateLimitLease>.Failure(Error)` (`RateLimit.Redis.ConnectionFailed`) without crashing the HTTP pipeline. **Do not** wrap `IRateLimiter.AcquireAsync` in outbound retry/hedging policies, because pipelined Redis Lua scripts may execute on the server after a client timeout and double-charge quotas.
4. **Temporal Semantics**: All temporal mechanics flow through injected `TimeProvider` (zero raw `DateTime.UtcNow` calls); distributed Redis limiters default to `redis.call('TIME')` on the Redis server when `TimeProvider` is `null` to eliminate multi-pod clock skew, enforce `PEXPIRE >= 1 ms`, and clamp `Retry-After` to `[1, int.MaxValue]` seconds.
5. **Safety & Liveness (Fail-Open vs. Fail-Closed & Bounded Memory)**: `RateLimitingMiddleware` defaults to **Fail-Open** (`FailClosed = false`) so Redis outages do not cause cascading HTTP 500/503 failures (unless `FailClosed = true` is explicitly selected for strict quota enforcement); `MaxPartitions` (`10,000` default) and isolated `ip:`/`dev:` `MaxTrackedKeys` (`50,000` default) bound memory growth under high-cardinality floods.
6. **Tier Decoupling**: Core `EricksonLopez.RateLimiting` never references ASP.NET Core or `StackExchange.Redis`, and `RateLimitLease` is a `readonly record struct` (`0 B` lease value allocation).

---

## 🛡️ Best Practices & Anti-Patterns

| Scenario | ❌ Avoid | ✅ Recommended |
|---|---|---|
| **Control Flow** | Throwing `RateLimitExceededException` or `RedisException`. | Returning strongly typed `Result<RateLimitLease>` with functional short-circuiting. |
| **Hot-Path Allocations** | Allocating abstract lease classes or capturing closures in delegates. | Utilizing `readonly record struct RateLimitLease` (0 bytes for single-algorithm limiters; `CompositeRateLimiter` allocates one fixed-size array per call). |
| **Distributed Quotas** | Multi-command Redis `INCR` + `EXPIRE` leading to race conditions and window drift. | Single round-trip atomic Lua scripts over Redis Sorted Sets (`ZSET`) or Hashes (`HSET`). |
| **Multi-Tenancy** | Partitioning solely by Client IP address (penalizing corporate NAT proxies). | Implementing hierarchical resolution: Subject ID $\to$ Tenant ID $\to$ Client IP. |
| **Concurrency Control** | Forgetting to release concurrency counters upon request completion or exception. | Utilizing `using (var lease = result.Value)` for deterministic `IDisposable` release. |
| **Infrastructure Faults** | Crashing the HTTP pipeline with unhandled 500 errors when Redis is down. | Configuring `FailClosed = false` with `OnRedisFailure` alerting and diagnostic headers. |
| **Time Testing** | Inserting `Task.Delay(1000)` into unit tests to wait for window reset. | Injecting `FakeTimeProvider` and advancing time deterministically via `fakeTime.Advance()`. |
| **Struct Initialization** | Returning `default(RateLimitLease)` with uninitialized properties. | Using factory methods `RateLimitLease.Successful(...)`, `RateLimitLease.Rejected(...)`, or official limiter contracts. |
| **Health Checks** | Applying rate limiting to infrastructure probes and liveness endpoints. | Exempting internal endpoints explicitly via `.DisableDistributedRateLimiting()` (or `.DisableRateLimiting()`). |

---

## ⚠️ Troubleshooting & Common Pitfalls

> [!CAUTION]
> Rate limiting operates on the inbound edge of your infrastructure. Misconfiguring resilience parameters or partition key resolvers can inadvertently block legitimate traffic or degrade availability during infrastructure maintenance.

### 1. Redis Connection Outage Freezing the Pipeline
- **Symptom:** During a Redis restart or network partition, API response times spike to the Redis connection timeout (e.g., 5 seconds) before failing.
- **Cause:** StackExchange.Redis configured with `abortConnect=true` or long connection timeouts without Fail-Open enabled.
- **Solution:** Configure `abortConnect=false,connectTimeout=500` in the Redis configuration string, and ensure `FailClosed = false` (default) is set in `RateLimitingMiddlewareOptions`.

### 2. `OnInfrastructureFailure` / `OnRedisFailure` Callback Flow Control
- **Symptom:** After handling `OnInfrastructureFailure` / `OnRedisFailure`, the HTTP request does not proceed to downstream endpoints.
- **Cause:** Writing a response body or changing `context.Response.StatusCode` (for example to `503`) inside the callback signals that the callback completed the HTTP response itself.
- **Solution:** For fail-open pass-through with diagnostic headers, keep `FailClosed = false` and only attach headers or log inside the callback without writing to `Response.Body` or setting an error status code; the middleware will automatically forward the request to `_next`.

### 3. Concurrency Slot Leaks in Custom Pipelines
- **Symptom:** `ConcurrencyRateLimiter` permanently blocks requests after running for a few hours, claiming 0 permits remaining.
- **Cause:** The consuming code acquired a lease from `ConcurrencyRateLimiter` but failed to call `lease.Dispose()`.
- **Solution:** Always wrap the acquired `RateLimitLease` in a `using` statement or invoke `lease.Dispose()` inside a `finally` block.

### 4. NAT Gateway / Proxy Collisions
- **Symptom:** Multiple independent corporate users report receiving unexpected HTTP 429 Too Many Requests errors simultaneously.
- **Cause:** Partitioning by client IP address alone (`PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly` or `context.Connection.RemoteIpAddress`) clusters all users behind a shared NAT proxy or VPN under a single key.
- **Solution:** Keep the default `PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp` mode in `RateLimitingMiddlewareOptions.ResolveDefaultPartitionKey`, which reads `TenantClaimTypes` (`["tenant_id", "tid", "company_id"]`) and `UserClaimTypes` (`["sub", ClaimTypes.NameIdentifier, "uid"]`) from authenticated claims before falling back to `ClientIpNormalizer` (or supply a custom `PartitionKeyResolver` only when a trusted gateway strips and injects tenant headers).

### 5. Window Boundary Burst Leaking
- **Symptom:** Traffic spikes up to 2x the permit quota during discrete minute boundary transitions.
- **Cause:** Using `FixedWindowRateLimiter` on high-concurrency endpoints where requests clustered at 00:59 and 01:01 both pass.
- **Solution:** Switch to `SlidingWindowRateLimiter` with multiple sub-segments or `TokenBucketRateLimiter` for continuous token replenishment.

---

## 🌐 Part of the EricksonLopez Ecosystem

`EricksonLopez.RateLimiting` is part of the **EricksonLopez** open-source .NET enterprise library suite:

- 🧱 [**EricksonLopez.SharedKernel**](https://github.com/ericksonlopezf/dotnet-shared-kernel) — Domain Primitives, Specifications, Value Objects, and Domain Events.
- ⚡ [**EricksonLopez.Result**](https://github.com/ericksonlopezf/dotnet-result) — High-Performance Struct-Based Result Pattern & Telemetry.
- 🚦 **EricksonLopez.RateLimiting** — Distributed Atomic Redis Lua & Zero-Allocation Rate Limiting.
- 📄 [**EricksonLopez.Pagination**](https://github.com/ericksonlopezf/dotnet-pagination) — High-Performance Offset, Keyset, and Cursor Pagination.
- 🔍 [**EricksonLopez.Specification**](https://github.com/ericksonlopezf/dotnet-specification) — Composable AOT-First Specification Pattern.
- 🔄 [**EricksonLopez.Concurrency**](https://github.com/ericksonlopezf/dotnet-concurrency) — Thread-safe atomic versioning, optimistic locking, and concurrency primitives.
- 🏢 [**EricksonLopez.MultiTenancy**](https://github.com/ericksonlopezf/dotnet-multitenancy) — Multi-Tenant context resolution, database separation, and PostgreSQL RLS security.
- 🔒 [**EricksonLopez.Security**](https://github.com/ericksonlopezf/dotnet-security) — Native AOT cryptography, key management, token security, and zero-trust policies.
- 🛡️ [**EricksonLopez.Resilience**](https://github.com/ericksonlopezf/dotnet-resilience) — Outbound fault tolerance, Polly v8 pipelines, and circuit breakers.

Explore the complete ecosystem at [https://ericksonlopez.dev](https://ericksonlopez.dev).

---

## 🤝 Contributing

Contributions are welcome! Please follow these steps to build, test, and contribute locally:

### Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`10.0.100` pinned via `global.json`)
- PowerShell 5.1+ / PowerShell 7+ (`pwsh`)
- Git

### Local Development Workflow

```bash
# 1. Clone the repository
git clone https://github.com/ericksonlopezf/dotnet-ratelimiting.git
cd dotnet-ratelimiting

# 2. Restore dependencies
dotnet restore EricksonLopez.RateLimiting.slnx

# 3. Build solution with warnings-as-errors enforcement
dotnet build EricksonLopez.RateLimiting.slnx --configuration Release

# 4. Execute all test suites on .NET 10 LTS (net10.0)
dotnet test EricksonLopez.RateLimiting.slnx --configuration Release

# 5. Run architecture and compliance verification
pwsh ./scripts/verify-compliance.ps1

# 6. Run mutation testing with Stryker.NET
dotnet stryker --config-file stryker-core-config.json
```

### Community & Governance Resources

- [**Contributing Guidelines**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/CONTRIBUTING.md) — Coding standards, git workflows, and pull request verification.
- [**Code of Conduct**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/CODE_OF_CONDUCT.md) — Contributor Covenant v2.1 standards.
- [**Security Policy**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/SECURITY.md) — Responsible vulnerability disclosure and reporting SLA.
- [**Support Guidelines**](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/SUPPORT.md) — Technical assistance and enterprise inquiries.

---

## 📄 License

Distributed under the [MIT License](https://github.com/ericksonlopezf/dotnet-ratelimiting/blob/main/LICENSE). Copyright © 2026 Erickson Lopez.
