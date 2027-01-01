// gfx v3 phase 5: evening atmosphere shared by every Mottainai shader (globals from SkyProfile.Apply).
// Height fog (exponential, integrated along the view ray) + a far-clip guard; the haze colour is the blurred HDRI sky in the
// view direction (warm toward the sun, blue away) plus Mie forward scattering, so distant hills fade into the sky behind them.
// Evaluated per vertex (MN_AtmosVS -> float4 rgb inscatter, a amount), applied per pixel (MN_ApplyAtmos).
#ifndef MOTTAINAI_ATMOSPHERE_INCLUDED
#define MOTTAINAI_ATMOSPHERE_INCLUDED

TEXTURE2D(_MN_SkyTex); SAMPLER(sampler_MN_SkyTex);
float4 _MN_SkyRot;   // x cos yaw, y sin yaw, z haze mip, w horizon haze strength
float4 _MN_SunDirW;  // xyz towards the sun (world), w cos(sun radius)
float4 _MN_SunColW;  // rgb sun colour * intensity, w intensity
float4 _MN_Fog;      // x density (1/m), y height falloff (1/m), z base height, w start distance
float4 _MN_FogB;     // x Mie strength, y Mie g, z far-clip guard start, w end
float4 _MN_HazeS;    // rgb horizon haze toward the sun
float4 _MN_HazeA;    // rgb horizon haze away from the sun (Rayleigh blue), w tint weight over the raw sky

// equirect lookup, same mapping as SkyBaker: u = atan2(x, z) / 2pi + 0.5, v = 0.5 + asin(y) / pi, yaw-rotated
float2 MN_SkyUV(float3 d)
{
    float c = _MN_SkyRot.x, s = _MN_SkyRot.y;
    float3 r = float3(d.x * c - d.z * s, d.y, d.x * s + d.z * c);
    return float2(atan2(r.x, r.z) * (0.5 * INV_PI) + 0.5, 0.5 + asin(clamp(r.y, -1.0, 1.0)) * INV_PI);
}

float3 MN_SkyLod(float3 d, float lod) { return SAMPLE_TEXTURE2D_LOD(_MN_SkyTex, sampler_MN_SkyTex, MN_SkyUV(d), lod).rgb; }

float MN_HG(float mu, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / (4.0 * PI * pow(max(1e-4, 1.0 + g2 - 2.0 * g * mu), 1.5));
}

// colour of the air between the eye and the horizon in direction v
float3 MN_Inscatter(float3 v)
{
    float3 hd = normalize(float3(v.x, max(v.y, 0.02), v.z));
    float3 sky = MN_SkyLod(hd, _MN_SkyRot.z);
    float ws = saturate(dot(v, _MN_SunDirW.xyz) * 0.5 + 0.5);
    sky = lerp(sky, lerp(_MN_HazeA.rgb, _MN_HazeS.rgb, ws * ws * ws), _MN_HazeA.w); // warm toward the sun, blue away
    return sky + _MN_SunColW.rgb * (_MN_FogB.x * MN_HG(dot(v, _MN_SunDirW.xyz), _MN_FogB.y));
}

float MN_FogAmount(float dist, float dy, float camY)
{
    float f = _MN_Fog.y, fdy = f * dy;
    float ht = abs(fdy) > 1e-3 ? (1.0 - exp(-fdy)) / fdy : 1.0;
    float od = _MN_Fog.x * exp(-f * (camY - _MN_Fog.z)) * ht * max(dist - _MN_Fog.w, 0.0);
    return max(1.0 - exp(-od), smoothstep(_MN_FogB.z, _MN_FogB.w, dist));
}

float4 MN_AtmosVS(float3 positionWS)
{
    float3 dv = positionWS - _WorldSpaceCameraPos;
    float dist = length(dv);
    float3 v = dv / max(dist, 1e-3);
    return float4(MN_Inscatter(v), MN_FogAmount(dist, dv.y, _WorldSpaceCameraPos.y));
}

float3 MN_ApplyAtmos(float3 c, float4 atm) { return lerp(c, atm.rgb, saturate(atm.a)); }

#endif
