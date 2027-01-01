// Shared PBR layer for the gfx v3 shaders (Toon surfaces, Foliage/kit, Terrain).
// URP BRDF / GI / main light do the lighting (shadows, SSAO, SH, reflections; the scene has only the sun, so no additional-light
// loop), with the baked bank light mixed into the sun shadow (MN_BAKED_RECEIVER); this file adds the CC0 texture arrays,
// palette tinting, height wetness, a stylized wrap fill and the subsurface approximation.
// Surface presets live in global arrays filled by MaterialLibrary.cs (index = Surf enum).
#ifndef MOTTAINAI_PBR_INCLUDED
#define MOTTAINAI_PBR_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Assets/_Mottainai/Shaders/Include/MottainaiAtmosphere.hlsl"
#include "Assets/_Mottainai/Shaders/Include/MottainaiBakedLight.hlsl"

TEXTURE2D_ARRAY(_MN_KitAlbedo); SAMPLER(sampler_MN_KitAlbedo);
TEXTURE2D_ARRAY(_MN_KitNormal);
TEXTURE2D_ARRAY(_MN_KitMask);
TEXTURE2D_ARRAY(_MN_TerrainAlbedo); SAMPLER(sampler_MN_TerrainAlbedo);
TEXTURE2D_ARRAY(_MN_TerrainNormal);
TEXTURE2D_ARRAY(_MN_TerrainMask);

#define MN_SURFS 24
float4 _MN_SurfA[MN_SURFS]; // x texture set (0 none, 1 kit, 2 terrain), y layer, z uv scale (1/m), w own-colour keep
float4 _MN_SurfB[MN_SURFS]; // x roughness min, y roughness max, z metallic (< 0: mask.b * -z), w normal strength
float4 _MN_SurfC[MN_SURFS]; // x subsurface, y thickness, z wetness response, w texture detail contrast
float4 _MN_SurfD[MN_SURFS]; // rgb subsurface colour
float4 _MN_KitMean[8];      // mean linear colour per kit layer
float4 _MN_TerrainMean[4];  // mean linear colour per terrain layer
float _MN_WaterLevel;
float _MN_Wrap;             // stylized terminator fill (keeps the toy look under PBR)
float _MottainaiTier;       // 0 Low (single projection), 1 High, 2 Ultra

struct MNSurf
{
    float3 albedo;
    float3 normal;      // same space as the input normal
    float smoothness;
    float metallic;
    float occlusion;
    float sss;
    float thickness;
    float3 sssColor;
};

