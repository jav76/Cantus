#if HAS_UNO && !__WASM__
using System;
using System.Collections.Generic;
using Cantus.Client.ViewModels;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Tessellates <see cref="VisualizerShape.Arc"/> primitives into chunked, immutable
/// <see cref="SKVertices"/> triangle meshes with built-in sub-pixel anti-aliasing skirts.
/// Every emitted staging and chunk array stays under the 85 KB LOH threshold to avoid
/// Gen2 pauses during live 60 fps playback.
/// </summary>
internal sealed class SkiaArcMeshBuilder
{
    private const float MAX_SAGITTA = 0.0008f;
    private const float SAGITTA_FACTOR = 8f;
    private const float HALF = 0.5f;
    private const float AA_FEATHER_SCALE = 0.85f;
    private const float MIN_RADIUS = 0.0001f;
    private const float SWEEP_EPSILON = 0.00001f;
    private const float FULL_TURN_RADIANS = 2f * MathF.PI;
    private const float FULL_TURN_EPSILON = 0.001f;
    private const int MAX_SEGMENTS_PER_ARC = 64;
    private const int STATION_VERTEX_COUNT = 4;
    private const int SEGMENT_INDEX_COUNT = 18;
    private const int RADIAL_BAND_COUNT = 3;
    private const int CAP_STATION_COUNT = 2;

    // 8,192 vertices * 8 bytes (SKPoint) = 65,536 bytes; 32,768 indices * 2 bytes (ushort) = 65,536 bytes.
    private const int MAX_CHUNK_VERTICES = 8_192;
    private const int MAX_CHUNK_INDICES = 32_768;

    private readonly SKPoint[] _positions = new SKPoint[MAX_CHUNK_VERTICES];
    private readonly SKColor[] _colors = new SKColor[MAX_CHUNK_VERTICES];
    private readonly ushort[] _indices = new ushort[MAX_CHUNK_INDICES];

    private int _vertexCount;
    private int _indexCount;

    public void Begin()
    {
        _vertexCount = 0;
        _indexCount = 0;
    }

    public void AppendArc(
        in VisualizerPrimitive primitive,
        float minStroke,
        float baseGain,
        float alphaScale,
        List<SKVertices> outputChunks)
    {
        SKColor solidColor = SkiaPrimitiveDrawer.ToColor(primitive.ColorA, baseGain, alphaScale);
        float radius = primitive.X1;
        float absSweep = MathF.Abs(primitive.Sweep);
        if (solidColor.Alpha == 0 || radius <= MIN_RADIUS || absSweep <= SWEEP_EPSILON)
        {
            return;
        }

        SKColor edgeColor = solidColor.WithAlpha(0);
        float safeMinStroke = MathF.Max(minStroke, SWEEP_EPSILON);
        float stroke = MathF.Max(primitive.Size, safeMinStroke);
        float feather = safeMinStroke * AA_FEATHER_SCALE;
        float coreHalfWidth = MathF.Max(0f, (stroke - feather) * HALF);

        float rCoreInner = MathF.Max(0f, radius - coreHalfWidth);
        float rCoreOuter = radius + coreHalfWidth;
        float rFeatherInner = MathF.Max(0f, rCoreInner - feather);
        float rFeatherOuter = rCoreOuter + feather;

        bool isFullTurn = absSweep >= FULL_TURN_RADIANS - FULL_TURN_EPSILON;
        float maxRadius = MathF.Max(MIN_RADIUS, rCoreOuter);
        float thetaMax = MathF.Sqrt((SAGITTA_FACTOR * MAX_SAGITTA) / maxRadius);
        int segments = Math.Clamp((int)MathF.Ceiling(absSweep / thetaMax), 1, MAX_SEGMENTS_PER_ARC);

        int totalStations = segments + 1 + (isFullTurn ? 0 : CAP_STATION_COUNT);
        int copyVertices = totalStations * STATION_VERTEX_COUNT;
        int copyIndices = (totalStations - 1) * SEGMENT_INDEX_COUNT;
        if (copyVertices > MAX_CHUNK_VERTICES || copyIndices > MAX_CHUNK_INDICES)
        {
            return;
        }

        float sign = primitive.Sweep >= 0f ? 1f : -1f;
        float featherAngle = feather / radius;
        float coreTrimAngle = isFullTurn ? 0f : MathF.Min(featherAngle * HALF, absSweep * HALF);
        float coreSweep = isFullTurn ? FULL_TURN_RADIANS * sign : (absSweep - (2f * coreTrimAngle)) * sign;
        float coreStep = coreSweep / segments;

        int copies = Math.Max(1, primitive.Repeat);
        float foldStep = FULL_TURN_RADIANS / copies;
        float centreX = primitive.X0;
        float centreY = primitive.Y0;

        for (int copy = 0; copy < copies; copy++)
        {
            if (_vertexCount + copyVertices > MAX_CHUNK_VERTICES || _indexCount + copyIndices > MAX_CHUNK_INDICES)
            {
                FlushChunk(outputChunks);
            }

            float copyStart = primitive.Start + (copy * foldStep);
            float coreStart = copyStart + (sign * coreTrimAngle);
            float coreEnd = coreStart + coreSweep;
            int baseVertex = _vertexCount;

            if (!isFullTurn)
            {
                EmitStation(
                    centreX,
                    centreY,
                    coreStart - (sign * featherAngle),
                    rFeatherInner,
                    rCoreInner,
                    rCoreOuter,
                    rFeatherOuter,
                    edgeColor,
                    edgeColor);
            }

            for (int seg = 0; seg <= segments; seg++)
            {
                float angle = seg == segments ? coreEnd : coreStart + (seg * coreStep);
                EmitStation(
                    centreX,
                    centreY,
                    angle,
                    rFeatherInner,
                    rCoreInner,
                    rCoreOuter,
                    rFeatherOuter,
                    edgeColor,
                    solidColor);
            }

            if (!isFullTurn)
            {
                EmitStation(
                    centreX,
                    centreY,
                    coreEnd + (sign * featherAngle),
                    rFeatherInner,
                    rCoreInner,
                    rCoreOuter,
                    rFeatherOuter,
                    edgeColor,
                    edgeColor);
            }

            EmitConnectivity(baseVertex, totalStations);
        }
    }

