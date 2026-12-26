// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class AspNetCoreMutationKillTests
{
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId Id, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }

    private sealed class NonSeekableMemoryStream : MemoryStream
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    private sealed class StartedResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = new MemoryStream();
        public bool HasStarted => true;

        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class DummyEndpointBuilder : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention) { }
    }

    [Fact]
    public void PathPrefixMatcher_IsExcluded_CoversHexBoundariesTraversalAndFastPath()
    {
        PathPrefixMatcher.IsExcluded(new PathString("/health"), []).Should().BeFalse();
        PathPrefixMatcher.IsExcluded(PathString.Empty, ["/health"]).Should().BeFalse();
        PathPrefixMatcher.IsExcluded(new PathString((string?)null), ["/health"]).Should().BeFalse();
        PathPrefixMatcher.IsExcluded(new PathString(""), ["/health"]).Should().BeFalse();
        PathPrefixMatcher.IsExcluded(new PathString((string?)null), []).Should().BeFalse();

        // Root exclusion matches everything; whitespace-only prefix ignored
        PathPrefixMatcher.IsExcluded(new PathString("/anything"), ["   ", "/"]).Should().BeTrue();
        PathPrefixMatcher.IsExcluded(new PathString("/anything"), ["   "]).Should().BeFalse();
        PathPrefixMatcher.IsExcluded(new PathString("/"), ["/health"]).Should().BeFalse();
        PathPrefixMatcher.CanonicalizePath("/a/").Should().Be("/a");

        // Segment canonicalization: trailing slashes, backslashes, duplicate slashes, dot segments, traversal
        PathPrefixMatcher.CanonicalizePath("/health/").Should().Be("/health");
        PathPrefixMatcher.CanonicalizePath("/api\\v1//./health/../health/").Should().Be("/api/v1/health");
        PathPrefixMatcher.CanonicalizePath("/../../..").Should().Be("/");
        PathPrefixMatcher.CanonicalizePath("/a/b/..").Should().Be("/a");
        PathPrefixMatcher.CanonicalizePath("relative/path").Should().Be("/relative/path");
        PathPrefixMatcher.CanonicalizePath("/.a/..b").Should().Be("/.a/..b");
        PathPrefixMatcher.CanonicalizePath("/api/orders").Should().Be("/api/orders");

        // Hex boundaries: '0','9','a','f','A','F' plus adjacent non-hex chars '/',':','`','g','@','G', printable 0x20/0x7E
        PathPrefixMatcher.CanonicalizePath("/%30%39%61%66%41%46").Should().Be("/09afAF");
        PathPrefixMatcher.CanonicalizePath("/%20%7E").Should().Be("/ ~");
        PathPrefixMatcher.CanonicalizePath("/%2F%3A%60%67%40%47").Should().Be("/%3A`g@G".Replace("%3A", ":"));
        PathPrefixMatcher.CanonicalizePath("/%2f%3a%60%67%40%47").Should().Be("/:`g@G");
        PathPrefixMatcher.CanonicalizePath("/%2G%2g%G2%0G%4@%6`").Should().Be("/%2G%2g%G2%0G%4@%6`");
        PathPrefixMatcher.CanonicalizePath("/health%01%1F%7f%zz%2").Should().Be("/health%01%1F%7f%zz%2");

        PathPrefixMatcher.IsExcluded(new PathString("/api/../%68ealth/live"), ["  /health/  "]).Should().BeTrue();
        PathPrefixMatcher.IsExcluded(new PathString("/metrics"), ["/health"]).Should().BeFalse();
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_DeviceTokenLengthAndStoreErrors_CoversArrayPoolLoggingAndFailClosed()
    {
        var store = Substitute.For<IDefensiveLockoutStore>();
        var logger = new CapturingLogger<DefensiveLockoutMiddleware>();
        var options = new DefensiveLockoutOptions
        {
            MaxDeviceTokenLength = 256,
            FailClosedOnStoreError = true
        };

        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            logger,
            Options.Create(options));

        await Assert.ThrowsAsync<ArgumentNullException>(() => middleware.InvokeAsync(null!, store));

        // 1. Empty StringValues (Count == 0) and whitespace Device-Token do NOT query device key
        store.CheckLockoutAsync("ip:203.0.113.10", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Locked(TimeSpan.FromSeconds(12), 4)));

        var ctxLockedIp = new DefaultHttpContext();
        ctxLockedIp.Request.Path = "/auth/login";
        ctxLockedIp.Request.Headers["Device-Token"] = new StringValues(Array.Empty<string>());
        ctxLockedIp.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        ctxLockedIp.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxLockedIp, store);

        ctxLockedIp.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        ctxLockedIp.Response.ContentType.Should().Be("application/problem+json");
        ctxLockedIp.Response.Headers[RateLimitingHeaders.RetryAfter].ToString().Should().Be("12");
        ctxLockedIp.Response.Body.Seek(0, SeekOrigin.Begin);
        new StreamReader(ctxLockedIp.Response.Body).ReadToEnd().Should().Contain("Retry after 12 seconds.");
        logger.Entries.Should().Contain(e => e.Message.Contains("203.0.113.10", StringComparison.Ordinal));
        await store.DidNotReceive().CheckLockoutAsync(Arg.Is<string>(k => k.StartsWith("dev:", StringComparison.Ordinal)), Arg.Any<CancellationToken>());

        // 2. Whitespace Device-Token falls back to null device key; non-401 response does not record failure
        var ctxOk200 = new DefaultHttpContext();
        ctxOk200.Request.Path = "/auth/login";
        ctxOk200.Request.Headers["Device-Token"] = "   ";
        ctxOk200.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.15");
        store.CheckLockoutAsync("ip:203.0.113.15", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        var okMiddleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            },
            logger,
            Options.Create(options));
        await okMiddleware.InvokeAsync(ctxOk200, store);
        await store.DidNotReceive().RecordFailureAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        // 3. Exact Max(MaxDeviceTokenLength=256, 4096) truncation => 4096 chars hashed, NOT 256 chars
        var longToken = new string('x', 5000);
        var expectedHash4096 = "dev:sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new string('x', 4096)))).ToLowerInvariant();
        store.CheckLockoutAsync("ip:203.0.113.11", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        store.CheckLockoutAsync(expectedHash4096, Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure("Store\"Down", "Redis unreachable")));

        var ctxDevErr = new DefaultHttpContext();
        ctxDevErr.Request.Path = "/auth/login";
        ctxDevErr.Request.Headers["Device-Token"] = longToken;
        ctxDevErr.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.11");
        ctxDevErr.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxDevErr, store);

        await store.Received(1).CheckLockoutAsync(expectedHash4096, Arg.Any<CancellationToken>());
        ctxDevErr.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        ctxDevErr.Response.ContentType.Should().Be("application/json");
        ctxDevErr.Response.Body.Seek(0, SeekOrigin.Begin);
        new StreamReader(ctxDevErr.Response.Body).ReadToEnd().Should().Contain("\\u0022");
        logger.Entries.Should().Contain(e => e.Message.Contains("Store\"Down", StringComparison.Ordinal));

        // 4. Exact 171 chars => GetMaxByteCount(171) == 516 (> 512) triggers ArrayPool rent & zeroed return; 170 chars => 513 (> 512)
        // Test <= 512 boundary: 169 chars => GetMaxByteCount(169) == 510 (stackalloc path)
        var exact510Token = new string('a', 169);
        var expectedShortHash = "dev:sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(exact510Token))).ToLowerInvariant();
        store.CheckLockoutAsync(expectedShortHash, Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Locked(TimeSpan.FromSeconds(9), 2)));
        var ctxShort = new DefaultHttpContext();
        ctxShort.Request.Path = "/auth/login";
        ctxShort.Request.Headers["Device-Token"] = exact510Token;
        ctxShort.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.11");
        ctxShort.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxShort, store);
        await store.Received(1).CheckLockoutAsync(expectedShortHash, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_DeviceLockedHasStartedAndRecordFailures_CoversAllRemainingBranches()
    {
        var store = Substitute.For<IDefensiveLockoutStore>();
        var logger = new CapturingLogger<DefensiveLockoutMiddleware>();

        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            logger,
            Options.Create(new DefensiveLockoutOptions
            {
                FailClosedOnStoreError = false,
                MonitoredPathSegments = ["   ", "/token/"]
            }));

        // Device locked logs DeviceLockedOut
        store.CheckLockoutAsync("ip:203.0.113.20", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        store.CheckLockoutAsync(Arg.Is<string>(k => k.StartsWith("dev:sha256:", StringComparison.Ordinal)), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Locked(TimeSpan.FromSeconds(5), 3)));

        var ctxDevLocked = new DefaultHttpContext();
        ctxDevLocked.Request.Path = "/api/token";
        ctxDevLocked.Request.Headers["Device-Token"] = "dev-abc";
        ctxDevLocked.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.20");
        ctxDevLocked.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxDevLocked, store);
        ctxDevLocked.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        logger.Entries.Should().Contain(e => e.Message.Contains('5', StringComparison.Ordinal) && e.Message.Contains("Device", StringComparison.OrdinalIgnoreCase));

        // HasStarted = true skips writing 429 and 503 bodies
        var ctxStarted429 = new DefaultHttpContext();
        ctxStarted429.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        ctxStarted429.Request.Path = "/api/token";
        ctxStarted429.Request.Headers["Device-Token"] = "dev-abc";
        ctxStarted429.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.20");
        await middleware.InvokeAsync(ctxStarted429, store);
        ctxStarted429.Response.StatusCode.Should().Be(StatusCodes.Status200OK);

        var failClosedMw = new DefensiveLockoutMiddleware(
            _ => Task.CompletedTask,
            logger,
            Options.Create(new DefensiveLockoutOptions { FailClosedOnStoreError = true }));
        store.CheckLockoutAsync("ip:203.0.113.29", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure("IpDown", "err")));
        var ctxStarted503 = new DefaultHttpContext();
        ctxStarted503.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        ctxStarted503.Request.Path = "/auth/login";
        ctxStarted503.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.29");
        await failClosedMw.InvokeAsync(ctxStarted503, store);
        ctxStarted503.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        logger.Entries.Should().Contain(e => e.Message.Contains("IpDown", StringComparison.Ordinal));

        // IP RecordFailureAsync failure logs & skips device RecordFailureAsync
        store.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        store.RecordFailureAsync("ip:203.0.113.21", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure("IpWriteFail", "err")));

        var ctxIpWriteFail = new DefaultHttpContext();
        ctxIpWriteFail.Request.Path = "/api/token";
        ctxIpWriteFail.Request.Headers["Device-Token"] = "dev-abc";
        ctxIpWriteFail.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.21");
        await middleware.InvokeAsync(ctxIpWriteFail, store);
        logger.Entries.Should().Contain(e => e.Message.Contains("IpWriteFail", StringComparison.Ordinal));
        await store.DidNotReceive().RecordFailureAsync(Arg.Is<string>(k => k.StartsWith("dev:", StringComparison.Ordinal)), Arg.Any<CancellationToken>());

        // Device RecordFailureAsync failure logs cleanly
        store.RecordFailureAsync("ip:203.0.113.22", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed(1)));
        store.RecordFailureAsync(Arg.Is<string>(k => k.StartsWith("dev:sha256:", StringComparison.Ordinal)), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure("DevWriteFail", "err")));

        var ctxDevWriteFail = new DefaultHttpContext();
        ctxDevWriteFail.Request.Path = "/api/token";
        ctxDevWriteFail.Request.Headers["Device-Token"] = "dev-abc";
        ctxDevWriteFail.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.22");
        await middleware.InvokeAsync(ctxDevWriteFail, store);
        logger.Entries.Should().Contain(e => e.Message.Contains("DevWriteFail", StringComparison.Ordinal));

        // Disabled middleware & null store bypass
        var bypassCalls = 0;
        var disabledMw = new DefensiveLockoutMiddleware(
            _ => { bypassCalls++; return Task.CompletedTask; },
            logger,
            Options.Create(new DefensiveLockoutOptions { Enabled = false }));
        await disabledMw.InvokeAsync(new DefaultHttpContext(), store);
        var noStoreMw = new DefensiveLockoutMiddleware(
            _ => { bypassCalls++; return Task.CompletedTask; },
            logger,
            Options.Create(new DefensiveLockoutOptions { Enabled = true }));
        await noStoreMw.InvokeAsync(new DefaultHttpContext(), lockoutStore: null);
        bypassCalls.Should().Be(2);

        // Fail-open on device CheckLockoutAsync failure skips RecordFailureAsync
        store.CheckLockoutAsync("ip:203.0.113.23", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        store.CheckLockoutAsync(Arg.Is<string>(k => k.StartsWith("dev:", StringComparison.Ordinal)), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure("DevCheckFail", "err")));
        var ctxFailOpenDev = new DefaultHttpContext();
        ctxFailOpenDev.Request.Path = "/api/token";
        ctxFailOpenDev.Request.Headers["Device-Token"] = "dev-abc";
        ctxFailOpenDev.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.23");
        await middleware.InvokeAsync(ctxFailOpenDev, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.23", Arg.Any<CancellationToken>());

        // Non-monitored path, 2-char segment "//" & "/a/" length==2 boundary, and empty MonitoredPathSegments
        var boundaryMw = new DefensiveLockoutMiddleware(
            ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; },
            logger,
            Options.Create(new DefensiveLockoutOptions
            {
                MonitoredPathSegments = ["   ", "//", "ab/", "/no-matcz", "/x/", "Stryker was here!"]
            }));
        store.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed()));
        store.RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Success(LockoutStatus.Allowed(1)));

        var emptyPathBoundaryMw = new DefensiveLockoutMiddleware(
            ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; },
            logger,
            Options.Create(new DefensiveLockoutOptions
            {
                MonitoredPathSegments = ["Stryker was here!"]
            }));
        var ctxEmptyPath = new DefaultHttpContext();
        ctxEmptyPath.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await emptyPathBoundaryMw.InvokeAsync(ctxEmptyPath, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var ctxUnmonitored = new DefaultHttpContext();
        ctxUnmonitored.Request.Path = "/orders";
        ctxUnmonitored.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await boundaryMw.InvokeAsync(ctxUnmonitored, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var ctxTrailingSlashBoundary = new DefaultHttpContext();
        ctxTrailingSlashBoundary.Request.Path = "/";
        ctxTrailingSlashBoundary.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await boundaryMw.InvokeAsync(ctxTrailingSlashBoundary, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var ctxNoLeadingSlash = new DefaultHttpContext();
        ctxNoLeadingSlash.Request.Path = "/ab";
        ctxNoLeadingSlash.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await boundaryMw.InvokeAsync(ctxNoLeadingSlash, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var ctxNoTrailingSlash = new DefaultHttpContext();
        ctxNoTrailingSlash.Request.Path = "/no-matc";
        ctxNoTrailingSlash.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await boundaryMw.InvokeAsync(ctxNoTrailingSlash, store);
        await store.DidNotReceive().RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var ctxEndsWithX = new DefaultHttpContext();
        ctxEndsWithX.Request.Path = "/api/x";
        ctxEndsWithX.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.24");
        await boundaryMw.InvokeAsync(ctxEndsWithX, store);
        await store.Received(1).RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());

        var emptySegMw = new DefensiveLockoutMiddleware(
            ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; },
            logger,
            Options.Create(new DefensiveLockoutOptions { MonitoredPathSegments = [] }));
        await emptySegMw.InvokeAsync(ctxUnmonitored, store);
        await store.Received(2).RecordFailureAsync("ip:203.0.113.24", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ExtensionsAndOptions_GuardsAndFallbacks_EnforcesAllContracts()
    {
        IServiceCollection nullServices = null!;
        Assert.Throws<ArgumentNullException>(() => nullServices.AddHttpRateLimiting());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddDefensiveLockout());
        Assert.Throws<ArgumentNullException>(() => ((IEndpointConventionBuilder)null!).DisableRateLimiting());
        Assert.Throws<ArgumentNullException>(() => ((IEndpointConventionBuilder)null!).RequireRateLimiting("p"));

        var dummyEndpoint = new DummyEndpointBuilder();
        dummyEndpoint.DisableRateLimiting().Should().BeSameAs(dummyEndpoint);

        // Separate ServiceCollections verify each extension's else-branch registers IOptions independently
        var sHttp = new ServiceCollection();
        sHttp.AddHttpRateLimiting();
        using var spHttp = sHttp.BuildServiceProvider();
        spHttp.GetRequiredService<IOptions<RateLimitingMiddlewareOptions>>().Value.Should().NotBeNull();

        var sDef = new ServiceCollection();
        sDef.AddDefensiveLockout();
        using var spDef = sDef.BuildServiceProvider();
        spDef.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value.Should().NotBeNull();
        spDef.GetRequiredService<IDefensiveLockoutStore>().Should().NotBeNull();

        var sNamed = new ServiceCollection();
        sNamed.AddRateLimiting(b => b.AddFixedWindow("p", o => o.PermitLimit = 10));
        using var spNamed = sNamed.BuildServiceProvider();
        spNamed.GetRequiredService<IOptions<RateLimitingMiddlewareOptions>>().Value.Should().NotBeNull();

        // Options guards + V1LegacyRemoteIpOnly null IP -> "anonymous" + default claim fallbacks ("tid", "uid")
        var opts = new RateLimitingMiddlewareOptions();
        Assert.Throws<ArgumentNullException>(() => opts.ResolveDefaultPartitionKey(null!));
        Assert.Throws<ArgumentNullException>(() => opts.ExcludedPathPrefixes = null!);
        Assert.Throws<ArgumentNullException>(() => opts.TenantClaimTypes = null!);
        Assert.Throws<ArgumentNullException>(() => opts.UserClaimTypes = null!);

        opts.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly;
        opts.ResolveDefaultPartitionKey(new DefaultHttpContext()).Should().Be("anonymous");

        opts.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp;
        var defaultTidIdentity = new ClaimsIdentity([new Claim("tenant_id", "t0")], "Bearer");
        opts.ResolveDefaultPartitionKey(new DefaultHttpContext { User = new ClaimsPrincipal(defaultTidIdentity) })
            .Should().Be("tenant:t0");

        var companyIdIdentity = new ClaimsIdentity([new Claim("company_id", "c1")], "Bearer");
        opts.ResolveDefaultPartitionKey(new DefaultHttpContext { User = new ClaimsPrincipal(companyIdIdentity) })
            .Should().Be("tenant:c1");

        var tidUidIdentity = new ClaimsIdentity([new Claim("tid", "t1"), new Claim("uid", "u1")], "Bearer");
        opts.ResolveDefaultPartitionKey(new DefaultHttpContext { User = new ClaimsPrincipal(tidUidIdentity) })
            .Should().Be("tenant:t1:user:u1");

        opts.TenantClaimTypes = ["   ", "tenant_id"];
        opts.UserClaimTypes = ["custom_sub"];
        var nameIdentity = new ClaimsIdentity([new Claim("tenant_id", "t2"), new Claim(ClaimTypes.Name, "%admin:root")], "Bearer");
        opts.ResolveDefaultPartitionKey(new DefaultHttpContext { User = new ClaimsPrincipal(nameIdentity) })
            .Should().Be("tenant:t2:user:%25admin%3Aroot");

        var whitespaceNameIdentity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "   ")], "Bearer");
        var ctxWsName = new DefaultHttpContext { User = new ClaimsPrincipal(whitespaceNameIdentity) };
        ctxWsName.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.55");
        opts.ResolveDefaultPartitionKey(ctxWsName).Should().Be("203.0.113.55");
    }

    [Fact]
    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test double implementing IRateLimiter.")]
    public async Task RateLimitingMiddleware_SyncCancellationAndPipelineDi_CoversAllPrecedenceAndStreamBranches()
    {
        // Pipeline with registered IOptions<RateLimitingMiddlewareOptions> and ILogger<DefensiveLockoutMiddleware>
        var regServices = new ServiceCollection();
        var regLogger = new CapturingLogger<DefensiveLockoutMiddleware>();
        regServices.AddSingleton<ILogger<DefensiveLockoutMiddleware>>(regLogger);
        regServices.AddHttpRateLimiting(o => o.PermitCost = 2);
        regServices.AddDefensiveLockout(o => o.MaxFailedAttempts = 1);
        regServices.AddSingleton<IRateLimiter>(new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        using var regSp = regServices.BuildServiceProvider();

        var regApp = new ApplicationBuilder(regSp);
        regApp.UseDefensiveLockout();
        regApp.UseHttpRateLimiting();
        regApp.Run(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });
        var regPipeline = regApp.Build();

        var regCtx = new DefaultHttpContext { RequestServices = regSp };
        regCtx.Request.Path = "/auth/login";
        regCtx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.77");
        await regPipeline(regCtx);
        regCtx.Response.Headers[RateLimitingHeaders.Remaining].ToString().Should().Be("8");

        var blockedCtx = new DefaultHttpContext { RequestServices = regSp };
        blockedCtx.Request.Path = "/auth/login";
        blockedCtx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.77");
        blockedCtx.Response.Body = new MemoryStream();
        await regPipeline(blockedCtx);
        blockedCtx.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        regLogger.Entries.Should().Contain(e => e.Message.Contains("198.51.100.77", StringComparison.Ordinal));

        // Synchronous rate limiter cancels cleanly when RequestAborted is cancelled
        var syncLimiter = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) });
        var syncMw = new RateLimitingMiddleware(_ => Task.CompletedTask, Options.Create(new RateLimitingMiddlewareOptions()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelCtx = new DefaultHttpContext { RequestAborted = cts.Token };
        await Assert.ThrowsAsync<OperationCanceledException>(() => syncMw.InvokeAsync(cancelCtx, syncLimiter));

        // OnInfrastructureFailure takes precedence over OnRedisFailure; non-seekable body stream skips length check
        var infraCalled = false;
        var redisCalled = false;
        var nextCalled = false;
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync("k1", 1, Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Failure("Infra.Err", "fail")));

        var mw = new RateLimitingMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, Options.Create(new RateLimitingMiddlewareOptions
        {
            PartitionKeyResolver = _ => "k1",
            FailClosed = false,
            OnInfrastructureFailure = (_, _, _) => { infraCalled = true; return Task.CompletedTask; },
            OnRedisFailure = (_, _, _) => { redisCalled = true; return Task.CompletedTask; }
        }));

        var nonSeekCtx = new DefaultHttpContext();
        nonSeekCtx.Response.Body = new NonSeekableMemoryStream();
        await mw.InvokeAsync(nonSeekCtx, limiter);
        infraCalled.Should().BeTrue();
        redisCalled.Should().BeFalse();
        nextCalled.Should().BeTrue();

        // Non-seekable stream on callback that changes StatusCode to 400 stops downstream _next
        var nextAfter400 = false;
        limiter.AcquireAsync("k2", 1, Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Failure("Infra.Err", "fail")));
        var mw400 = new RateLimitingMiddleware(_ =>
        {
            nextAfter400 = true;
            return Task.CompletedTask;
        }, Options.Create(new RateLimitingMiddlewareOptions
        {
            PartitionKeyResolver = _ => "k2",
            OnRedisFailure = (c, _, _) =>
            {
                c.Response.StatusCode = StatusCodes.Status400BadRequest;
                return Task.CompletedTask;
            }
        }));
        var ctx400 = new DefaultHttpContext();
        ctx400.Response.Body = new NonSeekableMemoryStream();
        await mw400.InvokeAsync(ctx400, limiter);
        nextAfter400.Should().BeFalse();

        // Seekable stream where callback writes body without changing status stops _next; pre-set StatusCode==400 vs ==399 verifies >= 400 boundary
        var nextAfterBodyWrite = false;
        var mwBody = new RateLimitingMiddleware(_ =>
        {
            nextAfterBodyWrite = true;
            return Task.CompletedTask;
        }, Options.Create(new RateLimitingMiddlewareOptions
        {
            PartitionKeyResolver = _ => "k3",
            OnInfrastructureFailure = (c, _, ct) => c.Response.WriteAsync("handled", ct)
        }));
        limiter.AcquireAsync("k3", 1, Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Failure("Infra.Err", "fail")));
        var seekCtx = new DefaultHttpContext();
        seekCtx.Response.Body = new MemoryStream();
        await mwBody.InvokeAsync(seekCtx, limiter);
        nextAfterBodyWrite.Should().BeFalse();

        var nextCallsBoundary = 0;
        var mwBoundary = new RateLimitingMiddleware(_ =>
        {
            nextCallsBoundary++;
            return Task.CompletedTask;
        }, Options.Create(new RateLimitingMiddlewareOptions
        {
            PartitionKeyResolver = _ => "k4",
            OnInfrastructureFailure = (_, _, _) => Task.CompletedTask
        }));
        limiter.AcquireAsync("k4", 1, Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Failure("Infra.Err", "fail")));

        var ctxPre400 = new DefaultHttpContext();
        ctxPre400.Response.StatusCode = StatusCodes.Status400BadRequest;
        await mwBoundary.InvokeAsync(ctxPre400, limiter);
        nextCallsBoundary.Should().Be(0);

        var ctxPre399 = new DefaultHttpContext();
        ctxPre399.Response.StatusCode = 399;
        ctxPre399.Response.Body = new MemoryStream();
        ctxPre399.Response.Body.Write([1, 2, 3]);
        await mwBoundary.InvokeAsync(ctxPre399, limiter);
        nextCallsBoundary.Should().Be(1);
    }
}
