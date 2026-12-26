# `EricksonLopez.RateLimiting` — Official Reference Showcase

[![.NET 10 LTS](https://img.shields.io/badge/.NET-10.0%20LTS-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Native AOT](https://img.shields.io/badge/Native%20AOT-100%25%20Compatible-brightgreen)](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](../../LICENSE)

Welcome to the **Official Reference Implementation** and **Executable Documentation** for the `EricksonLopez.RateLimiting` library suite.

---

## 1. Progressive Levels (`Levels 00–11`)

| Level | Title | Source File |
|---|---|---|
| **Level 00** | Conceptual & Invariant Foundation | [`Levels/Level00_Conceptual.cs`](Levels/Level00_Conceptual.cs) |
| **Level 01** | Quick Start (Minimal DI & Direct Usage) | [`Levels/Level01_QuickStart.cs`](Levels/Level01_QuickStart.cs) |
| **Level 02** | Complete Configuration & Native AOT `JsonSerializerContext` | [`Levels/Level02_Configuration.cs`](Levels/Level02_Configuration.cs) |
| **Level 03** | Real-World Domain Scenarios (`ClientIpNormalizer` & Multi-Tenancy) | [`Levels/Level03_RealWorldUseCases.cs`](Levels/Level03_RealWorldUseCases.cs) |
| **Level 04** | Advanced Integration (`RateLimiterPolicyBuilder` & Endpoints) | [`Levels/Level04_AdvancedIntegration.cs`](Levels/Level04_AdvancedIntegration.cs) |
| **Level 05** | Execution Mechanics (`ISynchronousRateLimiter`, Concurrency & Rollback) | [`Levels/Level05_Processing.cs`](Levels/Level05_Processing.cs) |
| **Level 06** | Fault Models, Error Handling & Defensive Lockout | [`Levels/Level06_ErrorHandling.cs`](Levels/Level06_ErrorHandling.cs) |
| **Level 07** | High-Throughput, Zero-Allocation & OpenTelemetry Metrics | [`Levels/Level07_Scalability.cs`](Levels/Level07_Scalability.cs) |
| **Level 08** | Custom Extensibility & Seam Replacement | [`Levels/Level08_Customization.cs`](Levels/Level08_Customization.cs) |
| **Level 09** | Official Satellite Packages (Distributed Redis Adapters) | [`Levels/Level09_Extensions.cs`](Levels/Level09_Extensions.cs) |
| **Level 10** | Enterprise Reference Architecture (Multi-Layer Pipeline) | [`Levels/Level10_EnterpriseArchitecture.cs`](Levels/Level10_EnterpriseArchitecture.cs) |
| **Level 11** | Comprehensive Public API Coverage Gate | [`Levels/Level11_ComprehensiveApiCoverage.cs`](Levels/Level11_ComprehensiveApiCoverage.cs) |

---

## 2. Quick Execution

```bash
# Run all 12 levels non-interactively (CI mode):
dotnet run --project samples/EricksonLopez.RateLimiting.Showcase/EricksonLopez.RateLimiting.Showcase.csproj -c Release -- --all

# Or run interactively:
dotnet run --project samples/EricksonLopez.RateLimiting.Showcase/EricksonLopez.RateLimiting.Showcase.csproj -c Release
```

---

## 3. Canonical Documentation Links

- [Public API Inventory](../../docs/showcase/api-inventory.md)
- [Functional Map & Formal Invariants](../../docs/showcase/functional-map.md)
- [Architecture Guide](../../docs/architecture.md)
- [Production Cookbook](../../docs/cookbook.md)
- [Technical API Reference](../../docs/api-reference.md)
