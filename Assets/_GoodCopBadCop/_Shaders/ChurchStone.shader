Shader "GoodCopBadCop/Weathered Church"
{
    Properties
    {
        [MainTexture] _BaseMap ("Surface", 2D) = "white" {}
        [MainColor] _BaseColor ("Tint", Color) = (1,1,1,1)
        _Weather ("Lichen and runoff", 2D) = "gray" {}
        _MossColor ("Damp stone", Color) = (0.25,0.29,0.18,1)
        _Weathering ("Weathering", Range(0,1)) = 0.7
        [HideInInspector] _Cull ("Cull", Float) = 0
        [HideInInspector] _ZWrite ("Write depth", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            // Some faces in the imported shell wind inward.
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_Weather);
            SAMPLER(sampler_Weather);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor, _MossColor;
                half _Weathering;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half fog : TEXCOORD3;
            };

            Varyings Vert(float3 position : POSITION, float3 normal : NORMAL, float2 uv : TEXCOORD0)
            {
                Varyings o;
                o.world = TransformObjectToWorld(position);
                o.positionCS = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(normal);
                o.uv = TRANSFORM_TEX(uv, _BaseMap);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                half3 n = normalize(i.normal) * IS_FRONT_VFACE(face, 1, -1);
                float3 p = i.world - TransformObjectToWorld(float3(0,0,0));
                // Long rain streaks on walls, broader mottling on horizontal surfaces.
                float2 planar = abs(n.x) > abs(n.z) ? p.zy : p.xy;
                float2 uv = abs(n.y) > 0.65 ? p.xz : planar * float2(1.0, 0.28);
                half streak = SAMPLE_TEXTURE2D(_Weather, sampler_Weather, uv * 0.23).r;
                half fleck = SAMPLE_TEXTURE2D(_Weather, sampler_Weather, (planar + p.xz * 0.6) * 0.61).g;
                half damp = 1 - smoothstep(0.15, 3.8, p.y);
                half stain = saturate(streak * 3 + fleck * 2);
                half3 base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
                half moss = smoothstep(0.34, 0.86, stain + damp * 0.4 + saturate(n.y) * 0.12);
                half3 aged = lerp(base * (0.53 + stain * 0.65), _MossColor.rgb * (0.35 + fleck * 3), moss * 0.68);
                InputData input = (InputData)0;
                input.positionWS = i.world;
                input.positionCS = i.positionCS;
                input.normalWS = n;
                input.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.world);
                input.shadowCoord = TransformWorldToShadowCoord(i.world);
                input.bakedGI = SampleSH(n);
                input.shadowMask = 1;
                input.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                input.fogCoord = i.fog;
                #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                    input.vertexLighting = VertexLighting(i.world, n);
                #endif
                SurfaceData surface = (SurfaceData)0;
                surface.albedo = lerp(base, aged * (1 - damp * 0.35), _Weathering);
                surface.alpha = surface.occlusion = 1;
                half3 lit = UniversalFragmentBlinnPhong(input, surface).rgb;
                return half4(MixFog(lit, i.fog), 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
    }
}
