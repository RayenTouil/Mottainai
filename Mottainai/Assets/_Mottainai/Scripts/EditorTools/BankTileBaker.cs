using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mottainai.Client;
using Unity.Collections;
using Unity.Jobs;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.EditorTools
{
    /// Bakes the forested valley around the river into reusable bank tiles (heightfield + analytic erosion noise,
    /// 3 LOD meshes with normals, tangents, UVs, vertex colours, baked scatter). Runtime only picks/mirrors tiles by seed.
    public static class BankTileBaker
    {
        public const string AssetPath = "Assets/_Mottainai/Resources/Generated/BankTiles.asset";
        const float L = 48f, Band = 10f, U0 = -1.2f, U1 = 92f;
        const int Rows = 49; // 1 m along z at LOD0
        // edge types per tile: 3 x (0,0), 3 x (1,1), 4 x (0,1); (1,0) = (0,1) mirrored along z
        static readonly int[,] Edges = { { 0, 0 }, { 0, 0 }, { 0, 0 }, { 1, 1 }, { 1, 1 }, { 1, 1 }, { 0, 1 }, { 0, 1 }, { 0, 1 }, { 0, 1 } };

        [MenuItem("Mottainai/Graphics/Generate Bank Tiles")]
        public static void Generate()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var us = USamples();
            int nu = us.Length, tileCount = Edges.GetLength(0);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(AssetPath));
            var set = AssetDatabase.LoadAssetAtPath<BankTileSet>(AssetPath);
            if (set == null) { set = ScriptableObject.CreateInstance<BankTileSet>(); AssetDatabase.CreateAsset(set, AssetPath); }
            // reuse mesh sub-assets by name: an identical re-bake keeps the file (and its LFS object) unchanged
            var old = new Dictionary<string, Mesh>();
            foreach (var o in AssetDatabase.LoadAllAssetRepresentationsAtPath(AssetPath)) if (o is Mesh om) old[om.name] = om;
            var used = new HashSet<string>();
            set.length = L; set.u = us; set.rows = Rows;
            set.tiles = new BankTileSet.Tile[tileCount];
            long verts = 0, tris = 0;
            for (int t = 0; t < tileCount; t++)
            {
                var job = new SampleJob { tile = t, e0 = Edges[t, 0], e1 = Edges[t, 1], nu = nu, us = new NativeArray<float>(us, Allocator.TempJob), outS = new NativeArray<Sample>(nu * Rows, Allocator.TempJob) };
                job.Schedule(nu * Rows, 16).Complete(); // Jobs on worker threads; Burst skipped (see DECISIONS.md)
                var s = job.outS.ToArray();
                job.us.Dispose(); job.outS.Dispose();

                var tile = new BankTileSet.Tile { edgeStart = Edges[t, 0], edgeEnd = Edges[t, 1], heights = new float[nu * Rows] };
                for (int i = 0; i < s.Length; i++) tile.heights[i] = s[i].h;
                var lods = new Mesh[3];
                for (int l = 0; l < 3; l++)
                {
                    string name = $"bankTile{t}_lod{l}";
                    bool reuse = old.TryGetValue(name, out var m);
                    if (!reuse) m = new Mesh { name = name };
                    BuildMesh(m, s, us, l);
                    MeshUtility.SetMeshCompression(m, ModelImporterMeshCompression.Medium);
                    if (!reuse) AssetDatabase.AddObjectToAsset(m, set);
                    used.Add(name);
                    lods[l] = m;
                }
                tile.lod0 = lods[0]; tile.lod1 = lods[1]; tile.lod2 = lods[2];
                verts += tile.lod0.vertexCount; tris += tile.lod0.triangles.Length / 3;
                tile.scatter = Scatter(t, s, us);
                set.tiles[t] = tile;
            }
            foreach (var kv in old) if (!used.Contains(kv.Key)) Object.DestroyImmediate(kv.Value, true);
            RiverFlowBaker.BakeInto(set); // phase 4 flow maps travel with the tiles
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(AssetPath);
            Debug.Log($"[BANKTILES] {tileCount} tiles {L} m x {U1 - U0:F0} m, LOD0 {verts / tileCount} verts / {tris / tileCount} tris per tile, scatter {System.Linq.Enumerable.Sum(set.tiles, x => x.scatter.Length)} points, {sw.ElapsedMilliseconds} ms -> {AssetPath}");
        }

        /// Phase 2 QA: seam continuity for every pair that can meet, river lane kept clear, runtime picker consistency,
        /// deterministic re-bake. Batch: -executeMethod Mottainai.EditorTools.BankTileBaker.Validate -quit (exit 1 on failure).
        public static void Validate()
        {
            var set = AssetDatabase.LoadAssetAtPath<BankTileSet>(AssetPath);
            bool ok = set != null;
            if (!ok) { Debug.LogError("[BANKTILES] QA FAIL: asset missing"); EditorApplication.Exit(1); return; }
            int nu = set.u.Length, last = set.rows - 1;
            // world-order edge rows of a tile: mirrored tiles swap start/end
            float H(int t, bool mirror, bool end, int i) => set.tiles[t].heights[((end ^ mirror) ? last : 0) * nu + i];
            float maxDh = 0f, minDot = 1f; int pairs = 0;
            var seamKinks = new List<float>(); var innerKinks = new List<float>();
            float Kink(float before, float after) => 1f - Vector3.Dot(new Vector3(0f, 1f, -before).normalized, new Vector3(0f, 1f, -after).normalized);
            // LOD0 vertex normal at a seam vertex, world order (mirror flips z)
            Vector3 N(int t, bool mirror, bool end, int i) { var n = set.tiles[t].lod0.normals[((end ^ mirror) ? last : 0) * nu + i]; if (mirror) n.z = -n.z; return n; }
            for (int a = 0; a < set.tiles.Length; a++)
            {
                var hs = set.tiles[a].heights;
                for (int j = 1; j < last; j++) for (int i = 0; i < nu; i++) innerKinks.Add(Kink(hs[j * nu + i] - hs[(j - 1) * nu + i], hs[(j + 1) * nu + i] - hs[j * nu + i]));
                for (int b = 0; b < set.tiles.Length; b++)
                    for (int m = 0; m < 4; m++)
                    {
                        bool ma = (m & 1) != 0, mb = (m & 2) != 0;
                        var A = set.tiles[a]; var B = set.tiles[b];
                        int aEnd = ma ? A.edgeStart : A.edgeEnd, bStart = mb ? B.edgeEnd : B.edgeStart;
                        if (aEnd != bStart) continue;
                        pairs++;
                        for (int i = 0; i < nu; i++)
                        {
                            maxDh = Mathf.Max(maxDh, Mathf.Abs(H(a, ma, true, i) - H(b, mb, false, i)));
                            minDot = Mathf.Min(minDot, Vector3.Dot(N(a, ma, true, i), N(b, mb, false, i)));
                            float sa = H(a, ma, true, i) - set.tiles[a].heights[(ma ? 1 : last - 1) * nu + i];
                            float sb = set.tiles[b].heights[(mb ? last - 1 : 1) * nu + i] - H(b, mb, false, i);
                            seamKinks.Add(Kink(sa, sb));
                        }
                    }
            }
            seamKinks.Sort(); innerKinks.Sort();
            float seamP99 = seamKinks[(int)(seamKinks.Count * 0.99f)], innerP99 = innerKinks[(int)(innerKinks.Count * 0.99f)];
            bool seamOk = maxDh < 1e-4f && minDot > 0.99f && seamP99 <= innerP99 * 1.5f;
            // river lane: everything at u < 0 (inside the 24 m river) stays under the water surface
            float laneMax = float.MinValue;
            foreach (var t in set.tiles) for (int j = 0; j < set.rows; j++) for (int i = 0; i < nu && set.u[i] < 0f; i++) laneMax = Mathf.Max(laneMax, t.heights[j * nu + i]);
            int badScatter = 0;
            foreach (var t in set.tiles) foreach (var p in t.scatter) { var k = (Flora)(int)p.w; if (p.x < -0.2f || ((k == Flora.Pine || k == Flora.Round) && p.x < 5f)) badScatter++; }
            bool laneOk = laneMax < -0.2f && badScatter == 0;
            // runtime picker: neighbouring cells always share the seam edge type
            int pickBad = 0, picks = 0;
            for (int seed = 1; seed <= 40; seed++)
                for (int side = 0; side < 2; side++)
                    for (int c = -20; c < 60; c++)
                    {
                        BankTiles.Pick(set, seed * 7919, side, c, out int t0, out bool m0);
                        BankTiles.Pick(set, seed * 7919, side, c + 1, out int t1, out bool m1);
                        int end0 = m0 ? set.tiles[t0].edgeStart : set.tiles[t0].edgeEnd, start1 = m1 ? set.tiles[t1].edgeEnd : set.tiles[t1].edgeStart;
                        picks++; if (end0 != start1) pickBad++;
                    }
            // deterministic bake: same heights and scatter again
            var h0 = new List<float[]>(); var s0 = new List<Vector4[]>();
            foreach (var t in set.tiles) { h0.Add((float[])t.heights.Clone()); s0.Add((Vector4[])t.scatter.Clone()); }
            Generate();
            set = AssetDatabase.LoadAssetAtPath<BankTileSet>(AssetPath);
            bool same = set.tiles.Length == h0.Count;
            for (int t = 0; same && t < h0.Count; t++) same = System.Linq.Enumerable.SequenceEqual(h0[t], set.tiles[t].heights) && System.Linq.Enumerable.SequenceEqual(s0[t], set.tiles[t].scatter);
            ok = seamOk && laneOk && pickBad == 0 && same;
            Debug.Log($"[BANKTILES] QA seams {pairs} pairs max dh {maxDh:E1} m, vertex normal min dot {minDot:F4}, crease p99 seam {seamP99:F4} vs inside {innerP99:F4} -> {(seamOk ? "PASS" : "FAIL")}; river lane max h {laneMax:F2} m, bad scatter {badScatter} -> {(laneOk ? "PASS" : "FAIL")}; picker {pickBad}/{picks} mismatched seams -> {(pickBad == 0 ? "PASS" : "FAIL")}; re-bake identical -> {(same ? "PASS" : "FAIL")}");
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        /// Cross-section samples: dense on the bank face, coarse on the valley walls.
        static float[] USamples()
        {
            var u = new List<float> { U0, -0.6f, 0f, 0.3f, 0.6f, 0.9f, 1.25f, 1.65f, 2.1f, 2.7f, 3.4f };
            float x = 3.4f;
            while (x < 12f) { x += 1f; u.Add(x); }
            while (x < 30f) { x += 1.5f; u.Add(x); }
            while (x < U1 - 0.01f) { x = Mathf.Min(U1, x + 2.5f); u.Add(x); }
            return u.ToArray();
        }

        // ---------------- terrain field ----------------
        [StructLayout(LayoutKind.Sequential)]
        public struct Sample { public float h, forest, sediment, exposure, ao; public Vector3 n; }

        static float SS(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

        /// Bank profile + floodplain relief/gullies + valley walls, before erosion. seed s, z already offset.
        static float BaseH(float u, float z, uint s, out float beach, out float ws, out float gully)
        {
            beach = SS(0.02f, 0.14f, Noise.Fbm(z * 0.02f, 1.7f, 3, 2f, 0.5f, s));
            float top = 2.0f + 0.18f * Noise.Fbm(z * 0.05f, 9.1f, 2, 2f, 0.5f, s + 3);
            float faceW = Mathf.Lerp(1.0f, 4.2f, beach);
            float h = u < 0f ? Mathf.Lerp(-1.0f, -0.35f, (u - U0) / -U0) : -0.35f + (top + 0.35f) * SS(0f, faceW, u);
            float fp = SS(faceW, faceW + 2.5f, u);
            float relief = 0.22f * Noise.Fbm(u * 0.09f, z * 0.09f, 3, 2f, 0.5f, s + 11);
            float gv = Mathf.Abs(Noise.Perlin(z * 0.035f + 0.35f * Noise.Perlin(u * 0.04f, z * 0.01f, s + 5), u * 0.004f, s + 7));
            gully = SS(0.09f, 0f, gv) * SS(0.5f, 4f, u) * (1f - SS(18f, 30f, u));
            ws = 24f + 12f * Noise.Fbm(z * 0.015f, 3.3f, 2, 2f, 0.5f, s + 13);
            float wall = SS(ws, U1 + 14f, u);
            float ridge = 20f + 16f * Noise.Fbm(z * 0.012f, 5.5f, 3, 2f, 0.5f, s + 17);
            h += fp * (relief - gully * 0.75f) + ridge * Mathf.Pow(wall, 1.5f);
            h += wall * 5f * Noise.Fbm(u * 0.025f, z * 0.025f, 3, 2f, 0.5f, s + 19);
            return h;
        }

        /// (height, forest density, sediment) of one unblended field.
        static Vector3 Field(float u, float z, uint s)
        {
            const float e = 0.25f;
            float h = BaseH(u, z, s, out float beach, out float ws, out float gully);
            float gx = (BaseH(u + e, z, s, out _, out _, out _) - BaseH(u - e, z, s, out _, out _, out _)) / (2f * e);
            float gz = (BaseH(u, z + e, s, out _, out _, out _) - BaseH(u, z - e, s, out _, out _, out _)) / (2f * e);
            // analytic erosion: ripples across the slope -> gullies and ridges running downhill the valley walls
            float eroded = 0f, freq = 0.07f, amp = 2.2f;
            for (int i = 0; i < 4; i++)
            {
                float len = Mathf.Sqrt(gx * gx + gz * gz) + 1e-5f;
                var o = Noise.ErosionOctave(u * freq, z * freq, -gz / len, gx / len, s + 31u + (uint)i * 61u);
                eroded += o.x * amp * Mathf.Clamp01(len * 1.2f);
                gx += o.y * amp * freq; gz += o.z * amp * freq;
                freq *= 2.1f; amp *= 0.45f;
            }
            h += eroded * SS(ws - 6f, ws + 6f, u);
            float forest = SS(ws - 8f, ws + 2f, u) * SS(-0.15f, 0.1f, Noise.Fbm(u * 0.03f, z * 0.03f, 2, 2f, 0.5f, s + 23));
            float sediment = Mathf.Max(beach * (1f - SS(0.5f, 3f, u)), gully * (1f - SS(3f, 9f, u)) * 0.8f);
            return new Vector3(h, forest, sediment);
        }

        static uint TileSeed(int t) => 100u + (uint)t * 977u;
        static float TileOff(int t) => t * 1700f;
        static uint EdgeSeed(int e) => 9001u + (uint)e * 131u;
        static float EdgeOff(int e) => 50000f + e * 3000f;

        /// Tile field blended near both ends into the edge fields. The edge field is even around the seam, so two tiles that
        /// share an edge type (mirrored or not) match in height and slope at the seam.
        public static Vector3 Blended(int t, int e0, int e1, float u, float z)
        {
            float w0 = 1f - SS(0f, Band, z), w1 = 1f - SS(0f, Band, L - z);
            var r = Field(u, z + TileOff(t), TileSeed(t)) * (1f - w0 - w1);
            if (w0 > 0f) r += Even(e0, u, z) * w0;
            if (w1 > 0f) r += Even(e1, u, L - z) * w1;
            return r;
        }

        static Vector3 Even(int e, float u, float d) => 0.5f * (Field(u, EdgeOff(e) + d, EdgeSeed(e)) + Field(u, EdgeOff(e) - d, EdgeSeed(e)));

        struct SampleJob : IJobParallelFor
        {
            public int tile, e0, e1, nu;
            [ReadOnly] public NativeArray<float> us;
            [WriteOnly] public NativeArray<Sample> outS;

            public void Execute(int index)
            {
                int j = index / nu, i = index % nu;
                float u = us[i], z = j * (L / (Rows - 1));
                var c = Blended(tile, e0, e1, u, z);
                const float e = 0.3f;
                float hu = Blended(tile, e0, e1, u + e, z).x - Blended(tile, e0, e1, u - e, z).x;
                float hz = Blended(tile, e0, e1, u, z + e).x - Blended(tile, e0, e1, u, z - e).x;
                var n = new Vector3(-hu / (2f * e), 1f, -hz / (2f * e)).normalized;
                const float r = 2f;
                float avg = 0.25f * (Blended(tile, e0, e1, u + r, z).x + Blended(tile, e0, e1, u - r, z).x + Blended(tile, e0, e1, u, z + r).x + Blended(tile, e0, e1, u, z - r).x);
                float cavity = avg - c.x;
                float ao = 1f - Mathf.Clamp01(cavity * 0.9f);
                ao *= Mathf.Lerp(0.78f, 1f, SS(-0.4f, 0.8f, c.x)); // bank foot
                float exposure = SS(0.2f, 0.45f, 1f - n.y);
                outS[index] = new Sample { h = c.x, forest = c.y * (1f - exposure * 0.6f), sediment = Mathf.Max(c.z, 1f - SS(0.15f, 0.7f, c.x)), exposure = exposure, ao = ao, n = n };
            }
        }

        // ---------------- meshes ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct TV { public Vector3 p; public Vector3 n; public ushort tx, ty, tz, tw; public Color32 c; public ushort u, v; }

        static List<int> LodColumns(int nu, int lod)
        {
            var cols = new List<int>();
            int[] face = lod == 1 ? new[] { 0, 2, 4, 6, 8, 10 } : new[] { 0, 2, 6, 10 };
            if (lod == 0) { for (int i = 0; i < nu; i++) cols.Add(i); return cols; }
            cols.AddRange(face);
            int step = lod == 1 ? 2 : 4;
            for (int i = 10 + step; i < nu; i += step) cols.Add(i);
            if (cols[cols.Count - 1] != nu - 1) cols.Add(nu - 1);
            return cols;
        }

        static void BuildMesh(Mesh m, Sample[] s, float[] us, int lod)
        {
            int nu = us.Length, rowStep = 1 << lod;
            var cols = LodColumns(nu, lod);
            int nc = cols.Count, nr = (Rows - 1) / rowStep + 1;
            var v = new List<TV>(nc * nr + nc * 2);
            var idx = new List<ushort>();
            TV Make(int j, int i, float drop)
            {
                var a = s[j * nu + i];
                float dhdu = -a.n.x / Mathf.Max(0.05f, a.n.y);
                var tan = new Vector3(1f, dhdu, 0f).normalized;
                return new TV
                {
                    p = new Vector3(us[i], a.h - drop, j * (L / (Rows - 1))), n = a.n,
                    tx = Mathf.FloatToHalf(tan.x), ty = Mathf.FloatToHalf(tan.y), tz = 0, tw = Mathf.FloatToHalf(1f),
                    c = new Color32((byte)(Mathf.Clamp01(a.ao) * 255f), (byte)(Mathf.Clamp01(a.sediment) * 255f), (byte)(Mathf.Clamp01(a.exposure) * 255f), (byte)(Mathf.Clamp01(a.forest) * 255f)),
                    u = Mathf.FloatToHalf(us[i] * 0.25f), v = Mathf.FloatToHalf(j * (L / (Rows - 1)) * 0.25f),
                };
            }
            for (int r = 0; r < nr; r++) foreach (int i in cols) v.Add(Make(r * rowStep, i, 0f));
            for (int r = 0; r < nr - 1; r++)
                for (int c = 0; c < nc - 1; c++)
                {
                    int a = r * nc + c, b = a + 1, cc = a + nc, d = cc + 1;
                    idx.Add((ushort)a); idx.Add((ushort)cc); idx.Add((ushort)b);
                    idx.Add((ushort)b); idx.Add((ushort)cc); idx.Add((ushort)d);
                }
            // skirts on both seams hide T-junction cracks between neighbouring tiles at different LODs
            int s0 = v.Count; foreach (int i in cols) v.Add(Make(0, i, 3f));
            int s1 = v.Count; foreach (int i in cols) v.Add(Make(Rows - 1, i, 3f));
            int last = (nr - 1) * nc;
            for (int c = 0; c < nc - 1; c++)
            {
                idx.Add((ushort)c); idx.Add((ushort)(c + 1)); idx.Add((ushort)(s0 + c + 1));
                idx.Add((ushort)c); idx.Add((ushort)(s0 + c + 1)); idx.Add((ushort)(s0 + c));
                idx.Add((ushort)(last + c + 1)); idx.Add((ushort)(last + c)); idx.Add((ushort)(s1 + c));
                idx.Add((ushort)(last + c + 1)); idx.Add((ushort)(s1 + c)); idx.Add((ushort)(s1 + c + 1));
            }
            m.Clear();
            m.SetVertexBufferParams(v.Count,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float16, 4),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2));
            m.SetVertexBufferData(v, 0, 0, v.Count);
            m.SetIndexBufferParams(idx.Count, IndexFormat.UInt16);
            m.SetIndexBufferData(idx, 0, 0, idx.Count);
            m.SetSubMesh(0, new SubMeshDescriptor(0, idx.Count), MeshUpdateFlags.DontRecalculateBounds);
            m.RecalculateBounds();
        }

        // ---------------- baked scatter ----------------
        static Sample At(Sample[] s, float[] us, float u, float z)
        {
            int nu = us.Length, i = 0;
            while (i < nu - 2 && us[i + 1] < u) i++;
            int j = Mathf.Clamp(Mathf.RoundToInt(z / (L / (Rows - 1))), 0, Rows - 1);
            return s[j * nu + (u - us[i] < us[i + 1] - u ? i : i + 1)];
        }

        static Vector4 P(float u, float y, float z, Flora k, float scale) => new Vector4(u, y, z, (int)k + Mathf.Clamp01((scale - 0.5f) / 1.5f) * 0.999f);

        static Vector4[] Scatter(int t, Sample[] s, float[] us)
        {
            var rng = new System.Random(4000 + t * 37);
            float R() => (float)rng.NextDouble();
            var pts = new List<Vector4>();
            float H(float u, float z) => Blended(t, Edges[t, 0], Edges[t, 1], u, z).x;
            void Grid(float cell, float u0, float u1, System.Action<float, float> place)
            {
                for (float z = cell * 0.5f; z < L; z += cell)
                    for (float u = u0 + cell * 0.5f; u < u1; u += cell)
                        place(u + (R() - 0.5f) * cell * 0.9f, Mathf.Clamp(z + (R() - 0.5f) * cell * 0.9f, 0.2f, L - 0.2f));
            }
            // forest on the valley walls
            Grid(3.4f, 14f, U1 - 2f, (u, z) =>
            {
                var a = At(s, us, u, z);
                if (R() > a.forest * 0.95f || a.n.y < 0.6f) return;
                float h = H(u, z);
                bool pine = h > 9f || R() < 0.6f;
                pts.Add(P(u, h - 0.25f, z, pine ? Flora.Pine : Flora.Round, 0.95f + R() * 0.7f));
            });
            // floodplain trees, kept off the fence/bin lane (u < 5) and the cottage lane (u 14-23)
            Grid(4f, 5.5f, 13f, (u, z) =>
            {
                var a = At(s, us, u, z);
                if (R() > 0.3f || a.sediment > 0.3f) return;
                pts.Add(P(u, H(u, z) - 0.1f, z, R() < 0.6f ? Flora.Round : Flora.Pine, 0.85f + R() * 0.4f));
            });
            Grid(5f, 4.5f, 32f, (u, z) =>
            {
                var a = At(s, us, u, z);
                if (R() > 0.2f + a.forest * 0.3f || a.n.y < 0.7f) return;
                pts.Add(P(u, H(u, z) - 0.05f, z, Flora.Bush, 0.8f + R() * 0.6f));
            });
            Grid(2.2f, 1.2f, 26f, (u, z) =>
            {
                var a = At(s, us, u, z);
                float h = H(u, z);
                if (R() > 0.45f * (1f - a.exposure) || h < 0.8f) return;
                pts.Add(P(u, h - 0.02f, z, Flora.Grass, 0.8f + R() * 0.6f));
            });
            Grid(6f, 20f, U1, (u, z) =>
            {
                var a = At(s, us, u, z);
                if (a.exposure < 0.35f || R() > 0.6f) return;
                pts.Add(P(u, H(u, z) - 0.3f, z, Flora.Rock, 1.2f + R() * 0.8f));
            });
            // waterline: shore rocks and reed clumps at the bank foot
            for (float z = 1f; z < L - 1f; z += 4.5f)
            {
                float u = 0.15f + R() * 0.8f, zz = z + R() * 3f;
                if (R() < 0.45f) pts.Add(P(u, H(u, zz) - 0.15f, zz, Flora.Rock, 0.6f + R() * 0.6f));
            }
            for (float z = 0.8f; z < L - 0.8f; z += 1.6f)
            {
                float u = -0.1f + R() * 1.2f, zz = z + (R() - 0.5f) * 1.2f;
                var a = At(s, us, u, zz);
                float h = H(u, zz);
                if (h < -0.35f || h > 0.7f || R() > 0.25f + a.sediment * 0.45f) continue;
                pts.Add(P(u, h - 0.05f, zz, Flora.Reed, 0.8f + R() * 0.5f));
            }
            return pts.ToArray();
        }
    }
}
