#ifndef GCBC_SKY_RIM_INCLUDED
#define GCBC_SKY_RIM_INCLUDED

// Keep the lower contour in shadow. Use ambient sky light so unlit spaces stay dark.
half3 SkyRim(float3 positionWS, half3 normalWS, half occlusion)
{
    half facing = abs(dot(normalWS, GetWorldSpaceNormalizeViewDir(positionWS)));
    half edge = 1.0h - smoothstep(0.04h, 0.36h, facing);
    half sky = saturate(normalWS.y + 0.68h);
    half3 tint = max(SampleSH(half3(0, 1, 0)), 0.0h);
    return tint * (edge * sky * occlusion * 0.27h);
}

#endif
