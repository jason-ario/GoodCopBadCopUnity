Shader "GoodCopBadCop/Seraph Shell"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Cull Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        struct Attributes
        {
            float3 pos : POSITION;
            float4 tint : COLOR;
        };
        struct Varyings
        {
            float4 pos : SV_POSITION;
            float3 world : TEXCOORD0;
            float4 tint : COLOR;
            float fog : TEXCOORD1;
        };
        Varyings Vert(Attributes v)
        {
            Varyings o;
            // Deform in object space so the small crowns follow the same folds as their roots.
            float3 p = v.pos;
            float t = _Time.y * 1.6;
            float3 wave = sin(p.yzx * 3.3 + p.zxy * 1.7 + t + float3(0, 2, 4));
            p *= 1 + wave * 0.175;
            p += 0.055 * sin(5 * p.zxy - t) * dot(p, p);
            o.world = TransformObjectToWorld(p);
            o.pos = TransformWorldToHClip(o.world);
            o.tint = v.tint;
            o.fog = ComputeFogFactor(o.pos.z);
            return o;
        }
        half4 Depth(Varyings i) : SV_Target { return 0; }
        ENDHLSL
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            half4 Frag(Varyings i) : SV_Target
            {
                float3 eye = GetWorldSpaceNormalizeViewDir(i.world);
                float3 n = normalize(cross(ddy(i.world), ddx(i.world)));
                n *= dot(n, eye) < 0 ? -1 : 1;
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.world));
                half3 light = EvaluateAmbientProbeSRGB(n) + 0.13 + sun.color * sun.shadowAttenuation * saturate(dot(n, sun.direction));
                half rim = pow(1 - saturate(dot(n, eye)), 3);
                half3 col = i.tint.rgb * (light + rim * half3(0.22, 0.32, 0.31));
                return half4(MixFog(col, i.fog), 1);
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
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            Offset 1, 1
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Depth
            ENDHLSL
        }
    }
}
