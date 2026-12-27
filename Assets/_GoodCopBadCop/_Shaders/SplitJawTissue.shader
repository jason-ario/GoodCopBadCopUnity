Shader "Good Cop Bad Cop/Split Jaw Tissue"
{
    Properties
    {
        [HideInInspector] _BaseMap ("Surface", 2D) = "white" {}
        [HideInInspector] _BaseColor ("Color", Color) = (1,1,1,1)
        [HideInInspector] _Cull ("Cull", Float) = 0
        [HideInInspector] _ZWrite ("Depth", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "SplitJaw"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            struct Surface
            {
                float4 positionCS : SV_POSITION;
                float4 worldAndFog : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 tint : COLOR0;
            };

            Surface Vert(float4 positionOS : POSITION, float3 normalOS : NORMAL, half4 color : COLOR)
            {
                Surface o;
                VertexPositionInputs p = GetVertexPositionInputs(positionOS.xyz);
                o.positionCS = p.positionCS;
                o.worldAndFog = float4(p.positionWS, ComputeFogFactor(p.positionCS.z));
                o.normal = TransformObjectToWorldNormal(normalOS);
                o.tint = color;
                return o;
            }

            half3 Illuminate(Light light, half3 n, half3 eye, half4 tint)
            {
                half diffuse = saturate(.44h + .56h * dot(n, light.direction));
                half shine = pow(saturate(dot(n, SafeNormalize(eye + light.direction))), 42.h);
                return (tint.rgb * diffuse + .15h * tint.a * shine)
                    * light.color * light.distanceAttenuation * light.shadowAttenuation;
            }

            half4 Frag(Surface i) : SV_Target
            {
                float3 p = i.worldAndFog.xyz;
                half3 eye = GetWorldSpaceNormalizeViewDir(p);
                half3 n = normalize(i.normal);
                if (dot(n, eye) < 0) n = -n;
                // Alpha stores moisture. Only the recesses are matte.
                half4 tint = half4(SRGBToLinear(i.tint.rgb), i.tint.a);
                half3 color = tint.rgb * (.12h + .47h * max(SampleSH(n), 0));
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadow = ComputeScreenPos(TransformWorldToHClip(p));
                #else
                    float4 shadow = TransformWorldToShadowCoord(p);
                #endif
                color += .62h * Illuminate(GetMainLight(shadow), n, eye, tint);
                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = p;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                    uint count = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(count)
                        Light lamp = GetAdditionalLight(lightIndex, p);
                        color += .54h * Illuminate(lamp, n, eye, tint);
                    LIGHT_LOOP_END
                #endif
                return half4(MixFog(color, i.worldAndFog.w), 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
