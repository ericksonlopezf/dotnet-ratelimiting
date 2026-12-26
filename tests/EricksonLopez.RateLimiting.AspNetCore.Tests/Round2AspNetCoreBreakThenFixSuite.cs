// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.RateLimiting.AspNetCore;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class Round2AspNetCoreBreakThenFixSuite
{
    [Fact]
    public async Task Middleware_RetryAfterExceedingIntMaxValue_ClampsToPositiveIntMaxValueWithoutOverflow()
    {
        var limiter = new StubRateLimiter(Result<RateLimitLease>.Success(
            RateLimitLease.Rejected(TimeSpan.MaxValue, DateTimeOffset.MaxValue, limit: 10)));

        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions()));

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, limiter);

        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        var retryHeader = context.Response.Headers[RateLimitingHeaders.RetryAfter].ToString();
        int.TryParse(retryHeader, out var parsedSeconds).Should().BeTrue();
        parsedSeconds.Should().Be(int.MaxValue);
    }

    [Fact]
    public async Task Middleware_RetryAfterZeroOrNegative_ClampsToMinimumOneSecond()
    {
        var limiter = new StubRateLimiter(Result<RateLimitLease>.Success(
            RateLimitLease.Rejected(TimeSpan.Zero, DateTimeOffset.UtcNow, limit: 10)));

        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions()));

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, limiter);

        context.Response.Headers[RateLimitingHeaders.RetryAfter].ToString().Should().Be("1");
    }

    [Fact]
    public async Task Middleware_FailClosed503_EscapesQuotesBackslashesAndNewlinesInErrorJson()
    {
        const string maliciousCode = "Redis.\"Admin\"";
        const string maliciousDescription = "Socket error at C:\\cluster\\node1\r\n\",\"admin\":true,\"x\":\"";
        var limiter = new StubRateLimiter(Result<RateLimitLease>.Failure(
            Error.Failure(maliciousCode, maliciousDescription)));

        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions { FailClosed = true }));

        var context = new DefaultHttpContext();
        var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await middleware.InvokeAsync(context, limiter);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        bodyStream.Position = 0;
        var jsonText = Encoding.UTF8.GetString(bodyStream.ToArray());

        using var doc = JsonDocument.Parse(jsonText);
        doc.RootElement.GetProperty("code").GetString().Should().Be(maliciousCode);
        doc.RootElement.GetProperty("error").GetString().Should().Be("Service temporarily unavailable.");
        jsonText.Should().NotContain("C:\\cluster\\node1");
        doc.RootElement.TryGetProperty("admin", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Middleware_WhenResponseHasAlreadyStarted_On503And429_DoesNotThrowMutatingResponseHeaders()
    {
        // 1. 503 FailClosed path with already-started response
        var failLimiter = new StubRateLimiter(Result<RateLimitLease>.Failure(
            Error.Failure("Redis.Down", "Unavailable")));
        var failClosedMw = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions { FailClosed = true }));

        var ctx503 = CreateAlreadyStartedHttpContext();
        var act503 = () => failClosedMw.InvokeAsync(ctx503, failLimiter);
        await act503.Should().NotThrowAsync();

        // 2. 429 Rejected path with already-started response
        var rejectLimiter = new StubRateLimiter(Result<RateLimitLease>.Success(
            RateLimitLease.Rejected(TimeSpan.FromSeconds(5), DateTimeOffset.UtcNow.AddSeconds(5), 10)));
        var rejectMw = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions()));

        var ctx429 = CreateAlreadyStartedHttpContext();
        var act429 = () => rejectMw.InvokeAsync(ctx429, rejectLimiter);
        await act429.Should().NotThrowAsync();
    }

    [Fact]
    public void MiddlewareOptions_And_AspNetCoreExtensions_EnforceNullPreconditions()
    {
        // 1. PartitionKeyResolver setter rejects null
        var opts = new RateLimitingMiddlewareOptions();
        Action setNullResolver = () => opts.PartitionKeyResolver = null!;
        setNullResolver.Should().Throw<ArgumentNullException>();

        // 2. AddRateLimiting rejects null services BEFORE invoking configure delegate
        IServiceCollection nullServices = null!;
        var configureInvoked = false;
        Action addNullServices = () => nullServices.AddRateLimiting(_ => configureInvoked = true);
        addNullServices.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("services");
        configureInvoked.Should().BeFalse();

        // 3. EndpointRateLimitingExtensions reject null builder with ArgumentNullException (even before policyName validation)
        IEndpointConventionBuilder nullBuilder = null!;
        Action reqNull = () => nullBuilder.RequireRateLimiting("   ");
        Action disNull = () => nullBuilder.DisableRateLimiting();
        reqNull.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("builder");
        disNull.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("builder");
    }

    [Fact]
    public async Task Middleware_WhenEndpointRequiresPolicyAndRegistryIsNull_ThrowsInvalidOperationException()
    {
        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions()));

        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("strict-policy")),
            "strict-endpoint"));

        var act = () => middleware.InvokeAsync(context, rateLimiter: null, policyRegistry: null);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Rate limiting policy 'strict-policy' is not registered.*");
    }

    private static DefaultHttpContext CreateAlreadyStartedHttpContext()
    {
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature());
        features.Set<IHttpResponseFeature>(new StartedHttpResponseFeature());
        features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
        return new DefaultHttpContext(features);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub for RateLimitLease.")]
    private sealed class StubRateLimiter : IRateLimiter
    {
        private readonly Result<RateLimitLease> _result;

        public StubRateLimiter(Result<RateLimitLease> result) => _result = result;

        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default) =>
            Task.FromResult(_result);
    }

    private sealed class StartedHttpResponseFeature : IHttpResponseFeature
    {
        private int _statusCode = StatusCodes.Status200OK;
        private readonly IHeaderDictionary _headers = new HeaderDictionary { IsReadOnly = true };

        public int StatusCode
        {
            get => _statusCode;
            set => throw new InvalidOperationException("StatusCode cannot be set because the response has already started.");
        }

        public string? ReasonPhrase { get; set; }

        public IHeaderDictionary Headers
        {
            get => _headers;
            set => throw new InvalidOperationException("Headers cannot be replaced after response has started.");
        }

        public Stream Body { get; set; } = Stream.Null;

        public bool HasStarted => true;

        public void OnStarting(Func<object, Task> callback, object state)
        {
        }

        public void OnCompleted(Func<object, Task> callback, object state)
        {
        }
    }
}
