using UnityEngine;

namespace Mottainai
{
    /// Shared procedural noise (mirror of Shaders/Include/MottainaiNoise.hlsl, same hash -> same values on CPU and GPU).
    /// Gradient (Perlin) 2D/3D, FBM, ridged FBM, Worley F1/F2, domain warp, analytic erosion (gullies along the slope).
    /// Visual only: terrain tiles, foam/caustic/cloud textures, wind, CPU wave bob.
    public static class Noise
    {
        public static uint Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du;
            x ^= x >> 15; x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        public static uint Hash(int x, int y, uint seed) => Hash((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ Hash(seed));
        public static uint Hash(int x, int y, int z, uint seed) => Hash((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu ^ Hash(seed));
        public static float Hash01(uint h) => (h & 0xFFFFFF) / 16777216f;

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float Grad(uint h, float x, float y)
        {
            // 8 unit-ish gradient directions
            switch (h & 7)
            {
                case 0: return x + y;
                case 1: return -x + y;
                case 2: return x - y;
                case 3: return -x - y;
                case 4: return x * 1.41421356f;
                case 5: return -x * 1.41421356f;
                case 6: return y * 1.41421356f;
                default: return -y * 1.41421356f;
            }
        }

        static float Grad(uint h, float x, float y, float z)
        {
            switch (h & 15)
            {
                case 0: return x + y; case 1: return -x + y; case 2: return x - y; case 3: return -x - y;
                case 4: return x + z; case 5: return -x + z; case 6: return x - z; case 7: return -x - z;
                case 8: return y + z; case 9: return -y + z; case 10: return y - z; case 11: return -y - z;
                case 12: return x + y; case 13: return -x + y; case 14: return -y + z; default: return -y - z;
            }
        }

        /// Gradient noise, about [-1, 1].
        public static float Perlin(float x, float y, uint seed = 0)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            float u = Fade(fx), v = Fade(fy);
            float a = Grad(Hash(ix, iy, seed), fx, fy);
            float b = Grad(Hash(ix + 1, iy, seed), fx - 1f, fy);
            float c = Grad(Hash(ix, iy + 1, seed), fx, fy - 1f);
            float d = Grad(Hash(ix + 1, iy + 1, seed), fx - 1f, fy - 1f);
            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v) * 0.7071f;
        }

