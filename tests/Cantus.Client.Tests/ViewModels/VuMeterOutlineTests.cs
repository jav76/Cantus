using System;
using System.Linq;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Windows.Foundation;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VuMeterOutlineTests
{
    private const double WIDTH = 200;
    private const double HEIGHT = 36;
    private const double CENTRE = HEIGHT / 2;

    [Fact]
    public void Build_StartsAndEndsOnTheLeftOfTheCentreLineInWholeBezierSegments()
    {
        Point[] outline = VuMeterOutline.Build(Levels(0.5f, 1f, 0f, 0.3f), WIDTH, HEIGHT);

        outline[0].Should().Be(new Point(0, CENTRE));
        outline[^1].Should().Be(new Point(0, CENTRE));
        (outline.Length - 1).Should().Be(3 * (2 * 3 + 4), "three curves per half and four straight edges");
    }

    [Fact]
    public void Build_PassesThroughEachBandAtItsBarHeightSpreadAcrossTheWidth()
    {
        float[] levels = Levels(0.25f, 1f, 0f);

        Point[] outline = VuMeterOutline.Build(levels, WIDTH, HEIGHT);

        for (int i = 0; i < levels.Length; i++)
        {
            double x = WIDTH * i / (levels.Length - 1);
            double reach = VuMeterViewModel.GetBarHeight(levels[i]) * CENTRE;
            outline.Should().Contain(p => Near(p, new Point(x, CENTRE - reach)));
            outline.Should().Contain(p => Near(p, new Point(x, CENTRE + reach)));
        }
    }

    [Fact]
    public void Build_IsMirroredAboutTheCentreLine()
    {
        Point[] outline = VuMeterOutline.Build(Levels(0.1f, 0.9f, 0.2f, 0.7f, 0f), WIDTH, HEIGHT);

        foreach (Point point in outline)
        {
            outline.Should().Contain(p => Near(p, new Point(point.X, 2 * CENTRE - point.Y)));
        }
    }

    [Fact]
    public void Build_SharpPeakNextToSilence_NeverCrossesTheCentreLineOrLeavesTheMeter()
    {
        Point[] outline = VuMeterOutline.Build(Levels(0f, 1f, 0f, 0f, 1f, 0f), WIDTH, HEIGHT);
        int half = outline.Length / 2;

        outline.Take(half + 1).Should().OnlyContain(p => p.Y <= CENTRE && p.Y >= 0, "the top half stays above the line");
        outline.Skip(half + 1).Should().OnlyContain(p => p.Y >= CENTRE && p.Y <= HEIGHT, "the bottom half stays below it");
        outline.Should().OnlyContain(p => p.X >= 0 && p.X <= WIDTH);
    }

    [Fact]
    public void Build_TooFewBands_IsJustTheStartPoint()
    {
        VuMeterOutline.Build(Levels(1f), WIDTH, HEIGHT).Should().Equal(new Point(0, CENTRE));
    }

    [Fact]
    public void ToPathData_WritesAMoveThenCubicSegmentsAndCloses()
    {
        Point[] outline =
        [
            new Point(0, 18),
            new Point(1.5, 2), new Point(3.25, 4), new Point(5, 6),
            new Point(7, 8), new Point(9, 10), new Point(0, 18),
        ];

        VuMeterOutline.ToPathData(outline).Should().Be("M0,18 C1.5,2 3.25,4 5,6 C7,8 9,10 0,18 Z");
    }

    [Fact]
    public void ToPathData_UsesInvariantDecimalsWhateverTheCulture()
    {
        System.Globalization.CultureInfo original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            string data = VuMeterOutline.ToPathData(VuMeterOutline.Build([0.3f, 0.8f], 100.5, 36));

            data.Should().StartWith("M0,18 ").And.Contain(" 100.5,18 ", "the right edge sits at x 100.5 on the centre line");
            data.Should().MatchRegex(@"^M[0-9.,]+ (C[0-9.,]+ [0-9.,]+ [0-9.,]+ )+Z$");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    // Point stores floats, so mirrored coordinates differ in the last bits.
    private static bool Near(Point a, Point b) => Math.Abs(a.X - b.X) < 1e-3 && Math.Abs(a.Y - b.Y) < 1e-3;

    private static float[] Levels(params float[] levels) => levels;
}
