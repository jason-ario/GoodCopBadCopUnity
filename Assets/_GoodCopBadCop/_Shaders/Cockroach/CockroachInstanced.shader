// Procedurally-instanced cockroach for the GPU swarm (CockroachSwarmRenderer).
// Every instance is read from _RoachInstances by SV_InstanceID; the walk cycle (alternating tripod
// gait), antenna sway, body bob and death curl/twitch are all animated here in the vertex stage.
Shader "GoodCopBadCop/CockroachInstanced"
{
    Properties
    {
        [NoScaleOffset] _Splatter ("Ground splatter", 2D) = "black" {}
        _BaseColor ("Base Color", Color) = (0.28, 0.14, 0.07, 1)
        _TintVariation ("Tint Variation", Range(0, 1)) = 0.35
        _BurntColor ("Burnt Color", Color) = (0.03, 0.025, 0.02, 1)
        _Smoothness ("Smoothness", Range(0, 1)) = 0.72
        _SpecColor ("Specular Color", Color) = (0.35, 0.3, 0.25, 1)
        _LegSwing ("Leg Swing (rad)", Range(0, 1.2)) = 0.45
        _LegLift ("Leg Lift", Range(0, 0.3)) = 0.09
        _BodyBob ("Body Bob", Range(0, 0.05)) = 0.012
        _AntennaSpeed ("Antenna Speed", Range(0, 20)) = 6
        _AntennaSwing ("Antenna Swing (rad)", Range(0, 1)) = 0.35
        _DeathCurl ("Death Leg Curl (rad)", Range(0, 2.5)) = 1.5
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _TintVariation;
            half4 _BurntColor;
            half _Smoothness;
            half4 _SpecColor;
            float _LegSwing;
            float _LegLift;
            float _BodyBob;
            float _AntennaSpeed;
            float _AntennaSwing;
            float _DeathCurl;
        CBUFFER_END

        TEXTURE2D(_Splatter);
        SAMPLER(sampler_Splatter);

        struct RoachInstance
        {
            float4 positionScale;
            float4 forwardPhase;
            float4 upDeath;
            float4 misc;
        };

        StructuredBuffer<RoachInstance> _RoachInstances;

        struct RoachAttributes
        {
            float4 positionOS : POSITION;
            float3 normalOS   : NORMAL;
            float4 color      : COLOR;
            float4 uv0        : TEXCOORD0;
            float4 uv1        : TEXCOORD1;
            uint instanceID   : SV_InstanceID;
        };

        float3 RotateY(float3 v, float a)
        {
            float s, c; sincos(a, s, c);
            return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
        }

        float3 RotateZ(float3 v, float a)
        {
            float s, c; sincos(a, s, c);
            return float3(v.x * c - v.y * s, v.x * s + v.y * c, v.z);
        }

        float3 RotateX(float3 v, float a)
        {
            float s, c; sincos(a, s, c);
            return float3(v.x, v.y * c - v.z * s, v.y * s + v.z * c);
        }

        void AnimateRoach(inout float3 p, inout float3 n, float4 uv0, float3 pivot, RoachInstance inst)
        {
            float part = uv0.x;
            float w = uv0.y;
            float side = uv0.z;
            float phase = inst.forwardPhase.w;
            float death = inst.upDeath.w;
            float alive = 1.0 - death;

            if (part > 0.5 && part < 2.5)
            {
                // Alternating tripod gait: tripod B runs half a cycle behind tripod A.
                float ph = phase + (part > 1.5 ? PI : 0.0) + uv0.w * 0.35;
                float swing = sin(ph) * _LegSwing * alive;
                float lift = max(0.0, cos(ph)) * _LegLift * w * alive;

                // Dead: legs fold up over the belly and twitch, decaying over time.
                float twitch = death * sin(_Time.y * 34.0 + uv0.w * 2.3 + inst.misc.z * 40.0 + side) * 0.35 * (1.0 - inst.misc.w);
                float curl = death * _DeathCurl + twitch;

                float3 o = p - pivot;
                float3 on = n;
                o = RotateY(o, -swing * side);
                on = RotateY(on, -swing * side);
                o = RotateZ(o, -curl * side);
                on = RotateZ(on, -curl * side);
                o.y += lift;
                p = pivot + o;
                n = on;
            }
            else if (part > 2.5)
            {
                float t = _Time.y * _AntennaSpeed + inst.misc.z * 31.0 + side * 1.7;
                float a = (sin(t) * _AntennaSwing + sin(t * 2.3) * _AntennaSwing * 0.4) * w;
                float3 o = p - pivot;
                o = RotateY(o, a * side * (0.4 + alive));
                o = RotateX(o, -cos(t * 0.8) * 0.25 * w - death * 0.6);
                n = RotateY(n, a * side);
                p = pivot + o;
            }
            else
            {
                p.y += sin(phase * 2.0) * _BodyBob * alive;
                p.x += sin(phase) * _BodyBob * 0.6 * alive * (p.z * 0.5);
            }
        }

        float3 StainUV(RoachAttributes v)
        {
            return float3(v.positionOS.xz / 1.7 + .5, v.uv0.x);
        }

        void ClipStain(float3 uv)
        {
            if (uv.z > 3.5)
                clip(SAMPLE_TEXTURE2D(_Splatter, sampler_Splatter, uv.xy).a - .28);
        }

        void RoachToWorld(RoachAttributes v, out float3 positionWS, out float3 normalWS, out RoachInstance inst)
        {
            inst = _RoachInstances[v.instanceID];
            float3 p = v.positionOS.xyz;
            float3 n = v.normalOS;
            float squash = smoothstep(0.0, 1.0, inst.upDeath.w);
            if (v.uv0.x > 3.5)
            {
                p.xz *= float2(0.8, 1.13) * squash;
                p = RotateY(p, inst.misc.z * 6.283185);
                p.y = 0.006 * squash;
            }
            else
            {
                AnimateRoach(p, n, v.uv0, v.uv1.xyz, inst);
                p.y = lerp(p.y, max(0.0, p.y) * 0.14 + 0.012, squash);
                p.xz *= 1.0 + 0.22 * squash;
            }

            float3 up = normalize(inst.upDeath.xyz);
            float3 fwd = inst.forwardPhase.xyz;
            float3 right = cross(up, fwd);
            float rl = length(right);
            right = rl > 1e-4 ? right / rl : float3(1, 0, 0);
            fwd = cross(right, up);

            float scale = inst.positionScale.w;
            positionWS = inst.positionScale.xyz + (right * p.x + up * p.y + fwd * p.z) * scale;
            normalWS = normalize(right * n.x + up * n.y + fwd * n.z);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half4 color       : TEXCOORD2;
                half fogFactor    : TEXCOORD3;
                float3 stainUV     : TEXCOORD4;
            };

            Varyings Vert(RoachAttributes v)
            {
                Varyings o;
                float3 posWS, nrmWS;
                RoachInstance inst;
                RoachToWorld(v, posWS, nrmWS, inst);

                o.stainUV = StainUV(v);
                o.positionWS = posWS;
                o.normalWS = nrmWS;
                o.positionCS = TransformWorldToHClip(posWS);

                half tint = (half)(1.0 + (inst.misc.y - 0.5) * _TintVariation);
                half3 albedo = _BaseColor.rgb * (half3)v.color.rgb * tint;
                albedo = lerp(albedo, _BurntColor.rgb, (half)saturate(inst.misc.x));
                if (v.uv0.x > 3.5)
                    albedo = half3(.15, .003, .002);
                else
                    albedo *= 1.0 - .48 * inst.upDeath.w;
                o.color = half4(albedo, 1);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                ClipStain(i.stainUV);
                InputData inputData = (InputData)0;
                inputData.positionWS = i.positionWS;
                inputData.positionCS = i.positionCS;
                inputData.normalWS = normalize(i.normalWS);
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                inputData.fogCoord = i.fogFactor;
                inputData.bakedGI = SampleSH(inputData.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = i.color.rgb;
                surface.specular = _SpecColor.rgb;
                surface.smoothness = _Smoothness;
                surface.occlusion = 1;
                surface.alpha = 1;
                surface.normalTS = half3(0, 0, 1);

                half4 color = UniversalFragmentBlinnPhong(inputData, surface);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                return half4(color.rgb, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 ShadowVert(RoachAttributes v) : SV_POSITION
            {
                float3 posWS, nrmWS;
                RoachInstance inst;
                RoachToWorld(v, posWS, nrmWS, inst);
                if (v.uv0.x > 3.5) return float4(0, 0, 0, 1);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, nrmWS, lightDir));
                positionCS = ApplyShadowClamping(positionCS);
                return positionCS;
            }

            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            float4 DepthVert(RoachAttributes v, out float3 stainUV : TEXCOORD0) : SV_POSITION
            {
                stainUV = StainUV(v);
                float3 posWS, nrmWS;
                RoachInstance inst;
                RoachToWorld(v, posWS, nrmWS, inst);
                return TransformWorldToHClip(posWS);
            }

            half DepthFrag(float3 stainUV : TEXCOORD0) : SV_Target { ClipStain(stainUV); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DNVert
            #pragma fragment DNFrag

            struct DNVaryings
            {
                float3 stainUV : TEXCOORD1;
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
            };

            DNVaryings DNVert(RoachAttributes v)
            {
                DNVaryings o;
                o.stainUV = StainUV(v);
                float3 posWS, nrmWS;
                RoachInstance inst;
                RoachToWorld(v, posWS, nrmWS, inst);
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = nrmWS;
                return o;
            }

            half4 DNFrag(DNVaryings i) : SV_Target
            {
                ClipStain(i.stainUV);
                return half4(NormalizeNormalPerPixel(i.normalWS), 0.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
