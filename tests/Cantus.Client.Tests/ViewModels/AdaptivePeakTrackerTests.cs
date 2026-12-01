using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class AdaptivePeakTrackerTests
{
    private const int BAND_COUNT = 4;
    private const float MARGIN = 0.02f;
    private const float FALL_PER_SECOND = 0.03f;
    private const long FRAME_MS = 33;

    [Fact]
    public void Update_BelowMinimumCeiling_ReportsNoPeaks()
    {
        // Arrange
        AdaptivePeakTracker tracker = new(BAND_COUNT, MARGIN, FALL_PER_SECOND);
        float[] raw = Filled(0.40f);
        bool[] peaked = new bool[BAND_COUNT];
        bool hasAnyPeak = false;

        // Act
        for (long now = 0; now <= 5000; now += FRAME_MS)
        {
            hasAnyPeak |= tracker.Update(raw, now, peaked);
            hasAnyPeak |= peaked.Contains(true);
        }

        // Assert
        hasAnyPeak.Should().BeFalse();
        tracker.Ceilings.ToArray().Should().OnlyContain(ceiling => ceiling == AdaptivePeakTracker.MIN_CEILING);
    }

    [Fact]
    public void Update_MatchingRecentMaximum_ReportsRisingEdgeOnce()
    {
        // Arrange
        AdaptivePeakTracker tracker = new(BAND_COUNT, MARGIN, FALL_PER_SECOND);
        bool[] peaked = new bool[BAND_COUNT];

        // Act
        bool first = tracker.Update(Filled(0.8f), 0, peaked);
        bool firstBand = peaked[0];
        bool held = tracker.Update(Filled(0.8f), 33, peaked);
        bool heldBand = peaked[0];
        bool fallen = tracker.Update(Filled(0.3f), 66, peaked);
        bool returned = tracker.Update(Filled(0.79f), 99, peaked);
        bool returnedBand = peaked[0];
        bool heldAgain = tracker.Update(Filled(0.79f), 132, peaked);

        // Assert
        first.Should().BeTrue();
        firstBand.Should().BeTrue();
        held.Should().BeFalse();
        heldBand.Should().BeFalse();
        fallen.Should().BeFalse();
        returned.Should().BeTrue();
        returnedBand.Should().BeTrue();
        heldAgain.Should().BeFalse();
    }

    [Fact]
    public void Update_OverTime_CeilingFallsAtConfiguredRate()
    {
        // Arrange
        AdaptivePeakTracker tracker = new(BAND_COUNT, MARGIN, FALL_PER_SECOND);
        bool[] peaked = new bool[BAND_COUNT];
        float[] silence = Filled(0f);
        tracker.Update(Filled(0.9f), 0, peaked);

        // Act
        for (long now = 100; now <= 1000; now += 100)
        {
            tracker.Update(silence, now, peaked);
        }

        float afterOneSecond = tracker.Ceilings[0];
        for (long now = 1100; now <= 30_000; now += 100)
        {
            tracker.Update(silence, now, peaked);
        }

        // Assert
        afterOneSecond.Should().BeApproximately(0.87f, 0.001f);
        tracker.Ceilings[0].Should().Be(AdaptivePeakTracker.MIN_CEILING);
    }

    [Fact]
    public void Reset_PutsCeilingsBackToTheMinimum()
    {
        // Arrange
        AdaptivePeakTracker tracker = new(BAND_COUNT, MARGIN, FALL_PER_SECOND);
        bool[] peaked = new bool[BAND_COUNT];
        tracker.Update(Filled(0.9f), 0, peaked);

        // Act
        tracker.Reset();

        // Assert
        tracker.Ceilings.ToArray().Should().OnlyContain(ceiling => ceiling == AdaptivePeakTracker.MIN_CEILING);
    }

    private static float[] Filled(float level)
    {
        float[] bands = new float[BAND_COUNT];
        Array.Fill(bands, level);
        return bands;
    }
}
