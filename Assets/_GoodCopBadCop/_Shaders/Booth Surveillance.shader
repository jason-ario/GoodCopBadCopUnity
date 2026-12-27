Shader "GoodCopBadCop/Booth Surveillance"
{
    Properties
    {
        _BaseMap ("Camera feed", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(float3 positionOS : POSITION, float2 uv : TEXCOORD0)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(positionOS);
                // The CRT mesh maps its height to U [0, 0.7] and its width to V.
                output.uv = float2(1 - uv.y, uv.x / 0.7);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half3 feed = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                half luma = dot(feed, half3(0.2126, 0.7152, 0.0722));
                // Lift shadows for night shifts and roll off bright daylight.
                half signal = sqrt(saturate(luma * 3 / (1 + luma * 3)));
                half scan = 0.94 + 0.06 * cos(input.uv.y * 480);
                return half4(signal * scan * half3(0.68, 1, 0.82), 1);
            }
            ENDHLSL
        }
    }
}
