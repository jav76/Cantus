using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Zero-allocation serializer that packs a <see cref="VisualizerDrawList"/> and
/// <see cref="VisualizerQuality"/> into a preallocated <see cref="float"/> buffer
/// for WebGL2 / JS interop and native GPU draw consumers.
/// </summary>
public static class VisualizerDrawListPacker
{
    public const int FORMAT_VERSION = 1;
    public const int HEADER_FLOATS = 36;
    public const int PRIMITIVE_STRIDE_FLOATS = 22;
    public const int POINT_STRIDE_FLOATS = 2;

    public const int MAX_BUFFER_FLOATS =
        HEADER_FLOATS
        + (VisualizerDrawList.MAX_PRIMITIVES * PRIMITIVE_STRIDE_FLOATS)
        + (VisualizerDrawList.MAX_POINTS * POINT_STRIDE_FLOATS);

    public const int HEADER_FORMAT_VERSION = 0;
    public const int HEADER_PRIMITIVE_COUNT = 1;
    public const int HEADER_POINT_COUNT = 2;
    public const int HEADER_RENDER_WIDTH = 3;
    public const int HEADER_RENDER_HEIGHT = 4;
    public const int HEADER_DPI_SCALE = 5;
    public const int HEADER_HAS_BLOOM = 6;
    public const int HEADER_BLOOM_PASSES = 7;
    public const int HEADER_SAMPLE_COUNT = 8;
    public const int HEADER_USES_LINEAR_F16 = 9;
    public const int HEADER_TRAIL_GAIN = 10;
    public const int HEADER_BLOOM_STRENGTH = 11;
    public const int HEADER_FEEDBACK_PIVOT_X = 12;
    public const int HEADER_FEEDBACK_PIVOT_Y = 13;
    public const int HEADER_FEEDBACK_SCALE_X = 14;
    public const int HEADER_FEEDBACK_SCALE_Y = 15;
    public const int HEADER_FEEDBACK_ROTATION = 16;
    public const int HEADER_FEEDBACK_TRANSLATE_X = 17;
    public const int HEADER_FEEDBACK_TRANSLATE_Y = 18;
    public const int HEADER_FEEDBACK_RETAIN = 19;
    public const int HEADER_FEEDBACK_FLOOR_FADE = 20;
    public const int HEADER_RAMP_LOW_R = 21;
    public const int HEADER_RAMP_LOW_G = 22;
    public const int HEADER_RAMP_LOW_B = 23;
    public const int HEADER_RAMP_LOW_A = 24;
    public const int HEADER_RAMP_MID_R = 25;
    public const int HEADER_RAMP_MID_G = 26;
    public const int HEADER_RAMP_MID_B = 27;
    public const int HEADER_RAMP_MID_A = 28;
    public const int HEADER_RAMP_HOT_R = 29;
    public const int HEADER_RAMP_HOT_G = 30;
    public const int HEADER_RAMP_HOT_B = 31;
    public const int HEADER_RAMP_HOT_A = 32;
    public const int HEADER_TIER = 33;
    public const int HEADER_USE_NEAREST_UPSCALE = 34;
    public const int HEADER_IS_DETAILED = 35;

    public const int PRIM_SHAPE = 0;
    public const int PRIM_FILL = 1;
    public const int PRIM_LAYER = 2;
    public const int PRIM_X0 = 3;
    public const int PRIM_Y0 = 4;
    public const int PRIM_X1 = 5;
    public const int PRIM_Y1 = 6;
    public const int PRIM_SIZE = 7;
    public const int PRIM_START = 8;
    public const int PRIM_SWEEP = 9;
    public const int PRIM_REPEAT = 10;
    public const int PRIM_POINT_START = 11;
    public const int PRIM_POINT_COUNT = 12;
    public const int PRIM_IS_CLOSED = 13;
    public const int PRIM_COLOR_A_R = 14;
    public const int PRIM_COLOR_A_G = 15;
    public const int PRIM_COLOR_A_B = 16;
    public const int PRIM_COLOR_A_A = 17;
    public const int PRIM_COLOR_B_R = 18;
    public const int PRIM_COLOR_B_G = 19;
    public const int PRIM_COLOR_B_B = 20;
    public const int PRIM_COLOR_B_A = 21;

    public const int POINT_X = 0;
    public const int POINT_Y = 1;

    private const float INV_BYTE_MAX = 1f / 255f;
    private const uint CHANNEL_MASK = 0xFF;
    private const int ALPHA_SHIFT = 24;
    private const int RED_SHIFT = 16;
    private const int GREEN_SHIFT = 8;
    private const int COLOR_R_OFFSET = 0;
    private const int COLOR_G_OFFSET = 1;
    private const int COLOR_B_OFFSET = 2;
    private const int COLOR_A_OFFSET = 3;

    /// <summary>
    /// Returns the exact number of floats required to pack <paramref name="list"/>.
    /// </summary>
    public static int GetRequiredFloatCount(VisualizerDrawList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return HEADER_FLOATS
            + (list.Items.Length * PRIMITIVE_STRIDE_FLOATS)
            + (list.Xs.Length * POINT_STRIDE_FLOATS);
    }

    /// <summary>
    /// Packs <paramref name="list"/> and <paramref name="quality"/> into <paramref name="destination"/>
    /// without allocating.
    /// </summary>
    /// <returns>The total number of floats written.</returns>
    public static int Pack(VisualizerDrawList list, VisualizerQuality quality, float[] destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return Pack(list, quality, destination.AsSpan());
    }

