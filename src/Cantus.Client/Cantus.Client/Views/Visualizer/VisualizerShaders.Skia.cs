#if HAS_UNO && !__WASM__
using System;
using Cantus.Client.Services;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Lazily compiles and caches the fixed set of SkSL <see cref="SKRuntimeEffect"/>
/// shaders used by the Skia GPU visualizer pipeline.
/// </summary>
internal sealed class VisualizerShaders
{
    private const string RADIAL_GLOW_SKSL = """
        uniform float2 uCenter;
        uniform float uRadius;
        uniform half4 uColor;

        half4 main(float2 coord) {
            float dist = length(coord - uCenter);
            float t = clamp(1.0 - dist / max(uRadius, 0.0001), 0.0, 1.0);
            return uColor * half(t);
        }
        """;

    private const string EDGE_MASK_SKSL = """
        uniform float2 uSize;
        uniform float uMargin;

        half4 main(float2 coord) {
            float2 halfSize = uSize * 0.5;
            float2 innerHalf = max(halfSize - float2(uMargin), float2(0.0));
            float r = min(uMargin, min(innerHalf.x, innerHalf.y));
            float2 p = abs(coord - halfSize) - (innerHalf - float2(r));
            float d = length(max(p, 0.0)) + min(max(p.x, p.y), 0.0) - r;
            float mask = smoothstep(uMargin, -uMargin, d);
            return half4(mask);
        }
        """;

    private static readonly ILogger<VisualizerShaders> _logger = ClientLoggingManager.CreateLogger<VisualizerShaders>();
    private static readonly Lazy<VisualizerShaders> _instance = new(() => new VisualizerShaders());

    private VisualizerShaders()
    {
        RadialGlow = Compile("radial_glow", RADIAL_GLOW_SKSL);
        EdgeMask = Compile("edge_mask", EDGE_MASK_SKSL);
    }

    public static VisualizerShaders Instance => _instance.Value;

    public SKRuntimeEffect? RadialGlow { get; }

    public SKRuntimeEffect? EdgeMask { get; }

    private static SKRuntimeEffect? Compile(string name, string source)
    {
        try
        {
            SKRuntimeEffect? effect = SKRuntimeEffect.CreateShader(source, out string errorText);
            if (effect is null)
            {
                _logger.LogWarning("Failed to compile visualizer SkSL shader {ShaderName}: {Error}", name, errorText);
            }
            else
            {
                _logger.LogDebug("Compiled visualizer SkSL shader {ShaderName}", name);
            }

            return effect;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exception compiling visualizer SkSL shader {ShaderName}", name);
            return null;
        }
    }
}
#endif
