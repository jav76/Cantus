using System;
using System.Globalization;
using System.Text;
using Windows.Foundation;

namespace Cantus.Client.ViewModels;

/// <summary>
/// The VU meter as one closed shape: a smooth curve through every band's height
/// (<see cref="VuMeterViewModel.GetBarHeight"/>), mirrored about the seek bar's centre line.
/// The curve is a Catmull-Rom spline turned into cubic Bezier segments, with control points
/// kept on their own side of the centre line so the two halves never cross.
/// </summary>
public static class VuMeterOutline
{
    /// <summary>
    /// The start point followed by Bezier points in threes (control 1, control 2, end): the
    /// top edge left to right, then the bottom edge right to left, ending back at the start.
    /// Bands are spread evenly from x 0 to <paramref name="width"/>.
    /// </summary>
    public static Point[] Build(ReadOnlySpan<float> levels, double width, double height)
    {
        int count = levels.Length;
        double centre = height / 2;
        if (count < 2)
        {
            return [new Point(0, centre)];
        }

        Point[] top = new Point[count];
        for (int i = 0; i < count; i++)
        {
            double reach = VuMeterViewModel.GetBarHeight(levels[i]) * centre;
            top[i] = new Point(width * i / (count - 1), centre - reach);
        }

        // Start, a line up the left edge, top curve, a line down the right edge, then the mirror.
        Point[] outline = new Point[1 + 3 * (2 * (count - 1) + 4)];
        int n = 0;
        Point start = new(0, centre);
        outline[n++] = start;
        n = AddLine(outline, n, start, top[0]);
        for (int i = 0; i < count - 1; i++)
        {
            (Point c1, Point c2) = Controls(top, i, centre);
            outline[n++] = c1;
            outline[n++] = c2;
            outline[n++] = top[i + 1];
        }

        Point rightCentre = new(width, centre);
        n = AddLine(outline, n, top[count - 1], rightCentre);
        n = AddLine(outline, n, rightCentre, Mirror(top[count - 1], centre));
        for (int i = count - 2; i >= 0; i--)
        {
            (Point c1, Point c2) = Controls(top, i, centre);
            outline[n++] = Mirror(c2, centre);
            outline[n++] = Mirror(c1, centre);
            outline[n++] = Mirror(top[i], centre);
        }

        AddLine(outline, n, Mirror(top[0], centre), start);
        return outline;
    }

    /// <summary>
    /// <see cref="Build"/>'s outline as path markup (<c>M x,y C x1,y1 x2,y2 x,y ... Z</c>), in
    /// invariant culture. The view parses this rather than assembling a PathGeometry, which the
    /// X11 desktop renderer does not paint when built in code.
    /// </summary>
    public static string ToPathData(Point[] outline)
    {
        StringBuilder data = new(outline.Length * 16);
        Append(data, "M", outline[0]);
        for (int i = 1; i + 2 < outline.Length; i += 3)
        {
            Append(data, "C", outline[i]);
            Append(data, string.Empty, outline[i + 1]);
            Append(data, string.Empty, outline[i + 2]);
        }

        return data.Append('Z').ToString();
    }

    private static void Append(StringBuilder data, string command, Point point)
    {
        data.Append(command)
            .Append(point.X.ToString("0.##", CultureInfo.InvariantCulture))
            .Append(',')
            .Append(point.Y.ToString("0.##", CultureInfo.InvariantCulture))
            .Append(' ');
    }

    private static (Point C1, Point C2) Controls(Point[] top, int i, double centre)
    {
        Point before = top[Math.Max(i - 1, 0)];
        Point from = top[i];
        Point to = top[i + 1];
        Point after = top[Math.Min(i + 2, top.Length - 1)];
        Point c1 = new(from.X + (to.X - before.X) / 6, Math.Min(centre, from.Y + (to.Y - before.Y) / 6));
        Point c2 = new(to.X - (after.X - from.X) / 6, Math.Min(centre, to.Y - (after.Y - from.Y) / 6));
        return (c1, c2);
    }

    private static int AddLine(Point[] outline, int n, Point from, Point to)
    {
        outline[n++] = from;
        outline[n++] = to;
        outline[n++] = to;
        return n;
    }

    private static Point Mirror(Point point, double centre) => new(point.X, 2 * centre - point.Y);
}
