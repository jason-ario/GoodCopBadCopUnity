Shader "GoodCopBadCop/Environment/Mine Cable"
{
    Properties
    {
        _MainTex ("Insulation", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _WindDirection ("Wind direction", Vector) = (1,0,0.5,0)
        _WindSpeed ("Wind speed", Float) = 0.69
        _WindAmplitude ("Sway", Range(0,1)) = 0.08
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _Color;
                float4 _WindDirection;
                float _WindSpeed;
                float _WindAmplitude;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float fog : TEXCOORD2;
            };

            Varyings Vert(float3 positionOS : POSITION, float3 normalOS : NORMAL,
                          float2 uv : TEXCOORD0, float4 color : COLOR)
            {
                // CableGenerator stores sway weight in red and phase in green.
                float time = _Time.y * _WindSpeed;
                float wave = sin(time + TWO_PI * color.g) + 0.35 * sin(time * 0.23 + 3.1 * color.g);
                positionOS += TransformWorldToObjectDir(_WindDirection.xyz) * (wave * _WindAmplitude * color.r);
                Varyings o;
                o.positionCS = TransformObjectToHClip(positionOS);
                o.normalWS = TransformObjectToWorldNormal(normalOS);
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 normal = normalize(i.normalWS);
                Light sun = GetMainLight();
                half3 light = SampleSH(normal) + sun.color * saturate(dot(normal, sun.direction));
                half3 albedo = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb * _Color.rgb;
                return half4(MixFog(albedo * light, i.fog), 1);
            }
            ENDHLSL
        }
    }
}
