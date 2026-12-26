// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class ClientIpNormalizerAndLockoutStoreTests
{
    [Theory]
    [InlineData("203.0.113.10", "203.0.113.10")]
    [InlineData("::ffff:203.0.113.10", "203.0.113.10")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("127.0.0.42", "127.0.0.1")]
    [InlineData("::1", "127.0.0.1")]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    public void ClientIpNormalizer_NormalizeIpAddress_CanonicalizesCorrectly(string input, string expected)
    {
        var ip = IPAddress.Parse(input);
        ClientIpNormalizer.Normalize(ip).Should().Be(expected);
    }

    [Fact]
    public void ClientIpNormalizer_NormalizeIpAddress_HandlesNullScopeIdAndInvalidFallback()
    {
        ClientIpNormalizer.Normalize((IPAddress?)null).Should().Be("unknown");
        ClientIpNormalizer.Normalize((IPAddress?)null, "anonymous").Should().Be("anonymous");

        var scopedIpv6 = IPAddress.Parse("fe80::1%7");
        ClientIpNormalizer.Normalize(scopedIpv6).Should().Be("fe80::1");

        Action badFallback1 = () => ClientIpNormalizer.Normalize(IPAddress.Loopback, "");
        badFallback1.Should().Throw<ArgumentException>();

        Action badFallback2 = () => ClientIpNormalizer.Normalize("127.0.0.1", "   ");
        badFallback2.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null, "unknown")]
    [InlineData("", "unknown")]
    [InlineData("   ", "unknown")]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("203.0.113.5:54321", "203.0.113.5")]
    [InlineData("ipv4:203.0.113.5:50051", "203.0.113.5")]
    [InlineData("IPV4:127.0.0.1:50051", "127.0.0.1")]
    [InlineData("ipv6:[::1]:50051", "127.0.0.1")]
    [InlineData("ipv6:[::ffff:203.0.113.5]:50051", "203.0.113.5")]
    [InlineData("ipv6:[2001:DB8::CAFE]:50051", "2001:db8::cafe")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("[fe80::1%eth0]:443", "fe80::1")]
    [InlineData("fe80::1%eth0", "fe80::1")]
    [InlineData("ipv6:::ffff:203.0.113.5:50051", "203.0.113.5")]
    [InlineData("2130706433", "unknown")]
    [InlineData("127.1", "unknown")]
    [InlineData("[2001:db8::1]:99999", "unknown")]
    [InlineData("203.0.113.5:notaport", "unknown")]
    [InlineData("unix:/tmp/grpc.sock", "unknown")]
    public void ClientIpNormalizer_NormalizeEndpointOrPeer_HandlesHttpAndGrpcFormats(string? raw, string expected)
    {
        ClientIpNormalizer.Normalize(raw).Should().Be(expected);
    }

    [Fact]
    public void DefensiveLockoutOptions_DefaultsAndGuardClauses_EnforceInvariants()
    {
        var opts = new DefensiveLockoutOptions();
        opts.Enabled.Should().BeTrue();
        opts.MaxFailedAttempts.Should().Be(10);
        opts.FailureWindow.Should().Be(TimeSpan.FromMinutes(5));
        opts.LockoutDuration.Should().Be(TimeSpan.FromMinutes(15));
        opts.ExcludedPathPrefixes.Should().Equal("/health");
        opts.FailClosedOnStoreError.Should().BeFalse();
        opts.MonitoredPathSegments.Should().Equal("/auth/");
        opts.DeviceTokenHeaderName.Should().Be("Device-Token");
        opts.MaxDeviceTokenLength.Should().Be(256);
        opts.MaxTrackedKeys.Should().Be(50_000);

        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxFailedAttempts = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.FailureWindow = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.LockoutDuration = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentNullException>(() => opts.ExcludedPathPrefixes = null!);
        Assert.Throws<ArgumentNullException>(() => opts.MonitoredPathSegments = null!);
        Assert.Throws<ArgumentException>(() => opts.DeviceTokenHeaderName = " ");
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDeviceTokenLength = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxTrackedKeys = 0);

        LockoutStatus.Allowed(-5).Should().Be(new LockoutStatus(false, TimeSpan.Zero, 0));
        LockoutStatus.Locked(TimeSpan.FromSeconds(-3), -1).Should().Be(new LockoutStatus(true, TimeSpan.Zero, 0));
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_TracksWindowTransitionsToLockoutAndExpiresDeterministically()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 3,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15)
        };

        var store = new InMemoryDefensiveLockoutStore(options, clock);

        var initial = await store.CheckLockoutAsync("ip:203.0.113.9");
        initial.IsSuccess.Should().BeTrue();
        initial.Value.IsLockedOut.Should().BeFalse();
        initial.Value.FailureCount.Should().Be(0);

        var f1 = await store.RecordFailureAsync("ip:203.0.113.9");
        f1.Value.Should().Be(new LockoutStatus(false, TimeSpan.Zero, 1));

        var f2 = await store.RecordFailureAsync("ip:203.0.113.9");
        f2.Value.Should().Be(new LockoutStatus(false, TimeSpan.Zero, 2));

        // Advance past FailureWindow before 3rd attempt -> window resets to 1!
        clock.Advance(TimeSpan.FromMinutes(5));
        var afterWindowExpiry = await store.RecordFailureAsync("ip:203.0.113.9");
        afterWindowExpiry.Value.Should().Be(new LockoutStatus(false, TimeSpan.Zero, 1));

        // Reach threshold of 3 within window -> locked for 15m!
        await store.RecordFailureAsync("ip:203.0.113.9");
        var locked = await store.RecordFailureAsync("ip:203.0.113.9");
        locked.Value.IsLockedOut.Should().BeTrue();
        locked.Value.RetryAfter.Should().Be(TimeSpan.FromMinutes(15));
        locked.Value.FailureCount.Should().Be(3);

        clock.Advance(TimeSpan.FromMinutes(5));
        var midLockout = await store.CheckLockoutAsync("ip:203.0.113.9");
        midLockout.Value.IsLockedOut.Should().BeTrue();
        midLockout.Value.RetryAfter.Should().Be(TimeSpan.FromMinutes(10));

        // Advance remaining 10m -> lockout expires!
        clock.Advance(TimeSpan.FromMinutes(10));
        var unlocked = await store.CheckLockoutAsync("ip:203.0.113.9");
        unlocked.Value.IsLockedOut.Should().BeFalse();
        unlocked.Value.FailureCount.Should().Be(0);
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_HeaderTokenFlood_NeverEvictsActiveLockedKeys()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15),
            MaxTrackedKeys = 25
        };

        var store = new InMemoryDefensiveLockoutStore(options, clock);

        // Lock out attacker IP
        await store.RecordFailureAsync("ip:198.51.100.66");
        var lockResult = await store.RecordFailureAsync("ip:198.51.100.66");
        lockResult.Value.IsLockedOut.Should().BeTrue();

        // Adversarial flood: 2,500 random unauthenticated device tokens attempting to evict ip:198.51.100.66
        for (var i = 0; i < 2_500; i++)
        {
            await store.RecordFailureAsync($"dev:spoofed-token-{i}");
        }

        // Active locked IP MUST remain locked out!
        var statusAfterFlood = await store.CheckLockoutAsync("ip:198.51.100.66");
        statusAfterFlood.IsSuccess.Should().BeTrue();
        statusAfterFlood.Value.IsLockedOut.Should().BeTrue();
        statusAfterFlood.Value.RetryAfter.Should().Be(TimeSpan.FromMinutes(15));

        // ResetAsync clears active lockout immediately
        var resetResult = await store.ResetAsync("ip:198.51.100.66");
        resetResult.IsSuccess.Should().BeTrue();
        (await store.CheckLockoutAsync("ip:198.51.100.66")).Value.IsLockedOut.Should().BeFalse();
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_ConcurrentFailuresAndDiRegistration_AreThreadSafe()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddInMemoryDefensiveLockout(o => o.MaxFailedAttempts = 10);

        using var sp = services.BuildServiceProvider();
        var store = sp.GetRequiredService<IDefensiveLockoutStore>();

        var tasks = new List<Task<EricksonLopez.Result.Result<LockoutStatus>>>(20);
        for (var i = 0; i < 20; i++)
        {
            tasks.Add(Task.Run(() => store.RecordFailureAsync("ip:192.0.2.99")));
        }

        await Task.WhenAll(tasks);

        var finalCheck = await store.CheckLockoutAsync("ip:192.0.2.99");
        finalCheck.Value.IsLockedOut.Should().BeTrue();
        finalCheck.Value.FailureCount.Should().Be(20);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.CheckLockoutAsync("ip:192.0.2.99", cts.Token));
    }
}
