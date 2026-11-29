Shader "GoodCopBadCop/Hidden/GroundFogInteraction"
{
    // Simulation pass for GroundFogInteractionMap. Not for materials.
    // Output: RG = push velocity (world XZ, m/s), B = cleared amount (0-1).
    Properties
    {
        _PrevTex("Prev", 2D) = "black" {}
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "Simulate"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #define MAX_INTERACTORS 16

            TEXTURE2D(_PrevTex);
            SAMPLER(sampler_linear_clamp);

            float4 _MapCenter;   // xy = center XZ, zw = previous center XZ
            float4 _SimParams;   // x = world size, y = dt, z = velocity decay, w = refill rate
            float4 _SimParams2;  // x = advection, y = outward push, z = max velocity, w = 1 / resolution
            int    _InteractorCount;
            float4 _Interactors[MAX_INTERACTORS];   // xy = pos XZ, z = radius, w = strength
            float4 _InteractorVel[MAX_INTERACTORS]; // xy = vel XZ

            // Procedural fullscreen triangle (no camera matrices needed; drawn via CommandBuffer.DrawProcedural).
            struct Attributes { uint vertexID : SV_VertexID; };
            struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = GetFullScreenTriangleVertexPosition(IN.vertexID);
                OUT.uv = GetFullScreenTriangleTexCoord(IN.vertexID);
                return OUT;
            }

            float4 SamplePrev(float2 uv)
            {
                float4 s = SAMPLE_TEXTURE2D_LOD(_PrevTex, sampler_linear_clamp, uv, 0);
                float inside = step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);
                return s * inside;
            }

            float4 frag(Varyings IN) : SV_Target
            {
                float size = _SimParams.x;
                float dt   = _SimParams.y;

                float2 worldXZ = _MapCenter.xy + (IN.uv - 0.5) * size;
                float2 prevUV  = (worldXZ - _MapCenter.zw) / size + 0.5;

                // Semi-Lagrangian self-advection gives the curling, drifting motion.
                float2 vel   = SamplePrev(prevUV).xy;
                float2 advUV = prevUV - vel * dt * _SimParams2.x / size;
                float4 s     = SamplePrev(advUV);

                // Slight blur of the velocity field to diffuse it outward.
                float t = _SimParams2.w;
                float2 blur = (SamplePrev(advUV + float2(t, 0)).xy + SamplePrev(advUV - float2(t, 0)).xy +
                               SamplePrev(advUV + float2(0, t)).xy + SamplePrev(advUV - float2(0, t)).xy) * 0.25;
                s.xy = lerp(s.xy, blur, saturate(dt * 6.0));

                s.xy *= exp(-_SimParams.z * dt);
                s.z   = max(0.0, s.z - _SimParams.w * dt);

                for (int i = 0; i < _InteractorCount; i++)
                {
                    float4 it = _Interactors[i];
                    float2 v  = _InteractorVel[i].xy;
                    float2 d  = worldXZ - it.xy;
                    float dist = length(d);
                    float f = saturate(1.0 - dist / max(it.z, 0.01));
                    f = f * f * (3.0 - 2.0 * f);
                    if (f <= 0.0) continue;

                    float speed    = length(v);
                    float2 outward = d / max(dist, 0.001);
                    float2 push    = v + outward * speed * _SimParams2.y;

                    float k = saturate(f * dt * 12.0);
                    s.xy = lerp(s.xy, push, k);
                    s.z  = max(s.z, f * it.w);
                }

                float m = length(s.xy);
                if (m > _SimParams2.z) s.xy *= _SimParams2.z / m;

                return float4(s.xy, saturate(s.z), 1.0);
            }
            ENDHLSL
        }

        // Pass 1: composite one Terrain's heightmap into the world-space ground height map (RHalf).
        // Drawn once per terrain with BlendOp Max over a cleared "no ground" value.
        Pass
        {
            Name "TerrainHeight"
            Blend One One
            BlendOp Max

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_TerrainHeightmap);
            SAMPLER(sampler_TerrainHeightmap);

            float4 _TerrainParams;    // xy = terrain pos XZ, zw = terrain size XZ
            float4 _TerrainParams2;   // x = terrain pos Y, y = height scale (size.y / kMaxHeight), z = heightmap resolution
            float4 _HeightMapCenter;  // xy = map center XZ, z = map world size

            struct Attributes { uint vertexID : SV_VertexID; };
            struct Varyings   { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = GetFullScreenTriangleVertexPosition(IN.vertexID);
                OUT.uv = GetFullScreenTriangleTexCoord(IN.vertexID);
                return OUT;
            }

            float4 frag(Varyings IN) : SV_Target
            {
                float2 worldXZ = _HeightMapCenter.xy + (IN.uv - 0.5) * _HeightMapCenter.z;
                float2 local = (worldXZ - _TerrainParams.xy) / _TerrainParams.zw;
                if (any(local < 0.0) || any(local > 1.0)) discard;

                // Heightmap texels sit on the terrain's vertex grid (res samples span the full size).
                float res = _TerrainParams2.z;
                float2 hmUV = local * ((res - 1.0) / res) + 0.5 / res;
                float h = SAMPLE_TEXTURE2D_LOD(_TerrainHeightmap, sampler_TerrainHeightmap, hmUV, 0).r;
                return float4(_TerrainParams2.x + h * _TerrainParams2.y, 0, 0, 1);
            }
            ENDHLSL
        }

        // Pass 2: rasterize a GroundFogSurface collider mesh top-down, writing its world Y (BlendOp Max = top surface).
        Pass
        {
            Name "MeshHeight"
            Blend One One
            BlendOp Max

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _HeightMapCenter;  // xy = map center XZ, z = map world size

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings   { float4 positionCS : SV_POSITION; float worldY : TEXCOORD0; };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 ws = TransformObjectToWorld(IN.positionOS.xyz);
                // Map world XZ straight to clip space, matching the fullscreen-triangle UV convention of the other passes.
                float2 uv = (ws.xz - _HeightMapCenter.xy) / _HeightMapCenter.z + 0.5;
                float2 clip = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                clip.y = -clip.y;
                #endif
                OUT.positionCS = float4(clip, 0.5, 1.0);
                OUT.worldY = ws.y;
                return OUT;
            }

            float4 frag(Varyings IN) : SV_Target
            {
                return float4(IN.worldY, 0, 0, 1);
            }
            ENDHLSL
        }
    }
}
