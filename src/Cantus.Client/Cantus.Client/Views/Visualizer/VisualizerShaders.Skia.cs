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
    private const string FEEDBACK_WARP_SKSL = """
        uniform shader uTrail;
        uniform float3x3 uInvMatrix;
        uniform float uRetain;
        uniform float uFloorFade;

        half4 main(float2 coord) {
            float3 src = uInvMatrix * float3(coord, 1.0);
            half4 col = uTrail.eval(src.xy);
            float newA = max(0.0, float(col.a) * uRetain - uFloorFade);
            float scale = col.a > 0.0001 ? (newA / float(col.a)) : 0.0;
            return half4(col.rgb * half(scale), half(newA));
        }
        """;

    private const string KAWASE_DOWN_SKSL = """
        uniform shader uTex;
        uniform float2 uSrcScale;
        uniform float2 uOffset;
        uniform float uThreshold;
        uniform float uKnee;

        half4 main(float2 coord) {
            float2 p = coord * uSrcScale;
            half4 c = uTex.eval(p) * 4.0;
            c += uTex.eval(p + float2(-uOffset.x, -uOffset.y));
            c += uTex.eval(p + float2( uOffset.x, -uOffset.y));
            c += uTex.eval(p + float2(-uOffset.x,  uOffset.y));
            c += uTex.eval(p + float2( uOffset.x,  uOffset.y));
            c *= 0.125;

            float luma = dot(float3(c.rgb), float3(0.2126, 0.7152, 0.0722));
            float soft = clamp(luma - uThreshold + uKnee, 0.0, 2.0 * uKnee);
            float kneeTerm = (soft * soft) / max(4.0 * uKnee, 0.0001);
            float contrib = max(luma - uThreshold, kneeTerm) / max(luma, 0.0001);
            float w = uThreshold > 0.0 ? clamp(contrib, 0.0, 1.0) : 1.0;
            return half4(c.rgb * half(w), c.a * half(w));
        }
        """;

    private const string KAWASE_UP_SKSL = """
        uniform shader uTex;
        uniform float2 uSrcScale;
        uniform float2 uOffset;

        half4 main(float2 coord) {
            float2 p = coord * uSrcScale;
            half4 c = uTex.eval(p + float2(-uOffset.x * 2.0, 0.0));
            c += uTex.eval(p + float2( uOffset.x * 2.0, 0.0));
            c += uTex.eval(p + float2(0.0, -uOffset.y * 2.0));
            c += uTex.eval(p + float2(0.0,  uOffset.y * 2.0));
            c += uTex.eval(p + float2(-uOffset.x, -uOffset.y)) * 2.0;
            c += uTex.eval(p + float2( uOffset.x, -uOffset.y)) * 2.0;
            c += uTex.eval(p + float2(-uOffset.x,  uOffset.y)) * 2.0;
            c += uTex.eval(p + float2( uOffset.x,  uOffset.y)) * 2.0;
            return c * (1.0 / 12.0);
        }
        """;

    private const string COMPOSITE_EDGE_SKSL = """
        uniform shader uScene;
        uniform shader uBloom;
        uniform float uBloomStrength;
        uniform float2 uResolution;
        uniform float uEdgeMargin;
        uniform float uEncodeSrgb;

        float linearToSrgb1(float x) {
            return x <= 0.0031308 ? x * 12.92 : 1.055 * pow(max(x, 0.0), 1.0 / 2.4) - 0.055;
        }

        half4 main(float2 coord) {
            half4 scene = uScene.eval(coord);
            half4 bloom = uBloom.eval(coord);
            float3 col = float3(scene.rgb) + float3(bloom.rgb) * uBloomStrength;
            float a = clamp(float(scene.a) + float(bloom.a) * uBloomStrength, 0.0, 1.0);
            col = col / (1.0 + col);
            col = min(col, float3(a));

            if (uEncodeSrgb > 0.5 && a > 0.0001) {
                float3 unpremul = col / a;
                col = float3(
                    linearToSrgb1(unpremul.r),
                    linearToSrgb1(unpremul.g),
                    linearToSrgb1(unpremul.b)) * a;
            }

            float2 halfSize = uResolution * 0.5;
            float2 b = max(halfSize - float2(uEdgeMargin), float2(0.0));
            float r = min(uEdgeMargin, min(b.x, b.y));
            float2 d = abs(coord - halfSize) - (b - float2(r));
            float sdf = length(max(d, 0.0)) + min(max(d.x, d.y), 0.0) - r;
            float edgeMask = smoothstep(uEdgeMargin, -uEdgeMargin, sdf);

            return half4(half3(col * edgeMask), half(a * edgeMask));
        }
        """;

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
        FeedbackWarp = Compile("feedback_warp", FEEDBACK_WARP_SKSL);
        KawaseDown = Compile("kawase_down", KAWASE_DOWN_SKSL);
        KawaseUp = Compile("kawase_up", KAWASE_UP_SKSL);
        CompositeEdge = Compile("composite_edge", COMPOSITE_EDGE_SKSL);
        RadialGlow = Compile("radial_glow", RADIAL_GLOW_SKSL);
        EdgeMask = Compile("edge_mask", EDGE_MASK_SKSL);
    }

    public static VisualizerShaders Instance => _instance.Value;

    public SKRuntimeEffect? FeedbackWarp { get; }

    public SKRuntimeEffect? KawaseDown { get; }

    public SKRuntimeEffect? KawaseUp { get; }

    public SKRuntimeEffect? CompositeEdge { get; }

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
