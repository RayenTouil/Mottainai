using System.IO;
using UnityEditor;
using UnityEngine;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 4: procedural, tileable water textures (no downloads). Detail A = directional swell ripples (5.5 m tile),
    /// detail B = isotropic capillary ripples (1.8 m tile), both integer-wavevector sine spectra (seamless) stored as RG
    /// normals; foam = R lace (Worley cell edges), G streak noise (periodic value fbm), B bubbles. 512 px each.
    /// Batch: -executeMethod Mottainai.EditorTools.WaterTextureBaker.Generate -quit
    public static class WaterTextureBaker
    {
        const int S = 512;

        /// Phase 4 setup in one batch run: water textures, river flow maps, URP tiers (opaque texture, reflection renderer).
        public static void SetupPhase4()
        {
            Generate();
            RiverFlowBaker.Bake();
            GraphicsTiersSetup.Apply();
        }

        [MenuItem("Mottainai/Graphics/Generate Water Textures")]
        public static void Generate()
        {
            Directory.CreateDirectory(TextureImportRules.WaterRoot);
            Write("water_detail_a", Normals(new System.Random(41), 56, 2f, 12f, 75f, 1.6f, 0.38f));
            Write("water_detail_b", Normals(new System.Random(73), 72, 5f, 30f, 180f, 1.3f, 0.42f));
            Write("water_foam", Foam());
            AssetDatabase.Refresh();
            Debug.Log("[WATERTEX] water_detail_a, water_detail_b, water_foam (512 px) -> " + TextureImportRules.WaterRoot);
        }

        static void Write(string name, Color32[] px)
        {
            var t = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
            t.SetPixels32(px);
            t.Apply(false);
            string path = TextureImportRules.WaterRoot + name + ".png";
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        /// Sum of sines with integer wave vectors (tiles exactly). spread = half-angle around +v (flow), deg.
        static Color32[] Normals(System.Random rnd, int count, float kMin, float kMax, float spread, float falloff, float slope)
        {
            var m = new int[count]; var n = new int[count]; var a = new float[count]; var ph = new float[count];
            var used = new System.Collections.Generic.HashSet<long>();
            int c = 0, guard = 0;
            while (c < count && guard++ < 100000)
            {
                float K = kMin + (float)rnd.NextDouble() * (kMax - kMin);
                float th = ((float)rnd.NextDouble() * 2f - 1f) * spread * Mathf.Deg2Rad;
                int mm = Mathf.RoundToInt(K * Mathf.Sin(th)), nn = Mathf.RoundToInt(K * Mathf.Cos(th));
                if (mm == 0 && nn == 0) continue;
                long key = ((long)mm << 32) ^ (uint)nn, neg = ((long)-mm << 32) ^ (uint)-nn;
                if (used.Contains(key) || used.Contains(neg)) continue;
                used.Add(key);
                m[c] = mm; n[c] = nn;
                a[c] = Mathf.Pow(Mathf.Sqrt(mm * mm + nn * nn), -falloff) * (0.6f + 0.4f * (float)rnd.NextDouble());
                ph[c] = (float)rnd.NextDouble() * Mathf.PI * 2f;
                c++;
            }
            var gx = new float[S * S]; var gy = new float[S * S];
            double rms = 0;
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float u = (float)x / S, v = (float)y / S, sx = 0f, sy = 0f;
                    for (int i = 0; i < c; i++)
                    {
                        float cs = Mathf.Cos(2f * Mathf.PI * (m[i] * u + n[i] * v) + ph[i]) * a[i] * 2f * Mathf.PI;
                        sx += cs * m[i]; sy += cs * n[i];
                    }
                    gx[y * S + x] = sx; gy[y * S + x] = sy;
                    rms += sx * sx + sy * sy;
                }
            float scale = slope / Mathf.Sqrt((float)(rms / (S * S)));
            var px = new Color32[S * S];
            for (int i = 0; i < px.Length; i++)
            {
                var nrm = new Vector3(-gx[i] * scale, -gy[i] * scale, 1f).normalized;
                px[i] = new Color32(B(nrm.x * 0.5f + 0.5f), B(nrm.y * 0.5f + 0.5f), B(nrm.z), 255);
            }
            return px;
        }

        static byte B(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static Color32[] Foam()
        {
            var px = new Color32[S * S];
            var p9 = Points(9, 11); var p18 = Points(18, 23); var p22 = Points(22, 37);
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float u = (x + 0.5f) / S, v = (y + 0.5f) / S;
                    Worley(p9, 9, u, v, out float f1a, out float f2a, out _);
                    Worley(p18, 18, u, v, out float f1b, out float f2b, out _);
                    float breakup = Fbm(u, v, 6, 4, 5);
                    float lace = Mathf.Max(1f - SS(0f, 0.11f, (f2a - f1a) * 9f), 0.6f * (1f - SS(0f, 0.12f, (f2b - f1b) * 18f)));
                    lace *= SS(0.25f, 0.7f, breakup + 0.15f);
                    float streak = Fbm(u, v, 8, 4, 9);
                    Worley(p22, 22, u, v, out float f1c, out _, out float size);
                    float bub = 1f - SS(0.12f + 0.2f * size, 0.3f + 0.25f * size, f1c * 22f);
                    px[y * S + x] = new Color32(B(lace), B(streak), B(bub), 255);
                }
            return px;
        }

        static float SS(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

        static Vector3[] Points(int n, int seed)
        {
            var r = new System.Random(seed);
            var p = new Vector3[n * n];
            for (int i = 0; i < p.Length; i++) p[i] = new Vector3((float)r.NextDouble(), (float)r.NextDouble(), (float)r.NextDouble());
            return p;
        }

        /// Periodic Worley: F1, F2 in tile units, z = random value of the nearest cell.
        static void Worley(Vector3[] pts, int n, float u, float v, out float f1, out float f2, out float id)
        {
            f1 = f2 = 9f; id = 0f;
            int cx = Mathf.FloorToInt(u * n), cy = Mathf.FloorToInt(v * n);
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cx + dx, gy = cy + dy;
                    var p = pts[((gy % n + n) % n) * n + ((gx % n + n) % n)];
                    float px = (gx + p.x) / n, py = (gy + p.y) / n;
                    float d = Mathf.Sqrt((px - u) * (px - u) + (py - v) * (py - v));
                    if (d < f1) { f2 = f1; f1 = d; id = p.z; } else if (d < f2) f2 = d;
                }
        }

        /// Periodic value-noise fbm on an n-cell lattice (doubling per octave).
        static float Fbm(float u, float v, int n, int oct, int seed)
        {
            float s = 0f, amp = 0.5f, norm = 0f;
            for (int o = 0; o < oct; o++)
            {
                s += amp * Value(u * n, v * n, n, seed + o * 17);
                norm += amp; amp *= 0.5f; n *= 2;
            }
            return s / norm;
        }

        static float Value(float x, float y, int n, int seed)
        {
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float H(int i, int j) { i = (i % n + n) % n; j = (j % n + n) % n; uint h = (uint)(i * 374761393 + j * 668265263 + seed * 1442695041); h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFF) / 65535f; }
            return Mathf.Lerp(Mathf.Lerp(H(x0, y0), H(x0 + 1, y0), fx), Mathf.Lerp(H(x0, y0 + 1), H(x0 + 1, y0 + 1), fx), fy);
        }
    }
}
