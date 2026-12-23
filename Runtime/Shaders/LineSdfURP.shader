Shader "MUD/Lines/LineSdfURP"
{
    Properties
    {
        _SrcBlend("Src Blend", Float) = 1
        _DstBlend("Dst Blend", Float) = 10
        _ZWrite("ZWrite", Float) = 0
        _ZTest("ZTest", Float) = 4
        _Cull("Cull", Float) = 0
        _ViewportSize("Viewport Size", Vector) = (1920,1080,0,0)
        _ColorTint("Color Tint", Color) = (1,1,1,1)
        _PremultiplyColor("Premultiply Color", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "LineSdf"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "LineCommon.hlsl"

            StructuredBuffer<GpuStyle> _StyleTable;
            CBUFFER_START(UnityPerMaterial)
            float4 _ViewportSize;
            float4 _ColorTint;
            float _UseStyleTable;
            float _SrcBlend;
            float _DstBlend;
            float _ZWrite;
            float _ZTest;
            float _Cull;
            float _PremultiplyColor;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float4 uv : TEXCOORD0;   // x=localX, y=localY, z=halfWidth, w=widthMode
                float4 uv1 : TEXCOORD1;  // segLen (dashes are pre-split on the CPU)
                float4 uv2 : TEXCOORD2;  // dashOffset, dashSpace, styleIndex, capMode
                float4 uv3 : TEXCOORD3;  // prevA.xyz, hasPrev
                float4 uv4 : TEXCOORD4;  // prevB.xyz, hasNext
                float4 uv5 : TEXCOORD5;  // nextA.xyz, isClosed
                float4 uv6 : TEXCOORD6;  // nextB.xyz, 0
                float4 uv7 : TEXCOORD7;  // run start/end plane distance, piece type (z)
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;
                float4 uv1 : TEXCOORD1;
                float4 uv2 : TEXCOORD2;
                float4 uv3 : TEXCOORD3;
                float4 uv4 : TEXCOORD4;
                float4 uv5 : TEXCOORD7;
                float4 uv6 : TEXCOORD8;
                float4 uv7 : TEXCOORD9;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                VertexPositionInputs p = GetVertexPositionInputs(i.positionOS);
                o.positionCS = p.positionCS;
                o.uv = i.uv; o.uv1 = i.uv1; o.uv2 = i.uv2; o.uv3 = i.uv3; o.uv4 = i.uv4; o.uv5 = i.uv5; o.uv6 = i.uv6; o.uv7 = i.uv7; o.color = i.color;
                if (_UseStyleTable > 0.5)
                {
                    uint si = (uint)round(i.uv2.z);
                    GpuStyle st = _StyleTable[si];
                    o.color = st.color;
                    // uv.z already holds the camera-baked world-space half width; do not replace it with style.width.
                    o.uv.w = st.widthMode;
                    o.uv2.w = st.capMode;
                }

                // Miter join piece (uv7.z == 2): wedge between the two outer offset lines.
                if (i.uv7.z > 1.5)
                {
                    float2 vp = LineViewport(_ViewportSize);
                    float4 pCS = p.positionCS;
                    float4 prevCS = TransformObjectToHClip(i.uv3.xyz);
                    float4 nextCS = TransformObjectToHClip(i.uv4.xyz);
                    if (pCS.w > 1e-4 && prevCS.w > 1e-4 && nextCS.w > 1e-4)
                    {
                        float2 pP = LineToPx(pCS.xy / pCS.w, vp);
                        float2 prevP = LineToPx(prevCS.xy / prevCS.w, vp);
                        float2 nextP = LineToPx(nextCS.xy / nextCS.w, vp);
                        float2 dA = pP - prevP; float lA = length(dA);
                        float2 dB = nextP - pP; float lB = length(dB);
                        if (lA > 1e-5 && lB > 1e-5)
                        {
                            dA /= lA; dB /= lB;
                            float crossZ = LineCross2(dA, dB);
                            if (abs(crossZ) > 1e-5)
                            {
                                float2 nA = float2(-dA.y, dA.x);
                                float2 nB = float2(-dB.y, dB.x);
                                float2 a = crossZ > 0.0 ? -nA : nA;
                                float2 b = crossZ > 0.0 ? -nB : nB;
                                float c = max(sqrt(saturate((1.0 + dot(a, b)) * 0.5)), 0.02);
                                float sn = sqrt(saturate(1.0 - c * c));
                                float2 mOut = a + b;
                                float ml = length(mOut);
                                if (ml > 1e-4)
                                {
                                    mOut /= ml;
                                    float2 bOut = float2(-mOut.y, mOut.x);
                                    float hwPx = max(i.uv.z, 1e-4);
                                    float uMax = hwPx / c + 1.0;
                                    float vMax = (hwPx / c) * sn + 1.0;
                                    float u = -1.0 + i.uv.x * (uMax + 1.0);
                                    float v = i.uv.y * vMax;
                                    float2 finalP = pP + mOut * u + bOut * v;
                                    float2 ndc = (finalP / vp) * 2.0 - 1.0;
                                    o.positionCS = float4(ndc * pCS.w, pCS.z, pCS.w);
                                    o.uv = float4(u, v, hwPx, i.uv.w);
                                    o.uv1 = float4(sn, c, 0, 0);
                                    o.uv7 = float4(0, 0, 2, 0);
                                }
                            }
                        }
                    }
                }
                return o;
            }

            float sdSegment(float2 p, float2 a, float2 b)
            {
                float2 pa = p - a, ba = b - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-8));
                return length(pa - ba * h);
            }

            float sdSegment3(float3 p, float3 a, float3 b)
            {
                float3 pa = p - a, ba = b - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-10));
                return length(pa - ba * h);
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (i.uv7.z > 0.5 && i.uv7.z < 1.5)
                {
                    #ifdef _LINE_DASHED
                    discard;
                    #endif
                    float discHalfW = max(i.uv.z, 1e-4);
                    float discD = length(i.uv.xy * i.uv1.x) - discHalfW;
                    float discAA = max(fwidth(discD), 1e-4);
                    float discCoverage = 1.0 - smoothstep(0.0, discAA, discD);
                    if (discCoverage <= 0.001) discard;
                    float4 discCol = LinePremultiply(i.color * _ColorTint, _PremultiplyColor);
                    return half4(discCol.rgb * discCoverage, discCol.a * discCoverage);
                }
                if (i.uv7.z > 1.5)
                {
                    // Miter wedge: q = (u, v) in the join frame, (sn, c) = sin/cos of its half angle.
                    float2 q = i.uv.xy;
                    float hw = max(i.uv.z, 1e-4);
                    float sn = i.uv1.x;
                    float c = max(i.uv1.y, 1e-3);
                    if (sn * q.x - c * abs(q.y) < 0.0) discard;
                    float dOuter = q.x * c + abs(q.y) * sn - hw;
                    float mCoverage = saturate(0.5 - dOuter);
                    if (mCoverage <= 0.001) discard;
                    float4 mCol = LinePremultiply(i.color * _ColorTint, _PremultiplyColor);
                    return half4(mCol.rgb * mCoverage, mCol.a * mCoverage);
                }
                float segLen = max(i.uv1.x, 1e-5);
                float halfW = max(i.uv.z, 1e-4);
                float2 p = float2(i.uv.x * segLen, i.uv.y * halfW);
                float2 a = float2(0, 0);
                float2 b = float2(segLen, 0);

                bool hasPrev = i.uv3.w > 0.5;
                bool hasNext = i.uv4.w > 0.5;
                bool isClosed = i.uv5.w > 0.5;
                float capMode = i.uv2.w; // 0=Butt,1=Square,2=Round

                // Project the adjacent segments into THIS segment's ribbon plane (2D) so the
                // neighbor capsule uses the same metric as self. Measuring in 3D world space
                // mixed two different distance spaces and produced dents/bulges at joins.
                float3 p0 = i.uv4.xyz; // self start (world)
                float3 p1 = i.uv5.xyz; // self end (world)
                float3 dir3 = p1 - p0;
                float dirLen = length(dir3);
                float3 dir = dirLen > 1e-6 ? dir3 / dirLen : float3(1, 0, 0);
                float3 mid = (p0 + p1) * 0.5;
                // Orthographic rays are parallel to the camera forward, not to the position vector.
                float3 viewDir = unity_OrthoParams.w > 0.5 ? -UNITY_MATRIX_V[2].xyz : mid - _WorldSpaceCameraPos;
                float3 nrm = cross(dir, viewDir);
                if (dot(nrm, nrm) < 1e-10)
                {
                    float3 up = (abs(dot(dir, float3(0, 1, 0))) > 0.95) ? float3(0, 0, 1) : float3(0, 1, 0);
                    nrm = cross(dir, up);
                }
                nrm = normalize(nrm);
                float3 prevA = i.uv3.xyz; float3 prevB = i.uv4.xyz;
                float3 nextA = i.uv5.xyz; float3 nextB = i.uv6.xyz;
                float2 prevA2 = float2(dot(prevA - p0, dir), dot(prevA - p0, nrm));
                float2 prevB2 = float2(dot(prevB - p0, dir), dot(prevB - p0, nrm));
                float2 nextA2 = float2(dot(nextA - p0, dir), dot(nextA - p0, nrm));
                float2 nextB2 = float2(dot(nextB - p0, dir), dot(nextB - p0, nrm));
                float dSelf = sdSegment(p, a, b);
                // Only let adjacent capsules influence the join region near the segment ends.
                float dPrev = (hasPrev && (i.uv.x * segLen) < halfW * 1.0) ? sdSegment(p, prevA2, prevB2) : 1e9;
                float dNext = (hasNext && (i.uv.x * segLen) > segLen - halfW * 1.0) ? sdSegment(p, nextA2, nextB2) : 1e9;
                float dMin = min(dSelf, min(dPrev, dNext));

                // Convert centerline distance to signed edge distance, then apply open-end caps.
                float d = dMin - halfW;
                if (!isClosed)
                {
                    if (!hasPrev)
                    {
                        if (capMode < 0.5) // Butt: clip against the start plane x >= 0.
                            d = max(d, -p.x);
                        else if (capMode < 1.5) // Square: union with the corner box extending halfW before x = 0.
                        {
                            float box = max(abs(p.x + halfW * 0.5) - halfW * 0.5, abs(p.y) - halfW);
                            d = min(d, box);
                        }
                        // Round: capsule end is already round.
                    }
                    if (!hasNext)
                    {
                        if (capMode < 0.5) // Butt: clip against the end plane x <= segLen.
                            d = max(d, p.x - segLen);
                        else if (capMode < 1.5) // Square: corner box extending halfW past x = segLen.
                        {
                            float box = max(abs(p.x - segLen - halfW * 0.5) - halfW * 0.5, abs(p.y) - halfW);
                            d = min(d, box);
                        }
                    }
                }

                // Run boundary planes: every quad of the run carries these distances, so no
                // segment's capsule union can leak past the dash cut. Round/Square caps move
                // the cut outwards by halfW (the capsule end / corner box is bounded by it).
                float capExt = capMode < 0.5 ? 0.0 : halfW;
                d = max(d, -(i.uv7.x + capExt));
                d = max(d, -(i.uv7.y + capExt));

                // Exact 1px AA ramp from the backend's world-per-pixel. fwidth of the distance
                // field is noisy where the closest segment switches or the field is clamped.
                float pxPerWorld = max(i.uv6.w, 1e-4);
                float coverage = saturate(0.5 - d * pxPerWorld);

                if (coverage <= 0.001) discard;
                float4 col = LinePremultiply(i.color * _ColorTint, _PremultiplyColor);
                return half4(col.rgb * coverage, col.a * coverage);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
