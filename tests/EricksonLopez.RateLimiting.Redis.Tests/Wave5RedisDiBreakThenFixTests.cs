// Copyright © Erickson Lopez. MIT License.
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using Xunit;

namespace EricksonLopez.RateLimiting.Redis.Tests;

public sealed class Wave5RedisDiBreakThenFixTests
{
    [Fact]
    public async Task AddRedisRateLimiting_WhenRedisIsOffline_DoesNotCrashDiActivation_AndReturnsFailureInAcquireAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisRateLimiting(o =>
        {
            o.Configuration = "127.0.0.1:1,abortConnect=true,connectTimeout=50,connectRetry=0";
        });

        await using var provider = services.BuildServiceProvider();

        // Resolving from DI must NOT perform a synchronous blocking Connect() that throws RedisConnectionException!
        var limiter = provider.GetRequiredService<IRateLimiter>();
        limiter.Should().BeOfType<RedisSlidingWindowRateLimiter>();

        var result = await limiter.AcquireAsync("fail-open-tenant", 1);
        result.IsFailure.Should().BeTrue("connection errors must be caught inside AcquireAsync so FailClosed=false middleware never crashes with HTTP 500");
        result.Error.Code.Should().Be(RateLimitingErrorCodes.ConnectionFailedCode);
    }

    [Fact]
    public async Task AddRedisRateLimiting_And_AddRedisDefensiveLockout_WithDistinctEndpoints_DoNotCollideMultiplexers()
    {
        using var listenerA = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var listenerB = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listenerA.Start();
        listenerB.Start();

        var portA = ((System.Net.IPEndPoint)listenerA.LocalEndpoint).Port;
        var portB = ((System.Net.IPEndPoint)listenerB.LocalEndpoint).Port;

        var hitsA = 0;
        var hitsB = 0;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var client = await listenerA.AcceptTcpClientAsync();
                    System.Threading.Interlocked.Increment(ref hitsA);
                    client.Close();
                }
                catch
                {
                    break;
                }
            }
        });

        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var client = await listenerB.AcceptTcpClientAsync();
                    System.Threading.Interlocked.Increment(ref hitsB);
                    client.Close();
                }
                catch
                {
                    break;
                }
            }
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisRateLimiting(o =>
        {
            o.Configuration = $"127.0.0.1:{portA},abortConnect=true,connectTimeout=150,connectRetry=0";
        });
        services.AddRedisDefensiveLockout(o =>
        {
            o.Configuration = $"127.0.0.1:{portB},abortConnect=true,connectTimeout=150,connectRetry=0";
        });

        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var lockoutStore = provider.GetRequiredService<IDefensiveLockoutStore>();

        var limiterRes = await limiter.AcquireAsync("k1", 1);
        var lockoutRes = await lockoutStore.CheckLockoutAsync("ip:203.0.113.9");

        limiterRes.IsFailure.Should().BeTrue();
        lockoutRes.IsFailure.Should().BeTrue();

        System.Threading.Volatile.Read(ref hitsA).Should().BeGreaterThanOrEqualTo(1, "AddRedisRateLimiting must connect to endpoint A");
        System.Threading.Volatile.Read(ref hitsB).Should().BeGreaterThanOrEqualTo(1, "AddRedisDefensiveLockout must connect to its own endpoint B rather than colliding with endpoint A");
    }

    [Fact]
    public void AddRedisOverloads_WithNullConfigure_AlwaysRegisterOptionsServicesWithoutAddLogging()
    {
        var multiplexer = Substitute.For<IConnectionMultiplexer>();

        var services1 = new ServiceCollection();
        services1.AddRedisRateLimiting(multiplexer, configure: null);
        using var sp1 = services1.BuildServiceProvider();
        sp1.GetRequiredService<IOptions<RedisRateLimiterOptions>>().Value.MaxPermits.Should().Be(100);

        var services2 = new ServiceCollection();
        services2.AddRedisTokenBucketRateLimiting(multiplexer, configure: null);
        using var sp2 = services2.BuildServiceProvider();
        sp2.GetRequiredService<IOptions<RedisTokenBucketRateLimiterOptions>>().Value.TokenLimit.Should().Be(100);
    }
}
