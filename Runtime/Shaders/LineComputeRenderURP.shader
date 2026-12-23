Shader "MUD/Lines/LineComputeRenderURP"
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
            Name "LineComputeRender"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile _ _LINE_DASHED

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "LineExpansion.hlsl"

            struct GpuSegment
            {
                float3 a; float arcFlag;     // arcs already in screen pixels when > 0.5
                float3 b; float styleIndex;
                float4 color;
                float4 params;   // halfW,widthMode,arcA,arcB
                float4 dash;
                float4 extra0;   // prev.xyz, joinModeAtA (0 none,1 miter,2 bevel,3 round)
                float4 extra1;   // next.xyz, joinModeAtB
                float4 extra2;   // capMode,hasPrev,hasNext,isClosed
            };

            StructuredBuffer<GpuSegment> _Segments;
            StructuredBuffer<uint> _VisibleIndices;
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

            // Six vertices per quad: (0,1,2) + (0,2,3).
            int CornerOf(int k) { return k < 3 ? k : (k == 3 ? 0 : k - 2); }
            float CornerU(int corner) { return corner >= 2 ? 1.0 : 0.0; }
            float CornerV(int corner) { return (corner == 0 || corner == 3) ? -1.0 : 1.0; }
            float JoinFlag(int mode) { return mode == 1 ? 1.0 : (mode >= 2 ? 2.0 : 0.0); }

            // Slot layout must mirror ComputeLineBackend.VertexCountFor.
            LineVaryings vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                uint segIdx = _VisibleIndices[instanceID];
                GpuSegment seg = _Segments[segIdx];

                LineSetup s = (LineSetup)0;
                s.vp = LineViewport(_ViewportSize);
                s.color = seg.color;
                s.dash = seg.dash;
                s.miterLimit = 4.0;
                s.halfWidth = max(seg.params.x, 0.0001);
                s.widthMode = seg.params.y;
                s.arcInScreen = seg.arcFlag > 0.5;
                int capInt = (int)round(seg.extra2.x);
                if (_UseStyleTable > 0.5)
                {
                    uint si = (uint)round(seg.styleIndex);
                    GpuStyle st = _StyleTable[si];
                    s.color = st.color;
                    s.dash = st.dash;
                    s.halfWidth = max(st.width * 0.5, 0.0001);
                    s.widthMode = st.widthMode;
                    s.miterLimit = max(st.miterLimit, 1.0);
                    capInt = (int)round(st.capMode);
                }

                bool hasPrev = seg.extra2.y > 0.5;
                bool hasNext = seg.extra2.z > 0.5;
                bool isClosed = seg.extra2.w > 0.5;
                int modeA = (int)round(seg.extra0.w);
                int modeB = (int)round(seg.extra1.w);

                s.aCS = TransformWorldToHClip(seg.a);
                s.bCS = TransformWorldToHClip(seg.b);
                s.aW = seg.a;
                s.bW = seg.b;
                float arcA = seg.params.z;
                float arcB = seg.params.w;
                bool clippedA, clippedB;
                if (!LineClipBody(s, arcA, arcB, clippedA, clippedB)) return LineDegenerate();

                int bodyCount = (modeA >= 2 || modeB >= 2) ? 12 : 6;
                int joinACount = hasPrev && modeA >= 1 ? 6 : 0;
                int capACount = !hasPrev && !isClosed && capInt != 0 ? 6 : 0;
                int joinBCount = hasNext && modeB >= 1 ? 6 : 0;
                int capBCount = !hasNext && !isClosed && capInt != 0 ? 6 : 0;

                int vid = (int)vertexID;
                if (vid >= bodyCount + joinACount + capACount + joinBCount + capBCount) return LineDegenerate();

                if (vid < bodyCount)
                {
                    float sideU, t;
                    if (bodyCount == 6)
                    {
                        int corner = CornerOf(vid);
                        sideU = corner == 0 || corner == 3 ? -1.0 : 1.0;
                        t = corner < 2 ? 0.0 : 1.0;
                    }
                    else
                    {
                        int half = vid < 6 ? 0 : 1;
                        int corner = CornerOf(vid - half * 6);
                        sideU = corner == 0 || corner == 3 ? 0.0 : (half == 0 ? 1.0 : -1.0);
                        t = corner < 2 ? 0.0 : 1.0;
                    }
                    bool nearOk = t < 0.5 ? !clippedA : !clippedB;
                    float4 auxCS = t < 0.5 ? TransformWorldToHClip(seg.extra0.xyz) : TransformWorldToHClip(seg.extra1.xyz);
                    float inFlag = t < 0.5 ? JoinFlag(modeA) : JoinFlag(modeB);

                    float arcAOut = arcA, arcBOut = arcB;
                    if (s.dash.w > 0.5 && s.dash.w < 1.5 && !s.arcInScreen)
                    {
                        float segWorld = max(arcB - arcA, 1e-5);
                        float scale = length(s.bP - s.aP) / segWorld;
                        arcAOut *= scale;
                        arcBOut *= scale;
                    }
                    return LineBodyVertex(s, sideU, t, inFlag, nearOk, auxCS, t < 0.5, arcAOut, arcBOut);
                }
                vid -= bodyCount;

                if (joinACount > 0)
                {
                    if (vid < 6)
                    {
                        if (clippedA) return LineDegenerate();
                        int corner = CornerOf(vid);
                        s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
                        s.prevW = seg.extra0.xyz;
                        s.nextW = seg.b;
                        return LineJoinVertex(s, CornerU(corner), CornerV(corner), modeA == 3 ? 1.0 : (modeA == 1 ? 2.0 : 0.0), seg.params.z);
                    }
                    vid -= 6;
                }
                if (capACount > 0)
                {
                    if (vid < 6)
                    {
                        if (clippedA) return LineDegenerate();
                        int corner = CornerOf(vid);
                        s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
                        s.bP = LineToPx(s.bCS.xy / s.bCS.w, s.vp);
                        return LineCapVertex(s, CornerU(corner), CornerV(corner), capInt, seg.params.z);
                    }
                    vid -= 6;
                }
                if (joinBCount > 0)
                {
                    if (vid < 6)
                    {
                        if (clippedB) return LineDegenerate();
                        int corner = CornerOf(vid);
                        s.aCS = s.bCS;
                        s.aW = seg.b; // the joint's world position: LineHalfWidthPx measures from here
                        s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
                        s.prevW = seg.a;
                        s.nextW = seg.extra1.xyz;
                        return LineJoinVertex(s, CornerU(corner), CornerV(corner), modeB == 3 ? 1.0 : (modeB == 1 ? 2.0 : 0.0), seg.params.w);
                    }
                    vid -= 6;
                }
                if (capBCount > 0)
                {
                    if (vid < 6)
                    {
                        if (clippedB) return LineDegenerate();
                        int corner = CornerOf(vid);
                        float4 aCS = s.aCS, bCS = s.bCS;
                        float3 aW = s.aW, bW = s.bW;
                        s.aCS = bCS;
                        s.bCS = aCS;
                        s.aW = bW;
                        s.bW = aW;
                        s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
                        s.bP = LineToPx(s.bCS.xy / s.bCS.w, s.vp);
                        return LineCapVertex(s, CornerU(corner), CornerV(corner), capInt, seg.params.w);
                    }
                }
                return LineDegenerate();
            }

            half4 frag(LineVaryings input) : SV_Target
            {
                return LineFragment(input, _PremultiplyColor, _ColorTint);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
