using System.Collections.Generic;
using UnityEngine;

namespace Mottainai.Client
{
    /// Runtime river flow map (gfx v3 phase 4): a world-anchored ring texture (unwidened x -15..15 m, z period 256 m,
    /// 0.5 m texels) composed from the flow baked per bank tile (Editor: RiverFlowBaker) for both banks, crossfaded on the
    /// centre line, plus swirls and wakes behind the course obstacles. RG = velocity in units of the current (x8, 0.5 = 0),
    /// B = depth (x3 m), A = turbulence. Water normals, foam streaks, leaves and waste drift all read it.
    public sealed class FlowField
    {
        public const float X0 = -15f, SpanX = 30f, Period = 256f, Texel = 0.5f;
        public const int W = 60, H = 512;
        const float Back = 40f, Ahead = 210f, CentreBlend = 2f;
        public const float BedEdge = 10.8f; // |x| of the bank tiles' inner edge (u = -1.2)
        public static FlowField Instance { get; private set; }
        static readonly int TexId = Shader.PropertyToID("_MN_FlowTex");

        public Texture2D Texture => tex;
        readonly Texture2D tex;
        readonly byte[] pix = new byte[W * H * 4];
        readonly float[] vx = new float[W], vz = new float[W], dep = new float[W], tur = new float[W];
        readonly BankTileSet set;
        readonly float hw;
        int seed = int.MinValue;
        long lo = long.MaxValue, hi = long.MinValue;
        bool dirty;
        public int RowsComposed { get; private set; }

        struct Obs { public int id; public float x, z, r; }
        List<Obs> obs = new List<Obs>(64), next = new List<Obs>(64);

        public static FlowField Create(BankTileSet tiles)
        {
            Instance?.Dispose();
            Instance = new FlowField(tiles);
            return Instance;
        }

        FlowField(BankTileSet tiles)
        {
            set = tiles != null && tiles.HasFlow ? tiles : null;
            hw = GameTuning.Current.riverWidth * 0.5f;
            tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true)
            {
                name = "MottainaiFlow", wrapModeU = TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear
            };
            for (long r = 0; r < H; r++) ComposeRow(r);
            Upload();
            Shader.SetGlobalTexture(TexId, tex);
        }

        public void Dispose()
        {
            if (tex != null) Object.Destroy(tex);
            if (Instance == this) Instance = null;
        }

        public bool Baked => set != null;

        /// Shared riverbed profile (bed mesh, flow bake, fallback depth): 2.1 m deep in the middle, -1.03 m at the tile edge.
        public static float BedHeight(float ax)
        {
            float t = Mathf.Clamp01((ax - 2f) / (BedEdge - 2f));
            return Mathf.Lerp(-2.1f, -1.03f, t * t * (3f - 2f * t));
        }

        public void Follow(float raftZ, int courseSeed)
        {
            if (courseSeed != seed) { seed = courseSeed; lo = long.MaxValue; hi = long.MinValue; }
            long r0 = (long)Mathf.Floor((raftZ - Back) / Texel), r1 = (long)Mathf.Floor((raftZ + Ahead) / Texel);
            if (r1 < lo || r0 > hi) { for (long r = r0; r <= r1; r++) ComposeRow(r); }
            else
            {
                for (long r = r0; r < lo; r++) ComposeRow(r);
                for (long r = hi + 1; r <= r1; r++) ComposeRow(r);
            }
            lo = r0; hi = r1;
        }

        // ---------------- obstacles (swirls behind rocks, icebergs, boats, logs) ----------------
        public void BeginObstacles() => next.Clear();
        public void Obstacle(int id, float x, float z, float r) => next.Add(new Obs { id = id, x = x, z = z, r = Mathf.Max(0.3f, r) });

        readonly List<Obs> changed = new List<Obs>(16);

        public void EndObstacles()
        {
            changed.Clear();
            foreach (var n in next) if (!Has(obs, n)) changed.Add(n);
            foreach (var o in obs) if (!Has(next, o)) changed.Add(o);
            (obs, next) = (next, obs); // recompose with the new set
            foreach (var c in changed) Invalidate(c);
        }

        static bool Has(List<Obs> list, Obs o)
        {
            foreach (var p in list) if (p.id == o.id && Mathf.Abs(p.x - o.x) < 0.3f && Mathf.Abs(p.z - o.z) < 0.3f) return true;
            return false;
        }

