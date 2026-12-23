Shader "MUD/Lines/LineIdURP"
{
    Properties
    {
        _PickIdColor("Pick Id Color", Color) = (0,0,0,0)
        _ZTest("ZTest", Float) = 4
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Opaque" }
        Pass
        {
            Name "LineId"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend Off ZWrite On ZTest [_ZTest] Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float4 _PickIdColor; // encoded objectId
            float _ZTest;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Varyings vert(Attributes i)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.positionCS = TransformObjectToHClip(i.positionOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                return half4(_PickIdColor);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
