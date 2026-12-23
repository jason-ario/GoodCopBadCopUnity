Shader "GoodCopBadCop/Seraph Lens"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            float4 _LensRect; // Viewport center and projected radii
            float _LensDepth, _Bend;

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv = i.texcoord;
                half4 scene = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
                float2 center = _LensRect.xy;
                #if UNITY_UV_STARTS_AT_TOP
                    center.y = 1 - center.y;
                #endif
                float2 p = (uv - center) / _LensRect.zw;
                float r = length(p);
                if (r >= 1 || r <= 0.18) return scene;

                float pulse = sin(17 * r - _Time.y * 1.6 + p.y * 3);
                float envelope = smoothstep(0.18, 0.34, r) * (1 - smoothstep(0.48, 1, r));
                float2 curl = float2(-p.y, p.x);
                float2 displacement = p * (0.10 + 0.10 * pulse) + curl * (0.03 + 0.04 * sin(_Time.y));
                displacement.y += 0.038 * sin(21 * r - 3 * _Time.y);
                float2 tap = uv + _LensRect.zw * envelope * _Bend * displacement;

                // Soften both ends of the lookup where the ground crosses the lens.
                float here = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                float there = LinearEyeDepth(SampleSceneDepth(saturate(tap)), _ZBufferParams);
                float fade = smoothstep(-0.8, 0.35, min(here, there) - _LensDepth);
                float2 edge = min(tap, 1 - tap);
                fade *= smoothstep(0, 0.035, min(edge.x, edge.y));
                fade *= smoothstep(0.9, 3, _LensDepth) * (1 - smoothstep(38, 58, _LensDepth));
                half3 warped = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, saturate(tap), 0).rgb;
                return half4(lerp(scene.rgb, warped, fade), scene.a);
            }
            ENDHLSL
        }
    }
}
