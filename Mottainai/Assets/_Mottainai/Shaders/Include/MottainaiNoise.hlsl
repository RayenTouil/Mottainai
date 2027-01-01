// Shared procedural noise, mirror of Scripts/Core/Noise.cs (same integer hash -> CPU == GPU).
// Include: #include "Assets/_Mottainai/Shaders/Include/MottainaiNoise.hlsl"
#ifndef MOTTAINAI_NOISE_INCLUDED
#define MOTTAINAI_NOISE_INCLUDED

uint MN_Hash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352du;
    x ^= x >> 15; x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}
uint MN_Hash2(int2 p, uint seed) { return MN_Hash((uint)p.x * 0x8da6b343u ^ (uint)p.y * 0xd8163841u ^ MN_Hash(seed)); }
uint MN_Hash3(int3 p, uint seed) { return MN_Hash((uint)p.x * 0x8da6b343u ^ (uint)p.y * 0xd8163841u ^ (uint)p.z * 0xcb1ab31fu ^ MN_Hash(seed)); }
float MN_Hash01(uint h) { return (h & 0xFFFFFFu) / 16777216.0; }
float MN_Fade(float t) { return t * t * t * (t * (t * 6.0 - 15.0) + 10.0); }

float MN_Grad2(uint h, float2 f)
{
    uint k = h & 7u;
    if (k == 0u) return f.x + f.y;
    if (k == 1u) return -f.x + f.y;
    if (k == 2u) return f.x - f.y;
    if (k == 3u) return -f.x - f.y;
    if (k == 4u) return f.x * 1.41421356;
    if (k == 5u) return -f.x * 1.41421356;
    if (k == 6u) return f.y * 1.41421356;
    return -f.y * 1.41421356;
}

// gradient noise about [-1, 1]
float MN_Perlin(float2 p, uint seed)
{
    int2 i = (int2)floor(p);
    float2 f = p - floor(p);
    float u = MN_Fade(f.x), v = MN_Fade(f.y);
    float a = MN_Grad2(MN_Hash2(i, seed), f);
    float b = MN_Grad2(MN_Hash2(i + int2(1, 0), seed), f - float2(1, 0));
    float c = MN_Grad2(MN_Hash2(i + int2(0, 1), seed), f - float2(0, 1));
    float d = MN_Grad2(MN_Hash2(i + int2(1, 1), seed), f - float2(1, 1));
    return lerp(lerp(a, b, u), lerp(c, d, u), v) * 0.7071;
}

float MN_Fbm(float2 p, int octaves, uint seed)
{
    float sum = 0.0, amp = 1.0, norm = 0.0;
    [loop] for (int i = 0; i < octaves; i++)
    {
        sum += MN_Perlin(p, seed + (uint)i * 131u) * amp;
        norm += amp;
        amp *= 0.5;
        p = float2(p.x * 0.8 - p.y * 0.6, p.x * 0.6 + p.y * 0.8) * 2.0;
    }
    return sum / norm;
}

// (F1, F2) cell distances
float2 MN_Worley(float2 p, uint seed)
{
    int2 i = (int2)floor(p);
    float f1 = 9.0, f2 = 9.0;
    [unroll] for (int oy = -1; oy <= 1; oy++)
    [unroll] for (int ox = -1; ox <= 1; ox++)
    {
        int2 c = i + int2(ox, oy);
        uint h = MN_Hash2(c, seed);
        float2 fp = float2(c) + float2(MN_Hash01(h), MN_Hash01(MN_Hash(h)));
        float2 d2 = fp - p;
        float d = dot(d2, d2);
        if (d < f1) { f2 = f1; f1 = d; } else if (d < f2) f2 = d;
    }
    return sqrt(float2(f1, f2));
}

float2 MN_Warp(float2 p, float amp, int octaves, uint seed)
{
    float qx = MN_Fbm(p, octaves, seed + 11u);
    float qy = MN_Fbm(p + float2(5.2, 1.3), octaves, seed + 23u);
    return p + amp * float2(qx, qy);
}

// cheap value noise for per-pixel use on mobile (1 hash per corner, no gradients)
float MN_Value(float2 p, uint seed)
{
    int2 i = (int2)floor(p);
    float2 f = p - floor(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = MN_Hash01(MN_Hash2(i, seed)), b = MN_Hash01(MN_Hash2(i + int2(1, 0), seed));
    float c = MN_Hash01(MN_Hash2(i + int2(0, 1), seed)), d = MN_Hash01(MN_Hash2(i + int2(1, 1), seed));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

#endif