        void Invalidate(Obs o)
        {
            long a = (long)Mathf.Floor((o.z - 2.5f * o.r - 1f) / Texel), b = (long)Mathf.Floor((o.z + 9f * o.r + 6f) / Texel);
            for (long r = System.Math.Max(a, lo); r <= System.Math.Min(b, hi); r++) ComposeRow(r);
        }

        public void Flush()
        {
            if (!dirty) return;
            Upload();
        }

        void Upload()
        {
            tex.SetPixelData(pix, 0);
            tex.Apply(false, false);
            dirty = false;
        }

        // ---------------- composition ----------------
        void ComposeRow(long R)
        {
            float z = (R + 0.5f) * Texel;
            if (set != null) BaseFromTiles(z);
            else for (int c = 0; c < W; c++) Analytic(X0 + (c + 0.5f) * Texel, z, hw, out vx[c], out vz[c], out dep[c], out tur[c]);
            foreach (var o in obs) Stamp(o, z);
            int ring = (int)(((R % H) + H) % H), p = ring * W * 4;
            for (int c = 0; c < W; c++, p += 4)
            {
                pix[p] = Enc(vx[c] / 8f + 0.5f);
                pix[p + 1] = Enc(vz[c] / 8f + 0.5f);
                pix[p + 2] = Enc(dep[c] / 3f);
                pix[p + 3] = Enc(tur[c]);
            }
            dirty = true;
            RowsComposed++;
        }

