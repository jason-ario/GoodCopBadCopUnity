Shader "GoodCopBadCop/GroundFog"
{
    // Low-lying raymarched ground fog that can be pushed around by GroundFogInteractor objects.
    //
    // Setup:
    //   - Put this material on a Cube (unrotated on X/Z). The cube bounds are the fog volume.
    //   - The fog hugs active Terrains (height map from GroundFogInteractionMap). Where there is no terrain it
    //     sits on the cube's authored BOTTOM face. GroundFogVolume stretches the cube vertically at runtime to cover
    //     the terrain height range under it, so only the XZ footprint really matters.
    //   - Volumetric Fog 2 FogVoids also clear this fog (shared _VF2_FogVoid* globals).
    //   - Add a GroundFogInteractionMap to the scene and GroundFogInteractor to players/NPCs.
    //   - Requires the URP Depth Texture (soft intersection with geometry).

    Properties
    {
        [Header(Look)]
        _FogColor("Lit Color", Color) = (0.82, 0.86, 0.9, 1)
        _ShadowColor("Ground Color", Color) = (0.45, 0.5, 0.58, 1)
        _Density("Density", Range(0, 10)) = 2.2
        _FogHeight("Fog Height (m)", Range(0.05, 5)) = 0.7
        _LightInfluence("Main Light Influence", Range(0, 2)) = 0.6
        _AmbientInfluence("Ambient Influence", Range(0, 2)) = 0.8
        _SelfLight("Self Illumination", Range(0, 2)) = 0.6
        _SceneFogTint("Tint Toward Scene Fog Color", Range(0, 1)) = 0.5
        _Unlit("Flat Color (ignore lighting)", Range(0, 1)) = 0
        [Toggle] _ApplySceneFog("Apply Scene Distance Fog", Float) = 1

        [Header(Noise)]
        _NoiseScale("Noise Scale", Range(0.01, 3)) = 0.45
        _NoiseStrength("Noise Strength", Range(0, 1)) = 0.85
        _Coverage("Coverage", Range(0, 1)) = 0.25
        _TopBillow("Top Surface Billow", Range(0, 1.5)) = 0.6
        _Wind("Wind XZ (m/s), Rise Speed", Vector) = (0.35, 0.15, 0.08, 0)

        [Header(Interaction)]
        _PushAmount("Push Displacement (s)", Range(0, 2)) = 0.6
        _ClearStrength("Carve Strength", Range(0, 1)) = 0.95
        _WakeLift("Wake Lift (m per m/s)", Range(0, 0.3)) = 0.06

        [Header(Volumetric Fog 2 Fog Voids)]
        _FogVoidStrength("Fog Void Strength", Range(0, 1)) = 1

        [Header(Quality)]
        _Steps("Long Ray Steps", Range(8, 64)) = 28
        _SampleSpacing("Short Ray Sample Spacing (m, 0 = fixed steps)", Range(0, 0.3)) = 0.16
        _VerticalStep("Vertical Step (fraction of Fog Height)", Range(0.05, 1)) = 0.2
        _MaxSteps("Max Steps Per Pixel", Range(32, 256)) = 128
        _MaxMarchDistance("Max March Distance (m)", Float) = 60
        _FarFadeLength("Far Fade Length (m)", Range(0, 100)) = 30
        _FarFadePower("Far Fade Curve", Range(0.5, 4)) = 1.5
        _NearFade("Near Camera Fade (m)", Range(0, 3)) = 0.4
        _EdgeFade("Volume Edge Fade (0-0.5)", Range(0.001, 0.5)) = 0.12

        // Set by GroundFogVolume to the authored box bottom, so off-terrain fog keeps its floor even after the
        // volume is stretched down to cover low terrain. -100000 = unset (use the box bottom).
        [HideInInspector] _GroundFloorY("Fallback Ground Y", Float) = -100000
    }

    SubShader
    {
        Tags
        {
            "RenderType"     = "Transparent"
            "Queue"          = "Transparent-10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector"= "True"
        }

        Pass
        {
            Name "GroundFog"
            Tags { "LightMode" = "UniversalForward" }

            // Back faces + ZTest Always so it still renders while the camera is inside the volume;
            // geometry occlusion is handled by the scene depth texture.
            Cull Front
            ZTest Always
            ZWrite Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"
            // Shares Volumetric Fog 2's FogVoid globals (_VF2_FogVoid*), submitted by its FogVoidManager.
            #include "Assets/VolumetricFog2/Resources/Shaders/FogVoids.cginc"

            CBUFFER_START(UnityPerMaterial)
                float4 _FogColor;
                float4 _ShadowColor;
                float  _Density;
                float  _FogHeight;
                float  _LightInfluence;
                float  _AmbientInfluence;
                float  _SelfLight;
                float  _SceneFogTint;
                float  _Unlit;
                float  _ApplySceneFog;
                float  _NoiseScale;
                float  _NoiseStrength;
                float  _Coverage;
                float  _TopBillow;
                float4 _Wind;
                float  _PushAmount;
                float  _ClearStrength;
                float  _WakeLift;
                float  _FogVoidStrength;
                float  _Steps;
                float  _SampleSpacing;
                float  _VerticalStep;
                float  _MaxSteps;
                float  _MaxMarchDistance;
                float  _FarFadeLength;
                float  _FarFadePower;
                float  _NearFade;
                float  _EdgeFade;
                float  _GroundFloorY;
            CBUFFER_END

            // Written globally by GroundFogInteractionMap.
            TEXTURE2D(_GroundFogInteractionTex);
            SAMPLER(sampler_GroundFogInteractionTex);
            float4 _GroundFogInteractionParams; // xy = center XZ, z = world size, w = enabled

            TEXTURE2D(_GroundFogHeightTex);
            SAMPLER(sampler_GroundFogHeightTex);
            float4 _GroundFogHeightParams;      // xy = center XZ, z = world size, w = enabled

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionOS = IN.positionOS.xyz;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                return OUT;
            }

            // ── Noise ──────────────────────────────────────────────────────
            float Hash13(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 31.32);
                return frac((p.x + p.y) * p.z);
            }

            float ValueNoise(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float n000 = Hash13(i);
                float n100 = Hash13(i + float3(1, 0, 0));
                float n010 = Hash13(i + float3(0, 1, 0));
                float n110 = Hash13(i + float3(1, 1, 0));
                float n001 = Hash13(i + float3(0, 0, 1));
                float n101 = Hash13(i + float3(1, 0, 1));
                float n011 = Hash13(i + float3(0, 1, 1));
                float n111 = Hash13(i + float3(1, 1, 1));
                float a = lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y);
                float b = lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y);
                return lerp(a, b, f.z);
            }

            float ScreenJitter(float2 pixel)
            {
                return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
            }

            // ── Fog density ───────────────────────────────────────────────
            // Match the unrotated FogVoids.cginc shape. Its fully cleared core
            // is convex, so both ends must be inside the SAME void. A ray
            // through a doorway or between two voids still needs the full march.
            float VoidRadiusSquared(float3 samplePos, float3 center, float4 size)
            {
                float3 delta = samplePos - center;
                float3 d = delta * delta * size.xyz;
                return lerp(max(d.x, max(d.y, d.z)), d.x + d.y + d.z, size.w);
            }

            bool FullyCleared(float3 first, float3 last)
            {
                if (_FogVoidStrength < 1.0) return false;
                for (int i = 0; i < _VF2_FogVoidCount; i++)
                {
                    float4 center = _VF2_FogVoidPositions[i];
                    float4 size = _VF2_FogVoidSizes[i];
                    float radius = max(VoidRadiusSquared(first, center.xyz, size),
                                       VoidRadiusSquared(last, center.xyz, size));
                    if ((1.0 - radius) * center.w >= 1.0) return true;
                }
                return false;
            }

            float4 SampleInteraction(float3 p)
            {
                float size = max(_GroundFogInteractionParams.z, 0.001);
                float2 uv = (p.xz - _GroundFogInteractionParams.xy) / size + 0.5;
                float2 e = saturate(min(uv, 1.0 - uv) * 10.0);
                float fade = e.x * e.y * _GroundFogInteractionParams.w;
                return SAMPLE_TEXTURE2D_LOD(_GroundFogInteractionTex, sampler_GroundFogInteractionTex, uv, 0) * fade;
            }

            // World ground Y under p: terrain height map where available, otherwise the box bottom.
            float GroundHeight(float3 p, float bottomY)
            {
                if (_GroundFogHeightParams.w < 0.5) return bottomY;
                float2 uv = (p.xz - _GroundFogHeightParams.xy) / max(_GroundFogHeightParams.z, 0.001) + 0.5;
                if (any(uv < 0.0) || any(uv > 1.0)) return bottomY;
                float g = SAMPLE_TEXTURE2D_LOD(_GroundFogHeightTex, sampler_GroundFogHeightTex, uv, 0).r;
                // "No ground" texels are -60000 and fall back to the floor. Real ground is used as-is, even when it
                // is below the floor, so the fog sinks into dips instead of being clamped to a flat level.
                return g > -30000.0 ? g : bottomY;
            }

            float2 FogDensityAndHeight(float3 p, float3 pOS, float groundY)
            {
                float4 inter = SampleInteraction(p);
                float speed = length(inter.xy);
                float h = p.y - groundY - speed * _WakeLift * (1.0 - inter.z);
                float billow = _TopBillow * _FogHeight;
                // Even the tallest noise peak cannot reach this sample. Keep the
                // original march positions so thin wakes and terrain edges survive.
                float2 result = float2(0, 1);
                [branch] if (h < _FogHeight + billow)
                {
                    float3 q = p;
                    q.xz -= _Wind.xy * _Time.y;
                    q.y  -= _Wind.z * _Time.y;
                    q.xz -= inter.xy * _PushAmount;   // fog is dragged along the push field
                    q *= _NoiseScale;

                    float n = ValueNoise(q) * 0.55;
                    // The remaining two octaves together can add at most 0.45.
                    [branch] if (h < _FogHeight + (n - 0.05) * 2.0 * billow)
                    {
                        n += ValueNoise(q * 2.03 + float3(17.1, 3.7, 9.2)) * 0.3;
                        n += ValueNoise(q * 4.07 + float3(5.3, 11.9, 2.1)) * 0.15;

                        // Lumpy top surface, lifted in the wake where fog is stirred but not carved.
                        h -= (n - 0.5) * 2.0 * billow;
                        float heightN = saturate(h / _FogHeight);
                        float hm = 1.0 - heightN;
                        hm *= hm;

                        float d = saturate((n - _Coverage) / max(1.0 - _Coverage, 0.001));
                        d = lerp(1.0, d, _NoiseStrength) * hm;

                        d *= 1.0 - inter.z * _ClearStrength;
                        d *= 1.0 - ApplyFogVoids(p) * _FogVoidStrength;

                        float2 edge = saturate((0.5 - abs(pOS.xz)) / _EdgeFade);
                        d *= edge.x * edge.y;
                        result = float2(d, heightN);
                    }
                }
                return result;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 camWS = _WorldSpaceCameraPos;
                float3 camOS = TransformWorldToObject(camWS);

                // Ray parameter t: 0 = camera, 1 = this back-face fragment (affine, so valid in OS and WS).
                float3 rayOS = IN.positionOS - camOS;
                float3 invRay = 1.0 / (rayOS + (rayOS == 0.0) * 1e-6);
                float3 t0 = (-0.5 - camOS) * invRay;
                float3 t1 = ( 0.5 - camOS) * invRay;
                float3 tmin = min(t0, t1);
                float3 tmax = max(t0, t1);
                float tNear = max(max(max(tmin.x, tmin.y), tmin.z), 0.0);
                float tFar  = min(min(tmax.x, tmax.y), tmax.z);

                float3 rayWS = IN.positionWS - camWS;
                float rayLen = length(rayWS);
                float3 dirWS = rayWS / rayLen;

                // Clamp against scene depth.
                float2 screenUV = IN.positionCS.xy / _ScaledScreenParams.xy;
                float rawDepth = SampleSceneDepth(screenUV);
                float eyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
                float3 camFwd = -UNITY_MATRIX_V[2].xyz;
                float sceneDist = eyeDepth / max(dot(dirWS, camFwd), 1e-4);

                // Far fade is measured from the camera (not the volume entry) so it forms a smooth
                // radial falloff into the scene haze instead of a hard line at the march limit.
                float maxDist = max(_MaxMarchDistance, 0.01);
                float fadeLen = clamp(_FarFadeLength, 0.001, maxDist);
                float fadeStart = maxDist - fadeLen;

                float startDist = tNear * rayLen;
                float endDist = min(min(tFar * rayLen, sceneDist), maxDist);
                if (endDist <= startDist) return 0;
                [branch] if (FullyCleared(camWS + dirWS * startDist, camWS + dirWS * endDist)) return 0;

                int steps = (int)_Steps;
                float span = endDist - startDist;
                // Short, depth-clipped rays otherwise pay for the full distant view.
                // Keep at least 12 samples (unless authored lower), and at least
                // six per cell of the highest noise octave when reducing work.
                float spacing = min(_SampleSpacing, 1.0 / (6.0 * 4.07 * _NoiseScale));
                float stepLen = max(span / steps, min(spacing, span / 12.0));

                // Adaptive step: limit how much height each step covers to a fraction of the fog height,
                // so a thin layer is always sampled several times. A ray's direction is constant, so this
                // stays uniform along the ray. Without it, low fog bands into rings around the camera.
                float fogTop = _FogHeight * (1.0 + _TopBillow) + _WakeLift * 8.0;
                float verticalStep = max(_FogHeight * _VerticalStep, 0.005);
                float adaptiveLen = verticalStep / max(abs(dirWS.y), 0.002);
                stepLen = min(stepLen, max(adaptiveLen, 0.02));
                int maxIterations = (int)_MaxSteps;

                float dist = startDist + stepLen * ScreenJitter(IN.positionCS.xy + frac(_Time.y * 7.0) * 61.0);

                float bottomY = _GroundFloorY > -99999.0 ? _GroundFloorY : TransformObjectToWorld(float3(0, -0.5, 0)).y;

                Light mainLight = GetMainLight();
                half3 ambient = SampleSH(half3(0, 1, 0)) * _AmbientInfluence;
                half3 lightCol = mainLight.color * _LightInfluence;
                half3 baseLit = lerp(_FogColor.rgb, unity_FogColor.rgb, _SceneFogTint);
                half3 baseGround = lerp(_ShadowColor.rgb, unity_FogColor.rgb, _SceneFogTint);
                float viewDot = max(dot(dirWS, camFwd), 1e-4);

                float transmittance = 1.0;
                float3 color = 0;

                [loop]
                for (int i = 0; i < maxIterations; i++)
                {
                    if (dist >= endDist) break;

                    // Visibility only decreases along this ray. Beyond the
                    // zero end of the extinction ramp no sample can contribute.
                    float visibility = 1.0;
                    if (_ApplySceneFog > 0.5)
                    {
                        visibility = DistanceFogOcclusionFactor(max(dist * viewDot - _ProjectionParams.y, 0.0));
                        if (visibility <= 0.34) break;
                    }

                    float3 p = camWS + dirWS * dist;
                    float tRay = dist / rayLen;
                    float3 pOS = camOS + rayOS * tRay;

                    float groundY = GroundHeight(p, bottomY);
                    float above = p.y - groundY - fogTop;
                    if (above > 0.0)
                    {
                        // Empty air above the fog layer: jump ahead. Safe for ground slopes up to 45 degrees
                        // (the gap closes at most |dir.y| + 1 per metre of ray).
                        dist += max(stepLen, above / (abs(dirWS.y) + 1.0));
                        continue;
                    }

                    float2 sampleFog = FogDensityAndHeight(p, pOS, groundY);
                    float d = sampleFog.x;
                    float heightN = sampleFog.y;
                    d *= saturate(dist / max(_NearFade, 0.001));
                    float farT = saturate((dist - fadeStart) / fadeLen);
                    d *= pow(saturate(1.0 - farT * farT * (3.0 - 2.0 * farT)), _FarFadePower);

                    if (d > 0.001)
                    {
                        // Reduce extinction, not just tint: long shallow rays otherwise
                        // accumulate an opaque band even when the yard is lost in haze.
                        // Leave nearby billows intact and reveal the volumetric pass behind them.
                        d *= smoothstep(0.34, 0.94, visibility);
                        float sigma = d * _Density;
                        float stepT = exp(-sigma * stepLen);

                        half3 albedo = lerp(baseGround, baseLit, heightN);
                        half3 lit = albedo * (_SelfLight + ambient + lightCol * lerp(0.35, 1.0, heightN));
                        // Unity distance fog is an unlit flat color; _Unlit lets the ground fog match it exactly.
                        lit = lerp(lit, albedo, _Unlit);

                        color += transmittance * (1.0 - stepT) * lit;
                        transmittance *= stepT;
                        if (transmittance < 0.01) break;
                    }

                    dist += stepLen;
                }

                return half4(color, 1.0 - transmittance);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
