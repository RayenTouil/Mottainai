// Shared water model (gfx v3 phase 4). Mirrors Client/WaterSim.cs exactly: the CPU raft/waste bobbing evaluates the same
// Gerstner waves, lake widening and flow field. All inputs are globals pushed by WaterSim.Push() once per frame.
#ifndef MOTTAINAI_WATER_INCLUDED
#define MOTTAINAI_WATER_INCLUDED

#define MN_WAVES 4
float4 _MN_Wave[MN_WAVES];   // dir.x, dir.z, k (rad/m), amplitude (m)
float4 _MN_WaveB[MN_WAVES];  // omega (rad/s), choppiness Q, phase, 0
float4 _MN_WaterP;           // time (s), advection offset along +z (m), clarity 0..1, planar reflection available
float4 _MN_Lake;             // lake start z, 1 / ramp length, widen per bank (m), widen knee |x| (m)
float4 _MN_LakeB;            // wave damping in the lake, flow speed in the lake, current (m/s), lake cube available
float4 _MN_FlowRect;         // x0, 1 / span x, 1 / ring period z, uniform advection rate (m/s)
TEXTURE2D(_MN_FlowTex); SAMPLER(sampler_MN_FlowTex); // RG flow (x8 m/s, 0.5 = 0), B depth (x3 m), A turbulence

float MN_LakeF(float z)
{
    float t = saturate((z - _MN_Lake.x) * _MN_Lake.y);
    return t * t * (3.0 - 2.0 * t);
}

// the river opens into the lake: banks shift outward rigidly beyond the knee, the riverbed stretches inside it
float MN_Widen(float x, float z)
{
    float w = _MN_Lake.z * MN_LakeF(z), b = _MN_Lake.w, ax = abs(x);
    float nx = ax < b ? ax * (1.0 + w / b) : ax + w;
    return x < 0.0 ? -nx : nx;
}

float MN_Unwiden(float x, float z)
{
    float w = _MN_Lake.z * MN_LakeF(z), b = _MN_Lake.w, ax = abs(x);
    float nx = ax < b + w ? ax / (1.0 + w / b) : ax - w;
    return x < 0.0 ? -nx : nx;
}

float3 MN_WidenWS(float3 p) { p.x = MN_Widen(p.x, p.z); return p; }

// decoded flow at an unwidened position: xy = velocity in units of the current, z = depth (m), w = turbulence
float4 MN_FlowSample(float xu, float z)
{
    float2 uv = float2((xu - _MN_FlowRect.x) * _MN_FlowRect.y, z * _MN_FlowRect.z);
    float4 r = SAMPLE_TEXTURE2D_LOD(_MN_FlowTex, sampler_MN_FlowTex, uv, 0);
    return float4((r.xy - 0.5) * 8.0, r.z * 3.0, r.w);
}

// wave amplitude scale: dies out in the shallows, x0.2 on the mirror lake
float MN_WaveDamp(float depth, float z)
{
    return saturate(depth / 0.7) * lerp(1.0, _MN_LakeB.x, MN_LakeF(z));
}

// Gerstner displacement of rest point p (world xz). n = surface normal, jac = horizontal compression (crest foam).
float3 MN_Gerstner(float2 p, float damp, out float3 n, out float jac)
{
    float3 d = 0;
    float3 g = float3(0, 1, 0);
    float2 q = p - float2(0.0, _MN_WaterP.y);
    [unroll] for (int i = 0; i < MN_WAVES; i++)
    {
        float4 w = _MN_Wave[i], wb = _MN_WaveB[i];
        float a = w.w * damp;
        float th = w.z * dot(w.xy, q) - wb.x * _MN_WaterP.x + wb.z;
        float s, c;
        sincos(th, s, c);
        d.xz += wb.y * a * w.xy * c;
        d.y += a * s;
        float ka = w.z * a;
        g.xz -= w.xy * ka * c;
        g.y -= wb.y * ka * s;
    }
    n = normalize(g);
    jac = g.y;
    return d;
}

#endif
