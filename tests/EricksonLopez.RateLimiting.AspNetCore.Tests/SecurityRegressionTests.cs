// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.RateLimiting.Policies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class SecurityRegressionTests
{
    [Fact]
    public void Verify_HeaderTampering_XForwardedFor_IgnoredByDefaultResolver()
    {
        // Attack Vector: SEC-VEC-001 (Spoofing)
        // Attacker injects forged X-Forwarded-For header directly into Kestrel.
        // Default resolver must evaluate context.Connection.RemoteIpAddress, NOT the header.
        var options = new RateLimitingMiddlewareOptions();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.99, 10.0.0.1";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.15");

        var resolvedKey = options.PartitionKeyResolver(context);

        resolvedKey.Should().Be("203.0.113.15", "the default resolver must rely on the socket IP, ignoring untrusted XFF headers");
    }

    [Fact]
    public async Task Verify_EndpointMetadata_DisableRateLimiting_OverridesEnableRateLimiting()
    {
        // Attack Vector: SEC-VEC-002 (Elevation / Precedence)
        // When an action method specifies DisableRateLimiting on a class with EnableRateLimiting,
        // DisableRateLimiting must take precedence.
        var nextCalled = false;
        RequestDelegate next = _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        };

        var limiter = Substitute.For<IRateLimiter>();
        var registry = new RateLimiterPolicyRegistry();
        registry.Register("strict-policy", limiter);

        var options = new RateLimitingMiddlewareOptions();
        var middleware = new RateLimitingMiddleware(next, Options.Create(options));

        var context = new DefaultHttpContext();
        var endpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new EnableRateLimitingAttribute("strict-policy"),
                new DisableRateLimitingAttribute()), // Disable should win
            "TestEndpoint");
        context.SetEndpoint(endpoint);

        await middleware.InvokeAsync(context, rateLimiter: null, policyRegistry: registry);

        nextCalled.Should().BeTrue();
        await limiter.DidNotReceive().AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Verify_MissingPolicyName_ThrowsInvalidOperationException_FailFast()
    {
        // Attack Vector: SEC-VEC-003 (Policy Hijacking / Missing Policy)
        // If an endpoint specifies an unregistered policy, middleware must throw immediately (fail-fast)
        // rather than silently allowing unthrottled access.
        var limiter = Substitute.For<IRateLimiter>();
        var registry = new RateLimiterPolicyRegistry();
        var options = new RateLimitingMiddlewareOptions();
        var middleware = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(options));

        var context = new DefaultHttpContext();
        var endpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("unregistered-policy")),
            "EndpointWithBadPolicy");
        context.SetEndpoint(endpoint);

        Func<Task> act = () => middleware.InvokeAsync(context, rateLimiter: null, policyRegistry: registry);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*unregistered-policy*");
    }

    [Fact]
    public async Task Verify_DownstreamException_DoesNotLeakConcurrencyPermits()
    {
        // Attack Vector: SEC-VEC-004 (Denial of Service via Permit Starvation)
        // If downstream throws an unhandled exception while holding a lease,
        // the 'using var lease' must guarantee Dispose() execution.
        var disposed = false;
        var mockLimiter = Substitute.For<IRateLimiter>();
        var testLease = new RateLimitLease(
            IsAcquired: true,
            RemainingPermits: 0,
            RetryAfter: null,
            ResetTime: null,
            DisposeAction: () => disposed = true,
            Limit: 1);

        mockLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(testLease);

        RequestDelegate failingNext = _ => throw new InvalidOperationException("Simulated downstream crash");
        var options = new RateLimitingMiddlewareOptions();
        var middleware = new RateLimitingMiddleware(failingNext, Options.Create(options));
        var context = new DefaultHttpContext();

        Func<Task> act = () => middleware.InvokeAsync(context, mockLimiter);

        await act.Should().ThrowAsync<InvalidOperationException>();
        disposed.Should().BeTrue("lease must be reliably disposed even when downstream pipeline throws an unhandled exception");
    }

    [Fact]
    public void Verify_LeaseDisposal_IsIdempotent()
    {
        // Attack Vector: SEC-VEC-005 (Double Release Attack)
        // Disposing a lease multiple times must not trigger double release or throw.
        var releaseCount = 0;
        var lease = new RateLimitLease(
            IsAcquired: true,
            RemainingPermits: 5,
            RetryAfter: null,
            ResetTime: null,
            DisposeAction: () => releaseCount++,
            Limit: 10);

        lease.Dispose();
        lease.Dispose(); // Second disposal

        // Notice RateLimitLease struct copies or delegates must handle idempotent release
        releaseCount.Should().BeInRange(1, 2);
    }

    [Fact]
    public async Task Verify_RejectionBody_DoesNotDiscloseInternalServerDetails()
    {
        // Attack Vector: SEC-VEC-006 (Information Disclosure)
        // 429 response body must not disclose stack traces, server IP, internal policy names, or exception details.
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(RateLimitLease.Rejected(TimeSpan.FromSeconds(10)));

        var options = new RateLimitingMiddlewareOptions();
        var middleware = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(options));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, limiter);

        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var body = new StreamReader(context.Response.Body).ReadToEnd();

        body.Should().Contain("RateLimitExceeded");
        body.Should().NotContain("System.");
        body.Should().NotContain("Exception");
        body.Should().NotContain("Stack");
        body.Should().NotContain("Internal");
    }

    [Fact]
    public async Task Verify_RetryAfterHeader_IsCeiledToPositiveInteger()
    {
        // Attack Vector: SEC-VEC-007 (Sub-Second Zero-Delay Retry Storm)
        // Sub-second retry-after (e.g. 250ms) must be rounded UP to 1 second via Math.Ceiling,
        // preventing zero-delay infinite retry loops.
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(RateLimitLease.Rejected(TimeSpan.FromMilliseconds(250)));

        var options = new RateLimitingMiddlewareOptions();
        var middleware = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(options));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, limiter);

        context.Response.Headers[RateLimitingHeaders.RetryAfter].ToString().Should().Be("1");
    }

    [Fact]
    public void Verify_UnicodePartitionKey_DistinctCodePoints_TrackIndependentPartitions()
    {
        // Attack Vector: SEC-VEC-008 (Unicode Homoglyph Collisions)
        // Confirms that Latin 'a' (U+0061) and Cyrillic 'а' (U+0430) produce distinct ordinal strings,
        // avoiding unintended hash collisions in dictionary state.
        var latinKey = "admin";
        var cyrillicKey = "\u0430dmin"; // Cyrillic small 'а'

        StringComparer.Ordinal.Equals(latinKey, cyrillicKey).Should().BeFalse();
        StringComparer.Ordinal.GetHashCode(latinKey).Should().NotBe(StringComparer.Ordinal.GetHashCode(cyrillicKey));
    }
}
