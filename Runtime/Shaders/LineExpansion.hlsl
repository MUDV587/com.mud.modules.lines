#ifndef MUD_LINE_EXPANSION_INCLUDED
#define MUD_LINE_EXPANSION_INCLUDED

// Shared screen-space expansion for the mesh (VertexExpansion) and procedural (Compute)
// backends. Include after Core.hlsl. Every primitive is a quad:
//   body:  4 corners (side -1/0/+1, endpoint 0/1)
//   join:  4 corners (cornerU 0/1, cornerV -1/1)
//   cap:   4 corners (cornerU 0/1, cornerV -1/1)
// Both backends feed the same functions and share the fragment, so the two paths cannot drift.

#include "LineCommon.hlsl"

// Screen-space half width in pixels for WidthMode.World at a world point. A world-width line is
// a camera-facing ribbon, so its pixel width depends only on the point's depth (not on the
// segment direction). Sample along the camera right vector (constant depth) so both sides and
// both segments meeting at a corner get the same width.
float LineHalfWidthPx(float3 pW, float halfW, float widthMode, float2 pP, float2 vp)
{
    if (widthMode < 0.5) return halfW;
    float3 camRight = normalize(UNITY_MATRIX_V[0].xyz);
    float4 oCS = TransformWorldToHClip(pW + camRight * halfW);
    if (oCS.w <= 1e-4) return halfW;
    float2 oP = LineToPx(oCS.xy / oCS.w, vp);
    return max(length(oP - pP), 1e-3);
}

struct LineSetup
{
    float2 vp;
    float4 color;
    float4 dash;        // dashLen, gapLen, offset, dashSpace
    float miterLimit;
    float halfWidth;    // style half width
    float widthMode;
    bool arcInScreen;
    float4 aCS;         // body: A; join: joint; cap: endpoint
    float4 bCS;         // body: B; cap: other endpoint
    float2 aP;
    float2 bP;
    float3 aW;
    float3 bW;
    float3 prevW;
    float3 nextW;
};

struct LineVaryings
{
    float4 positionCS : SV_POSITION;
    float4 color : COLOR;
    float4 geo : TEXCOORD0;   // body: (latPx, alongPx, segLenPx, hw); join: (u, v, hw, shape); cap: (u, v, hw, mode)
    float4 arc : TEXCOORD1;   // (arc, arcB, aa, primType)  primType: 0 body, 1 join, 2 cap
    float4 extra : TEXCOORD2; // join: (sinHalf, cosHalf, 0, 0)
    float4 dash : TEXCOORD3;  // (dashLen, gapLen, offset, 0)
};

LineVaryings LineDegenerate()
{
    LineVaryings o = (LineVaryings)0;
    o.positionCS = float4(2, 2, 2, 1);
    return o;
}

// Near-clips the body segment and projects its endpoints. False when fully behind the near plane.
bool LineClipBody(inout LineSetup s, inout float arcA, inout float arcB, out bool clippedA, out bool clippedB)
{
    float nearSign = UNITY_NEAR_CLIP_VALUE > 0.5 ? -1.0 : 1.0;
    clippedA = (s.aCS.z - UNITY_NEAR_CLIP_VALUE * s.aCS.w) * nearSign <= 0.0;
    clippedB = (s.bCS.z - UNITY_NEAR_CLIP_VALUE * s.bCS.w) * nearSign <= 0.0;
    if (s.aCS.w <= 1e-4 && s.bCS.w <= 1e-4) return false;
    bool visible = s.widthMode > 0.5
        ? LineClipNear(s.aCS, s.bCS, s.aW, s.bW, arcA, arcB)
        : LineClipNear(s.aCS, s.bCS, arcA, arcB);
    if (!visible) return false;
    s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
    s.bP = LineToPx(s.bCS.xy / s.bCS.w, s.vp);
    return true;
}

