Shader "MUD/Lines/LineURP"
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
        LOD 100

        Pass
        {
            Name "LinePass"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #pragma multi_compile _ _LINE_DASHED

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
                float4 color : COLOR;
                float4 uv : TEXCOORD0; // x=edgeDist(-1..1), y=arcLength, z=halfWidthPxOrWorld, w=widthMode(0=pixel,1=world)
                float4 dash : TEXCOORD1; // x=dashLen, y=gapLen, z=dashOffset, w=dashSpace(0=world,1=screen,2=style)
                float4 uv2 : TEXCOORD2; // x=styleIndex, y=arcInScreen(1=already screen-pixel arc), z=arcA, w=arcB
                float4 segA : TEXCOORD3; // segment start (world)
                float4 segB : TEXCOORD4; // segment end (world)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 color : COLOR;
                float4 uv : TEXCOORD0;
                float4 dash : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
                float4 meta : TEXCOORD3; // x=arc AA width (arc units per pixel)
                float4 geo : TEXCOORD4;  // x=alongPx, y=segLenPx, z=arcA, w=arcB
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float2 ToPx(float2 ndc, float2 vp) { return (ndc * 0.5 + 0.5) * vp; }

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS);
                output.positionCS = pos.positionCS;
                output.color = input.color;
                output.uv = input.uv;
                output.dash = input.dash;
                if (_UseStyleTable > 0.5)
                {
                    uint si = (uint)round(input.uv2.x);
                    GpuStyle st = _StyleTable[si];
                    output.color = st.color;
                    output.dash = st.dash;
                    output.uv.z = max(st.width * 0.5, 0.0001);
                    output.uv.w = st.widthMode;
                }

                // Dash cuts are perpendicular to the segment axis: derive the along-segment
                // coordinate in screen space, like the vertex expansion shader does.
                float2 vp = _ViewportSize.xy;
                if (vp.x < 1.0 || vp.y < 1.0) vp = _ScreenParams.xy;
                float4 aCS = TransformObjectToHClip(input.segA.xyz);
                float4 bCS = TransformObjectToHClip(input.segB.xyz);
                float2 aP = ToPx(aCS.xy / max(aCS.w, 1e-4), vp);
                float2 bP = ToPx(bCS.xy / max(bCS.w, 1e-4), vp);
                float2 du = bP - aP;
                float segLenPx = length(du);
                float2 dirP = segLenPx > 1e-5 ? du / segLenPx : float2(1, 0);
                float2 curP = ToPx(output.positionCS.xy / output.positionCS.w, vp);
                float along = segLenPx > 1e-5 ? dot(curP - aP, dirP) : 0.0;

                float arcA = input.uv2.z;
                float arcB = input.uv2.w;
                float worldLen = distance(input.segA.xyz, input.segB.xyz);
                bool screenDash = output.dash.w > 0.5 && output.dash.w < 1.5;
                if (screenDash)
                {
                    if (input.uv2.y < 0.5)
                    {
                        float scale = segLenPx / max(worldLen, 1e-5);
                        arcA *= scale;
                        arcB *= scale;
                    }
                    output.dash.w = 0.0; // arcs are already in pixels; frag must not convert again
                }
                float arcAA = abs(arcB - arcA) < 1e-6
                    ? (screenDash ? 1.0 : worldLen / max(segLenPx, 1e-5))
                    : abs(arcB - arcA) / max(segLenPx, 1e-5);

                output.meta = float4(arcAA, 0, 0, 0);
                output.geo = float4(along, segLenPx, arcA, arcB);
                output.screenPos = ComputeScreenPos(output.positionCS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                // Analytic AA: uv.x is normalized distance from centerline, 1 at edge
                float coverage = LineCoverage(abs(input.uv.x));

                #ifdef _LINE_DASHED
                float t = saturate(input.geo.x / max(input.geo.y, 1e-5));
                float arcLen = lerp(input.geo.z, input.geo.w, t);
                coverage *= LineComputeDashAlpha(arcLen, input.dash, max(input.meta.x, 1e-5));
                #endif

                if (coverage <= 0.001) discard;

                float4 color = LinePremultiply(input.color * _ColorTint, _PremultiplyColor);
                return half4(color.rgb * coverage, color.a * coverage);
            }
            ENDHLSL
        }
    }

    // Low-end fallback (GLES 3.0 / WebGL2): no StructuredBuffer / style table, per-vertex style only.
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        LOD 100

        Pass
        {
            Name "LinePassMinimal"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile _ _LINE_DASHED

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "LineCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float4 _ViewportSize;
            float4 _ColorTint;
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
                float4 color : COLOR;
                float4 uv : TEXCOORD0;   // x=edge, y=arcLength, z=halfWidth, w=widthMode
                float4 dash : TEXCOORD1; // x=dashLen, y=gapLen, z=offset, w=space
                float4 uv2 : TEXCOORD2;  // y=arcInScreen, z=arcA, w=arcB
                float4 segA : TEXCOORD3;
                float4 segB : TEXCOORD4;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 color : COLOR;
                float4 uv : TEXCOORD0;
                float4 dash : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
                float4 meta : TEXCOORD3;
                float4 geo : TEXCOORD4;
            };

            float2 ToPx(float2 ndc, float2 vp) { return (ndc * 0.5 + 0.5) * vp; }

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.uv = input.uv;
                output.dash = input.dash;

                float2 vp = _ViewportSize.xy;
                if (vp.x < 1.0 || vp.y < 1.0) vp = _ScreenParams.xy;
                float4 aCS = TransformObjectToHClip(input.segA.xyz);
                float4 bCS = TransformObjectToHClip(input.segB.xyz);
                float2 aP = ToPx(aCS.xy / max(aCS.w, 1e-4), vp);
                float2 bP = ToPx(bCS.xy / max(bCS.w, 1e-4), vp);
                float2 du = bP - aP;
                float segLenPx = length(du);
                float2 dirP = segLenPx > 1e-5 ? du / segLenPx : float2(1, 0);
                float2 curP = ToPx(output.positionCS.xy / output.positionCS.w, vp);
                float along = segLenPx > 1e-5 ? dot(curP - aP, dirP) : 0.0;

                float arcA = input.uv2.z;
                float arcB = input.uv2.w;
                float worldLen = distance(input.segA.xyz, input.segB.xyz);
                bool screenDash = output.dash.w > 0.5 && output.dash.w < 1.5;
                if (screenDash)
                {
                    if (input.uv2.y < 0.5)
                    {
                        float scale = segLenPx / max(worldLen, 1e-5);
                        arcA *= scale;
                        arcB *= scale;
                    }
                    output.dash.w = 0.0;
                }
                float arcAA = abs(arcB - arcA) < 1e-6
                    ? (screenDash ? 1.0 : worldLen / max(segLenPx, 1e-5))
                    : abs(arcB - arcA) / max(segLenPx, 1e-5);

                output.meta = float4(arcAA, 0, 0, 0);
                output.geo = float4(along, segLenPx, arcA, arcB);
                output.screenPos = ComputeScreenPos(output.positionCS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float coverage = LineCoverage(abs(input.uv.x));

                #ifdef _LINE_DASHED
                float t = saturate(input.geo.x / max(input.geo.y, 1e-5));
                float arcLen = lerp(input.geo.z, input.geo.w, t);
                coverage *= LineComputeDashAlpha(arcLen, input.dash, max(input.meta.x, 1e-5));
                #endif

                if (coverage <= 0.001) discard;
                float4 color = LinePremultiply(input.color * _ColorTint, _PremultiplyColor);
                return half4(color.rgb * coverage, color.a * coverage);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
