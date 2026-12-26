// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Net;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class Wave4AspNetCoreBreakThenFixTests
{
    [Fact]
    public async Task UseHttpRateLimiting_InRealApplicationBuilderPipeline_WorksWithOnlySingleLimiter_AndWithOnlyNamedPolicies()
    {
        // Scenario A: Only AddFixedWindowRateLimiter registered (no IRateLimiterPolicyRegistry, no AddHttpRateLimiting)
        var servicesA = new ServiceCollection();
        servicesA.AddFixedWindowRateLimiter(o => o.PermitLimit = 1);
        using var providerA = servicesA.BuildServiceProvider();

        var appA = new ApplicationBuilder(providerA);
        appA.UseHttpRateLimiting();
        appA.Run(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        var pipelineA = appA.Build();

        var ctxA1 = new DefaultHttpContext { RequestServices = providerA, Request = { Path = "/orders" }, Response = { Body = new MemoryStream() } };
        await pipelineA(ctxA1);
        ctxA1.Response.StatusCode.Should().Be(StatusCodes.Status200OK);

        var ctxA2 = new DefaultHttpContext { RequestServices = providerA, Request = { Path = "/orders" }, Response = { Body = new MemoryStream() } };
        await pipelineA(ctxA2);
        ctxA2.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);

        // Scenario B: Only AddRateLimiting without SetDefaultPolicy (no IRateLimiter in DI)
        var servicesB = new ServiceCollection();
        servicesB.AddRateLimiting(policies =>
        {
            policies.AddFixedWindow("strict", o => o.PermitLimit = 1);
        });
        using var providerB = servicesB.BuildServiceProvider();

        var appB = new ApplicationBuilder(providerB);
        appB.UseHttpRateLimiting();
        appB.Run(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        var pipelineB = appB.Build();

        var strictEndpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("strict")),
            "strict");

        var ctxB1 = new DefaultHttpContext { RequestServices = providerB, Request = { Path = "/strict" }, Response = { Body = new MemoryStream() } };
        ctxB1.SetEndpoint(strictEndpoint);
        await pipelineB(ctxB1);
        ctxB1.Response.StatusCode.Should().Be(StatusCodes.Status200OK);

        var ctxB2 = new DefaultHttpContext { RequestServices = providerB, Request = { Path = "/strict" }, Response = { Body = new MemoryStream() } };
        ctxB2.SetEndpoint(strictEndpoint);
        await pipelineB(ctxB2);
        ctxB2.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Theory]
    [InlineData("/health/../api/orders")]
    [InlineData("/health/%2e%2e/api/orders")]
    [InlineData("/health/live/../../api/orders")]
    [InlineData("//health/../api/orders")]
    public async Task RateLimitingMiddleware_PathTraversalOutOfExcludedPrefix_IsNotExcluded(string adversarialPath)
    {
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(RateLimitLease.Successful(5));

        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions()));

        var context = new DefaultHttpContext();
        context.Request.Path = adversarialPath;

        await middleware.InvokeAsync(context, limiter);

        await limiter.Received(1).AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ResolveDefaultPartitionKey_EscapesDelimitersInClaims_PreventingCrossTenantUserCollision()
    {
        var options = new RateLimitingMiddlewareOptions();

        // Forged/malicious M2M tenant claim attempting to impersonate tenant "acme" + user "victim"
        var forgedTenantOnlyCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tenant_id", "acme:user:victim")],
                authenticationType: "Bearer"))
        };

        var legitimateTenantUserCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tenant_id", "acme"), new Claim("sub", "victim")],
                authenticationType: "Bearer"))
        };

        var forgedKey = options.PartitionKeyResolver(forgedTenantOnlyCtx);
        var legitimateKey = options.PartitionKeyResolver(legitimateTenantUserCtx);

        legitimateKey.Should().Be("tenant:acme:user:victim");
        forgedKey.Should().Be("tenant:acme%3Auser%3Avictim");
        forgedKey.Should().NotBe(legitimateKey);
    }

    [Fact]
    public async Task OnRedisFailure_WithFailOpenDiagnosticHeaderOnly_ProceedsToDownstreamNext()
    {
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(
                Error.Failure(RateLimitingErrorCodes.ConnectionFailedCode, "Redis timeout")));

        var nextCalled = false;
        var options = new RateLimitingMiddlewareOptions
        {
            FailClosed = false,
            OnRedisFailure = (ctx, error, _) =>
            {
                if (error.Code == RateLimitingErrorCodes.ConnectionFailedCode)
                {
                    ctx.Response.Headers["X-RateLimit-Degraded"] = "true";
                }

                return Task.CompletedTask;
            }
        };

        var middleware = new RateLimitingMiddleware(
            ctx =>
            {
                nextCalled = true;
                return ctx.Response.WriteAsync("catalog-ok");
            },
            Options.Create(options));

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, limiter);

        nextCalled.Should().BeTrue("fail-open diagnostic callback that only sets a header must allow the request to proceed to _next");
        context.Response.Headers["X-RateLimit-Degraded"].ToString().Should().Be("true");
    }

    [Theory]
    [InlineData("010.010.010.010")]
    [InlineData("0177.0.0.1")]
    [InlineData("192.168.01.1:8080")]
    [InlineData("2001:db8::1%eth0")]
    [InlineData("[2001:db8::1%eth0]:443")]
    public void ClientIpNormalizer_RejectsOctalIpv4AndGlobalUnicastZoneSuffixes(string invalidOrAmbiguousPeer)
    {
        ClientIpNormalizer.Normalize(invalidOrAmbiguousPeer).Should().Be("unknown");
    }

    [Fact]
    public async Task PolicyPartitionKeyResolvers_ScopeToPolicyName_AndV1CompatibilityMode_IsolateKeysDeterministically()
    {
        var sharedBackendLimiter = Substitute.For<IRateLimiter>();
        sharedBackendLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(RateLimitLease.Successful(10));

        var registry = new EricksonLopez.RateLimiting.Policies.RateLimiterPolicyRegistry();
        registry.Register("login", sharedBackendLimiter);
        registry.Register("orders", sharedBackendLimiter);

        var options = new RateLimitingMiddlewareOptions
        {
            ScopePartitionKeyToPolicyName = true
        };
        options.PolicyPartitionKeyResolvers["login"] = ctx =>
            ClientIpNormalizer.Normalize(ctx.Connection.RemoteIpAddress, "anonymous");

        var middleware = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(options));

        var userPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tenant_id", "acme"), new Claim("sub", "u1")],
            authenticationType: "Bearer"));

        // Request 1: "login" policy uses per-policy IP resolver + policy:login: scope
        var loginCtx = new DefaultHttpContext
        {
            User = userPrincipal,
            Connection = { RemoteIpAddress = IPAddress.Parse("203.0.113.42") }
        };
        loginCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("login")),
            "login"));
        await middleware.InvokeAsync(loginCtx, rateLimiter: null, policyRegistry: registry);

        // Request 2: "orders" policy uses default tenant/user resolver + policy:orders: scope
        var ordersCtx = new DefaultHttpContext
        {
            User = userPrincipal,
            Connection = { RemoteIpAddress = IPAddress.Parse("203.0.113.42") }
        };
        ordersCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("orders")),
            "orders"));
        await middleware.InvokeAsync(ordersCtx, rateLimiter: null, policyRegistry: registry);

        await sharedBackendLimiter.Received(1).AcquireAsync("policy:login:203.0.113.42", 1, Arg.Any<CancellationToken>());
        await sharedBackendLimiter.Received(1).AcquireAsync("policy:orders:tenant:acme:user:u1", 1, Arg.Any<CancellationToken>());

        // V1 compatibility mode ignores authenticated claims and returns raw RemoteIpAddress
        var v1Options = new RateLimitingMiddlewareOptions
        {
            KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly
        };
        v1Options.PartitionKeyResolver(ordersCtx).Should().Be("203.0.113.42");
    }
}
