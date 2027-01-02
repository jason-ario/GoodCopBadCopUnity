Shader "GoodCopBadCop/Operator Tissue"
{
    Properties
    {
        _BaseMap ("Albedo", 2D) = "white" {}
        _BaseColor ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Float) = 0
        _Cull ("Cull", Float) = 2
        _Gloss ("Moisture", Range(0,1)) = .85
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Tissue"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _Cutoff, _Cull, _Gloss;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                half3 normalOS : NORMAL;
                half4 color : COLOR;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 tissue : COLOR;
                half fog : TEXCOORD2;
            };
            Varyings vert(Attributes v)
            {
                Varyings o;
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS);
                o.positionCS = pos.positionCS;
                o.world = pos.positionWS;
                o.normal = TransformObjectToWorldNormal(v.normalOS);
                o.tissue = v.color;
                o.fog = ComputeFogFactor(pos.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normal);
                half3 v = GetWorldSpaceNormalizeViewDir(i.world);
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.world));
                half3 base = SRGBToLinear(i.tissue.rgb) * _BaseColor.rgb;
                half3 ambient = SampleSH(n);
                half3 incident = sun.color * sun.shadowAttenuation;
                // Broad, warm scattering under the translucent sheath. The studio
                // practical is very dim so preserve the silhouette in shadow.
                half3 key = normalize(v + half3(-.52h,.84h,.04h));
                half wrap = saturate(.26h + .74h * dot(n,key));
                half rim = pow(1 - saturate(dot(n,v)), 3);
                half3 diffuse = half3(.27h,.18h,.17h) + ambient * .62h +
                    .68h * wrap + incident * saturate(.18h + dot(n,sun.direction)) * .56h;
                half gloss = i.tissue.a * _Gloss;
                half spec = pow(saturate(dot(n,normalize(v + key))), 53) * .29h;
                spec += pow(saturate(dot(n,normalize(v + sun.direction))), 38) * .24h * saturate(incident.r);
                half3 color = base * diffuse + gloss * (spec * half3(1,.85h,.74h) + rim * half3(.17h,.074h,.058h));
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
    }
}
