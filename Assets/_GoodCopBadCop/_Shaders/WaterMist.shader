Shader "GoodCopBadCop/WaterMist"
{
    Properties
    {
        _Noise ("Vapour noise", 2D) = "white" {}
        _Opacity ("Density", Range(0, 3)) = 1
        [PerRendererData] _SurfaceY ("Water height", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            TEXTURE2D(_Noise);
            SAMPLER(sampler_Noise);
            CBUFFER_START(UnityPerMaterial)
                half _Opacity;
                float _SurfaceY;
            CBUFFER_END
            struct Input { float3 positionOS:POSITION; half4 color:COLOR; float2 uv:TEXCOORD0; };
            struct Varyings
            {
                float4 pos:SV_POSITION;
                float2 uv:TEXCOORD0;
                half4 color:COLOR;
                float3 world:TEXCOORD1;
                float fog:TEXCOORD2;
            };
            Varyings Vert(Input v)
            {
                Varyings o;
                o.world = TransformObjectToWorld(v.positionOS);
                o.pos = TransformWorldToHClip(o.world);
                o.fog = ComputeFogFactor(o.pos.z);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }
            half4 Frag(Varyings i):SV_Target
            {
                float2 q = i.uv * 2 - 1;
                half edge = saturate(1 - dot(q,q));
                float2 drift = i.uv * .68 + i.world.xz * .049 - _Time.y * float2(.042,.07);
                half n = SAMPLE_TEXTURE2D(_Noise,sampler_Noise,drift).r;
                half fine = SAMPLE_TEXTURE2D(_Noise,sampler_Noise,drift * 2.13 + i.uv * .6 + _Time.y * .035).r;
                half wisps = .105 + .46 * smoothstep(.09,.53, n * .65 + fine * .35);
                float depth = LinearEyeDepth(SampleSceneDepth(GetNormalizedScreenSpaceUV(i.pos)),_ZBufferParams);
                half soft = smoothstep(0,1.02,i.world.y - _SurfaceY) * smoothstep(0,1.75,depth - i.pos.w);
                half fade = smoothstep(.5,3.0,i.pos.w) * (1 - smoothstep(28,46,i.pos.w));
                half3 tint = lerp(i.color.rgb,unity_FogColor.rgb,.44);
                return half4(MixFog(tint,i.fog),i.color.a * _Opacity * edge * edge * wisps * soft * fade);
            }
            ENDHLSL
        }
    }
}