// sideU: -1/0/+1 across the line; endpointT: 0 at A, 1 at B.
// inFlag: 1 = miter join (both sides), 2 = bevel/round join (miter on the inner side only),
// 0 = no join. auxCS is the previous or next point in clip space.
LineVaryings LineBodyVertex(in LineSetup s, float sideU, float endpointT, float inFlag, bool nearOk,
    float4 auxCS, bool auxIsPrev, float arcA, float arcB)
{
    float2 du = s.bP - s.aP;
    float segLenPx = length(du);
    if (segLenPx < 1e-5) return LineDegenerate();
    float2 dirP = du / segLenPx;
    float2 nrmP = float2(-dirP.y, dirP.x);

    float hwA = LineHalfWidthPx(s.aW, s.halfWidth, s.widthMode, s.aP, s.vp);
    float hwB = LineHalfWidthPx(s.bW, s.halfWidth, s.widthMode, s.bP, s.vp);
    float hwEnd = endpointT < 0.5 ? hwA : hwB;
    float2 baseP = endpointT < 0.5 ? s.aP : s.bP;
    float4 baseCS = endpointT < 0.5 ? s.aCS : s.bCS;
    float2 offset = nrmP * (sideU * hwEnd);
    const float pad = 1.0;

    if (inFlag > 0.5 && nearOk && abs(sideU) > 0.5)
    {
        float2 auxP = 0;
        bool hasAux = false;
        float2 dIn = dirP, dOut = dirP;
        if (auxCS.w > 1e-4)
        {
            auxP = LineToPx(auxCS.xy / auxCS.w, s.vp);
            hasAux = true;
            if (auxIsPrev) { float2 dd = s.aP - auxP; if (dot(dd, dd) > 1e-8) dIn = normalize(dd); }
            else { float2 dd = auxP - s.bP; if (dot(dd, dd) > 1e-8) dOut = normalize(dd); }
        }
        if (hasAux)
        {
            float2 auxDir = auxIsPrev ? dIn : dOut;
            float2 auxNormal = float2(-auxDir.y, auxDir.x);
            float2 m = auxNormal + nrmP;
            float ml = length(m);
            if (ml > 1e-4)
            {
                m /= ml;
                float denom = dot(m, nrmP);
                if (denom > 0.05)
                {
                    float2 mv = m * (hwEnd / denom);
                    if (inFlag < 1.5)
                    {
                        float maxLen = hwEnd * s.miterLimit;
                        float l = length(mv);
                        if (l > maxLen) mv *= maxLen / max(l, 1e-5);
                        offset = mv * sideU;
                    }
                    else
                    {
                        float cr = LineCross2(dIn, dOut);
                        float innerSign = cr > 0.0 ? 1.0 : -1.0;
                        bool isInner = abs(cr) > 1e-5 && abs(sideU - innerSign) < 0.5;
                        if (isInner) offset = mv * sideU;
                    }
                }
            }
        }
    }

    // Pad laterally so the outer half of the analytic edge ramp is not clipped.
    float2 finalP = baseP + offset + nrmP * (sideU * pad);
    float2 ndc = (finalP / s.vp) * 2.0 - 1.0;

    LineVaryings o;
    o.positionCS = float4(ndc * baseCS.w, baseCS.z, baseCS.w);
    o.color = s.color;
    o.dash = s.dash;
    o.extra = 0;
    float2 rel = finalP - s.aP;
    o.geo = float4(dot(finalP - s.aP, nrmP), dot(rel, dirP), segLenPx, hwEnd);
    o.arc = float4(arcA, arcB, abs(arcB - arcA) / max(segLenPx, 1e-5), 0.0);
    return o;
}

// Join quad at a corner. shape: 0 = bevel, 1 = round.
LineVaryings LineJoinVertex(in LineSetup s, float cornerU, float cornerV, float shape, float arc)
{
    float4 pCS = s.aCS;
    float4 prevCS = TransformObjectToHClip(s.prevW);
    float4 nextCS = TransformObjectToHClip(s.nextW);
    if (pCS.w <= 1e-4 || prevCS.w <= 1e-4 || nextCS.w <= 1e-4) return LineDegenerate();

    float2 pP = s.aP;
    float2 prevP = LineToPx(prevCS.xy / prevCS.w, s.vp);
    float2 nextP = LineToPx(nextCS.xy / nextCS.w, s.vp);
    float2 dA = pP - prevP;
    float lA = length(dA);
    float2 dB = nextP - pP;
    float lB = length(dB);
    if (lA < 1e-5 || lB < 1e-5) return LineDegenerate();
    dA /= lA;
    dB /= lB;
    float crossZ = LineCross2(dA, dB);
    if (abs(crossZ) < 1e-5) return LineDegenerate();

    float2 nA = float2(-dA.y, dA.x);
    float2 nB = float2(-dB.y, dB.x);
    // Outer side of the turn.
    float2 a = crossZ > 0.0 ? -nA : nA;
    float2 b = crossZ > 0.0 ? -nB : nB;
    float c = sqrt(saturate((1.0 + dot(a, b)) * 0.5));
    c = max(c, 0.02);
    float sn = sqrt(saturate(1.0 - c * c));
    float2 mOut = a + b;
    float ml = length(mOut);
    if (ml < 1e-4) return LineDegenerate();
    mOut /= ml;
    float2 bOut = float2(-mOut.y, mOut.x);

    float hwPx = LineHalfWidthPx(s.aW, s.halfWidth, s.widthMode, pP, s.vp);
    const float pad = 1.0;
    // shape: 0 = bevel, 1 = round, 2 = miter
    float uMax = shape > 1.5 ? hwPx / c : (shape > 0.5 ? hwPx : hwPx * c);
    // The widest point of every join fill is a chord end at (hw*c, +-hw*sn). Sizing v from
    // uMax left the bevel chord ends outside the quad (1 px holes at the outer corners).
    float vMax = hwPx * sn;
    uMax += pad;
    vMax += pad;
    float u = -pad + cornerU * (uMax + pad);
    float v = cornerV * vMax;
    float2 finalP = pP + mOut * u + bOut * v;
    float2 ndc = (finalP / s.vp) * 2.0 - 1.0;

    LineVaryings o;
    o.positionCS = float4(ndc * pCS.w, pCS.z, pCS.w);
    o.color = s.color;
    o.dash = s.dash;
    o.geo = float4(u, v, hwPx, shape);
    o.extra = float4(sn, c, 0, 0);

    float arcVal = arc;
    float screenDist = lA;
    float worldDist = distance(s.aW, s.prevW);
    float aa;
    if (s.dash.w > 0.5 && s.dash.w < 1.5)
    {
        if (!s.arcInScreen) arcVal *= screenDist / max(worldDist, 1e-5);
        aa = 1.0;
    }
    else aa = worldDist / max(screenDist, 1e-5);
    o.arc = float4(arcVal, 0.0, aa, 1.0);
    return o;
}