        static byte Enc(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        void BaseFromTiles(float z)
        {
            float len = set.length;
            int cell = Mathf.FloorToInt(z / len);
            float zl = z - cell * len;
            int rr = Mathf.Clamp(Mathf.FloorToInt(zl / set.flowTexel), 0, set.flowRows - 1);
            BankTiles.Pick(set, seed, 0, cell, out int tL, out bool mL);
            BankTiles.Pick(set, seed, 1, cell, out int tR, out bool mR);
            var dl = mL ? set.tiles[tL].flowMirror : set.tiles[tL].flow;
            var dr = mR ? set.tiles[tR].flowMirror : set.tiles[tR].flow;
            int nc = set.flowCols;
            for (int c = 0; c < W; c++)
            {
                float x = X0 + (c + 0.5f) * Texel;
                int cr = Mathf.RoundToInt((x - hw - set.flowU0) / set.flowTexel - 0.5f);
                int cl = Mathf.RoundToInt((-x - hw - set.flowU0) / set.flowTexel - 0.5f);
                bool okR = cr >= 0 && cr < nc, okL = cl >= 0 && cl < nc;
                float wr = okR && okL ? SS(-CentreBlend, CentreBlend, x) : okR ? 1f : 0f;
                float ax = 0f, az = 0f, ad = 0f, at = 0f;
                if (okR && wr > 0f) Acc(dr, (rr * nc + cr) * 4, 1f, wr, ref ax, ref az, ref ad, ref at);
                if (okL && wr < 1f) Acc(dl, (rr * nc + cl) * 4, -1f, 1f - wr, ref ax, ref az, ref ad, ref at);
                vx[c] = ax; vz[c] = az; dep[c] = ad; tur[c] = at;
            }
        }

        static void Acc(byte[] d, int i, float sx, float w, ref float ax, ref float az, ref float ad, ref float at)
        {
            ax += sx * (d[i] / 255f - 0.5f) * 8f * w;
            az += (d[i + 1] / 255f - 0.5f) * 8f * w;
            ad += d[i + 2] / 255f * 3f * w;
            at += d[i + 3] / 255f * w;
        }

        static float SS(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

        /// Analytic river (no baked tiles): fast centre, slow banks.
        public static void Analytic(float xu, float z, float hw, out float fx, out float fz, out float depth, out float turb)
        {
            float ax = Mathf.Abs(xu), dShore = hw + 0.4f - ax;
            fx = 0f;
            fz = dShore <= 0f ? 0f : 1.15f * (0.35f + 0.65f * SS(0f, 7f, dShore));
            depth = ax < BedEdge ? -BedHeight(ax) : Mathf.Max(0f, Mathf.Lerp(1.0f, 0f, (ax - BedEdge) / 1.6f));
            turb = 0.25f * (1f - SS(0f, 1.5f, dShore)) + 0.15f * SS(4f, 9f, dShore);
        }

        /// Potential flow around the obstacle, a slow wake and two counter-rotating eddies behind it, foam turbulence.
        void Stamp(Obs o, float z)
        {
            float b = z - o.z, r = o.r;
            if (b < -2.5f * r - 1f || b > 9f * r + 6f) return;
            float w = WaterSim.LakeWiden * WaterSim.LakeF(o.z);
            float xu0 = WaterSim.Unwiden(o.x, o.z);
            float sx = Mathf.Abs(o.x) < WaterSim.LakeKnee + w ? 1f / (1f + w / WaterSim.LakeKnee) : 1f; // unwidened metres per world metre
            float ext = (2.5f * r + 2f) * sx;
            int c0 = Mathf.Max(0, Mathf.FloorToInt((xu0 - ext - X0) / Texel)), c1 = Mathf.Min(W - 1, Mathf.CeilToInt((xu0 + ext - X0) / Texel));
            float r2 = r * r, R = r + 0.5f, G = 1.2f;
            for (int c = c0; c <= c1; c++)
            {
                float a = (X0 + (c + 0.5f) * Texel - xu0) / sx;
                float rho2 = a * a + b * b;
                if (rho2 < r2) { vx[c] = 0f; vz[c] = 0f; tur[c] = 1f; continue; }
                float U = Mathf.Max(0.2f, vz[c]);
                float rho4 = rho2 * rho2;
                float dvz = -U * r2 * (b * b - a * a) / rho4, dvx = -U * 2f * r2 * a * b / rho4;
                float t = 0f;
                if (b > 0f)
                {
                    float ww = r * 0.9f + 0.18f * b;
                    float g = Mathf.Exp(-(a * a) / (ww * ww)) * Mathf.Exp(-b / (7f * r + 2f));
                    dvz -= 0.75f * g * (U + dvz);
                    float cb = 1.7f * r + 0.6f;
                    Eddy(a, b, -0.75f * r, cb, R, -G * U, ref dvx, ref dvz);
                    Eddy(a, b, 0.75f * r, cb, R, G * U, ref dvx, ref dvz);
                    t = 0.85f * g;
                }
                else if (rho2 < 4f * r2) t = 0.5f * (1f - Mathf.Sqrt(rho2) / (2f * r));
                vx[c] += dvx * sx; vz[c] += dvz; tur[c] = Mathf.Max(tur[c], t);
            }
        }

        /// Gaussian vortex, s > 0 counter-clockwise seen from above (x right, z up).
        static void Eddy(float a, float b, float ca, float cb, float R, float s, ref float dvx, ref float dvz)
        {
            float ra = a - ca, rb = b - cb;
            float f = Mathf.Exp(-(ra * ra + rb * rb) / (R * R)) * s / R;
            dvx += -rb * f; dvz += ra * f;
        }

        // ---------------- CPU sampling (same texels as the GPU, bilinear) ----------------
        public static Vector4 Sample(float xu, float z)
        {
            var f = Instance;
            if (f != null && f.TrySample(xu, z, out var v)) return v;
            Analytic(xu, z, GameTuning.Current.riverWidth * 0.5f, out float a, out float b, out float d, out float t);
            return new Vector4(a, b, d, t);
        }

        public static float Depth(float xu, float z) => Sample(xu, z).z;

        bool TrySample(float xu, float z, out Vector4 v)
        {
            v = default;
            float fx = Mathf.Clamp((xu - X0) / Texel - 0.5f, 0f, W - 1.001f), fz = z / Texel - 0.5f;
            int ix = (int)fx; long iz = (long)Mathf.Floor(fz);
            if (iz < lo || iz + 1 > hi) return false;
            float tx = fx - ix, tz = fz - iz;
            v = Vector4.Lerp(Vector4.Lerp(Texel4(ix, iz), Texel4(ix + 1, iz), tx), Vector4.Lerp(Texel4(ix, iz + 1), Texel4(ix + 1, iz + 1), tx), tz);
            return true;
        }

        Vector4 Texel4(int ix, long iz)
        {
            int ring = (int)(((iz % H) + H) % H), p = (ring * W + Mathf.Min(ix, W - 1)) * 4;
            return new Vector4((pix[p] / 255f - 0.5f) * 8f, (pix[p + 1] / 255f - 0.5f) * 8f, pix[p + 2] / 255f * 3f, pix[p + 3] / 255f);
        }
    }
}