        public static float Perlin(float x, float y, float z, uint seed = 0)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y), iz = Mathf.FloorToInt(z);
            float fx = x - ix, fy = y - iy, fz = z - iz;
            float u = Fade(fx), v = Fade(fy), w = Fade(fz);
            float n000 = Grad(Hash(ix, iy, iz, seed), fx, fy, fz), n100 = Grad(Hash(ix + 1, iy, iz, seed), fx - 1, fy, fz);
            float n010 = Grad(Hash(ix, iy + 1, iz, seed), fx, fy - 1, fz), n110 = Grad(Hash(ix + 1, iy + 1, iz, seed), fx - 1, fy - 1, fz);
            float n001 = Grad(Hash(ix, iy, iz + 1, seed), fx, fy, fz - 1), n101 = Grad(Hash(ix + 1, iy, iz + 1, seed), fx - 1, fy, fz - 1);
            float n011 = Grad(Hash(ix, iy + 1, iz + 1, seed), fx, fy - 1, fz - 1), n111 = Grad(Hash(ix + 1, iy + 1, iz + 1, seed), fx - 1, fy - 1, fz - 1);
            float x00 = Mathf.Lerp(n000, n100, u), x10 = Mathf.Lerp(n010, n110, u), x01 = Mathf.Lerp(n001, n101, u), x11 = Mathf.Lerp(n011, n111, u);
            return Mathf.Lerp(Mathf.Lerp(x00, x10, v), Mathf.Lerp(x01, x11, v), w) * 0.5f;
        }

        /// Fractal sum, normalized to about [-1, 1].
        public static float Fbm(float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f, uint seed = 0)
        {
            float sum = 0f, amp = 1f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += Perlin(x, y, seed + (uint)i * 131u) * amp;
                norm += amp;
                amp *= gain;
                // rotate each octave (~37 deg) to hide the lattice
                float nx = (x * 0.8f - y * 0.6f) * lacunarity, ny = (x * 0.6f + y * 0.8f) * lacunarity;
                x = nx; y = ny;
            }
            return sum / norm;
        }

        /// Ridged multifractal [0, 1]: sharp crests (mountain ridges).
        public static float Ridged(float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f, uint seed = 0)
        {
            float sum = 0f, amp = 0.5f, norm = 0f, prev = 1f;
            for (int i = 0; i < octaves; i++)
            {
                float n = 1f - Mathf.Abs(Perlin(x, y, seed + (uint)i * 197u));
                n *= n;
                sum += n * amp * prev;
                norm += amp;
                prev = Mathf.Clamp01(n * 1.6f);
                amp *= gain;
                float nx = (x * 0.8f - y * 0.6f) * lacunarity, ny = (x * 0.6f + y * 0.8f) * lacunarity;
                x = nx; y = ny;
            }
            return sum / norm;
        }

        /// Worley cellular noise: (F1, F2) distances to the 2 nearest feature points (cell units). F2 - F1 = cracks/caustics.
        public static Vector2 Worley(float x, float y, uint seed = 0)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float f1 = 9f, f2 = 9f;
            for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                {
                    uint h = Hash(ix + ox, iy + oy, seed);
                    float px = ix + ox + Hash01(h), py = iy + oy + Hash01(Hash(h));
                    float dx = px - x, dy = py - y, d = dx * dx + dy * dy;
                    if (d < f1) { f2 = f1; f1 = d; } else if (d < f2) f2 = d;
                }
            return new Vector2(Mathf.Sqrt(f1), Mathf.Sqrt(f2));
        }

        /// Tileable Worley (period in cells), for baked textures.
        public static Vector2 WorleyTiled(float x, float y, int period, uint seed = 0)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float f1 = 9f, f2 = 9f;
            for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                {
                    int cx = ix + ox, cy = iy + oy;
                    int wx = ((cx % period) + period) % period, wy = ((cy % period) + period) % period;
                    uint h = Hash(wx, wy, seed);
                    float px = cx + Hash01(h), py = cy + Hash01(Hash(h));
                    float dx = px - x, dy = py - y, d = dx * dx + dy * dy;
                    if (d < f1) { f2 = f1; f1 = d; } else if (d < f2) f2 = d;
                }
            return new Vector2(Mathf.Sqrt(f1), Mathf.Sqrt(f2));
        }

        /// Domain warp (iq): returns warped coordinates p + amp * fbm-vector(p).
        public static Vector2 Warp(float x, float y, float amp, int octaves = 3, uint seed = 0)
        {
            float qx = Fbm(x, y, octaves, 2f, 0.5f, seed + 11u);
            float qy = Fbm(x + 5.2f, y + 1.3f, octaves, 2f, 0.5f, seed + 23u);
            return new Vector2(x + amp * qx, y + amp * qy);
        }

        /// One octave of analytic erosion noise: oriented cosine ripples, aligned with the slope direction dir,
        /// blended over jittered cells with a Gaussian. Returns (height, d/dx, d/dy) in [-1, 1].
        public static Vector3 ErosionOctave(float x, float y, float dirX, float dirY, uint seed = 0)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            const float F = 2f * Mathf.PI;
            float va = 0f, vdx = 0f, vdy = 0f, wt = 0f;
            for (int j = -2; j <= 1; j++)
                for (int i = -2; i <= 1; i++)
                {
                    uint h = Hash(ix - i, iy - j, seed);
                    float hx = Hash01(h) * 0.5f, hy = Hash01(Hash(h)) * 0.5f;
                    float px = fx + i - hx, py = fy + j - hy;
                    float w = Mathf.Exp(-(px * px + py * py) * 2f);
                    wt += w;
                    float mag = (px * dirX + py * dirY) * F;
                    va += Mathf.Cos(mag) * w;
                    float s = -Mathf.Sin(mag) * w;
                    vdx += s * dirX; vdy += s * dirY;
                }
            return new Vector3(va / wt, vdx / wt, vdy / wt);
        }

        /// Eroded terrain (Clay John style, finite-difference slope): base FBM height carved by erosion octaves that follow
        /// the local slope, so gullies run downhill and ridges stay sharp. Returns height in about [-1, 1].
        public static float Eroded(float x, float y, int baseOctaves, int erosionOctaves, float strength, uint seed = 0)
        {
            const float e = 0.01f;
            float h = Fbm(x, y, baseOctaves, 2f, 0.5f, seed);
            float gx = (Fbm(x + e, y, baseOctaves, 2f, 0.5f, seed) - h) / e;
            float gy = (Fbm(x, y + e, baseOctaves, 2f, 0.5f, seed) - h) / e;
            float freq = 3f, amp = strength, sum = 0f;
            for (int i = 0; i < erosionOctaves; i++)
            {
                float len = Mathf.Sqrt(gx * gx + gy * gy) + 1e-5f;
                // ripples run across the slope -> gullies run along it
                var o = ErosionOctave(x * freq, y * freq, -gy / len, gx / len, seed + 977u + (uint)i * 61u);
                float slope = Mathf.Clamp01(len * 0.6f);
                sum += o.x * amp * slope;
                gx += o.y * amp * freq * 0.5f;
                gy += o.z * amp * freq * 0.5f;
                freq *= 2f; amp *= 0.5f;
            }
            return h + sum;
        }
    }
}
