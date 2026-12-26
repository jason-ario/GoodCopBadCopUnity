Shader "Hidden/GoodCopBadCop/ActorRim"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        // Restrict the additive light to pixels written by the original opaque pass.
        ZTest Equal ZWrite Off Blend One One ColorMask RGB
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half fog : TEXCOORD2;
        };

        Varyings Vert(float3 positionOS : POSITION, float3 normalOS : NORMAL)
        {
            Varyings o;
            VertexPositionInputs pos = GetVertexPositionInputs(positionOS);
            o.positionCS = pos.positionCS;
            o.positionWS = pos.positionWS;
            o.normalWS = TransformObjectToWorldNormal(normalOS);
            o.fog = ComputeFogFactor(pos.positionCS.z);
            return o;
        }

        // Match Sketch Shader's vertex grid so its depth matches at the silhouette.
        Varyings VertSketch(float3 positionOS : POSITION, float3 normalOS : NORMAL)
        {
            Varyings o = Vert(positionOS, normalOS);
            o.positionCS.xy = floor(o.positionCS.xy / o.positionCS.w * 512 + 0.5) / 512 * o.positionCS.w;
            return o;
        }

        half4 Frag(Varyings i) : SV_Target
        {
            half3 n = normalize(i.normalWS);
            half facing = abs(dot(n, GetWorldSpaceNormalizeViewDir(i.positionWS)));
            half edge = 1.0h - smoothstep(0.04h, 0.37h, facing);
            // DrawRenderer may have no light probe in the gameplay camera.
            // Keep the sky tint, compressing the day/night range for dark uniforms.
            half3 rim = sqrt(saturate(unity_AmbientSky.rgb)) * (edge * saturate(n.y + 0.68h) * 0.054h);
            return half4(MixFogColor(rim, half3(0,0,0), i.fog), 0);
        }
        ENDHLSL

        Pass
        {
            Name "Actor"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            ENDHLSL
        }
        Pass
        {
            Name "SketchActor"
            HLSLPROGRAM
            #pragma vertex VertSketch
            #pragma fragment Frag
            #pragma multi_compile_fog
            ENDHLSL
        }
    }
}
