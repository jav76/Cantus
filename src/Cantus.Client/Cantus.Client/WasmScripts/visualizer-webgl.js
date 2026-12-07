// WebGL2 hardware-accelerated visualizer renderer for Cantus (net10.0-browserwasm).
// Reads packed binary DrawList floats from WASM MemoryView and executes feedback warp,
// instanced SDF shapes, Catmull-Rom path ribbons, Dual-Kawase bloom, and analytical edge fade.
(function () {
    "use strict";

    var FORMAT_VERSION = 1;
    var HEADER_FLOATS = 36;
    var PRIMITIVE_STRIDE_FLOATS = 22;
    var POINT_STRIDE_FLOATS = 2;
    var MAX_BUFFER_FLOATS = 8100;
    var MAX_PRIMITIVES = 320;
    var INSTANCE_STRIDE_FLOATS = 20;
    var PATH_SUBDIVISIONS = 4;
    var MAX_PATH_VERTICES = 8192;

    var SHAPE_RECT = 0;
    var SHAPE_CIRCLE = 1;
    var SHAPE_RING = 2;
    var SHAPE_ARC = 3;
    var SHAPE_PATH = 4;

    var LAYER_TRAIL = 0;
    var LAYER_FRONT = 1;
    var LAYER_GLOW = 2;

    var STATUS_OK = 0;
    var STATUS_CONTEXT_LOST = 1;
    var STATUS_FAILED = 2;

    var instances = Object.create(null);

    var QUAD_VERT_SOURCE = `#version 300 es
precision highp float;
layout(location = 0) in vec2 aPos;
out vec2 vUv;
void main() {
    vUv = aPos * 0.5 + 0.5;
    gl_Position = vec4(aPos, 0.0, 1.0);
}
`;

    var FEEDBACK_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uPrevTrail;
uniform vec2 uResolution;
uniform float uUnit;
uniform vec2 uPivot;
uniform vec2 uInvScale;
uniform vec2 uCosSin;
uniform vec2 uTranslate;
uniform float uRetain;
uniform float uFloorFade;
out vec4 fragColor;
void main() {
    vec2 halfRes = 0.5 * uResolution;
    vec2 dstScene = vec2(
        (vUv.x * 2.0 - 1.0) * (halfRes.x / uUnit),
        (1.0 - vUv.y * 2.0) * (halfRes.y / uUnit)
    );
    vec2 delta = dstScene - uPivot - uTranslate;
    vec2 unrotated = vec2(
        delta.x * uCosSin.x - delta.y * uCosSin.y,
        delta.x * uCosSin.y + delta.y * uCosSin.x
    );
    vec2 srcScene = uPivot + unrotated * uInvScale;
    vec2 srcUv = vec2(
        srcScene.x * (uUnit / uResolution.x) + 0.5,
        0.5 - srcScene.y * (uUnit / uResolution.y)
    );
    float inBounds = step(0.0, srcUv.x) * step(srcUv.x, 1.0)
                   * step(0.0, srcUv.y) * step(srcUv.y, 1.0);
    vec4 col = texture(uPrevTrail, clamp(srcUv, 0.0, 1.0)) * inBounds;
    float newAlpha = clamp(col.a * uRetain - uFloorFade, 0.0, 1.0);
    float scale = col.a > 1e-5 ? (newAlpha / col.a) : 0.0;
    fragColor = vec4(col.rgb * scale, newAlpha);
}
`;

    var SDF_VERT_SOURCE = `#version 300 es
precision highp float;
layout(location = 0) in vec2 aCorner;
layout(location = 1) in vec4 aGeom0;
layout(location = 2) in vec4 aGeom1;
layout(location = 3) in vec4 aGeom2;
layout(location = 4) in vec4 aColorA;
layout(location = 5) in vec4 aColorB;

uniform vec2 uResolution;
uniform float uUnit;

out vec2 vScenePos;
out vec4 vGeom0;
out vec4 vGeom1;
out vec4 vGeom2;
out vec4 vColorA;
out vec4 vColorB;

void main() {
    float shape = aGeom1.x;
    float strokeSize = aGeom1.z;
    float aaPad = 2.5 / uUnit;
    vec2 scenePos;

    if (shape < 0.5) {
        vec2 minP = min(aGeom0.xy, aGeom0.zw) - vec2(aaPad);
        vec2 maxP = max(aGeom0.xy, aGeom0.zw) + vec2(aaPad);
        vec2 center = 0.5 * (minP + maxP);
        vec2 halfExt = 0.5 * (maxP - minP);
        scenePos = center + aCorner * halfExt;
    } else {
        float radius = max(aGeom0.z, 0.0);
        float halfStroke = shape < 1.5 ? 0.0 : max(0.5 * strokeSize, 0.5 / uUnit);
        float ext = radius + halfStroke + aaPad;
        scenePos = aGeom0.xy + aCorner * ext;
    }

    vec2 halfRes = 0.5 * uResolution;
    vec2 ndc = vec2(
        scenePos.x * (uUnit / halfRes.x),
        -scenePos.y * (uUnit / halfRes.y)
    );
    gl_Position = vec4(ndc, 0.0, 1.0);
    vScenePos = scenePos;
    vGeom0 = aGeom0;
    vGeom1 = aGeom1;
    vGeom2 = aGeom2;
    vColorA = aColorA;
    vColorB = aColorB;
}
`;

    var SDF_FRAG_SOURCE = `#version 300 es
precision highp float;

in vec2 vScenePos;
in vec4 vGeom0;
in vec4 vGeom1;
in vec4 vGeom2;
in vec4 vColorA;
in vec4 vColorB;

uniform float uUnit;
uniform vec4 uRampLow;
uniform vec4 uRampMid;
uniform vec4 uRampHot;

out vec4 fragColor;

const float TAU = 6.28318530718;

vec3 sampleSweepRamp(vec2 pos) {
    float angle = (dot(pos, pos) > 1e-10) ? atan(pos.y, pos.x) : 0.0;
    float t = mod(angle / TAU, 1.0);
    if (t < 0.25) {
        return mix(uRampMid.rgb, uRampLow.rgb, t * 4.0);
    } else if (t < 0.5) {
        return mix(uRampLow.rgb, uRampMid.rgb, (t - 0.25) * 4.0);
    } else if (t < 0.75) {
        return mix(uRampMid.rgb, uRampHot.rgb, (t - 0.5) * 4.0);
    } else {
        return mix(uRampHot.rgb, uRampMid.rgb, (t - 0.75) * 4.0);
    }
}

void main() {
    float shape = vGeom1.x;
    float fill = vGeom1.y;
    float strokeSize = vGeom1.z;
    float startAngle = vGeom1.w;
    float sweepAngle = vGeom2.x;
    float repeatCount = vGeom2.y;
    float minStrokeHalf = 0.5 / uUnit;

    float d = 1.0;
    float dist = 0.0;
    float aa = 0.75 / uUnit;

    if (shape < 0.5) {
        vec2 rMin = min(vGeom0.xy, vGeom0.zw);
        vec2 rMax = max(vGeom0.xy, vGeom0.zw);
        vec2 boxCenter = 0.5 * (rMin + rMax);
        vec2 boxHalf = 0.5 * (rMax - rMin);
        vec2 q = abs(vScenePos - boxCenter) - boxHalf;
        d = length(max(q, vec2(0.0))) + min(max(q.x, q.y), 0.0);
        aa = max(fwidth(d), 0.75 / uUnit);
    } else if (shape < 1.5) {
        vec2 rel = vScenePos - vGeom0.xy;
        float r = max(vGeom0.z, 0.0);
        dist = length(rel);
        d = dist - r;
        aa = max(fwidth(dist), 0.75 / uUnit);
    } else if (shape < 2.5) {
        vec2 rel = vScenePos - vGeom0.xy;
        float r = max(vGeom0.z, 0.0);
        float halfStroke = max(0.5 * strokeSize, minStrokeHalf);
        dist = length(rel);
        d = abs(dist - r) - halfStroke;
        aa = max(fwidth(dist), 0.75 / uUnit);
    } else {
        vec2 rel = vScenePos - vGeom0.xy;
        float r = max(vGeom0.z, 0.0);
        float halfStroke = max(0.5 * strokeSize, minStrokeHalf);
        dist = length(rel);
        float absSweep = abs(sweepAngle);
        if (absSweep <= 1e-6) {
            discard;
        }
        float aStart = sweepAngle < 0.0 ? (startAngle + sweepAngle) : startAngle;
        float copies = max(1.0, floor(repeatCount + 0.5));
        float sector = TAU / copies;
        if (absSweep >= sector) {
            d = abs(dist - r) - halfStroke;
            aa = max(fwidth(dist), 0.75 / uUnit);
        } else {
            float theta = (dot(rel, rel) > 1e-10) ? atan(rel.y, rel.x) : 0.0;
            float halfArc = 0.5 * absSweep;
            float arcCenter = aStart + halfArc;
            float folded = mod(theta - arcCenter + 0.5 * sector, sector) - 0.5 * sector;
            float dRad = abs(dist - r) - halfStroke;
            float dTan = (abs(folded) - halfArc) * dist;
            vec2 qArc = vec2(dRad, dTan);
            d = length(max(qArc, vec2(0.0))) + min(max(qArc.x, qArc.y), 0.0);
            aa = max(fwidth(d), 0.75 / uUnit);
        }
    }

    float cov = 1.0 - smoothstep(-0.5 * aa, 0.5 * aa, d);
    if (cov <= 1e-4) {
        discard;
    }

    vec4 col = vColorA;
    if (fill > 2.5) {
        col = vec4(sampleSweepRamp(vScenePos), vColorA.a);
    } else if (fill > 1.5) {
        float denom = vGeom0.w - vGeom0.y;
        float t = abs(denom) > 1e-6 ? clamp((vScenePos.y - vGeom0.y) / denom, 0.0, 1.0) : 0.0;
        col = mix(vColorA, vColorB, t);
    } else if (fill > 0.5) {
        float r = max(vGeom0.z, 1e-5);
        float t = clamp(dist / r, 0.0, 1.0);
        col = vec4(vColorA.rgb, vColorA.a * (1.0 - t));
    }

    float alpha = col.a * cov;
    if (alpha <= 1e-4) {
        discard;
    }
    fragColor = vec4(col.rgb * alpha, alpha);
}
`;

    var PATH_VERT_SOURCE = `#version 300 es
precision highp float;
layout(location = 0) in vec2 aPos;
layout(location = 1) in float aEdgeDist;
layout(location = 2) in float aHalfWidth;
layout(location = 3) in float aFill;
layout(location = 4) in vec4 aColor;

uniform vec2 uResolution;
uniform float uUnit;

out vec2 vScenePos;
out float vEdgeDist;
out float vHalfWidth;
out float vFill;
out vec4 vColor;

void main() {
    vec2 halfRes = 0.5 * uResolution;
    vec2 ndc = vec2(
        aPos.x * (uUnit / halfRes.x),
        -aPos.y * (uUnit / halfRes.y)
    );
    gl_Position = vec4(ndc, 0.0, 1.0);
    vScenePos = aPos;
    vEdgeDist = aEdgeDist;
    vHalfWidth = aHalfWidth;
    vFill = aFill;
    vColor = aColor;
}
`;

    var PATH_FRAG_SOURCE = `#version 300 es
precision highp float;

in vec2 vScenePos;
in float vEdgeDist;
in float vHalfWidth;
in float vFill;
in vec4 vColor;

uniform float uUnit;
uniform vec4 uRampLow;
uniform vec4 uRampMid;
uniform vec4 uRampHot;

out vec4 fragColor;

const float TAU = 6.28318530718;

vec3 sampleSweepRamp(vec2 pos) {
    float angle = (dot(pos, pos) > 1e-10) ? atan(pos.y, pos.x) : 0.0;
    float t = mod(angle / TAU, 1.0);
    if (t < 0.25) {
        return mix(uRampMid.rgb, uRampLow.rgb, t * 4.0);
    } else if (t < 0.5) {
        return mix(uRampLow.rgb, uRampMid.rgb, (t - 0.25) * 4.0);
    } else if (t < 0.75) {
        return mix(uRampMid.rgb, uRampHot.rgb, (t - 0.5) * 4.0);
    } else {
        return mix(uRampHot.rgb, uRampMid.rgb, (t - 0.75) * 4.0);
    }
}

void main() {
    float d = abs(vEdgeDist) - vHalfWidth;
    float aa = max(fwidth(vEdgeDist), 0.75 / uUnit);
    float cov = 1.0 - smoothstep(-0.5 * aa, 0.5 * aa, d);
    if (cov <= 1e-4) {
        discard;
    }

    vec3 rgb = vFill > 2.5 ? sampleSweepRamp(vScenePos) : vColor.rgb;
    float alpha = vColor.a * cov;
    if (alpha <= 1e-4) {
        discard;
    }
    fragColor = vec4(rgb * alpha, alpha);
}
`;

    var BLOOM_DOWN_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uSource;
uniform vec2 uTexelSize;
uniform float uUseThreshold;
uniform float uThreshold;
uniform float uKnee;
out vec4 fragColor;
void main() {
    vec2 halfOff = uTexelSize * 0.5;
    vec4 sum = texture(uSource, vUv) * 4.0;
    sum += texture(uSource, vUv - halfOff);
    sum += texture(uSource, vUv + halfOff);
    sum += texture(uSource, vUv + vec2(halfOff.x, -halfOff.y));
    sum += texture(uSource, vUv + vec2(-halfOff.x, halfOff.y));
    vec4 col = sum * 0.125;

    if (uUseThreshold > 0.5) {
        float lum = max(col.r, max(col.g, col.b));
        float soft = clamp(lum - uThreshold + uKnee, 0.0, 2.0 * uKnee);
        soft = (soft * soft) / (4.0 * uKnee + 1e-5);
        float contrib = max(soft, lum - uThreshold) / max(lum, 1e-5);
        col *= clamp(contrib, 0.0, 1.0);
    }
    fragColor = col;
}
`;

    var BLOOM_UP_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uSource;
uniform vec2 uTexelSize;
out vec4 fragColor;
void main() {
    vec2 off = uTexelSize * 1.5;
    vec4 sum = vec4(0.0);
    sum += texture(uSource, vUv + vec2(-off.x, 0.0)) * 2.0;
    sum += texture(uSource, vUv + vec2(off.x, 0.0)) * 2.0;
    sum += texture(uSource, vUv + vec2(0.0, -off.y)) * 2.0;
    sum += texture(uSource, vUv + vec2(0.0, off.y)) * 2.0;
    sum += texture(uSource, vUv + vec2(-off.x, -off.y));
    sum += texture(uSource, vUv + vec2(off.x, -off.y));
    sum += texture(uSource, vUv + vec2(-off.x, off.y));
    sum += texture(uSource, vUv + vec2(off.x, off.y));
    fragColor = sum / 12.0;
}
`;

    var COMBINE_BLOOM_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uTrail;
uniform sampler2D uBloom;
uniform float uBloomStrength;
out vec4 fragColor;
void main() {
    vec4 base = texture(uTrail, vUv);
    if (uBloomStrength > 1e-4) {
        vec4 glow = texture(uBloom, vUv);
        base += glow * uBloomStrength;
    }
    fragColor = base;
}
`;

    var COMPOSITE_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uPresent;
uniform vec2 uResolution;
out vec4 fragColor;
void main() {
    vec4 col = texture(uPresent, vUv);
    float alpha = clamp(col.a, 0.0, 1.0);
    vec3 rgb = max(col.rgb, vec3(0.0));

    float peak = max(rgb.r, max(rgb.g, rgb.b));
    if (peak > 0.85) {
        float knee = 0.85;
        float excess = peak - knee;
        float mappedPeak = knee + excess / (1.0 + excess * 1.15);
        rgb *= (mappedPeak / peak);
    }
    rgb = min(rgb, vec3(alpha));

    float margin = max(0.10 * min(uResolution.x, uResolution.y), 1.0);
    vec2 px = vUv * uResolution;
    vec2 center = 0.5 * uResolution;
    vec2 cornerCenterBox = max(center - vec2(2.0 * margin), vec2(0.0));
    vec2 q = abs(px - center) - cornerCenterBox;
    float sd = length(max(q, vec2(0.0))) + min(max(q.x, q.y), 0.0) - margin;
    float edgeFade = 1.0 - smoothstep(-margin, margin, sd);

    fragColor = vec4(rgb * edgeFade, alpha * edgeFade);
}
`;

    var BLIT_PIXELS_FRAG_SOURCE = `#version 300 es
precision highp float;
in vec2 vUv;
uniform sampler2D uPixels;
out vec4 fragColor;
void main() {
    vec4 c = texture(uPixels, vec2(vUv.x, 1.0 - vUv.y));
    fragColor = vec4(c.rgb * c.a, c.a);
}
`;

    function compileShader(gl, type, source) {
        var shader = gl.createShader(type);
        if (!shader) {
            return null;
        }
        gl.shaderSource(shader, source);
        gl.compileShader(shader);
        if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
            console.error("CantusVisualizerWebGL shader compile error:", gl.getShaderInfoLog(shader));
            gl.deleteShader(shader);
            return null;
        }
        return shader;
    }

    function createProgram(gl, vertSrc, fragSrc) {
        var vert = compileShader(gl, gl.VERTEX_SHADER, vertSrc);
        if (!vert) {
            return null;
        }
        var frag = compileShader(gl, gl.FRAGMENT_SHADER, fragSrc);
        if (!frag) {
            gl.deleteShader(vert);
            return null;
        }
        var program = gl.createProgram();
        if (!program) {
            gl.deleteShader(vert);
            gl.deleteShader(frag);
            return null;
        }
        gl.attachShader(program, vert);
        gl.attachShader(program, frag);
        gl.linkProgram(program);
        gl.deleteShader(vert);
        gl.deleteShader(frag);
        if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
            console.error("CantusVisualizerWebGL program link error:", gl.getProgramInfoLog(program));
            gl.deleteProgram(program);
            return null;
        }
        return program;
    }

    function createTarget(gl, width, height, useFloat16) {
        var tex = gl.createTexture();
        var fbo = gl.createFramebuffer();
        if (!tex || !fbo) {
            if (tex) { gl.deleteTexture(tex); }
            if (fbo) { gl.deleteFramebuffer(fbo); }
            return null;
        }
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);

        var internalFmt = useFloat16 ? gl.RGBA16F : gl.RGBA8;
        var pixelType = useFloat16 ? gl.HALF_FLOAT : gl.UNSIGNED_BYTE;
        gl.texImage2D(gl.TEXTURE_2D, 0, internalFmt, width, height, 0, gl.RGBA, pixelType, null);

        gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
        var status = gl.checkFramebufferStatus(gl.FRAMEBUFFER);
        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
        gl.bindTexture(gl.TEXTURE_2D, null);

        if (status !== gl.FRAMEBUFFER_COMPLETE) {
            gl.deleteFramebuffer(fbo);
            gl.deleteTexture(tex);
            return null;
        }

        return { tex: tex, fbo: fbo, width: width, height: height };
    }

    function deleteTarget(gl, target) {
        if (!target) {
            return;
        }
        if (target.fbo) { gl.deleteFramebuffer(target.fbo); }
        if (target.tex) { gl.deleteTexture(target.tex); }
    }

    function probeFloat16(gl) {
        var extFloat = gl.getExtension("EXT_color_buffer_float");
        var extHalf = gl.getExtension("EXT_color_buffer_half_float");
        gl.getExtension("OES_texture_float_linear");
        gl.getExtension("OES_texture_half_float_linear");
        if (!extFloat && !extHalf) {
            return false;
        }
        var test = createTarget(gl, 16, 16, true);
        if (!test) {
            return false;
        }
        deleteTarget(gl, test);
        return true;
    }

    function destroyGpuResources(state) {
        var gl = state.gl;
        if (!gl) {
            return;
        }
        if (state.targets) {
            deleteTarget(gl, state.targets.trail0);
            deleteTarget(gl, state.targets.trail1);
            deleteTarget(gl, state.targets.present);
            deleteTarget(gl, state.targets.halfA);
            deleteTarget(gl, state.targets.halfB);
            deleteTarget(gl, state.targets.quarter);
            deleteTarget(gl, state.targets.eighth);
            state.targets = null;
        }
        if (state.blitTex) {
            gl.deleteTexture(state.blitTex);
            state.blitTex = null;
        }
        if (state.quadVao) { gl.deleteVertexArray(state.quadVao); state.quadVao = null; }
        if (state.quadVbo) { gl.deleteBuffer(state.quadVbo); state.quadVbo = null; }
        if (state.sdfVao) { gl.deleteVertexArray(state.sdfVao); state.sdfVao = null; }
        if (state.sdfInstanceVbo) { gl.deleteBuffer(state.sdfInstanceVbo); state.sdfInstanceVbo = null; }
        if (state.pathVao) { gl.deleteVertexArray(state.pathVao); state.pathVao = null; }
        if (state.pathVbo) { gl.deleteBuffer(state.pathVbo); state.pathVbo = null; }

        if (state.programs) {
            var p = state.programs;
            if (p.feedback) { gl.deleteProgram(p.feedback.prog); }
            if (p.sdf) { gl.deleteProgram(p.sdf.prog); }
            if (p.path) { gl.deleteProgram(p.path.prog); }
            if (p.bloomDown) { gl.deleteProgram(p.bloomDown.prog); }
            if (p.bloomUp) { gl.deleteProgram(p.bloomUp.prog); }
            if (p.combineBloom) { gl.deleteProgram(p.combineBloom.prog); }
            if (p.composite) { gl.deleteProgram(p.composite.prog); }
            if (p.blitPixels) { gl.deleteProgram(p.blitPixels.prog); }
            state.programs = null;
        }
        state.width = 0;
        state.height = 0;
        state.blitWidth = 0;
        state.blitHeight = 0;
    }

    function buildGpuPipeline(state) {
        var gl = state.gl;
        if (!gl || gl.isContextLost()) {
            return false;
        }
        destroyGpuResources(state);
        state.supportsFloat16 = probeFloat16(gl);

        var feedbackProg = createProgram(gl, QUAD_VERT_SOURCE, FEEDBACK_FRAG_SOURCE);
        var sdfProg = createProgram(gl, SDF_VERT_SOURCE, SDF_FRAG_SOURCE);
        var pathProg = createProgram(gl, PATH_VERT_SOURCE, PATH_FRAG_SOURCE);
        var bloomDownProg = createProgram(gl, QUAD_VERT_SOURCE, BLOOM_DOWN_FRAG_SOURCE);
        var bloomUpProg = createProgram(gl, QUAD_VERT_SOURCE, BLOOM_UP_FRAG_SOURCE);
        var combineProg = createProgram(gl, QUAD_VERT_SOURCE, COMBINE_BLOOM_FRAG_SOURCE);
        var compositeProg = createProgram(gl, QUAD_VERT_SOURCE, COMPOSITE_FRAG_SOURCE);
        var blitProg = createProgram(gl, QUAD_VERT_SOURCE, BLIT_PIXELS_FRAG_SOURCE);

        if (!feedbackProg || !sdfProg || !pathProg || !bloomDownProg || !bloomUpProg || !combineProg || !compositeProg || !blitProg) {
            if (feedbackProg) { gl.deleteProgram(feedbackProg); }
            if (sdfProg) { gl.deleteProgram(sdfProg); }
            if (pathProg) { gl.deleteProgram(pathProg); }
            if (bloomDownProg) { gl.deleteProgram(bloomDownProg); }
            if (bloomUpProg) { gl.deleteProgram(bloomUpProg); }
            if (combineProg) { gl.deleteProgram(combineProg); }
            if (compositeProg) { gl.deleteProgram(compositeProg); }
            if (blitProg) { gl.deleteProgram(blitProg); }
            return false;
        }

        state.programs = {
            feedback: {
                prog: feedbackProg,
                uPrevTrail: gl.getUniformLocation(feedbackProg, "uPrevTrail"),
                uResolution: gl.getUniformLocation(feedbackProg, "uResolution"),
                uUnit: gl.getUniformLocation(feedbackProg, "uUnit"),
                uPivot: gl.getUniformLocation(feedbackProg, "uPivot"),
                uInvScale: gl.getUniformLocation(feedbackProg, "uInvScale"),
                uCosSin: gl.getUniformLocation(feedbackProg, "uCosSin"),
                uTranslate: gl.getUniformLocation(feedbackProg, "uTranslate"),
                uRetain: gl.getUniformLocation(feedbackProg, "uRetain"),
                uFloorFade: gl.getUniformLocation(feedbackProg, "uFloorFade")
            },
            sdf: {
                prog: sdfProg,
                uResolution: gl.getUniformLocation(sdfProg, "uResolution"),
                uUnit: gl.getUniformLocation(sdfProg, "uUnit"),
                uRampLow: gl.getUniformLocation(sdfProg, "uRampLow"),
                uRampMid: gl.getUniformLocation(sdfProg, "uRampMid"),
                uRampHot: gl.getUniformLocation(sdfProg, "uRampHot")
            },
            path: {
                prog: pathProg,
                uResolution: gl.getUniformLocation(pathProg, "uResolution"),
                uUnit: gl.getUniformLocation(pathProg, "uUnit"),
                uRampLow: gl.getUniformLocation(pathProg, "uRampLow"),
                uRampMid: gl.getUniformLocation(pathProg, "uRampMid"),
                uRampHot: gl.getUniformLocation(pathProg, "uRampHot")
            },
            bloomDown: {
                prog: bloomDownProg,
                uSource: gl.getUniformLocation(bloomDownProg, "uSource"),
                uTexelSize: gl.getUniformLocation(bloomDownProg, "uTexelSize"),
                uUseThreshold: gl.getUniformLocation(bloomDownProg, "uUseThreshold"),
                uThreshold: gl.getUniformLocation(bloomDownProg, "uThreshold"),
                uKnee: gl.getUniformLocation(bloomDownProg, "uKnee")
            },
            bloomUp: {
                prog: bloomUpProg,
                uSource: gl.getUniformLocation(bloomUpProg, "uSource"),
                uTexelSize: gl.getUniformLocation(bloomUpProg, "uTexelSize")
            },
            combineBloom: {
                prog: combineProg,
                uTrail: gl.getUniformLocation(combineProg, "uTrail"),
                uBloom: gl.getUniformLocation(combineProg, "uBloom"),
                uBloomStrength: gl.getUniformLocation(combineProg, "uBloomStrength")
            },
            composite: {
                prog: compositeProg,
                uPresent: gl.getUniformLocation(compositeProg, "uPresent"),
                uResolution: gl.getUniformLocation(compositeProg, "uResolution")
            },
            blitPixels: {
                prog: blitProg,
                uPixels: gl.getUniformLocation(blitProg, "uPixels")
            }
        };

        // Shared fullscreen quad VBO
        var quadVerts = new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]);
        state.quadVbo = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, state.quadVbo);
        gl.bufferData(gl.ARRAY_BUFFER, quadVerts, gl.STATIC_DRAW);

        state.quadVao = gl.createVertexArray();
        gl.bindVertexArray(state.quadVao);
        gl.bindBuffer(gl.ARRAY_BUFFER, state.quadVbo);
        gl.enableVertexAttribArray(0);
        gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

        // Instanced SDF VAO
        state.sdfInstanceVbo = gl.createBuffer();
        state.sdfVao = gl.createVertexArray();
        gl.bindVertexArray(state.sdfVao);
        gl.bindBuffer(gl.ARRAY_BUFFER, state.quadVbo);
        gl.enableVertexAttribArray(0);
        gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
        gl.vertexAttribDivisor(0, 0);

        gl.bindBuffer(gl.ARRAY_BUFFER, state.sdfInstanceVbo);
        gl.bufferData(gl.ARRAY_BUFFER, MAX_PRIMITIVES * INSTANCE_STRIDE_FLOATS * 4, gl.DYNAMIC_DRAW);
        var strideBytes = INSTANCE_STRIDE_FLOATS * 4;
        for (var attr = 0; attr < 5; attr++) {
            gl.enableVertexAttribArray(1 + attr);
            gl.vertexAttribPointer(1 + attr, 4, gl.FLOAT, false, strideBytes, attr * 16);
            gl.vertexAttribDivisor(1 + attr, 1);
        }

        // Dynamic Path ribbon VAO (x, y, edgeDist, halfWidth, fill, r, g, b, a = 9 floats/vertex)
        state.pathVbo = gl.createBuffer();
        state.pathVao = gl.createVertexArray();
        gl.bindVertexArray(state.pathVao);
        gl.bindBuffer(gl.ARRAY_BUFFER, state.pathVbo);
        gl.bufferData(gl.ARRAY_BUFFER, MAX_PATH_VERTICES * 9 * 4, gl.DYNAMIC_DRAW);
        var pathStride = 9 * 4;
        gl.enableVertexAttribArray(0);
        gl.vertexAttribPointer(0, 2, gl.FLOAT, false, pathStride, 0);
        gl.enableVertexAttribArray(1);
        gl.vertexAttribPointer(1, 1, gl.FLOAT, false, pathStride, 8);
        gl.enableVertexAttribArray(2);
        gl.vertexAttribPointer(2, 1, gl.FLOAT, false, pathStride, 12);
        gl.enableVertexAttribArray(3);
        gl.vertexAttribPointer(3, 1, gl.FLOAT, false, pathStride, 16);
        gl.enableVertexAttribArray(4);
        gl.vertexAttribPointer(4, 4, gl.FLOAT, false, pathStride, 20);

        gl.bindVertexArray(null);
        gl.bindBuffer(gl.ARRAY_BUFFER, null);
        state.needsRebuild = false;
        return true;
    }

    function ensureTargets(state, width, height, wantFloat16) {
        var useFloat16 = !!(wantFloat16 && state.supportsFloat16);
        if (state.targets && state.width === width && state.height === height && state.useFloat16 === useFloat16) {
            return true;
        }
        var gl = state.gl;
        if (state.targets) {
            deleteTarget(gl, state.targets.trail0);
            deleteTarget(gl, state.targets.trail1);
            deleteTarget(gl, state.targets.present);
            deleteTarget(gl, state.targets.halfA);
            deleteTarget(gl, state.targets.halfB);
            deleteTarget(gl, state.targets.quarter);
            deleteTarget(gl, state.targets.eighth);
            state.targets = null;
        }

        var w2 = Math.max(1, width >> 1);
        var h2 = Math.max(1, height >> 1);
        var w4 = Math.max(1, width >> 2);
        var h4 = Math.max(1, height >> 2);
        var w8 = Math.max(1, width >> 3);
        var h8 = Math.max(1, height >> 3);

        var t0 = createTarget(gl, width, height, useFloat16);
        var t1 = createTarget(gl, width, height, useFloat16);
        var pr = createTarget(gl, width, height, useFloat16);
        var ha = createTarget(gl, w2, h2, useFloat16);
        var hb = createTarget(gl, w2, h2, useFloat16);
        var q = createTarget(gl, w4, h4, useFloat16);
        var e = createTarget(gl, w8, h8, useFloat16);

        if (!t0 || !t1 || !pr || !ha || !hb || !q || !e) {
            deleteTarget(gl, t0);
            deleteTarget(gl, t1);
            deleteTarget(gl, pr);
            deleteTarget(gl, ha);
            deleteTarget(gl, hb);
            deleteTarget(gl, q);
            deleteTarget(gl, e);
            return false;
        }

        state.targets = {
            trail0: t0,
            trail1: t1,
            present: pr,
            halfA: ha,
            halfB: hb,
            quarter: q,
            eighth: e
        };
        state.width = width;
        state.height = height;
        state.useFloat16 = useFloat16;
        state.trailIndex = 0;

        clearTarget(gl, t0);
        clearTarget(gl, t1);
        clearTarget(gl, pr);
        return true;
    }

    function clearTarget(gl, target) {
        if (!target) {
            return;
        }
        gl.bindFramebuffer(gl.FRAMEBUFFER, target.fbo);
        gl.viewport(0, 0, target.width, target.height);
        gl.clearColor(0.0, 0.0, 0.0, 0.0);
        gl.clear(gl.COLOR_BUFFER_BIT);
    }

    function tessellateCatmullRom(f, pointBase, pointStart, pointCount, isClosed, outX, outY) {
        var segments = isClosed ? pointCount : (pointCount - 1);
        var count = 0;

        for (var i = 0; i < segments; i++) {
            var before = isClosed ? ((i - 1 + pointCount) % pointCount) : Math.max(i - 1, 0);
            var next = (i + 1) % pointCount;
            var after = isClosed ? ((i + 2) % pointCount) : Math.min(i + 2, pointCount - 1);

            var i0 = pointBase + ((pointStart + before) * POINT_STRIDE_FLOATS);
            var i1 = pointBase + ((pointStart + i) * POINT_STRIDE_FLOATS);
            var i2 = pointBase + ((pointStart + next) * POINT_STRIDE_FLOATS);
            var i3 = pointBase + ((pointStart + after) * POINT_STRIDE_FLOATS);

            var p0x = f[i1];
            var p0y = f[i1 + 1];
            var p3x = f[i2];
            var p3y = f[i2 + 1];

            var c1x = p0x + (p3x - f[i0]) / 6.0;
            var c1y = p0y + (p3y - f[i0 + 1]) / 6.0;
            var c2x = p3x - (f[i3] - p0x) / 6.0;
            var c2y = p3y - (f[i3 + 1] - p0y) / 6.0;

            for (var s = 0; s < PATH_SUBDIVISIONS; s++) {
                var t = s / PATH_SUBDIVISIONS;
                var u = 1.0 - t;
                var u2 = u * u;
                var t2 = t * t;
                var b0 = u2 * u;
                var b1 = 3.0 * u2 * t;
                var b2 = 3.0 * u * t2;
                var b3 = t2 * t;

                outX[count] = b0 * p0x + b1 * c1x + b2 * c2x + b3 * p3x;
                outY[count] = b0 * p0y + b1 * c1y + b2 * c2y + b3 * p3y;
                count++;
            }
        }

        if (!isClosed) {
            var lastIdx = pointBase + ((pointStart + pointCount - 1) * POINT_STRIDE_FLOATS);
            outX[count] = f[lastIdx];
            outY[count] = f[lastIdx + 1];
            count++;
        }

        return count;
    }

    function appendPathRibbon(state, polyX, polyY, polyLen, isClosed, halfWidth, aaPad, fill, r, g, b, a, vertOut, vertCount) {
        if (polyLen < 2) {
            return vertCount;
        }

        var extrude = halfWidth + aaPad;
        var totalEmit = isClosed ? (polyLen + 1) : polyLen;
        var needed = (vertCount > 0 ? 2 : 0) + totalEmit * 2;
        if (vertCount + needed > MAX_PATH_VERTICES) {
            return vertCount;
        }

        function emitVertex(px, py, edgeDist) {
            var base = vertCount * 9;
            vertOut[base] = px;
            vertOut[base + 1] = py;
            vertOut[base + 2] = edgeDist;
            vertOut[base + 3] = halfWidth;
            vertOut[base + 4] = fill;
            vertOut[base + 5] = r;
            vertOut[base + 6] = g;
            vertOut[base + 7] = b;
            vertOut[base + 8] = a;
            vertCount++;
        }

        var firstStart = vertCount;

        for (var j = 0; j < totalEmit; j++) {
            var idx = j % polyLen;
            var prevIdx = isClosed ? ((idx - 1 + polyLen) % polyLen) : Math.max(idx - 1, 0);
            var nextIdx = isClosed ? ((idx + 1) % polyLen) : Math.min(idx + 1, polyLen - 1);

            var cx = polyX[idx];
            var cy = polyY[idx];

            var t1x = cx - polyX[prevIdx];
            var t1y = cy - polyY[prevIdx];
            var len1 = Math.hypot(t1x, t1y);
            if (len1 > 1e-6) {
                t1x /= len1;
                t1y /= len1;
            }

            var t2x = polyX[nextIdx] - cx;
            var t2y = polyY[nextIdx] - cy;
            var len2 = Math.hypot(t2x, t2y);
            if (len2 > 1e-6) {
                t2x /= len2;
                t2y /= len2;
            }

            if (len1 <= 1e-6 && len2 <= 1e-6) {
                continue;
            }
            if (len1 <= 1e-6) {
                t1x = t2x;
                t1y = t2y;
            }
            if (len2 <= 1e-6) {
                t2x = t1x;
                t2y = t1y;
            }

            var tx = t1x + t2x;
            var ty = t1y + t2y;
            var tLen = Math.hypot(tx, ty);
            var nx, ny;
            var miter = 1.0;

            if (tLen > 1e-5) {
                tx /= tLen;
                ty /= tLen;
                nx = -ty;
                ny = tx;
                var n2x = -t2y;
                var n2y = t2x;
                var dotN = nx * n2x + ny * n2y;
                miter = dotN > 0.35 ? Math.min(1.0 / dotN, 2.0) : 2.0;
            } else {
                nx = -t2y;
                ny = t2x;
            }

            var offset = extrude * miter;
            var lx = cx + nx * offset;
            var ly = cy + ny * offset;
            var rx = cx - nx * offset;
            var ry = cy - ny * offset;

            // Connect separate ribbons with degenerate triangles
            if (j === 0 && firstStart > 0) {
                var prevBase = (firstStart - 1) * 9;
                emitVertex(vertOut[prevBase], vertOut[prevBase + 1], vertOut[prevBase + 2]);
                emitVertex(lx, ly, extrude);
            }

            emitVertex(lx, ly, extrude);
            emitVertex(rx, ry, -extrude);
        }

        return vertCount;
    }

    function drawLayerPrimitives(state, f, primCount, pointBase, pointCount, width, height, unit, trailGain, isTrailPass) {
        var gl = state.gl;
        var instData = state.instanceFloats;
        var instCount = 0;
        var pathVerts = state.pathFloats;
        var pathVertCount = 0;
        var minHalfWidth = 0.5 / unit;
        var aaPad = 1.5 / unit;

        var cachedStart = -1;
        var cachedCount = -1;
        var cachedClosed = false;
        var cachedPolyLen = 0;

        for (var i = 0; i < primCount; i++) {
            var base = HEADER_FLOATS + i * PRIMITIVE_STRIDE_FLOATS;
            var layer = Math.round(f[base + 2]);
            if (isTrailPass ? (layer === LAYER_FRONT) : (layer === LAYER_TRAIL)) {
                continue;
            }

            var gain = (isTrailPass && layer === LAYER_GLOW) ? trailGain : 1.0;
            var shape = Math.round(f[base]);
            var fill = Math.round(f[base + 1]);
            var aR = f[base + 14];
            var aG = f[base + 15];
            var aB = f[base + 16];
            var aA = Math.min(1.0, Math.max(0.0, f[base + 17] * gain));
            var bR = f[base + 18];
            var bG = f[base + 19];
            var bB = f[base + 20];
            var bA = Math.min(1.0, Math.max(0.0, f[base + 21] * gain));

            if (aA <= 1e-4 && (fill !== 2 || bA <= 1e-4)) {
                continue;
            }

            if (shape === SHAPE_PATH) {
                var pStart = Math.round(f[base + 11]);
                var pCount = Math.round(f[base + 12]);
                var isClosed = f[base + 13] > 0.5;
                if (pCount < 2 || pStart < 0 || pStart + pCount > pointCount) {
                    continue;
                }
                if (pStart !== cachedStart || pCount !== cachedCount || isClosed !== cachedClosed) {
                    cachedStart = pStart;
                    cachedCount = pCount;
                    cachedClosed = isClosed;
                    cachedPolyLen = tessellateCatmullRom(f, pointBase, pStart, pCount, isClosed, state.polyX, state.polyY);
                }
                var halfW = Math.max(0.5 * f[base + 7], minHalfWidth);
                pathVertCount = appendPathRibbon(
                    state,
                    state.polyX,
                    state.polyY,
                    cachedPolyLen,
                    isClosed,
                    halfW,
                    aaPad,
                    fill,
                    aR, aG, aB, aA,
                    pathVerts,
                    pathVertCount
                );
            } else {
                if (instCount >= MAX_PRIMITIVES) {
                    continue;
                }
                var dst = instCount * INSTANCE_STRIDE_FLOATS;
                // aGeom0: x0, y0, x1, y1
                instData[dst] = f[base + 3];
                instData[dst + 1] = f[base + 4];
                instData[dst + 2] = f[base + 5];
                instData[dst + 3] = f[base + 6];
                // aGeom1: shape, fill, size, start
                instData[dst + 4] = shape;
                instData[dst + 5] = fill;
                instData[dst + 6] = f[base + 7];
                instData[dst + 7] = f[base + 8];
                // aGeom2: sweep, repeat, 0, 0
                instData[dst + 8] = f[base + 9];
                instData[dst + 9] = f[base + 10];
                instData[dst + 10] = 0.0;
                instData[dst + 11] = 0.0;
                // aColorA
                instData[dst + 12] = aR;
                instData[dst + 13] = aG;
                instData[dst + 14] = aB;
                instData[dst + 15] = aA;
                // aColorB
                instData[dst + 16] = bR;
                instData[dst + 17] = bG;
                instData[dst + 18] = bB;
                instData[dst + 19] = bA;
                instCount++;
            }
        }

        if (instCount === 0 && pathVertCount === 0) {
            return;
        }

        gl.enable(gl.BLEND);
        gl.blendEquation(gl.FUNC_ADD);
        gl.blendFunc(gl.ONE, gl.ONE);

        if (instCount > 0) {
            var sdf = state.programs.sdf;
            gl.useProgram(sdf.prog);
            gl.uniform2f(sdf.uResolution, width, height);
            gl.uniform1f(sdf.uUnit, unit);
            gl.uniform4f(sdf.uRampLow, f[21], f[22], f[23], f[24]);
            gl.uniform4f(sdf.uRampMid, f[25], f[26], f[27], f[28]);
            gl.uniform4f(sdf.uRampHot, f[29], f[30], f[31], f[32]);

            gl.bindVertexArray(state.sdfVao);
            gl.bindBuffer(gl.ARRAY_BUFFER, state.sdfInstanceVbo);
            gl.bufferSubData(gl.ARRAY_BUFFER, 0, instData.subarray(0, instCount * INSTANCE_STRIDE_FLOATS));
            gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, instCount);
        }

        if (pathVertCount > 0) {
            var path = state.programs.path;
            gl.useProgram(path.prog);
            gl.uniform2f(path.uResolution, width, height);
            gl.uniform1f(path.uUnit, unit);
            gl.uniform4f(path.uRampLow, f[21], f[22], f[23], f[24]);
            gl.uniform4f(path.uRampMid, f[25], f[26], f[27], f[28]);
            gl.uniform4f(path.uRampHot, f[29], f[30], f[31], f[32]);

            gl.bindVertexArray(state.pathVao);
            gl.bindBuffer(gl.ARRAY_BUFFER, state.pathVbo);
            gl.bufferSubData(gl.ARRAY_BUFFER, 0, pathVerts.subarray(0, pathVertCount * 9));
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, pathVertCount);
        }

        gl.bindVertexArray(null);
    }

    function runBloomDown(state, src, dst, useThreshold) {
        var gl = state.gl;
        var p = state.programs.bloomDown;
        gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
        gl.viewport(0, 0, dst.width, dst.height);
        gl.useProgram(p.prog);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, src.tex);
        gl.uniform1i(p.uSource, 0);
        gl.uniform2f(p.uTexelSize, 1.0 / src.width, 1.0 / src.height);
        gl.uniform1f(p.uUseThreshold, useThreshold ? 1.0 : 0.0);
        gl.uniform1f(p.uThreshold, 0.10);
        gl.uniform1f(p.uKnee, 0.08);
        gl.bindVertexArray(state.quadVao);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }

    function runBloomUp(state, src, dst) {
        var gl = state.gl;
        var p = state.programs.bloomUp;
        gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
        gl.viewport(0, 0, dst.width, dst.height);
        gl.useProgram(p.prog);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, src.tex);
        gl.uniform1i(p.uSource, 0);
        gl.uniform2f(p.uTexelSize, 1.0 / src.width, 1.0 / src.height);
        gl.bindVertexArray(state.quadVao);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }

    function createEmptyState(canvas) {
        var scratchBuffer = new ArrayBuffer(MAX_BUFFER_FLOATS * 4);
        return {
            canvas: canvas,
            gl: null,
            programs: null,
            targets: null,
            quadVao: null,
            quadVbo: null,
            sdfVao: null,
            sdfInstanceVbo: null,
            pathVao: null,
            pathVbo: null,
            blitTex: null,
            blitWidth: 0,
            blitHeight: 0,
            width: 0,
            height: 0,
            useFloat16: false,
            supportsFloat16: false,
            trailIndex: 0,
            contextLost: false,
            needsRebuild: false,
            listenersAttached: false,
            onLost: null,
            onRestored: null,
            scratchBytes: new Uint8Array(scratchBuffer),
            scratchFloats: new Float32Array(scratchBuffer),
            instanceFloats: new Float32Array(MAX_PRIMITIVES * INSTANCE_STRIDE_FLOATS),
            pathFloats: new Float32Array(MAX_PATH_VERTICES * 9),
            polyX: new Float32Array(MAX_PATH_VERTICES),
            polyY: new Float32Array(MAX_PATH_VERTICES)
        };
    }

    globalThis.CantusVisualizerWebGL = {
        getDevicePixelRatio: function () {
            return window.devicePixelRatio || 1.0;
        },

        init: function (htmlId, preferHardware) {
            var dpr = window.devicePixelRatio || 1.0;
            var canvas = document.getElementById(htmlId);
            if (!canvas) {
                return JSON.stringify({
                    supported: false,
                    isHardware: false,
                    maxTextureSize: 0,
                    supportsFloat16: false,
                    renderer: "",
                    devicePixelRatio: dpr,
                    fallbackReason: "Canvas element not found"
                });
            }

            var state = instances[htmlId];
            if (state && state.gl && !state.contextLost) {
                if (state.needsRebuild && !buildGpuPipeline(state)) {
                    return JSON.stringify({
                        supported: false,
                        isHardware: false,
                        maxTextureSize: 0,
                        supportsFloat16: false,
                        renderer: state.renderer || "",
                        devicePixelRatio: dpr,
                        fallbackReason: "Shader compilation failed"
                    });
                }
                return JSON.stringify({
                    supported: true,
                    isHardware: state.isHardware,
                    maxTextureSize: state.maxTextureSize,
                    supportsFloat16: state.supportsFloat16,
                    renderer: state.renderer || "",
                    devicePixelRatio: dpr,
                    fallbackReason: state.fallbackReason || ""
                });
            }

            if (!state) {
                state = createEmptyState(canvas);
                instances[htmlId] = state;
            }

            var baseAttrs = {
                alpha: true,
                premultipliedAlpha: true,
                antialias: false,
                depth: false,
                stencil: false,
                preserveDrawingBuffer: false,
                powerPreference: "high-performance"
            };

            var gl = null;
            var caveatTriggered = false;
            if (preferHardware) {
                gl = canvas.getContext("webgl2", Object.assign({}, baseAttrs, { failIfMajorPerformanceCaveat: true }));
                if (!gl) {
                    caveatTriggered = true;
                    gl = canvas.getContext("webgl2", Object.assign({}, baseAttrs, { failIfMajorPerformanceCaveat: false }));
                }
            } else {
                gl = canvas.getContext("webgl2", Object.assign({}, baseAttrs, { failIfMajorPerformanceCaveat: false }));
            }

            if (!gl) {
                return JSON.stringify({
                    supported: false,
                    isHardware: false,
                    maxTextureSize: 0,
                    supportsFloat16: false,
                    renderer: "",
                    devicePixelRatio: dpr,
                    fallbackReason: "WebGL2 context unavailable"
                });
            }

            state.gl = gl;
            if (!state.listenersAttached) {
                state.onLost = function (evt) {
                    evt.preventDefault();
                    state.contextLost = true;
                    state.needsRebuild = true;
                };
                state.onRestored = function () {
                    state.contextLost = false;
                    state.needsRebuild = true;
                };
                canvas.addEventListener("webglcontextlost", state.onLost, false);
                canvas.addEventListener("webglcontextrestored", state.onRestored, false);
                state.listenersAttached = true;
            }

            var debugInfo = gl.getExtension("WEBGL_debug_renderer_info");
            var renderer = debugInfo
                ? (gl.getParameter(debugInfo.UNMASKED_RENDERER_WEBGL) || "")
                : (gl.getParameter(gl.RENDERER) || "");
            var softwareRegex = /swiftshader|llvmpipe|softpipe|software|microsoft basic render/i;
            var isSoftware = caveatTriggered || softwareRegex.test(renderer);
            var isHardware = !isSoftware;
            var fallbackReason = isSoftware
                ? (caveatTriggered
                    ? ("WebGL2 performance caveat: " + (renderer || "Software"))
                    : ("Software WebGL2: " + renderer))
                : "";

            var maxTextureSize = gl.getParameter(gl.MAX_TEXTURE_SIZE) || 4096;
            var supportsFloat16 = probeFloat16(gl);

            state.isHardware = isHardware;
            state.maxTextureSize = maxTextureSize;
            state.supportsFloat16 = supportsFloat16;
            state.renderer = renderer;
            state.fallbackReason = fallbackReason;

            if (!buildGpuPipeline(state)) {
                destroyGpuResources(state);
                state.gl = null;
                return JSON.stringify({
                    supported: false,
                    isHardware: false,
                    maxTextureSize: 0,
                    supportsFloat16: false,
                    renderer: renderer,
                    devicePixelRatio: dpr,
                    fallbackReason: "WebGL2 shader compilation failed"
                });
            }

            return JSON.stringify({
                supported: true,
                isHardware: isHardware,
                maxTextureSize: maxTextureSize,
                supportsFloat16: supportsFloat16,
                renderer: renderer,
                devicePixelRatio: dpr,
                fallbackReason: fallbackReason
            });
        },

        render: function (htmlId, packedByteView, floatCount, resetTrail) {
            var state = instances[htmlId];
            if (!state || !state.gl) {
                return STATUS_FAILED;
            }
            var gl = state.gl;
            if (state.contextLost || gl.isContextLost()) {
                state.contextLost = true;
                state.needsRebuild = true;
                return STATUS_CONTEXT_LOST;
            }
            if (state.needsRebuild && !buildGpuPipeline(state)) {
                return STATUS_FAILED;
            }
            if (floatCount < HEADER_FLOATS || floatCount > MAX_BUFFER_FLOATS) {
                return STATUS_FAILED;
            }

            packedByteView.copyTo(state.scratchBytes.subarray(0, floatCount * 4));
            var f = state.scratchFloats;

            if (Math.round(f[0]) !== FORMAT_VERSION) {
                return STATUS_FAILED;
            }
            var primCount = Math.round(f[1]);
            var pointCount = Math.round(f[2]);
            var pointBase = HEADER_FLOATS + primCount * PRIMITIVE_STRIDE_FLOATS;
            if (primCount < 0 || pointCount < 0 || pointBase + pointCount * POINT_STRIDE_FLOATS > floatCount) {
                return STATUS_FAILED;
            }

            var width = Math.max(16, Math.round(f[3]));
            var height = Math.max(16, Math.round(f[4]));
            var hasBloom = f[6] > 0.5;
            var bloomPasses = Math.max(0, Math.round(f[7]));
            var usesLinearF16 = f[9] > 0.5;
            var trailGain = f[10];
            var bloomStrength = Math.min(1.0, Math.max(0.0, f[11]));

            if (state.canvas.width !== width || state.canvas.height !== height) {
                state.canvas.width = width;
                state.canvas.height = height;
            }

            if (!ensureTargets(state, width, height, usesLinearF16)) {
                return STATUS_FAILED;
            }

            var unit = Math.min(width, height) * 0.5;
            var targets = state.targets;
            var trailSrc = state.trailIndex === 0 ? targets.trail0 : targets.trail1;
            var trailDst = state.trailIndex === 0 ? targets.trail1 : targets.trail0;

            // 1. Feedback warp
            gl.disable(gl.BLEND);
            if (resetTrail) {
                clearTarget(gl, trailSrc);
                clearTarget(gl, trailDst);
            } else {
                var sx = Math.abs(f[14]) > 1e-6 ? (1.0 / f[14]) : 1.0;
                var sy = Math.abs(f[15]) > 1e-6 ? (1.0 / f[15]) : 1.0;
                var rot = f[16];
                var fb = state.programs.feedback;

                gl.bindFramebuffer(gl.FRAMEBUFFER, trailDst.fbo);
                gl.viewport(0, 0, width, height);
                gl.useProgram(fb.prog);
                gl.activeTexture(gl.TEXTURE0);
                gl.bindTexture(gl.TEXTURE_2D, trailSrc.tex);
                gl.uniform1i(fb.uPrevTrail, 0);
                gl.uniform2f(fb.uResolution, width, height);
                gl.uniform1f(fb.uUnit, unit);
                gl.uniform2f(fb.uPivot, f[12], f[13]);
                gl.uniform2f(fb.uInvScale, sx, sy);
                gl.uniform2f(fb.uCosSin, Math.cos(-rot), Math.sin(-rot));
                gl.uniform2f(fb.uTranslate, f[17], f[18]);
                gl.uniform1f(fb.uRetain, f[19]);
                gl.uniform1f(fb.uFloorFade, f[20]);
                gl.bindVertexArray(state.quadVao);
                gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
            }

            // 2. Trail + Glow primitives into trailDst
            drawLayerPrimitives(state, f, primCount, pointBase, pointCount, width, height, unit, trailGain, true);

            // 3. Dual-Kawase Bloom
            gl.disable(gl.BLEND);
            var activeBloomStrength = (hasBloom && bloomPasses > 0 && bloomStrength > 1e-4) ? bloomStrength : 0.0;
            if (activeBloomStrength > 0.0) {
                runBloomDown(state, trailDst, targets.halfA, true);
                runBloomDown(state, targets.halfA, targets.quarter, false);
                if (bloomPasses >= 2) {
                    runBloomDown(state, targets.quarter, targets.eighth, false);
                    runBloomUp(state, targets.eighth, targets.quarter);
                }
                runBloomUp(state, targets.quarter, targets.halfB);
            }

            // 4. Combine trailDst + bloom into present FBO
            var cb = state.programs.combineBloom;
            gl.bindFramebuffer(gl.FRAMEBUFFER, targets.present.fbo);
            gl.viewport(0, 0, width, height);
            gl.useProgram(cb.prog);
            gl.activeTexture(gl.TEXTURE0);
            gl.bindTexture(gl.TEXTURE_2D, trailDst.tex);
            gl.uniform1i(cb.uTrail, 0);
            gl.activeTexture(gl.TEXTURE1);
            gl.bindTexture(gl.TEXTURE_2D, targets.halfB.tex);
            gl.uniform1i(cb.uBloom, 1);
            gl.uniform1f(cb.uBloomStrength, activeBloomStrength);
            gl.bindVertexArray(state.quadVao);
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);

            // 5. Front + Glow primitives into present FBO
            drawLayerPrimitives(state, f, primCount, pointBase, pointCount, width, height, unit, 1.0, false);

            // 6. Final composite with SDF edge fade & soft-knee tone mapping -> screen
            gl.disable(gl.BLEND);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.viewport(0, 0, width, height);
            var comp = state.programs.composite;
            gl.useProgram(comp.prog);
            gl.activeTexture(gl.TEXTURE0);
            gl.bindTexture(gl.TEXTURE_2D, targets.present.tex);
            gl.uniform1i(comp.uPresent, 0);
            gl.uniform2f(comp.uResolution, width, height);
            gl.bindVertexArray(state.quadVao);
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
            gl.bindVertexArray(null);

            state.trailIndex ^= 1;
            return STATUS_OK;
        },

        // Uploads software-rendered unpremultiplied RGBA8 pixels onto an existing WebGL2 canvas
        // so switching from WebGL2 to Software fallback at runtime never fails on getContext("2d").
        blitPixels: function (htmlId, pixelByteView, width, height, useNearest) {
            var state = instances[htmlId];
            if (!state || !state.gl) {
                return STATUS_FAILED;
            }
            var gl = state.gl;
            if (state.contextLost || gl.isContextLost()) {
                state.contextLost = true;
                state.needsRebuild = true;
                return STATUS_CONTEXT_LOST;
            }
            if (state.needsRebuild && !buildGpuPipeline(state)) {
                return STATUS_FAILED;
            }

            if (state.canvas.width !== width || state.canvas.height !== height) {
                state.canvas.width = width;
                state.canvas.height = height;
            }

            if (!state.blitTex) {
                state.blitTex = gl.createTexture();
            }
            var filter = useNearest ? gl.NEAREST : gl.LINEAR;
            gl.bindTexture(gl.TEXTURE_2D, state.blitTex);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filter);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);

            var byteLen = width * height * 4;
            if (!state.blitBytes || state.blitBytes.length !== byteLen) {
                state.blitBytes = new Uint8Array(byteLen);
            }
            pixelByteView.copyTo(state.blitBytes);

            if (state.blitWidth !== width || state.blitHeight !== height) {
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, state.blitBytes);
                state.blitWidth = width;
                state.blitHeight = height;
            } else {
                gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, state.blitBytes);
            }

            gl.disable(gl.BLEND);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.viewport(0, 0, width, height);
            var bp = state.programs.blitPixels;
            gl.useProgram(bp.prog);
            gl.activeTexture(gl.TEXTURE0);
            gl.bindTexture(gl.TEXTURE_2D, state.blitTex);
            gl.uniform1i(bp.uPixels, 0);
            gl.bindVertexArray(state.quadVao);
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
            gl.bindVertexArray(null);

            return STATUS_OK;
        },

        clear: function (htmlId) {
            var state = instances[htmlId];
            if (!state || !state.gl || state.contextLost || state.gl.isContextLost()) {
                return;
            }
            var gl = state.gl;
            if (state.targets) {
                clearTarget(gl, state.targets.trail0);
                clearTarget(gl, state.targets.trail1);
                clearTarget(gl, state.targets.present);
            }
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.viewport(0, 0, state.canvas.width || 1, state.canvas.height || 1);
            gl.clearColor(0.0, 0.0, 0.0, 0.0);
            gl.clear(gl.COLOR_BUFFER_BIT);
        },

        dispose: function (htmlId) {
            var state = instances[htmlId];
            if (!state) {
                return;
            }
            if (state.listenersAttached && state.canvas) {
                state.canvas.removeEventListener("webglcontextlost", state.onLost, false);
                state.canvas.removeEventListener("webglcontextrestored", state.onRestored, false);
            }
            destroyGpuResources(state);
            state.gl = null;
            state.blitBytes = null;
            delete instances[htmlId];
        }
    };
})();
