# Quick Start & Getting Started — `EricksonLopez.RateLimiting`

## 1. Installation

```bash
dotnet add package EricksonLopez.RateLimiting
dotnet add package EricksonLopez.RateLimiting.AspNetCore
dotnet add package EricksonLopez.RateLimiting.Redis
dotnet add package Microsoft.Extensions.DependencyInjection
```

## 2. Minimal In-Memory Setup

```csharp
using EricksonLopez.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddFixedWindowRateLimiter(options =>
{
    options.PermitLimit = 100;
    options.Window = TimeSpan.FromMinutes(1);
});

using var provider = services.BuildServiceProvider();
var limiter = provider.GetRequiredService<IRateLimiter>();

var result = await limiter.AcquireAsync("client-ip:192.0.2.1", permits: 1);
if (result.IsSuccess && result.Value.IsAcquired)
{
    Console.WriteLine($"Remaining permits: {result.Value.RemainingPermits}");
}
```

## 3. ASP.NET Core Middleware & Endpoint Policies

```csharp
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

app.UseHttpRateLimiting();
app.MapGet("/orders", () => Results.Ok()).RequireDistributedRateLimiting("orders-policy");
```
