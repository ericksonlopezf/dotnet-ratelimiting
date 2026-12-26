// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests.E2E;

public sealed class OptionsValidationE2ETests
{
    #region Tier 1: Feature Coverage

    [Fact]
    public void RateLimiterOptions_DefaultValues_MatchSpecification()
    {
        // Act
        var options = new RateLimiterOptions();

        // Assert
        options.PermitLimit.Should().Be(100);
        options.Window.Should().Be(TimeSpan.FromMinutes(1));
        options.SegmentsPerWindow.Should().Be(6);
        options.MaxPartitions.Should().Be(10_000);
    }

    [Fact]
    public void ConcurrencyRateLimiterOptions_DefaultValues_MatchSpecification()
    {
        // Act
        var options = new ConcurrencyRateLimiterOptions();

        // Assert
        options.PermitLimit.Should().Be(10);
        options.MaxPartitions.Should().Be(10_000);
    }

    [Fact]
    public void RateLimiterOptions_ValidCustomValues_AssignedSuccessfully()
    {
        // Act
        var options = new RateLimiterOptions
        {
            PermitLimit = 50,
            Window = TimeSpan.FromSeconds(30),
            SegmentsPerWindow = 10,
            MaxPartitions = 5_000
        };

        // Assert
        options.PermitLimit.Should().Be(50);
        options.Window.Should().Be(TimeSpan.FromSeconds(30));
        options.SegmentsPerWindow.Should().Be(10);
        options.MaxPartitions.Should().Be(5_000);
    }

    [Fact]
    public void ConcurrencyRateLimiterOptions_ValidCustomValues_AssignedSuccessfully()
    {
        // Act
        var options = new ConcurrencyRateLimiterOptions
        {
            PermitLimit = 25,
            MaxPartitions = 2_000
        };

        // Assert
        options.PermitLimit.Should().Be(25);
        options.MaxPartitions.Should().Be(2_000);
    }

    [Fact]
    public void RateLimiterOptions_ExtremeValidBoundaries_AssignedSuccessfully()
    {
        // Act: Lower valid boundary (1) and upper boundary (int.MaxValue)
        var optionsMin = new RateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromTicks(1),
            SegmentsPerWindow = 1,
            MaxPartitions = 1
        };

        var optionsMax = new RateLimiterOptions
        {
            PermitLimit = int.MaxValue,
            Window = TimeSpan.FromDays(365),
            SegmentsPerWindow = 1000,
            MaxPartitions = int.MaxValue
        };

        // Assert
        optionsMin.PermitLimit.Should().Be(1);
        optionsMin.Window.Should().Be(TimeSpan.FromTicks(1));
        optionsMin.SegmentsPerWindow.Should().Be(1);
        optionsMin.MaxPartitions.Should().Be(1);

        optionsMax.PermitLimit.Should().Be(int.MaxValue);
        optionsMax.Window.Should().Be(TimeSpan.FromDays(365));
        optionsMax.SegmentsPerWindow.Should().Be(1000);
        optionsMax.MaxPartitions.Should().Be(int.MaxValue);
    }

    #endregion

    #region Tier 2: Boundary & Corner Cases

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void RateLimiterOptions_PermitLimitZeroOrNegative_ThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        var options = new RateLimiterOptions();
        var act = () => options.PermitLimit = invalidLimit;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void RateLimiterOptions_WindowZeroOrNegative_ThrowsArgumentOutOfRangeException()
    {
        var options = new RateLimiterOptions();

        var actZero = () => options.Window = TimeSpan.Zero;
        actZero.Should().Throw<ArgumentOutOfRangeException>();

        var actNegative = () => options.Window = TimeSpan.FromSeconds(-5);
        actNegative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RateLimiterOptions_SegmentsPerWindowZeroOrNegative_ThrowsArgumentOutOfRangeException(int invalidSegments)
    {
        var options = new RateLimiterOptions();
        var act = () => options.SegmentsPerWindow = invalidSegments;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RateLimiterOptions_MaxPartitionsZeroOrNegative_ThrowsArgumentOutOfRangeException(int invalidPartitions)
    {
        var options = new RateLimiterOptions();
        var act = () => options.MaxPartitions = invalidPartitions;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void ConcurrencyRateLimiterOptions_PermitLimitZeroOrNegative_ThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        var options = new ConcurrencyRateLimiterOptions();
        var act = () => options.PermitLimit = invalidLimit;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ConcurrencyRateLimiterOptions_MaxPartitionsZeroOrNegative_ThrowsArgumentOutOfRangeException(int invalidPartitions)
    {
        var options = new ConcurrencyRateLimiterOptions();
        var act = () => options.MaxPartitions = invalidPartitions;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    #endregion
}
