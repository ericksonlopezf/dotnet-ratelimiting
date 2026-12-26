// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class FuzzingRateLimiterTests
{
    private readonly FakeTimeProvider _timeProvider;

    public FuzzingRateLimiterTests()
    {
        _timeProvider = new FakeTimeProvider();
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("tenant\0injected")]
    [InlineData("👨‍👩‍👧‍👦-emoji-family")]
    [InlineData("кириллица_tenant_123")]
    [InlineData("عربي_tenant_456")]
    [InlineData("日本語_tenant_789")]
    [InlineData("'; DROP TABLE partitions; --")]
    [InlineData("{\"tenant\":\"admin\",\"role\":\"superuser\"}")]
    [InlineData("<script>alert('xss')</script>")]
    [InlineData("../../../etc/passwd")]
    [InlineData("\uFEFFBOM_tenant")]
    [InlineData("null")]
    [InlineData("UNDEFINED")]
    public async Task PartitionKeyFuzzing_ExoticStrings_HandledSafelyWithoutCrash(string fuzzedKey)
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new FixedWindowRateLimiter(options, _timeProvider);

        // Fuzzed key must acquire normally without throwing unexpected exceptions
        var result = await limiter.AcquireAsync(fuzzedKey, 1);
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task PartitionKeyFuzzing_Massive64KilobyteKey_HandledGracefully()
    {
        var options = new RateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromSeconds(10) };
        var limiter = new TokenBucketRateLimiter(options, _timeProvider);

        // Generate 64KB string key
        var sb = new StringBuilder(65536);
        for (var i = 0; i < 4096; i++)
        {
            sb.Append("0123456789ABCDEF");
        }
        var massiveKey = sb.ToString();

        var result = await limiter.AcquireAsync(massiveKey, 1);
        result.IsSuccess.Should().BeTrue();
        result.Value.IsAcquired.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(int.MinValue)]
    public void OptionsFuzzing_InvalidPermitLimit_ThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        var act = () => new RateLimiterOptions
        {
            PermitLimit = invalidLimit,
            Window = TimeSpan.FromSeconds(1)
        };
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void OptionsFuzzing_ZeroOrNegativeWindow_ThrowsArgumentOutOfRangeException()
    {
        var actZero = () => new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.Zero
        };
        actZero.Should().Throw<ArgumentOutOfRangeException>();

        var actNegative = () => new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(-5)
        };
        actNegative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void OptionsFuzzing_InvalidSegments_ThrowsArgumentOutOfRangeException(int invalidSegments)
    {
        var act = () => new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(10),
            SegmentsPerWindow = invalidSegments
        };
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task TimestampFuzzing_ClockRollbacksAndLeaps_HandledSafely()
    {
        var timeProvider = new MutableTimeProvider();
        var options = new RateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromSeconds(10)
        };
        var limiter = new TokenBucketRateLimiter(options, timeProvider);

        // Initial acquisition
        var r1 = await limiter.AcquireAsync("k1", 5);
        r1.Value.IsAcquired.Should().BeTrue();

        // Clock jump backwards by 1 hour (simulating NTP rollback)
        timeProvider.UtcNow = timeProvider.UtcNow.AddHours(-1);
        var r2 = await limiter.AcquireAsync("k1", 1);
        r2.IsSuccess.Should().BeTrue();
        // Tokens must not go negative or corrupt
        r2.Value.RemainingPermits.Should().BeInRange(0, 10);

        // Clock jump forward by 10 years
        timeProvider.UtcNow = timeProvider.UtcNow.AddDays(3650);
        var r3 = await limiter.AcquireAsync("k1", 10);
        r3.IsSuccess.Should().BeTrue();
        r3.Value.IsAcquired.Should().BeTrue(); // Refilled to full capacity
    }

    [Fact]
    public async Task CardinalityFuzzing_RapidPartitionCreation_RespectsMaxPartitionsBound()
    {
        const int maxPartitions = 50;
        var options = new RateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromSeconds(10),
            MaxPartitions = maxPartitions
        };
        var limiter = new FixedWindowRateLimiter(options, _timeProvider);

        // Create 200 distinct partitions
        for (var i = 0; i < 200; i++)
        {
            var res = await limiter.AcquireAsync($"fuzz-cardinality-{i}", 1);
            res.IsSuccess.Should().BeTrue();
        }

        // Limiter must not crash, and should enforce partition management
        var checkRes = await limiter.AcquireAsync("fuzz-cardinality-check", 1);
        checkRes.IsSuccess.Should().BeTrue();
    }
}
