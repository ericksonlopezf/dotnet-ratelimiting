// Copyright © Erickson Lopez. MIT License.
using System;
using System.Net;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level06_ErrorHandling : ILevel
{
    public int LevelNumber => 6;
    public string Title => "Fault Models, Error Handling & Defensive Lockout";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 06: ERROR HANDLING, RESILIENCE & DEFENSIVE LOCKOUT");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        Console.WriteLine($"    -> RateLimitingErrorCodes.ConnectionFailedCode = '{RateLimitingErrorCodes.ConnectionFailedCode}'");
        Console.WriteLine($"    -> RateLimitingHeaders: Limit='{RateLimitingHeaders.Limit}', Remaining='{RateLimitingHeaders.Remaining}', Reset='{RateLimitingHeaders.Reset}', RetryAfter='{RateLimitingHeaders.RetryAfter}'");

        // 6a. RateLimitLease constructors & deconstructors
        var leaseConstructed4 = new RateLimitLease(true, 5, TimeSpan.FromSeconds(10), DateTimeOffset.UtcNow);
        leaseConstructed4.Deconstruct(out var acq4, out var rem4, out _, out _);
        Console.WriteLine($"    -> RateLimitLease Constructor(4-param) Deconstruct: Acquired={acq4}, Remaining={rem4}");

        var leaseConstructed5 = new RateLimitLease(true, 3, TimeSpan.FromSeconds(5), DateTimeOffset.UtcNow, () => Console.WriteLine("       [Callback] Lease Disposed!"));
        leaseConstructed5.Deconstruct(out var acq5, out var rem5, out _, out _, out var dispose5);
        Console.WriteLine($"    -> RateLimitLease Constructor(5-param) Deconstruct: Acquired={acq5}, Remaining={rem5}, HasCallback={dispose5 != null}");
        leaseConstructed5.Dispose();

        var leaseFull = new RateLimitLease(
            IsAcquired: false, RemainingPermits: 0, RetryAfter: TimeSpan.FromSeconds(30),
            ResetTime: DateTimeOffset.UtcNow.AddMinutes(1), DisposeAction: null, Limit: 100);
        Console.WriteLine($"    -> RateLimitLease Constructor(6-param full): IsAcquired={leaseFull.IsAcquired}, Limit={leaseFull.Limit}");

        // 6b. RateLimitLease factory methods (including 4-param Rejected overload)
        var leaseS1 = RateLimitLease.Successful(9);
        var leaseS2 = RateLimitLease.Successful(8, DateTimeOffset.UtcNow.AddMinutes(1), limit: 10);
        var leaseS3 = RateLimitLease.Successful(7, DateTimeOffset.UtcNow.AddMinutes(1), () => { });
        var disposeCallbackFired = false;
        var leaseS4 = RateLimitLease.Successful(6, DateTimeOffset.UtcNow.AddMinutes(1), () => { disposeCallbackFired = true; }, limit: 10);
        leaseS4.Dispose();
        var leaseRej3 = RateLimitLease.Rejected(TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow.AddMinutes(1), limit: 10);
        var leaseRej4 = RateLimitLease.Rejected(TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow.AddMinutes(1), limit: 10, remainingPermits: 3);
        Console.WriteLine($"    -> Factories: S1={leaseS1.RemainingPermits}, S2={leaseS2.Limit}, S3={leaseS3.DisposeAction != null}, S4Fired={disposeCallbackFired}, Rej3={leaseRej3.RemainingPermits}, Rej4Remaining={leaseRej4.RemainingPermits}");

        // 6c. RateLimitingMiddleware invocation (OnRejected + OnInfrastructureFailure / OnRedisFailure)
        var directLimiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1 });
        var policyRegistry = new RateLimiterPolicyRegistry();

        var middlewareOptions = new RateLimitingMiddlewareOptions
        {
            PermitCost = 1,
            FailClosed = false,
            OnRejected = async (ctx, lease, ct) =>
            {
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await ctx.Response.WriteAsync("Custom Rejection: Limit Exceeded", ct);
            },
            OnInfrastructureFailure = async (ctx, err, _) =>
            {
                ctx.Response.Headers["X-RateLimit-Degraded"] = err.Code;
                await Task.CompletedTask;
            },
            OnRedisFailure = async (ctx, err, _) =>
            {
                if (err.Code == RateLimitingErrorCodes.ConnectionFailedCode)
                {
                    ctx.Response.Headers["X-RateLimit-Degraded"] = "true";
                }
                await Task.CompletedTask;
            }
        };

        var middleware = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(middlewareOptions));

        var httpContextOk = new DefaultHttpContext();
        httpContextOk.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        await middleware.InvokeAsync(httpContextOk, directLimiter, policyRegistry);

        var httpContextRejected = new DefaultHttpContext();
        httpContextRejected.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        await middleware.InvokeAsync(httpContextRejected, directLimiter, policyRegistry);
        Console.WriteLine($"    -> RateLimitingMiddleware: OK={httpContextOk.Response.StatusCode}, Rejected={httpContextRejected.Response.StatusCode}");

        // 6d. LockoutStatus + InMemoryDefensiveLockoutStore + AddInMemoryDefensiveLockout + DefensiveLockoutMiddleware
        var statusAllowed = LockoutStatus.Allowed(1);
        var statusLocked = LockoutStatus.Locked(TimeSpan.FromMinutes(15), 5);
        var statusDirect = new LockoutStatus(false, TimeSpan.Zero, 0);
        Console.WriteLine($"    -> LockoutStatus: Allowed={statusAllowed.IsLockedOut}({statusAllowed.FailureCount}), Locked={statusLocked.IsLockedOut}({statusLocked.RetryAfter.TotalMinutes}m), Direct={statusDirect.IsLockedOut}");

        var lockoutServices = new ServiceCollection();
        lockoutServices.AddInMemoryDefensiveLockout(opt =>
        {
            opt.MaxFailedAttempts = 2;
            opt.FailureWindow = TimeSpan.FromMinutes(5);
            opt.LockoutDuration = TimeSpan.FromMinutes(10);
        });
        await using var lockoutProvider = lockoutServices.BuildServiceProvider();
        var store = lockoutProvider.GetRequiredService<IDefensiveLockoutStore>();

        var checkInitial = await store.CheckLockoutAsync("ip:203.0.113.50");
        var fail1 = await store.RecordFailureAsync("ip:203.0.113.50");
        var fail2 = await store.RecordFailureAsync("ip:203.0.113.50");
        var checkLocked = await store.CheckLockoutAsync("ip:203.0.113.50");
        var resetResult = await store.ResetAsync("ip:203.0.113.50");
        var checkAfterReset = await store.CheckLockoutAsync("ip:203.0.113.50");
        Console.WriteLine($"    -> InMemoryDefensiveLockoutStore: InitialLocked={checkInitial.Value.IsLockedOut}, Fail1={fail1.Value.FailureCount}, Fail2Locked={fail2.Value.IsLockedOut}, CheckLocked={checkLocked.Value.IsLockedOut}, ResetOk={resetResult.IsSuccess}, AfterResetLocked={checkAfterReset.Value.IsLockedOut}");

        // 6e. DefensiveLockoutMiddleware direct + AspNetCore DI (AddDefensiveLockout + UseDefensiveLockout)
        var lockoutMw = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions { MaxFailedAttempts = 2 }));

        var authCtx = new DefaultHttpContext();
        authCtx.Request.Path = "/auth/login";
        authCtx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.77");
        authCtx.Request.Headers["Device-Token"] = "demo-device-fingerprint";
        await lockoutMw.InvokeAsync(authCtx, store);
        await lockoutMw.InvokeAsync(authCtx, store);

        var blockedCtx = new DefaultHttpContext();
        blockedCtx.Request.Path = "/auth/login";
        blockedCtx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.77");
        await lockoutMw.InvokeAsync(blockedCtx, store);
        Console.WriteLine($"    -> DefensiveLockoutMiddleware: BlockedStatus={blockedCtx.Response.StatusCode}, RetryAfter={blockedCtx.Response.Headers[RateLimitingHeaders.RetryAfter]}");

        var webBuilder = WebApplication.CreateBuilder();
        webBuilder.Services.AddDefensiveLockout(o => { o.MaxFailedAttempts = 5; });
        await using var webApp = webBuilder.Build();
        webApp.UseDefensiveLockout();
        Console.WriteLine("    -> AddDefensiveLockout & UseDefensiveLockout pipeline registration verified.");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 06 Error Handling completed successfully.");
        Console.ResetColor();
    }
}
