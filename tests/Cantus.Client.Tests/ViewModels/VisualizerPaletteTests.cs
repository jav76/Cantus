using Cantus.Client.Models;
using FluentAssertions;
using Windows.UI;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerPaletteTests
{
    private const uint BLACK = 0xFF000000;
    private const uint WHITE = 0xFFFFFFFF;
    private const uint LOW = 0xFF102030;
    private const uint MID = 0xFF405060;
    private const uint HOT = 0xFFF0E0D0;

    [Fact]
    public void From_Palette_UsesAccents()
    {
        // Arrange
        ColorPalette theme = ColorPalette.EmeraldSynth;

        // Act
        VisualizerPalette palette = VisualizerPalette.From(theme);

        // Assert
        palette.Low.Should().Be(Argb(theme.SecondaryAccent));
        palette.Mid.Should().Be(Argb(theme.PrimaryAccent));
        palette.Hot.Should().Be(VisualizerPalette.Lerp(Argb(theme.ActiveLyricColor), WHITE, 0.55f));
        palette.Flash.Should().Be(Argb(theme.TextPrimary));
    }

    [Fact]
    public void From_Palette_EveryColourIsOpaque()
    {
        // Act
        VisualizerPalette palette = VisualizerPalette.From(ColorPalette.CyberpunkSunset);

        // Assert
        new[] { palette.Low, palette.Mid, palette.Hot, palette.Flash }
            .Should().OnlyContain(color => color >> 24 == 255);
    }

    [Fact]
    public void Ramp_Endpoints_ReturnLowAndHot()
    {
        // Arrange
        VisualizerPalette palette = new(LOW, MID, HOT, WHITE);

        // Act / Assert
        palette.Ramp(0f).Should().Be(LOW);
        palette.Ramp(0.5f).Should().Be(MID);
        palette.Ramp(1f).Should().Be(HOT);
        palette.Ramp(-1f).Should().Be(LOW);
        palette.Ramp(2f).Should().Be(HOT);
    }

    [Fact]
    public void Ramp_QuarterWay_IsHalfwayFromLowToMid()
    {
        // Arrange
        VisualizerPalette palette = new(LOW, MID, HOT, WHITE);

        // Act / Assert
        palette.Ramp(0.25f).Should().Be(0xFF283848);
    }

    [Fact]
    public void Lerp_OutOfRange_Clamps()
    {
        // Act / Assert
        VisualizerPalette.Lerp(BLACK, WHITE, -0.5f).Should().Be(BLACK);
        VisualizerPalette.Lerp(BLACK, WHITE, 1.5f).Should().Be(WHITE);
        VisualizerPalette.Lerp(BLACK, WHITE, 0.2f).Should().Be(0xFF333333);
    }

    [Theory]
    [InlineData(0f, 0x00102030u)]
    [InlineData(0.5f, 0x80102030u)]
    [InlineData(1f, 0xFF102030u)]
    [InlineData(-1f, 0x00102030u)]
    [InlineData(3f, 0xFF102030u)]
    public void WithAlpha_ReplacesAlphaAndClamps(float alpha, uint expected)
    {
        // Act / Assert
        VisualizerPalette.WithAlpha(LOW, alpha).Should().Be(expected);
    }

    private static uint Argb(Color color)
        => 0xFF000000 | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
}