    public void End(List<SKVertices> outputChunks)
    {
        if (_vertexCount > 0)
        {
            FlushChunk(outputChunks);
        }
    }

    private void EmitStation(
        float centreX,
        float centreY,
        float angle,
        float rFeatherInner,
        float rCoreInner,
        float rCoreOuter,
        float rFeatherOuter,
        SKColor edgeColor,
        SKColor coreColor)
    {
        (float sin, float cos) = MathF.SinCos(angle);
        int v = _vertexCount;

        _positions[v] = new SKPoint(centreX + (rFeatherInner * cos), centreY + (rFeatherInner * sin));
        _positions[v + 1] = new SKPoint(centreX + (rCoreInner * cos), centreY + (rCoreInner * sin));
        _positions[v + 2] = new SKPoint(centreX + (rCoreOuter * cos), centreY + (rCoreOuter * sin));
        _positions[v + 3] = new SKPoint(centreX + (rFeatherOuter * cos), centreY + (rFeatherOuter * sin));

        _colors[v] = edgeColor;
        _colors[v + 1] = coreColor;
        _colors[v + 2] = coreColor;
        _colors[v + 3] = edgeColor;

        _vertexCount = v + STATION_VERTEX_COUNT;
    }

    private void EmitConnectivity(int baseVertex, int totalStations)
    {
        int idx = _indexCount;
        for (int s = 1; s < totalStations; s++)
        {
            int prev = baseVertex + ((s - 1) * STATION_VERTEX_COUNT);
            int curr = baseVertex + (s * STATION_VERTEX_COUNT);
            for (int band = 0; band < RADIAL_BAND_COUNT; band++)
            {
                ushort p0 = (ushort)(prev + band);
                ushort p1 = (ushort)(prev + band + 1);
                ushort c0 = (ushort)(curr + band);
                ushort c1 = (ushort)(curr + band + 1);

                _indices[idx++] = p0;
                _indices[idx++] = c0;
                _indices[idx++] = c1;

                _indices[idx++] = p0;
                _indices[idx++] = c1;
                _indices[idx++] = p1;
            }
        }

        _indexCount = idx;
    }

    private void FlushChunk(List<SKVertices> outputChunks)
    {
        if (_vertexCount == 0 || _indexCount == 0)
        {
            _vertexCount = 0;
            _indexCount = 0;
            return;
        }

        SKPoint[] positions = new SKPoint[_vertexCount];
        SKColor[] colors = new SKColor[_vertexCount];
        ushort[] indices = new ushort[_indexCount];

        Array.Copy(_positions, positions, _vertexCount);
        Array.Copy(_colors, colors, _vertexCount);
        Array.Copy(_indices, indices, _indexCount);

        outputChunks.Add(SKVertices.CreateCopy(
            SKVertexMode.Triangles,
            positions,
            null,
            colors,
            indices));

        _vertexCount = 0;
        _indexCount = 0;
    }
}
#endif
