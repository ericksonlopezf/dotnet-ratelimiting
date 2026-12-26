// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Net;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class DefensiveLockoutAndMiddlewareEnhancementsTests
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/HEALTH/READY")]
    public async Task DefensiveLockoutMiddleware_ExcludedHealthProbes_NeverLockedOutEvenWhenIpIsLocked(string probePath)
    {
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 1 });
        await store.RecordFailureAsync("ip:203.0.113.25");

        var nextCalled = false;
        var middleware = new DefensiveLockoutMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions()));

        var context = new DefaultHttpContext();
        context.Request.Path = probePath;
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.25");

        await middleware.InvokeAsync(context, store);

        nextCalled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_SegmentPrefixBoundary_DoesNotBypassHealthcareEndpoint()
    {
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 1 });
        await store.RecordFailureAsync("ip:203.0.113.25");

        var nextCalled = false;
        var middleware = new DefensiveLockoutMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions()));

        var context = new DefaultHttpContext();
        context.Request.Path = "/healthcare/auth/login";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.25");
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, store);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Headers[RateLimitingHeaders.RetryAfter].ToString().Should().Be("900");
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_DeviceTokenSpoofing_CannotBypassIpLockout_AndIpv4MappedIpv6UnifiesKey()
    {
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            LockoutDuration = TimeSpan.FromMinutes(15)
        };
        var store = new InMemoryDefensiveLockoutStore(options);

        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(options));

        // Attempt 1 via IPv4 with Device-Token A
        var ctx1 = new DefaultHttpContext();
        ctx1.Request.Path = "/api/v1/auth/login";
        ctx1.Request.Headers["Device-Token"] = "device-A";
        ctx1.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.44");
        await middleware.InvokeAsync(ctx1, store);

        // Attempt 2 via IPv4-mapped IPv6 with spoofed Device-Token B -> triggers IP lockout!
        var ctx2 = new DefaultHttpContext();
        ctx2.Request.Path = "/api/v1/auth/login";
        ctx2.Request.Headers["Device-Token"] = "device-B";
        ctx2.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:198.51.100.44");
        await middleware.InvokeAsync(ctx2, store);

        // Attempt 3 with brand-new spoofed Device-Token C (or no Device-Token) MUST be blocked with 429!
        var nextExecuted = false;
        var checkMiddleware = new DefensiveLockoutMiddleware(
            _ =>
            {
                nextExecuted = true;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(options));

        var ctx3 = new DefaultHttpContext();
        ctx3.Request.Path = "/api/v1/auth/login";
        ctx3.Request.Headers["Device-Token"] = "device-C-fresh-spoof";
        ctx3.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.44");
        ctx3.Response.Body = new MemoryStream();

        await checkMiddleware.InvokeAsync(ctx3, store);

        nextExecuted.Should().BeFalse();
        ctx3.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        ctx3.Response.Headers[RateLimitingHeaders.RetryAfter].ToString().Should().Be("900");
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_MultiIpSweepSameDeviceToken_BlocksDeviceTokenAndHashesOverlongTokens()
    {
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            MaxDeviceTokenLength = 32
        };
        var store = new InMemoryDefensiveLockoutStore(options);
        var overlongToken = new string('X', 128);

        var failingAuth = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(options));

        // 2 distinct IPs sharing the same overlong device token
        for (var i = 1; i <= 2; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/auth/token";
            ctx.Request.Headers["Device-Token"] = overlongToken;
            ctx.Connection.RemoteIpAddress = IPAddress.Parse($"203.0.113.{i}");
            await failingAuth.InvokeAsync(ctx, store);
        }

        // 3rd distinct IP with the same device token is blocked by secondary device perimeter!
        var ctxBlocked = new DefaultHttpContext();
        ctxBlocked.Request.Path = "/auth/token";
        ctxBlocked.Request.Headers["Device-Token"] = overlongToken;
        ctxBlocked.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.200");
        ctxBlocked.Response.Body = new MemoryStream();

        await failingAuth.InvokeAsync(ctxBlocked, store);
        ctxBlocked.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_StoreFailure_HonorsFailOpenAndFailClosed()
    {
        var failingStore = Substitute.For<IDefensiveLockoutStore>();
        failingStore.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(EricksonLopez.Result.Result<LockoutStatus>.Failure(
                EricksonLopez.Result.Error.Failure(RateLimitingErrorCodes.ConnectionFailedCode, "Redis down")));

        var openCalled = false;
        var openMiddleware = new DefensiveLockoutMiddleware(
            _ =>
            {
                openCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions { FailClosedOnStoreError = false }));

        var openCtx = new DefaultHttpContext { Request = { Path = "/auth/login" } };
        await openMiddleware.InvokeAsync(openCtx, failingStore);
        openCalled.Should().BeTrue();

        var closedCalled = false;
        var closedMiddleware = new DefensiveLockoutMiddleware(
            _ =>
            {
                closedCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions { FailClosedOnStoreError = true }));

        var closedCtx = new DefaultHttpContext
        {
            Request = { Path = "/auth/login" },
            Response = { Body = new MemoryStream() }
        };
        await closedMiddleware.InvokeAsync(closedCtx, failingStore);
        closedCalled.Should().BeFalse();
        closedCtx.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task RateLimitingMiddleware_ExcludedPathPrefixes_SkipsLimiterForHealthProbes(string probePath)
    {
        var limiter = Substitute.For<IRateLimiter>();
        var nextCalled = false;
        var middleware = new RateLimitingMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            Options.Create(new RateLimitingMiddlewareOptions()));

        var context = new DefaultHttpContext();
        context.Request.Path = probePath;

        await middleware.InvokeAsync(context, limiter);

        nextCalled.Should().BeTrue();
        await limiter.DidNotReceive().AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void RateLimitingMiddlewareOptions_PostAuthenticationPartitioning_PartitionsByTenantAndUserClaims()
    {
        var options = new RateLimitingMiddlewareOptions();

        // 1. Authenticated user with tenant + sub claims
        var tenantUserCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tenant_id", "tenant-acme"), new Claim("sub", "user-77")],
                authenticationType: "Bearer"))
        };
        options.PartitionKeyResolver(tenantUserCtx).Should().Be("tenant:tenant-acme:user:user-77");

        // 2. Authenticated M2M principal with tid claim only
        var m2mCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tid", "tenant-m2m")],
                authenticationType: "Bearer"))
        };
        options.PartitionKeyResolver(m2mCtx).Should().Be("tenant:tenant-m2m");

        // 3. Authenticated principal with NameIdentifier claim only
        var userOnlyCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "user-only-9")],
                authenticationType: "Bearer"))
        };
        options.PartitionKeyResolver(userOnlyCtx).Should().Be("user:user-only-9");

        // 4. Unauthenticated request with forged headers falls back to canonicalized socket IP
        var anonCtx = new DefaultHttpContext();
        anonCtx.Request.Headers["X-Tenant-Id"] = "forged-tenant";
        anonCtx.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:198.51.100.88");
        options.PartitionKeyResolver(anonCtx).Should().Be("198.51.100.88");
    }

    [Fact]
    public void DefensiveLockoutExtensions_RegisterServicesAndMiddlewareCleanly()
    {
        var services = new ServiceCollection();
        services.AddDefensiveLockout(o => o.MaxFailedAttempts = 4);

        using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<IDefensiveLockoutStore>().Should().BeOfType<InMemoryDefensiveLockoutStore>();
        sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value.MaxFailedAttempts.Should().Be(4);

        var app = Substitute.For<IApplicationBuilder>();
        app.UseDefensiveLockout();
        app.Received(1).Use(Arg.Any<Func<RequestDelegate, RequestDelegate>>());

        Assert.Throws<ArgumentNullException>(() => RateLimitingAspNetCoreExtensions.AddDefensiveLockout(null!));
        Assert.Throws<ArgumentNullException>(() => RateLimitingAspNetCoreExtensions.UseDefensiveLockout(null!));
    }
}
