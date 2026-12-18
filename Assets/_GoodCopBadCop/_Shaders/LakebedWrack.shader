Shader "GoodCopBadCop/Lakebed Wrack"
{
    Properties
    {
        [MainTexture] _BaseMap ("Plant", 2D) = "white" {}
        _Root ("Silt", Color) = (0.12,0.09,0.06,1)
        _Tip ("Dried tips", Color) = (0.52,0.41,0.27,1)
        _Cutoff ("Cutout", Range(0,1)) = 0.42
        _Drift ("Current (metres)", Range(0,1.5)) = 0.12
        _Speed ("Current speed", Range(0,2)) = 0.72
        _RibbonHeight ("Ribbon mesh height (zero for reeds)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="AlphaTest" "RenderType"="TransparentCutout" }
        Cull Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);
        CBUFFER_START(UnityPerMaterial)
            half4 _Root, _Tip;
            float _Cutoff, _Drift, _Speed, _RibbonHeight;
        CBUFFER_END
        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 positionWS : TEXCOORD2;
            float3 heightTintFog : TEXCOORD3;
            UNITY_VERTEX_OUTPUT_STEREO
        };
        Varyings Vert(Attributes input)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Varyings o = (Varyings)0;
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 p = TransformObjectToWorld(input.positionOS);
            float3 root = TransformObjectToWorld(float3(0,0,0));
            float h = saturate(input.positionOS.y * 1.15);
            float phase = dot(root.xz, float2(0.53,0.34));
            float wave = _Time.y * _Speed + phase - h * 1.8;
            // Rooted stems bend down at their tips. Nearby clumps share the current.
            float2 current = float2(sin(wave), 0.52 * cos(wave * 0.76 + h));
            current += 0.24 * sin(wave * 1.87 + p.zx * 2.3);
            float tint = 0.86 + 0.14 * sin(phase * 5.1);
            if (_RibbonHeight > 0)
            {
                // Ribbon UVs encode edge-to-edge distance and a stable phase per blade.
                h = saturate(input.positionOS.y / _RibbonHeight);
                float blade = input.uv.y * 6.283185;
                float travel = _Time.y * _Speed + phase - 4.5 * h;
                float ripple = sin(1.63 * travel + blade - h * 2.1);
                float2 bend = float2(0.38 + sin(travel) + 0.31 * ripple,
                                     0.46 * cos(travel * 0.82) + 0.27 * sin(blade + travel));
                float flex = _Drift * h * (0.35 + 0.65 * h);
                p.xz += flex * bend;
                p.y -= 0.09 * flex * dot(bend, bend);
                tint *= (0.76 + 0.22 * cos(blade)) * (1.0 - 0.46 * abs(input.uv.x - 0.5));
            }
            else
            {
                p.xz += h * h * (float2(0.13,0.04) + _Drift * current);
                p.y -= max(0, p.y - root.y) * h * h * 0.23;
            }
            o.positionWS = p;
            o.positionCS = TransformWorldToHClip(p);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.uv = input.uv;
            o.heightTintFog = float3(h, tint, ComputeFogFactor(o.positionCS.z));
            return o;
        }
        half3 Plant(Varyings i)
        {
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
            clip(c.a - _Cutoff);
            return lerp(_Root.rgb, _Tip.rgb, i.heightTintFog.x) *
                (0.42 + 1.45 * Luminance(c.rgb)) * i.heightTintFog.y;
        }
        ENDHLSL
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            half4 Frag(Varyings i) : SV_Target
            {
                half3 color = Plant(i);
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half transmission = 0.35 + 0.65 * abs(dot(normalize(i.normalWS), sun.direction));
                half3 light = SampleSH(half3(0,1,0)) + sun.color * transmission * sun.shadowAttenuation * sun.distanceAttenuation;
                return half4(MixFog(color * light, i.heightTintFog.z), 1);
            }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="DepthOnly" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Depth
            #pragma multi_compile_instancing
            half4 Depth(Varyings i) : SV_Target { Plant(i); return 0; }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="DepthNormalsOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Normals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 Normals(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                Plant(i);
                float3 n = normalize(i.normalWS) * IS_FRONT_VFACE(face, 1, -1);
                #if defined(_GBUFFER_NORMALS_OCT)
                    return half4(PackFloat2To888(saturate(PackNormalOctQuadEncode(n) * 0.5 + 0.5)), 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }
}
