Shader "GoodCopBadCop/ToxicSludgeWater"
{
    // Stagnant toxic water that is fogged like opaque geometry.
    //
    // Why it is drawn in the OPAQUE phase (queue AlphaTest+49 = 2499):
    //   The Volumetric Fog 2 render feature runs before transparents, so its distant fog is composited
    //   over the opaque image before any Transparent-queue object draws. A transparent water shader is
    //   therefore never covered by it. Drawing last among opaques (still alpha blended) puts the water
    //   under VF2 fog, Unity fog and GroundFog exactly like the terrain around it.
    //
    // Shore fade: the shader has no DepthOnly/DepthNormals pass, so it is excluded from the depth prepass
    //   (forced by SSAO's DepthNormals source). _CameraDepthTexture therefore still contains the pool bed
    //   while this draws, and the depth difference drives the shallow/deep color and soft shoreline.
    //   If a renderer has no depth prepass, turn off "Depth Shore Fade".
    //   Opacity no longer depends on scene depth unless "Shore Transparency" is enabled, because the Play
    //   mode camera's depth texture may already include the water surface (made it fully see-through).

    Properties
    {
        [Header(Water Colors)]
        _ShallowColor ("Shallow Edge Color", Color) = (0.12, 0.2, 0.06, 1)
        _DeepColor ("Deep Water Color", Color) = (0.005, 0.14, 0.005, 1)
        _Opacity ("Max Opacity", Range(0, 1)) = 1

        [Header(Depth Settings)]
        [ToggleUI] _UseShoreFade ("Depth Shore Fade (color)", Float) = 1
        [ToggleUI] _ShoreTransparency ("Shore Transparency (needs depth prepass)", Float) = 0
        _MaxDepth ("Depth Fade Distance", Float) = 3
        _EdgeSoftness ("Edge Softness", Float) = 1

        [Header(Sludge Movement)]
        _NoiseTex ("Sludge Noise Texture", 2D) = "white" {}
        _ScrollSpeed ("Scroll Speed (XY layer 1, ZW layer 2)", Vector) = (0.09, 0, -0.03, 0.05)
        _SecondLayerScale ("Second Layer Scale", Float) = 2.3
        _NoiseStrength ("Noise Distortion", Range(0, 1)) = 0.35

        [Header(World Space Mapping)]
        [ToggleUI] _UseWorldUV ("Use World Space UVs (XZ)", Float) = 1
        _WorldUVScale ("World UV Scale (tiles per meter)", Float) = 0.02
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "AlphaTest+49"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 100

        Pass
        {
            Name "ForwardOnlyUnlit"
            // UniversalForwardOnly: PC_Renderer uses Deferred, where opaque-queue "UniversalForward" passes are
            // never drawn (only GBuffer / ForwardOnly). ForwardOnly also renders on Forward/Forward+ renderers.
            Tags { "LightMode" = "UniversalForwardOnly" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 screenPos : TEXCOORD0;
                float2 uv : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                float3 positionWS : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            // Void boxes (WaterVolumeBox, mode Void) pushed as globals: world-to-local matrices of unit cubes.
            // Any surface pixel inside one is discarded, cutting a hole in the water.
            #define MAX_WATER_VOIDS 16
            float _WaterVoidCount;
            float4x4 _WaterVoidWorldToLocal[MAX_WATER_VOIDS];

            void ClipWaterVoids(float3 positionWS)
            {
                int count = min((int)_WaterVoidCount, MAX_WATER_VOIDS);
                for (int i = 0; i < count; i++)
                {
                    float3 p = mul(_WaterVoidWorldToLocal[i], float4(positionWS, 1.0)).xyz;
                    if (all(abs(p) <= 0.5)) discard;
                }
            }

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _DeepColor;
                half _Opacity;
                float _UseShoreFade;
                float _ShoreTransparency;
                float _MaxDepth;
                float _EdgeSoftness;
                float4 _NoiseTex_ST;
                float4 _ScrollSpeed;
                float _SecondLayerScale;
                float _NoiseStrength;
                float _UseWorldUV;
                float _WorldUVScale;
            CBUFFER_END

            Varyings vert (Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float3 positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(positionWS);
                OUT.positionWS = positionWS;
                OUT.screenPos = ComputeScreenPos(OUT.positionCS);
                float2 baseUV = lerp(IN.uv, positionWS.xz * _WorldUVScale, _UseWorldUV);
                OUT.uv = baseUV * _NoiseTex_ST.xy + _NoiseTex_ST.zw;
                OUT.fogFactor = ComputeFogFactor(OUT.positionCS.z);
                return OUT;
            }

            half4 frag (Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                ClipWaterVoids(IN.positionWS);

                float2 uv1 = IN.uv + _Time.y * _ScrollSpeed.xy;
                float2 uv2 = IN.uv * _SecondLayerScale + _Time.y * _ScrollSpeed.zw;
                half n1 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, uv1).r;
                half n2 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, uv2).r;
                half sludgeNoise = n1 * 0.6 + n2 * 0.4;

                float depthDifference = 1e4;
                if (_UseShoreFade > 0.5)
                {
                    float2 screenUV = IN.screenPos.xy / IN.screenPos.w;
                    float sceneZ = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                    depthDifference = max(0.0, sceneZ - IN.screenPos.w);
                }

                float depthFade = saturate(depthDifference / max(_MaxDepth, 1e-4));
                float noisyFade = saturate(depthFade + (sludgeNoise * _NoiseStrength - _NoiseStrength * 0.5));

                half4 col = lerp(_ShallowColor, _DeepColor, noisyFade);
                // Opacity is depth-independent by default: in Play mode the game camera's depth texture can
                // already contain the water surface (copy-depth path), which made depthDifference ~0 and the
                // water fully transparent. Shore transparency is opt-in for renderers with a depth prepass.
                half shoreAlpha = saturate(depthDifference * _EdgeSoftness - sludgeNoise * _NoiseStrength);
                col.a = lerp(1.0h, shoreAlpha, step(0.5, _ShoreTransparency)) * _Opacity;

                col.rgb = MixFog(col.rgb, IN.fogFactor);
                return col;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