    /// <summary>
    /// Packs <paramref name="list"/> and <paramref name="quality"/> into <paramref name="destination"/>
    /// without allocating.
    /// </summary>
    /// <returns>The total number of floats written.</returns>
    public static int Pack(VisualizerDrawList list, VisualizerQuality quality, Span<float> destination)
    {
        ArgumentNullException.ThrowIfNull(list);

        ReadOnlySpan<VisualizerPrimitive> items = list.Items;
        ReadOnlySpan<float> xs = list.Xs;
        ReadOnlySpan<float> ys = list.Ys;
        int primitiveCount = items.Length;
        int pointCount = xs.Length;
        int totalFloats = HEADER_FLOATS
            + (primitiveCount * PRIMITIVE_STRIDE_FLOATS)
            + (pointCount * POINT_STRIDE_FLOATS);

        if (destination.Length < totalFloats)
        {
            throw new ArgumentException(
                $"Destination buffer requires {totalFloats} floats but has length {destination.Length}.",
                nameof(destination));
        }

        FeedbackTransform feedback = list.Feedback;
        destination[HEADER_FORMAT_VERSION] = FORMAT_VERSION;
        destination[HEADER_PRIMITIVE_COUNT] = primitiveCount;
        destination[HEADER_POINT_COUNT] = pointCount;
        destination[HEADER_RENDER_WIDTH] = quality.Width;
        destination[HEADER_RENDER_HEIGHT] = quality.Height;
        destination[HEADER_DPI_SCALE] = (float)quality.DpiScale;
        destination[HEADER_HAS_BLOOM] = quality.HasBloom ? 1f : 0f;
        destination[HEADER_BLOOM_PASSES] = quality.BloomPasses;
        destination[HEADER_SAMPLE_COUNT] = quality.SampleCount;
        destination[HEADER_USES_LINEAR_F16] = quality.UsesLinearF16 ? 1f : 0f;
        destination[HEADER_TRAIL_GAIN] = list.TrailGain;
        destination[HEADER_BLOOM_STRENGTH] = list.BloomStrength;
        destination[HEADER_FEEDBACK_PIVOT_X] = feedback.PivotX;
        destination[HEADER_FEEDBACK_PIVOT_Y] = feedback.PivotY;
        destination[HEADER_FEEDBACK_SCALE_X] = feedback.ScaleX;
        destination[HEADER_FEEDBACK_SCALE_Y] = feedback.ScaleY;
        destination[HEADER_FEEDBACK_ROTATION] = feedback.Rotation;
        destination[HEADER_FEEDBACK_TRANSLATE_X] = feedback.TranslateX;
        destination[HEADER_FEEDBACK_TRANSLATE_Y] = feedback.TranslateY;
        destination[HEADER_FEEDBACK_RETAIN] = feedback.Retain;
        destination[HEADER_FEEDBACK_FLOOR_FADE] = feedback.FloorFade;
        WriteColor(list.RampLow, destination, HEADER_RAMP_LOW_R);
        WriteColor(list.RampMid, destination, HEADER_RAMP_MID_R);
        WriteColor(list.RampHot, destination, HEADER_RAMP_HOT_R);
        destination[HEADER_TIER] = (int)quality.Tier;
        destination[HEADER_USE_NEAREST_UPSCALE] = quality.UseNearestUpscale ? 1f : 0f;
        destination[HEADER_IS_DETAILED] = quality.IsDetailed ? 1f : 0f;

        int offset = HEADER_FLOATS;
        for (int i = 0; i < primitiveCount; i++)
        {
            ref readonly VisualizerPrimitive primitive = ref items[i];
            destination[offset + PRIM_SHAPE] = (int)primitive.Shape;
            destination[offset + PRIM_FILL] = (int)primitive.Fill;
            destination[offset + PRIM_LAYER] = (int)primitive.Layer;
            destination[offset + PRIM_X0] = primitive.X0;
            destination[offset + PRIM_Y0] = primitive.Y0;
            destination[offset + PRIM_X1] = primitive.X1;
            destination[offset + PRIM_Y1] = primitive.Y1;
            destination[offset + PRIM_SIZE] = primitive.Size;
            destination[offset + PRIM_START] = primitive.Start;
            destination[offset + PRIM_SWEEP] = primitive.Sweep;
            destination[offset + PRIM_REPEAT] = primitive.Repeat;
            destination[offset + PRIM_POINT_START] = primitive.PointStart;
            destination[offset + PRIM_POINT_COUNT] = primitive.PointCount;
            destination[offset + PRIM_IS_CLOSED] = primitive.IsClosed ? 1f : 0f;
            WriteColor(primitive.ColorA, destination, offset + PRIM_COLOR_A_R);
            WriteColor(primitive.ColorB, destination, offset + PRIM_COLOR_B_R);
            offset += PRIMITIVE_STRIDE_FLOATS;
        }

        for (int i = 0; i < pointCount; i++)
        {
            destination[offset + POINT_X] = xs[i];
            destination[offset + POINT_Y] = ys[i];
            offset += POINT_STRIDE_FLOATS;
        }

        return totalFloats;
    }

    private static void WriteColor(uint argb, Span<float> destination, int offset)
    {
        destination[offset + COLOR_R_OFFSET] = ((argb >> RED_SHIFT) & CHANNEL_MASK) * INV_BYTE_MAX;
        destination[offset + COLOR_G_OFFSET] = ((argb >> GREEN_SHIFT) & CHANNEL_MASK) * INV_BYTE_MAX;
        destination[offset + COLOR_B_OFFSET] = (argb & CHANNEL_MASK) * INV_BYTE_MAX;
        destination[offset + COLOR_A_OFFSET] = ((argb >> ALPHA_SHIFT) & CHANNEL_MASK) * INV_BYTE_MAX;
    }
}
