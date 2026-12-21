// Adjust the final image without feeding back into bloom or tonemapping.
Shader "GoodCopBadCop/ScreenBrightness"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            Name "ScreenBrightness"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float _BrightnessGain;

            half4 Frag(Varyings input) : SV_Target
            {
                half4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, input.texcoord);
                // Scale RGB together to preserve hue. Fade the adjustment to zero as
                // the brightest channel approaches white, leaving HDR peaks intact.
                float peak = max(color.r, max(color.g, color.b));
                float headroom = 1.0 - saturate(peak);
                color.rgb *= lerp(1.0, _BrightnessGain, headroom * headroom);
                return color;
            }
            ENDHLSL
        }
    }
}
