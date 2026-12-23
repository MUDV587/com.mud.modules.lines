Shader "MUD/Lines/LineVertexExpansionURP"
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
            Name "LineVertexExpansion"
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
                float3 positionOS : POSITION;   // body: endpoint A; join: corner point; cap: endpoint
                float3 normalOS : NORMAL;       // body: endpoint B; cap: other endpoint; join: unused
                float4 color : COLOR;
                float4 uv : TEXCOORD0;          // body: x=side(-1/0/1), y=endpoint(0/1); piece: x=cornerU(0/1), y=cornerV(-1/1); z=halfWidth, w=widthMode
                float4 uv1 : TEXCOORD1;         // x=arcA(or corner arc), y=arcB, z=dashLen, w=gapLen
                float4 uv2 : TEXCOORD2;         // x=dashOffset, y=dashSpace, z=miterLimit
                float4 uv3 : TEXCOORD3;         // prev.xyz, hasPrev
                float4 uv4 : TEXCOORD4;         // next.xyz, hasNext
                float4 uv5 : TEXCOORD5;         // x=styleIndex, y=arcInScreen, z=flag(miter/shape/capMode), w=primType(0 body,1 join,2 cap)
            };

            LineVaryings vert(Attributes input)
            {
                LineSetup s = (LineSetup)0;
                s.vp = LineViewport(_ViewportSize);
                s.color = input.color;
                s.dash = float4(input.uv1.z, input.uv1.w, input.uv2.x, input.uv2.y);
                s.miterLimit = max(input.uv2.z, 1.0);
                s.halfWidth = max(input.uv.z, 0.0001);
                s.widthMode = input.uv.w;
                s.arcInScreen = input.uv5.y > 0.5;
                if (_UseStyleTable > 0.5)
                {
                    uint si = (uint)round(input.uv5.x);
                    GpuStyle st = _StyleTable[si];
                    s.color = st.color;
                    s.halfWidth = max(st.width * 0.5, 0.0001);
                    s.widthMode = st.widthMode;
                    s.dash = st.dash;
                    s.miterLimit = max(st.miterLimit, 1.0);
                }

                s.aCS = TransformObjectToHClip(input.positionOS);
                s.bCS = TransformObjectToHClip(input.normalOS);
                s.aW = TransformObjectToWorld(input.positionOS);
                s.bW = TransformObjectToWorld(input.normalOS);
                s.prevW = input.uv3.xyz;
                s.nextW = input.uv4.xyz;

                float primType = input.uv5.w;
                float inFlag = input.uv5.z;

                if (primType < 0.5)
                {
                    float arcA = input.uv1.x;
                    float arcB = input.uv1.y;
                    bool clippedA, clippedB;
                    if (!LineClipBody(s, arcA, arcB, clippedA, clippedB)) return LineDegenerate();
                    bool auxIsPrev = input.uv.y < 0.5;
                    bool nearOk = auxIsPrev ? !clippedA : !clippedB;
                    float4 auxCS = TransformObjectToHClip(auxIsPrev ? input.uv3.xyz : input.uv4.xyz);

                    float arcAOut = arcA, arcBOut = arcB;
                    if (s.dash.w > 0.5 && s.dash.w < 1.5 && !s.arcInScreen)
                    {
                        float segWorld = max(arcB - arcA, 1e-5);
                        float scale = length(s.bP - s.aP) / segWorld;
                        arcAOut *= scale;
                        arcBOut *= scale;
                    }
                    return LineBodyVertex(s, input.uv.x, input.uv.y, inFlag, nearOk, auxCS, auxIsPrev, arcAOut, arcBOut);
                }

                s.aP = LineToPx(s.aCS.xy / s.aCS.w, s.vp);
                if (primType < 1.5)
                    return LineJoinVertex(s, input.uv.x, input.uv.y, inFlag, input.uv1.x);

                s.bP = LineToPx(s.bCS.xy / s.bCS.w, s.vp);
                return LineCapVertex(s, input.uv.x, input.uv.y, inFlag, input.uv1.x);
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
