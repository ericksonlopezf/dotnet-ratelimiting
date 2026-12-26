// Copyright © Erickson Lopez. MIT License.
using System.IO;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class Wave5OptionsDiBreakThenFixTests
{
    [Fact]
    public async Task AddInMemoryDefensiveLockout_SynchronizesOptionsWithDefensiveLockoutMiddlewareViaIOptions()
    {
        var services = new ServiceCollection();
        services.AddInMemoryDefensiveLockout(o =>
        {
            o.MaxFailedAttempts = 1;
            o.MonitoredPathSegments = ["/custom-signin"];
        });

        using var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseDefensiveLockout();
        app.Run(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });
        var pipeline = app.Build();

        // 1st 401 on /custom-signin must record failure and trigger lockout (MaxFailedAttempts = 1)
        var ctx1 = new DefaultHttpContext
        {
            RequestServices = provider,
            Request = { Path = "/custom-signin" },
            Connection = { RemoteIpAddress = IPAddress.Parse("198.51.100.21") },
            Response = { Body = new MemoryStream() }
        };
        await pipeline(ctx1);
        ctx1.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);

        // 2nd request from same IP must now be intercepted with 429 Too Many Requests
        var ctx2 = new DefaultHttpContext
        {
            RequestServices = provider,
            Request = { Path = "/custom-signin" },
            Connection = { RemoteIpAddress = IPAddress.Parse("198.51.100.21") },
            Response = { Body = new MemoryStream() }
        };
        await pipeline(ctx2);
        ctx2.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task CoreRateLimiterExtensions_ParticipateInStandardIOptionsConfigurationPipeline()
    {
        var services = new ServiceCollection();
        services.AddSlidingWindowRateLimiter();
        services.Configure<RateLimiterOptions>(o => o.PermitLimit = 3);

        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();

        var leaseResult = await limiter.AcquireAsync("tenant-opt", 1);
        leaseResult.IsSuccess.Should().BeTrue();
        leaseResult.Value.Limit.Should().Be(3, "Core Add*RateLimiter extensions must honor standard services.Configure<RateLimiterOptions> pipelines");
    }
}
