using System;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerDrawListPackerTests
{
    private const float COLOR_TOLERANCE = 1f / 255f + 1e-5f;

    [Fact]
    public void Pack_EmptyDrawList_WritesHeaderAndQualityMetadata()
    {
        // Arrange
        VisualizerDrawList list = new()
        {
            Feedback = FeedbackTransform.Identity,
            RampLow = 0xFF112233,
            RampMid = 0xFF445566,
            RampHot = 0xFF778899,
            TrailGain = 2.5f,
            BloomStrength = 0.65f,
        };
        VisualizerQuality quality = new(
            VisualizerTier.High,
            1920,
            1080,
            HasBloom: true,
            UseNearestUpscale: false,
            IsDetailed: true,
            DpiScale: 2.0,
            SampleCount: 4,
            BloomPasses: 2,
            UsesLinearF16: true,
            IsHardwareAccelerated: true);
        float[] buffer = new float[VisualizerDrawListPacker.MAX_BUFFER_FLOATS];

        // Act
        int count = VisualizerDrawListPacker.Pack(list, quality, buffer);

        // Assert
        count.Should().Be(VisualizerDrawListPacker.HEADER_FLOATS);
        buffer[VisualizerDrawListPacker.HEADER_FORMAT_VERSION].Should().Be(VisualizerDrawListPacker.FORMAT_VERSION);
        buffer[VisualizerDrawListPacker.HEADER_PRIMITIVE_COUNT].Should().Be(0f);
        buffer[VisualizerDrawListPacker.HEADER_POINT_COUNT].Should().Be(0f);
        buffer[VisualizerDrawListPacker.HEADER_RENDER_WIDTH].Should().Be(1920f);
        buffer[VisualizerDrawListPacker.HEADER_RENDER_HEIGHT].Should().Be(1080f);
        buffer[VisualizerDrawListPacker.HEADER_DPI_SCALE].Should().Be(2.0f);
        buffer[VisualizerDrawListPacker.HEADER_HAS_BLOOM].Should().Be(1f);
        buffer[VisualizerDrawListPacker.HEADER_BLOOM_PASSES].Should().Be(2f);
        buffer[VisualizerDrawListPacker.HEADER_SAMPLE_COUNT].Should().Be(4f);
        buffer[VisualizerDrawListPacker.HEADER_USES_LINEAR_F16].Should().Be(1f);
        buffer[VisualizerDrawListPacker.HEADER_TRAIL_GAIN].Should().Be(2.5f);
        buffer[VisualizerDrawListPacker.HEADER_BLOOM_STRENGTH].Should().Be(0.65f);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_SCALE_X].Should().Be(1f);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_SCALE_Y].Should().Be(1f);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_RETAIN].Should().Be(1f);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_FLOOR_FADE].Should().Be(0f);
        buffer[VisualizerDrawListPacker.HEADER_TIER].Should().Be((int)VisualizerTier.High);
        buffer[VisualizerDrawListPacker.HEADER_USE_NEAREST_UPSCALE].Should().Be(0f);
        buffer[VisualizerDrawListPacker.HEADER_IS_DETAILED].Should().Be(1f);

        AssertColor(buffer, VisualizerDrawListPacker.HEADER_RAMP_LOW_R, 0xFF112233);
        AssertColor(buffer, VisualizerDrawListPacker.HEADER_RAMP_MID_R, 0xFF445566);
        AssertColor(buffer, VisualizerDrawListPacker.HEADER_RAMP_HOT_R, 0xFF778899);
    }

    [Theory]
    [InlineData(VisualizerScene.Vortex)]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Pack_ComposedScene_SerializesAllPrimitivesPointsAndFeedbackAccurately(VisualizerScene scene)
    {
        // Arrange
        VisualizerDrawList list = new();
        float[] bands = new float[VisualizerComposer.BAND_COUNT];
        float[] peakHold = new float[VisualizerComposer.BAND_COUNT];
        for (int i = 0; i < VisualizerComposer.BAND_COUNT; i++)
        {
            bands[i] = 0.25f + (0.6f * (i % 7) / 6f);
            peakHold[i] = Math.Min(1f, bands[i] + 0.1f);
        }

        AudioFeatures features = new(
            Bass: 0.8f,
            Mid: 0.6f,
            Treble: 0.5f,
            Loudness: 0.7f,
            Intensity: 0.75f,
            Centroid: 0.55f,
            KickPulse: 0.9f,
            SnarePulse: 0.5f,
            HatPulse: 0.3f,
            Flow: 1.2,
            Spin: 0.8,
            FlowDelta: 0.04f,
            SpinDelta: 0.02f);
        AudioEvents events = new(KickStrength: 0.9f, SnareStrength: 0.7f, HatStrength: 0.4f, PeakRisenMask: 0b10101UL);
        VisualizerFrameInput input = new(features, 1f / 60f, 0.04f, 0.02f, events, 16f / 9f, IsDetailed: true);
        VisualizerPalette palette = VisualizerPalette.From(ColorPalette.MidnightViolet);

        VisualizerComposer.Compose(scene, in input, bands, peakHold, in palette, list);

        VisualizerQuality quality = new(
            VisualizerTier.High,
            1920,
            1080,
            HasBloom: true,
            UseNearestUpscale: false,
            IsDetailed: true,
            DpiScale: 1.5,
            SampleCount: 4,
            BloomPasses: 2,
            UsesLinearF16: true,
            IsHardwareAccelerated: true);
        float[] buffer = new float[VisualizerDrawListPacker.MAX_BUFFER_FLOATS];

        // Act
        int written = VisualizerDrawListPacker.Pack(list, quality, buffer);

        // Assert
        written.Should().Be(VisualizerDrawListPacker.GetRequiredFloatCount(list));
        int primCount = (int)buffer[VisualizerDrawListPacker.HEADER_PRIMITIVE_COUNT];
        int pointCount = (int)buffer[VisualizerDrawListPacker.HEADER_POINT_COUNT];
        primCount.Should().Be(list.Items.Length);
        pointCount.Should().Be(list.Xs.Length);
        primCount.Should().BeGreaterThan(0);

        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_PIVOT_X].Should().Be(list.Feedback.PivotX);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_PIVOT_Y].Should().Be(list.Feedback.PivotY);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_SCALE_X].Should().Be(list.Feedback.ScaleX);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_SCALE_Y].Should().Be(list.Feedback.ScaleY);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_ROTATION].Should().Be(list.Feedback.Rotation);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_TRANSLATE_X].Should().Be(list.Feedback.TranslateX);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_TRANSLATE_Y].Should().Be(list.Feedback.TranslateY);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_RETAIN].Should().Be(list.Feedback.Retain);
        buffer[VisualizerDrawListPacker.HEADER_FEEDBACK_FLOOR_FADE].Should().Be(list.Feedback.FloorFade);

        int primOffset = VisualizerDrawListPacker.HEADER_FLOATS;
        for (int i = 0; i < primCount; i++)
        {
            VisualizerPrimitive expected = list.Items[i];
            buffer[primOffset + VisualizerDrawListPacker.PRIM_SHAPE].Should().Be((int)expected.Shape);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_FILL].Should().Be((int)expected.Fill);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_LAYER].Should().Be((int)expected.Layer);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_X0].Should().Be(expected.X0);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_Y0].Should().Be(expected.Y0);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_X1].Should().Be(expected.X1);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_Y1].Should().Be(expected.Y1);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_SIZE].Should().Be(expected.Size);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_START].Should().Be(expected.Start);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_SWEEP].Should().Be(expected.Sweep);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_REPEAT].Should().Be(expected.Repeat);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_POINT_START].Should().Be(expected.PointStart);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_POINT_COUNT].Should().Be(expected.PointCount);
            buffer[primOffset + VisualizerDrawListPacker.PRIM_IS_CLOSED].Should().Be(expected.IsClosed ? 1f : 0f);
            AssertColor(buffer, primOffset + VisualizerDrawListPacker.PRIM_COLOR_A_R, expected.ColorA);
            AssertColor(buffer, primOffset + VisualizerDrawListPacker.PRIM_COLOR_B_R, expected.ColorB);
            primOffset += VisualizerDrawListPacker.PRIMITIVE_STRIDE_FLOATS;
        }

        int pointOffset = primOffset;
        for (int i = 0; i < pointCount; i++)
        {
            buffer[pointOffset + VisualizerDrawListPacker.POINT_X].Should().Be(list.Xs[i]);
            buffer[pointOffset + VisualizerDrawListPacker.POINT_Y].Should().Be(list.Ys[i]);
            pointOffset += VisualizerDrawListPacker.POINT_STRIDE_FLOATS;
        }

        pointOffset.Should().Be(written);
    }

    [Fact]
    public void Pack_MaxCapacityDrawList_FitsInsideMaxBufferFloats()
    {
        // Arrange
        VisualizerDrawList list = new();
        for (int i = 0; i < VisualizerDrawList.MAX_PRIMITIVES; i++)
        {
            list.Add(new VisualizerPrimitive
            {
                Shape = VisualizerShape.Rect,
                Fill = VisualizerFill.VerticalPair,
                Layer = VisualizerLayer.Front,
                X0 = -0.5f,
                Y0 = -0.5f,
                X1 = 0.5f,
                Y1 = 0.5f,
                ColorA = 0xAA112233,
                ColorB = 0xBB445566,
            });
        }

        for (int i = 0; i < VisualizerDrawList.MAX_POINTS; i++)
        {
            list.AddPoint(i * 0.01f, -i * 0.01f);
        }

        VisualizerQuality quality = new(VisualizerTier.High, 1920, 1080, true, false, true);
        float[] buffer = new float[VisualizerDrawListPacker.MAX_BUFFER_FLOATS];

        // Act
        int written = VisualizerDrawListPacker.Pack(list, quality, buffer);

        // Assert
        written.Should().Be(VisualizerDrawListPacker.MAX_BUFFER_FLOATS);
    }

    [Fact]
    public void Pack_DoesNotAllocate()
    {
        // Arrange
        VisualizerDrawList list = new();
        int pointStart = list.AddPoint(0f, 0f);
        list.AddPoint(0.5f, 0.5f);
        list.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Path,
            Fill = VisualizerFill.SweepRamp,
            Layer = VisualizerLayer.Glow,
            Size = 0.01f,
            ColorA = 0xFF00AAFF,
            PointStart = pointStart,
            PointCount = 2,
            IsClosed = false,
        });
        VisualizerQuality quality = new(VisualizerTier.High, 1280, 720, true, false, true);
        float[] buffer = new float[VisualizerDrawListPacker.MAX_BUFFER_FLOATS];
        VisualizerDrawListPacker.Pack(list, quality, buffer);

        // Act
        long before = GC.GetAllocatedBytesForCurrentThread();
        int written = VisualizerDrawListPacker.Pack(list, quality, buffer);
        long after = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        written.Should().BeGreaterThan(VisualizerDrawListPacker.HEADER_FLOATS);
        (after - before).Should().Be(0);
    }

    [Fact]
    public void Pack_BufferTooSmall_ThrowsArgumentException()
    {
        // Arrange
        VisualizerDrawList list = new();
        VisualizerQuality quality = new(VisualizerTier.Low, 480, 272, false, true, false);
        float[] tiny = new float[VisualizerDrawListPacker.HEADER_FLOATS - 1];

        // Act
        Action act = () => VisualizerDrawListPacker.Pack(list, quality, tiny);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    private static void AssertColor(float[] buffer, int offset, uint expectedArgb)
    {
        float expectedR = ((expectedArgb >> 16) & 0xFF) / 255f;
        float expectedG = ((expectedArgb >> 8) & 0xFF) / 255f;
        float expectedB = (expectedArgb & 0xFF) / 255f;
        float expectedA = ((expectedArgb >> 24) & 0xFF) / 255f;

        buffer[offset].Should().BeApproximately(expectedR, COLOR_TOLERANCE);
        buffer[offset + 1].Should().BeApproximately(expectedG, COLOR_TOLERANCE);
        buffer[offset + 2].Should().BeApproximately(expectedB, COLOR_TOLERANCE);
        buffer[offset + 3].Should().BeApproximately(expectedA, COLOR_TOLERANCE);
    }
}
