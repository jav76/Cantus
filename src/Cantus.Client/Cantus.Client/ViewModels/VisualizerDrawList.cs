using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Everything a painter needs for one visualizer frame: the primitives, the
/// points their paths use, and how the previous frame feeds back. One instance
/// is reused every frame, so building a frame allocates nothing.
/// </summary>
public sealed class VisualizerDrawList
{
    public const int MAX_PRIMITIVES = 320;
    public const int MAX_POINTS = 512;

    private readonly VisualizerPrimitive[] _items = new VisualizerPrimitive[MAX_PRIMITIVES];
    private readonly float[] _xs = new float[MAX_POINTS];
    private readonly float[] _ys = new float[MAX_POINTS];
    private int _count;
    private int _pointCount;

    public ReadOnlySpan<VisualizerPrimitive> Items => _items.AsSpan(0, _count);

    public ReadOnlySpan<float> Xs => _xs.AsSpan(0, _pointCount);

    public ReadOnlySpan<float> Ys => _ys.AsSpan(0, _pointCount);

    public FeedbackTransform Feedback { get; set; } = FeedbackTransform.Identity;

    /// <summary>The bass end of this frame's sweep ramp, 0xAARRGGBB.</summary>
    public uint RampLow { get; set; }

    /// <summary>The middle of this frame's sweep ramp.</summary>
    public uint RampMid { get; set; }

    /// <summary>The treble end of this frame's sweep ramp.</summary>
    public uint RampHot { get; set; }

    /// <summary>Scales the alpha of glow primitives where they are drawn into the feedback buffer.</summary>
    public float TrailGain { get; set; }

    public float BloomStrength { get; set; }

    /// <summary>Empties the primitives and points. The feedback, ramp and gains keep their values until set again.</summary>
    public void Clear()
    {
        _count = 0;
        _pointCount = 0;
    }

    /// <summary>Appends a primitive. A full list drops it.</summary>
    public void Add(in VisualizerPrimitive primitive)
    {
        if (_count < MAX_PRIMITIVES)
        {
            _items[_count++] = primitive;
        }
    }

    /// <summary>Appends a path point.</summary>
    /// <returns>The index of the point, or -1 when the list is full and the point was dropped.</returns>
    public int AddPoint(float x, float y)
    {
        if (_pointCount >= MAX_POINTS)
        {
            return -1;
        }

        _xs[_pointCount] = x;
        _ys[_pointCount] = y;
        return _pointCount++;
    }
}
