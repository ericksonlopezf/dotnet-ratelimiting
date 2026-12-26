// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.RateLimiting.AspNetCore.Tests;

public sealed class Wave3LockoutBreakThenFixTests
{
    [Fact]
    public async Task InMemoryDefensiveLockoutStore_RotatingDeviceTokenFlood_NeverEvictsUnlockedIpFailureCounter()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 5,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15),
            MaxTrackedKeys = 50
        };
        var store = new InMemoryDefensiveLockoutStore(options, clock);

        // Attacker performs 5 failed login attempts from IP 203.0.113.77,
        // flooding 200 rotating Device-Token keys between each attempt to trigger eviction.
        LockoutStatus lastIpStatus = default;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var res = await store.RecordFailureAsync("ip:203.0.113.77");
            lastIpStatus = res.Value;

            for (var flood = 0; flood < 200; flood++)
            {
                await store.RecordFailureAsync($"dev:sha256:flood-{attempt}-{flood}");
            }
        }

        lastIpStatus.IsLockedOut.Should().BeTrue("device-token flooding must not evict unlocked IP failure counters before reaching MaxFailedAttempts");
        var check = await store.CheckLockoutAsync("ip:203.0.113.77");
        check.Value.IsLockedOut.Should().BeTrue();
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_MassActiveLockedFlood_EnforcesHardMemoryCeiling()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 1,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15),
            MaxTrackedKeys = 100
        };
        var store = new InMemoryDefensiveLockoutStore(options, clock);

        // Lock out 1,500 distinct device keys (each reaches MaxFailedAttempts = 1 immediately)
        for (var i = 0; i < 1_500; i++)
        {
            var res = await store.RecordFailureAsync($"dev:sha256:bot-{i}");
            res.Value.IsLockedOut.Should().BeTrue();
            clock.Advance(TimeSpan.FromMilliseconds(1));
        }

        // Inspect all internal ConcurrentDictionary fields on InMemoryDefensiveLockoutStore to verify strict OOM cap
        var totalRetainedEntries = 0;
        foreach (var field in typeof(InMemoryDefensiveLockoutStore).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (field.GetValue(store) is ICollection collection)
            {
                totalRetainedEntries += collection.Count;
            }
        }

        totalRetainedEntries.Should().BeLessThanOrEqualTo(200, "active locked entries must obey a hard ceiling proportional to MaxTrackedKeys to prevent OOM");
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_EnforcesTrueSlidingFailureWindowAcrossBoundary()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 10,
            FailureWindow = TimeSpan.FromMinutes(5),
            LockoutDuration = TimeSpan.FromMinutes(15)
        };
        var store = new InMemoryDefensiveLockoutStore(options, clock);

        // t = 0: 1st failure starts tracking
        await store.RecordFailureAsync("ip:198.51.100.12");

        // t = 4m59s: 8 more failures (total 9 within [0, 4m59s])
        clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        for (var i = 0; i < 8; i++)
        {
            var r = await store.RecordFailureAsync("ip:198.51.100.12");
            r.Value.IsLockedOut.Should().BeFalse();
        }

        // t = 5m01s: t=0 failure expires, leaving 8 failures from t=4m59s inside [1s, 5m01s].
        // Adding 2 failures at t=5m01s reaches 10 failures in a 2-second burst -> MUST lock out!
        clock.Advance(TimeSpan.FromSeconds(2));
        var ninth = await store.RecordFailureAsync("ip:198.51.100.12");
        ninth.Value.IsLockedOut.Should().BeFalse();
        ninth.Value.FailureCount.Should().Be(9);

        var tenth = await store.RecordFailureAsync("ip:198.51.100.12");
        tenth.Value.IsLockedOut.Should().BeTrue("10 failures within 2 seconds across a 5-minute sliding boundary must trigger lockout");
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_FailOpenStoreOutage_ShortCircuitsRedundantStoreCallsPerRequest()
    {
        var failingStore = Substitute.For<IDefensiveLockoutStore>();
        var err = Error.Failure(RateLimitingErrorCodes.ConnectionFailedCode, "Redis timeout");
        failingStore.CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(err));
        failingStore.RecordFailureAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<LockoutStatus>.Failure(err));

        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(new DefensiveLockoutOptions { FailClosedOnStoreError = false }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/auth/login";
        context.Request.Headers["Device-Token"] = "mobile-device-1";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.55");

        await middleware.InvokeAsync(context, failingStore);

        await failingStore.Received(1).CheckLockoutAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await failingStore.DidNotReceive().RecordFailureAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DefensiveLockoutMiddleware_RespectsPathBase_AndMatchesTerminalAuthSegment()
    {
        var options = new DefensiveLockoutOptions { MaxFailedAttempts = 1 };
        var store = new InMemoryDefensiveLockoutStore(options);

        var middleware = new DefensiveLockoutMiddleware(
            ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            NullLogger<DefensiveLockoutMiddleware>.Instance,
            Options.Create(options));

        // Request mounted under PathBase "/auth" + Path "" or Path "/auth" without trailing slash
        var ctx = new DefaultHttpContext();
        ctx.Request.PathBase = "/api";
        ctx.Request.Path = "/auth";
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.88");

        await middleware.InvokeAsync(ctx, store);

        var status = await store.CheckLockoutAsync("ip:198.51.100.88");
        status.Value.IsLockedOut.Should().BeTrue("401 on /api/auth terminal segment must be recorded by default /auth/ segment monitor");
    }
}
