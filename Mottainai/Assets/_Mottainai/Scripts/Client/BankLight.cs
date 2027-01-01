using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace Mottainai.Client
{
    /// gfx v3 phase 5 baked bank light: sun visibility (R) through the bank forest + ambient occlusion under it (G) + sun
    /// visibility of the far forest only (B: trees that cast no realtime shadow on High/Ultra, see RealtimeBand), baked
    /// once per placed tile from the real instances (tier density, lake widening, neighbour spill) into a world-space ring
    /// texture (MottainaiBakedLight.hlsl). Low: its only cast shadow (+ blobs). High/Ultra: realtime near, baked past the
    /// shadow distance, AO everywhere. Time-sliced on device, synchronous in batch mode (shots/QA).
    public class BankLight : MonoBehaviour
    {
        public const float Texel = 0.75f, X0 = -120f;
        public const int NX = 320, NZ = 512, RowsPerCell = 64; // 240 m x 384 m ring; 48 m cells
        const int RowsPerFrame = 12, CastersPerFrame = 48;
        public struct Caster { public Vector3 p; public Flora kind; public float scale; }
        /// High/Ultra: only casters within this distance of the river edge (unwidened) render realtime shadows; farther
        /// ones are in channel B and mixed in with min() (no overlap, no double shadow).
        public const float RealtimeBand = 45f;
        public static bool IsRealtimeCaster(Vector3 p, float hw) => Mathf.Abs(WaterSim.Unwiden(p.x, p.z)) < hw + RealtimeBand;

        public static BankLight Instance { get; private set; }
        public static bool Busy => Instance != null && Instance.job != null;
        public static bool Synchronous = Application.isBatchMode; // stills: bake at once; benches clear it to measure the device path
        public Texture2D Texture => tex;

        static readonly int TexId = Shader.PropertyToID("_MN_BakedLight"), RectId = Shader.PropertyToID("_MN_BakedRect");
        BankTiles banks;
        Texture2D tex;
        readonly Dictionary<int, int> baked = new Dictionary<int, int>(); // cell -> stamp
        readonly Queue<Job> queue = new Queue<Job>();
        Job job;

        class Job
        {
            public int ca, cb, rows, stamp, stage, next;
            public float[] h, vis, ao, far;
            public Caster[] casters;
        }

        public static BankLight Create(BankTiles b)
        {
            var l = b.gameObject.AddComponent<BankLight>();
            l.banks = b;
            l.tex = new Texture2D(NX, NZ, TextureFormat.RGBA32, false, true)
            { name = "BankLight", wrapModeU = TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            var px = l.tex.GetPixelData<byte>(0);
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            l.tex.Apply(false);
            Instance = l;
            l.Publish(true);
            return l;
        }

        void Publish(bool on)
        {
            Shader.SetGlobalTexture(TexId, tex);
            Shader.SetGlobalVector(RectId, new Vector4(X0, 1f / (NX * Texel), 1f / (NZ * Texel), on ? 1f : 0f));
        }

        void OnEnable() { if (tex != null) Publish(true); }
        void OnDisable() { Shader.SetGlobalVector(RectId, Vector4.zero); }
        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (tex != null) Destroy(tex);
        }

        /// Called after every scatter rebuild with the live casters of cells c0..c1. Bakes cells whose stamp changed plus
        /// the neighbour their long shadows spill into.
        public void Request(int c0, int c1, int stamp, List<Caster> casters)
        {
            int spill = SkyProfile.Loaded && SkyProfile.SunDir.z > 0f ? -1 : 1; // shadows run away from the sun
            int lo = int.MaxValue, hi = int.MinValue;
            for (int c = c0; c <= c1; c++)
            {
                if (baked.TryGetValue(c, out int s) && s == stamp) continue;
                lo = Mathf.Min(lo, Mathf.Min(c, c + spill)); hi = Mathf.Max(hi, Mathf.Max(c, c + spill));
            }
            if (lo > hi) return;
            lo = Mathf.Max(lo, c0); hi = Mathf.Min(hi, c1);
            var j = new Job { ca = lo, cb = hi, stamp = stamp, rows = (hi - lo + 1) * RowsPerCell, casters = casters.ToArray() };
            j.h = new float[j.rows * NX]; j.vis = new float[j.h.Length]; j.ao = new float[j.h.Length]; j.far = new float[j.h.Length];
            for (int i = 0; i < j.vis.Length; i++) { j.vis[i] = 1f; j.ao[i] = 1f; j.far[i] = 1f; }
            for (int c = lo; c <= hi; c++) { baked.Remove(c); baked.Remove(c - 8); baked.Remove(c + 8); }
            queue.Enqueue(j);
            if (Synchronous) while (Step()) { }
        }

        void Update() => Step();

        bool Step()
        {
            if (job == null)
            {
                if (queue.Count == 0) return false;
                job = queue.Dequeue();
                Write(job, true); // neutral rows while baking (stale ring content would show for a few frames)
            }
            Advance(job);
            if (job.stage == 2)
            {
                Write(job, false);
                for (int c = job.ca; c <= job.cb; c++) baked[c] = job.stamp;
                job = null;
            }
            return job != null || queue.Count > 0;
        }

        void Advance(Job j)
        {
            if (j.stage == 0)
            {
                int end = Mathf.Min(j.rows, j.next + (Synchronous ? j.rows : RowsPerFrame));
                for (int r = j.next; r < end; r++) Heights(j, r);
                j.next = end;
                if (end >= j.rows) { j.stage = 1; j.next = 0; }
                return;
            }
            int cend = Mathf.Min(j.casters.Length, j.next + (Synchronous ? j.casters.Length : CastersPerFrame));
            var s = SkyProfile.Loaded ? SkyProfile.SunDir : new Vector3(0.6f, 0.45f, 0.6f).normalized;
            for (int i = j.next; i < cend; i++) Rasterise(j, j.casters[i], s);
            j.next = cend;
            if (cend >= j.casters.Length) j.stage = 2;
        }

        void Heights(Job j, int r)
        {
            float len = BankTileLen, z = j.ca * len + (r + 0.5f) * Texel, hw = GameTuning.Current.riverWidth * 0.5f;
            int cell = Mathf.FloorToInt(z / len), o = r * NX;
            float zl = z - cell * len;
            banks.Pick(0, cell, out int tl, out bool ml);
            banks.Pick(1, cell, out int tr, out bool mr);
            var set = banks.Set;
            for (int i = 0; i < NX; i++)
            {
                float x = X0 + (i + 0.5f) * Texel, ux = WaterSim.Unwiden(x, z), au = Mathf.Abs(ux);
                j.h[o + i] = au <= hw ? 0f : ux >= 0f ? set.Height(tr, au - hw, mr ? len - zl : zl) : set.Height(tl, au - hw, ml ? len - zl : zl);
            }
        }

        float BankTileLen => banks.Set.length;

        // caster volume (object space, per unit scale): ellipsoid centre y, radii, crown opacity, AO strength
        static void Shape(Flora k, out float cy, out Vector3 r, out float opacity, out float aoK)
        {
            switch (k)
            {
                case Flora.Pine: cy = 3.2f; r = new Vector3(1.0f, 2.1f, 1.0f); opacity = 0.9f; aoK = 0.45f; break;
                case Flora.Round: cy = 3.1f; r = new Vector3(1.45f, 1.25f, 1.45f); opacity = 0.85f; aoK = 0.45f; break;
                case Flora.Bush: cy = 0.35f; r = new Vector3(0.75f, 0.5f, 0.7f); opacity = 0.8f; aoK = 0.35f; break;
                default: cy = 0.1f; r = new Vector3(1.3f, 0.9f, 1.15f); opacity = 1f; aoK = 0.4f; break;
            }
        }

        void Rasterise(Job j, Caster c, Vector3 s)
        {
            Shape(c.kind, out float cy, out Vector3 r, out float opacity, out float aoK);
            bool farCaster = !IsRealtimeCaster(c.p, GameTuning.Current.riverWidth * 0.5f);
            r *= c.scale;
            var C = c.p + new Vector3(0f, cy * c.scale, 0f);
            float rh = Mathf.Max(r.x, r.z);
            float sh = Mathf.Max(1e-3f, Mathf.Sqrt(s.x * s.x + s.z * s.z)), tanEl = Mathf.Max(0.05f, s.y / sh);
            var d = new Vector2(-s.x / sh, -s.z / sh); var n = new Vector2(-d.y, d.x);
            float t0 = -rh * 1.2f, t1 = (C.y + r.y + 0.3f) / tanEl + rh * 1.2f, w = rh * 1.25f;
            var cxz = new Vector2(C.x, C.z);
            var q0 = cxz + d * t0 - n * w; var q1 = cxz + d * t1 - n * w; var q2 = cxz + d * t1 + n * w; var q3 = cxz + d * t0 + n * w;
            var inv = new Vector3(1f / r.x, 1f / r.y, 1f / r.z);
            var dir = Vector3.Scale(s, inv); float dd = Vector3.Dot(dir, dir);
            float zBase = j.ca * BankTileLen;
            int r0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(Mathf.Min(q0.y, q1.y), Mathf.Min(q2.y, q3.y)) - zBase) / Texel));
            int r1 = Mathf.Min(j.rows - 1, Mathf.CeilToInt((Mathf.Max(Mathf.Max(q0.y, q1.y), Mathf.Max(q2.y, q3.y)) - zBase) / Texel));
            for (int row = r0; row <= r1; row++)
            {
                float z = zBase + (row + 0.5f) * Texel, xa = float.MaxValue, xb = float.MinValue;
                Edge(q0, q1, z, ref xa, ref xb); Edge(q1, q2, z, ref xa, ref xb); Edge(q2, q3, z, ref xa, ref xb); Edge(q3, q0, z, ref xa, ref xb);
                if (xa > xb) continue;
                int i0 = Mathf.Max(0, Mathf.FloorToInt((xa - X0) / Texel)), i1 = Mathf.Min(NX - 1, Mathf.CeilToInt((xb - X0) / Texel));
                int o = row * NX;
                for (int i = i0; i <= i1; i++)
                {
                    var o3 = new Vector3((X0 + (i + 0.5f) * Texel - C.x) * inv.x, (j.h[o + i] - C.y) * inv.y, (z - C.z) * inv.z);
                    float t = Mathf.Max(0f, -Vector3.Dot(o3, dir) / dd);
                    float dist = (o3 + dir * t).magnitude;
                    if (dist >= 1.15f) continue;
                    float a = 1f - Mathf.SmoothStep(0f, 1f, (dist - 0.7f) / 0.45f);
                    j.vis[o + i] *= 1f - a * opacity;
                    if (farCaster) j.far[o + i] *= 1f - a * opacity;
                }
            }
            // AO: canopy / rock occlusion around the base
            float ra = rh * 1.7f + 0.4f;
            int ar0 = Mathf.Max(0, Mathf.FloorToInt((c.p.z - ra - zBase) / Texel)), ar1 = Mathf.Min(j.rows - 1, Mathf.CeilToInt((c.p.z + ra - zBase) / Texel));
            int ai0 = Mathf.Max(0, Mathf.FloorToInt((c.p.x - ra - X0) / Texel)), ai1 = Mathf.Min(NX - 1, Mathf.CeilToInt((c.p.x + ra - X0) / Texel));
            for (int row = ar0; row <= ar1; row++)
            {
                float dz = zBase + (row + 0.5f) * Texel - c.p.z;
                for (int i = ai0; i <= ai1; i++)
                {
                    float dx = X0 + (i + 0.5f) * Texel - c.p.x, q = Mathf.Sqrt(dx * dx + dz * dz) / ra;
                    if (q >= 1f) continue;
                    j.ao[row * NX + i] *= 1f - aoK * (1f - q) * (1f - q);
                }
            }
        }

        static byte B(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static void Edge(Vector2 a, Vector2 b, float z, ref float xa, ref float xb)
        {
            if ((a.y - z) * (b.y - z) > 0f || Mathf.Abs(b.y - a.y) < 1e-5f) return;
            float x = a.x + (z - a.y) / (b.y - a.y) * (b.x - a.x);
            xa = Mathf.Min(xa, x); xb = Mathf.Max(xb, x);
        }

        void Write(Job j, bool neutral)
        {
            NativeArray<byte> px = tex.GetPixelData<byte>(0);
            for (int r = 0; r < j.rows; r++)
            {
                int ring = (((j.ca * RowsPerCell + r) % NZ) + NZ) % NZ, o = ring * NX * 4, src = r * NX;
                for (int i = 0; i < NX; i++)
                {
                    int q = o + i * 4;
                    px[q] = neutral ? (byte)255 : B(j.vis[src + i]);
                    px[q + 1] = neutral ? (byte)255 : B(j.ao[src + i]);
                    px[q + 2] = neutral ? (byte)255 : B(j.far[src + i]);
                    px[q + 3] = 255;
                }
            }
            tex.Apply(false);
        }
    }
}
