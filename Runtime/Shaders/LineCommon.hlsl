#ifndef MUD_LINE_COMMON_INCLUDED
#define MUD_LINE_COMMON_INCLUDED

// Shared line shader helpers. Include after Core.hlsl (uses UNITY_NEAR_CLIP_VALUE).

// GPU-side style layout. Must match GpuLineStyle in LineStyleTable.cs (96 bytes).
struct GpuStyle
{
    float4 color;
    float4 dash;
    float4 xrayOccluded;
    float4 xrayVisible;
    float width;
    float widthMode;
    float miterLimit;
    float renderQueueOffset;
    float capMode;
    float joinMode;
    float depthMode;
    float blendMode;
};

float2 LineViewport(float4 viewportSize)
{
    float2 vp = viewportSize.xy;
    if (vp.x < 1.0 || vp.y < 1.0) vp = _ScreenParams.xy;
    return vp;
}

float2 LineToPx(float2 ndc, float2 vp) { return (ndc * 0.5 + 0.5) * vp; }
float2 LinePixelToNdc(float2 px, float2 vp) { return px * (2.0 / vp) - 1.0; }
float LineCross2(float2 a, float2 b) { return a.x * b.y - a.y * b.x; }

// Coverage for a quad whose x is -1..1 across the line.
float LineCoverage(float edge)
{
    float aa = max(fwidth(edge), 1e-4);
    // Center the 1 px ramp on the edge (edge = 1 is 50% coverage), matching the analytic
    // expansion's LineStripAA; ending the ramp at the edge made CPU lines 1 px narrower.
    return 1.0 - smoothstep(1.0 - aa * 0.5, 1.0 + aa * 0.5, edge);
}

// Analytic AA for a strip of full width pxWidth centered at 0, dPx pixels from the centerline.
// Two edges keep sub-pixel widths from being clamped to at least 0.5 coverage.
float LineStripAA(float dPx, float pxWidth)
{
    float hw = max(pxWidth * 0.5, 1e-4);
    float d = abs(dPx);
    return saturate(hw + 0.5 - d) - saturate(0.5 - hw - d);
}

// Dash alpha from accumulated arc length, with an explicit AA width in arc units.
// Prefer this when the arc is interpolated piecewise: fwidth of a clamped interpolation
// collapses to 0 and turns the AA edge into a hard step.
float LineComputeDashAlpha(float arcLength, float4 dash, float aa)
{
    float dashLen = dash.x;
    float gapLen = dash.y;
    float offset = dash.z;
    if (dashLen <= 0.0 || gapLen <= 0.0) return 1.0;
    float cycle = dashLen + gapLen;
    // Wrap to [0, cycle) without abs(): abs folds the phase around the offset and leaves a
    // fake gap (p = 0) at arcLength == offset. floor-based modulo works for negative offsets too.
    float p = arcLength - offset;
    p -= cycle * floor(p / cycle);
    aa = max(aa, 1e-4);
    float a1 = smoothstep(0.0, aa, p);
    float a2 = 1.0 - smoothstep(dashLen - aa, dashLen, p);
    return saturate(a1 * a2);
}

// Dash alpha from accumulated arc length.
float LineComputeDashAlpha(float arcLength, float4 dash)
{
    // fwidth is already ~1px in whatever unit arcLength uses (pixels or world units).
    return LineComputeDashAlpha(arcLength, dash, fwidth(arcLength));
}

// Premultiplies rgb by alpha when the material asks for it (straight-alpha input).
float4 LinePremultiply(float4 color, float premultiply)
{
    color.rgb = lerp(color.rgb, color.rgb * color.a, premultiply);
    return color;
}

// Homogeneous near-plane clip. Returns false when the whole segment is behind the near plane.
// Positive distance = in front. Reversed-Z (D3D, near at z = w) flips the sign of z - near*w.
bool LineClipNear(inout float4 aCS, inout float4 bCS, inout float arcA, inout float arcB)
{
    float sign = UNITY_NEAR_CLIP_VALUE > 0.5 ? -1.0 : 1.0;
    float nearA = (aCS.z - UNITY_NEAR_CLIP_VALUE * aCS.w) * sign;
    float nearB = (bCS.z - UNITY_NEAR_CLIP_VALUE * bCS.w) * sign;
    if (nearA < 0.0 && nearB < 0.0) return false;
    if (nearA < 0.0 || nearB < 0.0)
    {
        float t = saturate(nearA / (nearA - nearB));
        if (nearA < 0.0) { aCS = lerp(aCS, bCS, t); arcA = lerp(arcA, arcB, t); }
        else { bCS = lerp(aCS, bCS, t); arcB = lerp(arcA, arcB, t); }
    }
    return true;
}

// Near-plane clip that also clips world-space endpoints (for shaders offsetting in world space).
bool LineClipNear(inout float4 aCS, inout float4 bCS, inout float3 aW, inout float3 bW, inout float arcA, inout float arcB)
{
    float sign = UNITY_NEAR_CLIP_VALUE > 0.5 ? -1.0 : 1.0;
    float nearA = (aCS.z - UNITY_NEAR_CLIP_VALUE * aCS.w) * sign;
    float nearB = (bCS.z - UNITY_NEAR_CLIP_VALUE * bCS.w) * sign;
    if (nearA < 0.0 && nearB < 0.0) return false;
    if (nearA < 0.0 || nearB < 0.0)
    {
        float t = saturate(nearA / (nearA - nearB));
        if (nearA < 0.0) { aCS = lerp(aCS, bCS, t); aW = lerp(aW, bW, t); arcA = lerp(arcA, arcB, t); }
        else { bCS = lerp(aCS, bCS, t); bW = lerp(aW, bW, t); arcB = lerp(arcA, arcB, t); }
    }
    return true;
}

#endif