// Cap quad at an open end. mode: 1 = square, 2 = round.
LineVaryings LineCapVertex(in LineSetup s, float cornerU, float cornerV, float mode, float arc)
{
    float4 pCS = s.aCS;
    float4 oCS = s.bCS;
    if (pCS.w <= 1e-4 || oCS.w <= 1e-4) return LineDegenerate();
    float2 pP = s.aP;
    float2 oP = s.bP;
    float2 outDir = pP - oP;
    float sLen = length(outDir);
    if (sLen < 1e-5) return LineDegenerate();
    outDir /= sLen;
    float2 nrm = float2(-outDir.y, outDir.x);

    float hwPx = LineHalfWidthPx(s.aW, s.halfWidth, s.widthMode, pP, s.vp);
    float worldDist = distance(s.aW, s.bW);

    const float pad = 1.0;
    float u = cornerU * (hwPx + pad);
    float v = cornerV * (hwPx + pad);
    float2 finalP = pP + outDir * u + nrm * v;
    float2 ndc = (finalP / s.vp) * 2.0 - 1.0;

    LineVaryings o;
    o.positionCS = float4(ndc * pCS.w, pCS.z, pCS.w);
    o.color = s.color;
    o.dash = s.dash;
    o.geo = float4(u, v, hwPx, mode);
    o.extra = 0;

    float arcVal = arc;
    float aa;
    if (s.dash.w > 0.5 && s.dash.w < 1.5)
    {
        if (!s.arcInScreen) arcVal *= sLen / max(worldDist, 1e-5);
        aa = 1.0;
    }
    else aa = worldDist / max(sLen, 1e-5);
    o.arc = float4(arcVal, 0.0, aa, 2.0);
    return o;
}

half4 LineFragment(LineVaryings i, float premultiply, float4 colorTint) : SV_Target
{
    float primType = i.arc.w;
    float coverage;
    float dashArc = 0.0;
    float dashAA = 1.0;

    if (primType < 0.5)
    {
        // Body: lateral analytic AA (two-edge so sub-pixel widths keep coverage); arc clamps at
        // endpoints so miter corners lock to the corner arc.
        float lat = i.geo.x;
        float hw = max(i.geo.w, 1e-4);
        coverage = LineStripAA(lat, hw * 2.0);
        float segLen = max(i.geo.z, 1e-5);
        float along = i.geo.y;
        dashArc = lerp(i.arc.x, i.arc.y, saturate(along / segLen));
        dashAA = i.arc.z;
    }
    else if (primType < 1.5)
    {
        // Join piece local frame: u = along outer bisector, v = across. Hard-clip the wedge
        // (shared with the body offset edges), AA only the outer bevel chord / round arc.
        float2 q = i.geo.xy;
        float hw = max(i.geo.z, 1e-4);
        float shape = i.geo.w;
        float sn = i.extra.x;
        float c = max(i.extra.y, 1e-3);
        if (sn * q.x - c * abs(q.y) < 0.0) discard;
        float dOuter;
        if (shape > 1.5)
        {
            // The miter fill is interior to the spike: fill it hard so the AA seam between the
            // body halves is solid, and let the body's own AA define the silhouette (a soft
            // fill edge would overwrite that AA with lower coverage and widen the tip).
            if (q.x * c + abs(q.y) * sn - hw >= 0.0) discard;
            coverage = 1.0;
        }
        else
        {
            dOuter = shape > 0.5 ? length(q) - hw : q.x - hw * c; // round arc / bevel chord
            coverage = saturate(0.5 - dOuter);
        }
        dashArc = i.arc.x;
        dashAA = i.arc.z;
    }
    else
    {
        // Cap piece local frame: u = outward from endpoint, v = across. Hard-clip at the
        // endpoint plane, AA the outer edges.
        float2 q = i.geo.xy;
        float hw = max(i.geo.z, 1e-4);
        float mode = i.geo.w;
        if (q.x < 0.0) discard;
        float dOuter = mode > 1.5 ? length(float2(q.x, q.y)) - hw : max(q.x - hw, abs(q.y) - hw);
        coverage = saturate(0.5 - dOuter);
        dashArc = i.arc.x;
        dashAA = i.arc.z;
    }

    #ifdef _LINE_DASHED
    coverage *= LineComputeDashAlpha(dashArc, i.dash, dashAA);
    #endif

    if (coverage <= 0.001) discard;
    float4 color = LinePremultiply(i.color * colorTint, premultiply);
    return half4(color.rgb * coverage, color.a * coverage);
}

#endif
