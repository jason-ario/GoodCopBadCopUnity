Shader "Hidden/GoodCopBadCop/ReplacementFace"
{
    Properties { _MainTex ("Face", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Eyes;
            float2 _Mouth;
            float _Stage, _SplitMask, _Grin, _EyesOnly;
            float4 _Detached;

            float4 frag(v2f_img input) : SV_Target
            {
                float4 skin = tex2D(_MainTex, input.uv);
                float2 uv = float2(input.uv.x, 1-input.uv.y) * 256;
                float2 left = _Eyes.xy, right = _Eyes.zw, mouth = _Mouth;
                // Tina's mask has separate, reversed UV islands on either side of the nose.
                if (_SplitMask > 0)
                {
                    if (uv.x > 155 || uv.y < 128) return skin;
                    uv.x = min(uv.x, 158-uv.x);
                    left = float2(-15,171);
                    right = float2(32,171);
                    mouth = float2(9,218);
                }

                float span = distance(left,right);
                float2 x = (right-left)/span;
                float2 y = float2(-x.y,x.x);
                float2 eye = dot(uv-left,x) < span*.5 ? left : right;
                if (_Detached.x > 0)
                {
                    float d = min(distance(uv,_Detached.xy),distance(uv,_Detached.zw));
                    if (d < 13)
                        return float4(.002 + 1-smoothstep(.95,1.75,d).xxx,skin.a);
                }
                float2 e = mul(float2x2(x,y),uv-eye)/span;
                float r = length(e*float2(1,1.06)) / (.305 + .023*_Stage);
                // Keep the original skin outside the sockets on eyes-only replacements.
                if (_EyesOnly > 0 && r >= 1.7) return skin;
                float2 center = (left+right)*.5;
                float fade = 1-smoothstep(.75,1.48,length(uv-lerp(center,mouth,.5))/span);
                if (_EyesOnly > 0) fade *= 1-smoothstep(1.02,1.7,r);
                float lum = dot(skin.rgb,float3(.2126,.7152,.0722));
                skin.rgb = lerp(skin.rgb,lum*float3(.82,.89,.76),fade*.52);

                // Bruising, uneven lid folds, near-black sockets and a pin of white.
                float folds = r + .025*sin(9*atan2(e.y,e.x)+r*4);
                float bruise = 1-smoothstep(.91,1.65,folds);
                skin.rgb *= 1-bruise*float3(.65,.79,.68);
                skin.rgb *= 1-.39*bruise*(.5+.5*sin(32*folds));
                float pupil = 1-smoothstep(.091,.165,length(e+float2(.005,.008))/.305);
                skin.rgb = lerp(skin.rgb, float3(.002,.001,.003)+pupil*.98,1-smoothstep(.91,1.02,folds));

                if (_EyesOnly > 0) return skin;

                // A tight lip crease with one corner pulled slightly higher.
                float2 p = mul(float2x2(x,y),uv-mouth)/span;
                p /= _Grin;
                float u = p.x / (.73 + .052 * _Stage);
                float a = abs(u);
                float arc = p.y + (.205 + .028 * _Stage) * u*u + .026*u - .018;
                float taper = 1 - smoothstep(.65, 1, a);
                float crease = abs(arc) - (.012 + .031 * saturate(1 - a*a));
                float lip = (1 - smoothstep(.0, .085, crease)) * taper;
                skin.rgb = lerp(skin.rgb, skin.rgb * float3(.61, .29, .32), lip);
                float seam = (1 - smoothstep(-.009, .019, crease)) * taper;
                skin.rgb = lerp(skin.rgb, float3(.009, .002, .003), seam);
                return skin;
            }
            ENDCG
        }
    }
}
