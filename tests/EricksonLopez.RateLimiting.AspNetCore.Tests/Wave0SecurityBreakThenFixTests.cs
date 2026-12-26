// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class Wave0SecurityBreakThenFixTests
{
    [Fact]
    public async Task RateLimitingMiddleware_FailClosed503_NeverDisclosesInternalErrorDescription()
    {
        const string sensitiveDetail = "No connection is active/available: redis-prod-internal.corp.local:6379, password=supersecret";
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<RateLimitLease>.Failure(Error.Failure(RateLimitingErrorCodes.ConnectionFailedCode, sensitiveDetail)));

        var middleware = new RateLimitingMiddleware(
            _ => Task.CompletedTask,
            Options.Create(new RateLimitingMiddlewareOptions { FailClosed = true }));

        var context = new DefaultHttpContext();
        using var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await middleware.InvokeAsync(context, limiter);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var body = Encoding.UTF8.GetString(bodyStream.ToArray());

        body.Should().NotContain("redis-prod-internal.corp.local");
        body.Should().NotContain("supersecret");
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("error").GetString().Should().Be("Service temporarily unavailable.");
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_FailClosed503_NeverDisclosesInternalErrorDescription()
    {
        const string sensitiveDetail = "SocketException at 10.240.0.19:6379 (C:\\secrets\\redis.pfx)";
        var store = Substitute.For<IDefensiveLockoutStore>();
        store.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(Error.Failure(RateLimitingErrorCodes.ConnectionFailedCode, sensitiveDetail)));

        var middleware = new DefensiveLockoutMiddleware(
            _ => Task.CompletedTask,
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions { FailClosedOnStoreError = true }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/auth/login";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.77");
        using var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await middleware.InvokeAsync(context, store);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var body = Encoding.UTF8.GetString(bodyStream.ToArray());

        body.Should().NotContain("10.240.0.19");
        body.Should().NotContain("redis.pfx");
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("error").GetString().Should().Be("Service temporarily unavailable.");
    }

    [Theory]
    [InlineData("short-secret-token-123")]
    [InlineData("jwt-eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.secret-payload")]
    public async Task DefensiveLockoutMiddleware_AlwaysHashesDeviceTokenWithSha256_NeverStoresOrLogsRawSecret(string rawSecretToken)
    {
        var observedStoreKeys = new List<string>();
        var failingStore = Substitute.For<IDefensiveLockoutStore>();
        failingStore.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var k = ci.ArgAt<string>(0);
                observedStoreKeys.Add(k);
                return k.StartsWith("dev:", StringComparison.Ordinal)
                    ? Result<LockoutStatus>.Failure(Error.Failure("Store.Err", "simulated failure"))
                    : Result<LockoutStatus>.Success(LockoutStatus.Allowed(0));
            });
        failingStore.RecordFailureAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                observedStoreKeys.Add(ci.ArgAt<string>(0));
                return Result<LockoutStatus>.Success(LockoutStatus.Allowed(1));
            });

        var sinkLogger = new CapturingLogger<DefensiveLockoutMiddleware>();
        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            sinkLogger,
            Options.Create(new DefensiveLockoutOptions { MaxDeviceTokenLength = 256, FailClosedOnStoreError = false }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/auth/login";
        context.Request.Headers["Device-Token"] = rawSecretToken;
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.21");

        await middleware.InvokeAsync(context, failingStore);

        observedStoreKeys.Should().Contain(k => k.StartsWith("dev:sha256:", StringComparison.Ordinal));
        observedStoreKeys.Should().NotContain(k => k.Contains(rawSecretToken, StringComparison.Ordinal));
        sinkLogger.Messages.Should().NotContain(m => m.Contains(rawSecretToken, StringComparison.Ordinal));
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