float3 MN_NormalRG(half4 t, float strength)
{
    float2 xy = (t.rg * 2.0 - 1.0) * strength;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

#define MN_FETCH(SET, uv, layer, gx, gy, A, N, M) \
    A = SAMPLE_TEXTURE2D_ARRAY_GRAD(_MN_##SET##Albedo, sampler_MN_##SET##Albedo, uv, layer, gx, gy); \
    N = SAMPLE_TEXTURE2D_ARRAY_GRAD(_MN_##SET##Normal, sampler_MN_##SET##Albedo, uv, layer, gx, gy); \
    M = SAMPLE_TEXTURE2D_ARRAY_GRAD(_MN_##SET##Mask, sampler_MN_##SET##Albedo, uv, layer, gx, gy);

void MN_Fetch(float set, float2 uv, float layer, float2 gx, float2 gy, out half4 a, out half4 n, out half4 m)
{
    [branch] if (set > 1.5) { MN_FETCH(Terrain, uv, layer, gx, gy, a, n, m) }
    else { MN_FETCH(Kit, uv, layer, gx, gy, a, n, m) }
}

// Triplanar (dominant axis only on Low) with whiteout normal blend. p/dpx/dpy: texture-space position and its
// screen derivatives (taken outside any branch), n: geometric normal in the same space.
void MN_Triplanar(float set, float layer, float3 p, float3 dpx, float3 dpy, float3 n, float strength,
                  out float3 albedo, out float3 nOut, out float4 mask)
{
    float3 w = pow(abs(n), 4.0);
    w /= (w.x + w.y + w.z);
    if (_MottainaiTier < 0.5)
    {
        float3 m = step(w.yzx, w) * step(w.zxy, w);
        w = m / max(m.x + m.y + m.z, 1.0);
    }
    float3 s = n < 0 ? -1.0 : 1.0;
    albedo = 0; mask = 0;
    float3 nx = 0, ny = 0, nz = 0;
    half4 a, t, m;
    [branch] if (w.x > 0.02)
    {
        float2 f = float2(s.x, 1);
        MN_Fetch(set, p.zy * f, layer, dpx.zy * f, dpy.zy * f, a, t, m);
        float3 tn = MN_NormalRG(t, strength); tn.x *= s.x;
        nx = float3(tn.xy + n.zy, abs(tn.z) * n.x).zyx;
        albedo += a.rgb * w.x; mask += m * w.x;
    }
    [branch] if (w.y > 0.02)
    {
        float2 f = float2(s.y, 1);
        MN_Fetch(set, p.xz * f, layer, dpx.xz * f, dpy.xz * f, a, t, m);
        float3 tn = MN_NormalRG(t, strength); tn.x *= s.y;
        ny = float3(tn.xy + n.xz, abs(tn.z) * n.y).xzy;
        albedo += a.rgb * w.y; mask += m * w.y;
    }
    [branch] if (w.z > 0.02)
    {
        float2 f = float2(-s.z, 1);
        MN_Fetch(set, p.xy * f, layer, dpx.xy * f, dpy.xy * f, a, t, m);
        float3 tn = MN_NormalRG(t, strength); tn.x *= -s.z;
        nz = float3(tn.xy + n.xy, abs(tn.z) * n.z);
        albedo += a.rgb * w.z; mask += m * w.z;
    }
    float ws = max(w.x * (w.x > 0.02) + w.y * (w.y > 0.02) + w.z * (w.z > 0.02), 1e-3);
    albedo /= ws; mask /= ws;
    nOut = normalize(nx * w.x + ny * w.y + nz * w.z + n * 1e-4);
}

// Palette carries the hue, the texture its luminance detail (contrast `detail`) plus `keep` of its own colour.
float3 MN_Tint(float3 tex, float3 texMean, float3 palette, float keep, float detail)
{
    float3 rel = tex / max(texMean, 1e-3);
    float l = dot(rel, float3(0.299, 0.587, 0.114));
    float3 d = lerp(l.xxx, rel, keep);
    return palette * max(lerp(1.0, d, detail), 0.0);
}

float MN_Wetness(float y) { return saturate(1.0 - (y - _MN_WaterLevel - 0.08) / 0.5); }

// id: Surf index, palette: authored colour (linear), p/n: texture space (metres) and normal, yWS: world height.
MNSurf MN_EvalSurface(int id, float3 palette, float3 p, float3 dpx, float3 dpy, float3 n, float yWS)
{
    float4 A = _MN_SurfA[id], B = _MN_SurfB[id], C = _MN_SurfC[id];
    MNSurf s;
    s.albedo = palette; s.normal = n; s.occlusion = 1;
    float rough = B.x;
    float metal = max(B.z, 0.0);
    [branch] if (A.x > 0.5)
    {
        float3 alb, nn; float4 mk;
        float sc = A.z;
        MN_Triplanar(A.x, A.y, p * sc, dpx * sc, dpy * sc, n, B.w, alb, nn, mk);
        int L = (int)A.y;
        float3 mean = A.x > 1.5 ? _MN_TerrainMean[L].rgb : _MN_KitMean[L].rgb;
        s.albedo = MN_Tint(alb, mean, palette, A.w, C.w);
        s.normal = nn;
        rough = lerp(B.x, B.y, mk.g);
        metal = B.z < 0 ? mk.b * -B.z : B.z;
        s.occlusion = lerp(1.0, mk.r, 0.85);
    }
    float wet = MN_Wetness(yWS) * C.z;
    s.albedo *= lerp(1.0, 0.55, wet);
    rough = lerp(rough, 0.3, wet * 0.85);
    s.smoothness = 1.0 - rough;
    s.metallic = metal;
    s.sss = C.x;
    s.thickness = C.y;
    s.sssColor = _MN_SurfD[id].rgb;
    return s;
}

// Wrap fill on the terminator + view-dependent back translucency through thin parts.
float3 MN_Extra(Light light, float3 n, float3 v, MNSurf s)
{
    float ndl = dot(n, light.direction);
    float atten = light.distanceAttenuation * lerp(0.35, 1.0, light.shadowAttenuation);
    float fill = saturate((ndl + 0.6) / 1.6) - saturate(ndl);
    float3 c = s.albedo * (1.0 - s.metallic) * fill * _MN_Wrap;
    [branch] if (s.sss > 0.001)
    {
        float3 h = normalize(light.direction + n * 0.4);
        float back = pow(saturate(dot(v, -h)), 3.0) * (1.0 - s.thickness);
        float wrapS = saturate((ndl + 0.8) / 1.8) - saturate(ndl);
        c += s.albedo * s.sssColor * s.sss * (back * 1.4 + wrapS * 0.5);
    }
    return c * light.color * atten;
}

InputData MN_Input(float3 positionWS, float4 positionCS, float3 normalWS, float4 atm)
{
    InputData d = (InputData)0;
    d.positionWS = positionWS;
    d.positionCS = positionCS;
    d.normalWS = normalize(normalWS);
    d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(positionWS);
    d.shadowCoord = TransformWorldToShadowCoord(positionWS);
    d.fogCoord = 0;
    d.bakedGI = SampleSH(d.normalWS);
    d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    d.shadowMask = half4(1, 1, 1, 1);
    return d;
}

half4 MN_Shade(InputData d, MNSurf s, float4 atm, float3 emission)
{
    SurfaceData sd = (SurfaceData)0;
    sd.albedo = s.albedo;
    sd.metallic = s.metallic;
    sd.smoothness = s.smoothness;
    sd.occlusion = s.occlusion;
    sd.emission = emission;
    sd.alpha = 1;
    sd.normalTS = float3(0, 0, 1);
    BRDFData brdf;
    InitializeBRDFData(sd, brdf);
    BRDFData brdfCC = CreateClearCoatBRDFData(sd, brdf);
    AmbientOcclusionFactor ao = CreateAmbientOcclusionFactor(d, sd);
    Light l = GetMainLight(d, d.shadowMask, ao);
#if defined(MN_BAKED_RECEIVER)
    float3 bk = MN_Baked(d.positionWS);
    l.shadowAttenuation = MN_MixShadow(l.shadowAttenuation, bk, d.positionWS);
    ao.indirectAmbientOcclusion *= lerp(1.0, bk.y, MN_BAKED_RECEIVER);
#endif
    float3 c = GlobalIllumination(brdf, brdfCC, 0, d.bakedGI, ao.indirectAmbientOcclusion, d.positionWS, d.normalWS, d.viewDirectionWS, d.normalizedScreenSpaceUV);
    c += LightingPhysicallyBased(brdf, brdfCC, l, d.normalWS, d.viewDirectionWS, 0, false) + sd.emission;
    c += MN_Extra(l, d.normalWS, d.viewDirectionWS, s) * s.occlusion;
    c = MN_ApplyAtmos(min(c, 60000.0), atm);
    return half4(c, 1);
}

// object scale (columns of the object-to-world matrix)
float3 MN_ObjectScale()
{
    float4x4 m = GetObjectToWorldMatrix();
    return float3(length(m._m00_m10_m20), length(m._m01_m11_m21), length(m._m02_m12_m22));
}

// scaled-object-space normal -> world (M = R * S, so world = M * (n / S))
float3 MN_ScaledToWorldNormal(float3 nS, float3 scale)
{
    return normalize(mul((float3x3)GetObjectToWorldMatrix(), nS / scale));
}

#endif
