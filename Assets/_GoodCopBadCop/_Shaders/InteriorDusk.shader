Shader "GoodCopBadCop/Interior Dusk"
{
    Properties
    {
        _InteriorColor ("Fog color", Color) = (0,0,0,1)
        _InteriorStrength ("Darkness", Range(0,1)) = 1
        _InteriorDensity ("Fog density", Float) = 0.1
        _EntranceFadeDistance ("Entrance fade distance", Float) = 2
        _EntranceOpacity ("Entrance opacity", Range(0,1)) = 1
        _EntranceFromAbove ("Underground entrance", Float) = 0
        _DarkenThroughOpenings ("Darken through openings", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+150" "RenderType"="Transparent" }
        Pass
        {
            // One back face per visible ray. Depth selects the actual opaque surface.
            Cull Front ZTest Always ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _InteriorColor;
                float _InteriorStrength;
                float _InteriorDensity;
                float _EntranceFadeDistance;
                float _EntranceOpacity;
                float _EntranceFromAbove;
                float _DarkenThroughOpenings;
            CBUFFER_END

            float4 Vert(float3 pos : POSITION, out float3 exitLocal : TEXCOORD0) : SV_POSITION
            {
                exitLocal = pos;
                return TransformObjectToHClip(pos);
            }

            half4 Frag(float4 positionCS : SV_POSITION, float3 exitLocal : TEXCOORD0) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(positionCS);
                float depth = SampleSceneDepth(uv);
                // The rasterized back face is the far end of the ray inside this room.
                // Stop there for sky and distant geometry, preserving nearer occluders.
                #if UNITY_REVERSED_Z
                    bool beyond = depth < positionCS.z;
                #else
                    bool beyond = depth > positionCS.z;
                #endif
                #if !UNITY_REVERSED_Z
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
                #endif
                float3 surface = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float3 local = TransformWorldToObject(surface);
                if (_DarkenThroughOpenings > 0.5 && beyond)
                {
                    local = clamp(exitLocal, -0.5, 0.5);
                    surface = TransformObjectToWorld(local);
                }
                float3 edge = 0.5 - abs(local);
                clip(min(edge.x, min(edge.y, edge.z)));

                // Distance back toward the eye until the ray leaves this oriented box.
                float3 toEye = GetCameraPositionWS() - surface;
                float3 ray = TransformWorldToObjectDir(toEye, false);
                float3 t = (0.5 - sign(ray) * local) / max(abs(ray), 1e-6);
                float entry = saturate(min(t.x, min(t.y, t.z)));
                float distanceToSurface = length(toEye);
                float inside = distanceToSurface * entry;
                // Protect exposed rooftops. Underground stairwells enter through the top.
                float entryHeight = local.y + ray.y * entry;
                float opening = 1.0 - (1.0 - _EntranceFromAbove) * smoothstep(0.32, 0.48, entryHeight);
                float fog = inside * _InteriorDensity;
                float fade = max(0.1, _EntranceFadeDistance);
                float opacity = lerp(_EntranceOpacity, 1.0, _DarkenThroughOpenings * smoothstep(fade, 2.0 * fade, inside));
                float amount = smoothstep(0.08, fade, inside) * opacity;
                float transmission = pow(saturate(1.0 - _InteriorStrength), 2.5);
                amount *= 1.0 - transmission * exp2(-fog * fog * _InteriorStrength);

                // Keep the exterior haze between the eye and the doorway.
                float outside = distanceToSurface - inside;
                float haze = max(0.0, outside - 6.0) * unity_FogParams.x;
                float visibility = exp2(-haze * haze) * (1.0 - smoothstep(12.0, 28.0, outside));
                return half4(_InteriorColor.rgb * 0.025, amount * opening * visibility);
            }
            ENDHLSL
        }
    }
}
