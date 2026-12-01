using System;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerQualityTests
{
    private const double BUDGET_TOLERANCE = 0.05;
    private const double ASPECT_TOLERANCE = 0.05;

    [Theory]
    [InlineData(1920, 1080, 16.0 / 9.0)]
    [InlineData(628, 820, 628.0 / 820.0)]
    [InlineData(1200, 800, 1.5)]
    [InlineData(4000, 1000, VisualizerQuality.MAX_ASPECT)]
    [InlineData(300, 1200, VisualizerQuality.MIN_ASPECT)]
    public void GetBufferSize_KeepsAspectAndBudget(double elementWidth, double elementHeight, double expectedAspect)
    {
        foreach (VisualizerTier tier in Enum.GetValues<VisualizerTier>())
        {
            // Act
            (int width, int height) = VisualizerQuality.GetBufferSize(elementWidth, elementHeight, tier);

            // Assert
            (width % 4).Should().Be(0);
            (height % 4).Should().Be(0);
            ((double)(width * height)).Should().BeApproximately(Budget(tier), Budget(tier) * BUDGET_TOLERANCE);
            ((double)width / height).Should().BeApproximately(expectedAspect, expectedAspect * ASPECT_TOLERANCE);
        }
    }

    [Fact]
    public void GetBufferSize_WidescreenHigh_Is480By272()
    {
        // Act / Assert
        VisualizerQuality.GetBufferSize(1920, 1080, VisualizerTier.High).Should().Be((480, 272));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 600)]
    [InlineData(800, 0)]
    [InlineData(double.NaN, 600)]
    public void GetBufferSize_ElementWithoutASize_UsesWidescreen(double elementWidth, double elementHeight)
    {
        // Act / Assert
        VisualizerQuality.GetBufferSize(elementWidth, elementHeight, VisualizerTier.High)
            .Should().Be(VisualizerQuality.GetBufferSize(1920, 1080, VisualizerTier.High));
    }

    [Fact]
    public void GetBufferSize_LowerTier_IsSmaller()
    {
        // Act
        (int highWidth, int highHeight) = VisualizerQuality.GetBufferSize(1920, 1080, VisualizerTier.High);
        (int mediumWidth, int mediumHeight) = VisualizerQuality.GetBufferSize(1920, 1080, VisualizerTier.Medium);
        (int lowWidth, int lowHeight) = VisualizerQuality.GetBufferSize(1920, 1080, VisualizerTier.Low);

        // Assert
        (mediumWidth * mediumHeight).Should().BeLessThan(highWidth * highHeight);
        (lowWidth * lowHeight).Should().BeLessThan(mediumWidth * mediumHeight);
    }

    private static double Budget(VisualizerTier tier) => tier switch
    {
        VisualizerTier.High => VisualizerQuality.HIGH_PIXELS,
        VisualizerTier.Medium => VisualizerQuality.MEDIUM_PIXELS,
        _ => VisualizerQuality.LOW_PIXELS,
    };
}
