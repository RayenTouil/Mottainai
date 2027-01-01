// gfx v3 phase 5: baked bank light (BankLight.cs) - world-space ring texture, R sun visibility through the bank forest,
// G ambient occlusion under it, B sun visibility of the far forest only (no realtime casters beyond 45 m of the river).
// Low: R is the only cast shadow. High/Ultra: realtime (near-river trees) min B, then R past the shadow distance.
#ifndef MOTTAINAI_BAKED_LIGHT_INCLUDED
#define MOTTAINAI_BAKED_LIGHT_INCLUDED

TEXTURE2D(_MN_BakedLight); SAMPLER(sampler_MN_BakedLight);
float4 _MN_BakedRect; // x world x0, y 1/span x, z 1/span z (ring, repeat), w enabled

float3 MN_Baked(float3 p)
{
    [branch] if (_MN_BakedRect.w < 0.5) return float3(1.0, 1.0, 1.0);
    float2 uv = float2((p.x - _MN_BakedRect.x) * _MN_BakedRect.y, p.z * _MN_BakedRect.z);
    return SAMPLE_TEXTURE2D_LOD(_MN_BakedLight, sampler_MN_BakedLight, uv, 0).rgb;
}

// realtime (already faded to 1 at the shadow distance by URP) with the far forest; all-baked beyond; Low all-baked
float MN_MixShadow(float realtime, float3 baked, float3 p)
{
#if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
    float fade = GetMainLightShadowFade(p);
#else
    float fade = 1.0;
#endif
    return min(realtime, lerp(baked.b, baked.r, fade));
}

#endif
