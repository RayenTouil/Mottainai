using Mottainai.Client;
using UnityEditor;
using UnityEngine;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 4: bakes a flow map per bank tile, once as laid out and once z-mirrored (the runtime picker mirrors
    /// tiles), from the river cross-section: fast centre, slow shallows, flow bending along the shoreline, eddies behind
    /// waterline rocks and shore points. Stored in BankTiles.asset; FlowField composes it at runtime.
    /// Batch: -executeMethod Mottainai.EditorTools.RiverFlowBaker.Bake -quit
    public static class RiverFlowBaker
    {
        public const float Texel = 0.5f, Centre = 2f, Land = 3f;
        const int Win = 16; // shore distance search radius (texels)

        [MenuItem("Mottainai/Graphics/Bake River Flow")]
        public static void Bake()
        {
            var set = AssetDatabase.LoadAssetAtPath<BankTileSet>(BankTileBaker.AssetPath);
            if (set == null || set.tiles == null) { Debug.LogError("[FLOW] no bank tiles"); if (Application.isBatchMode) EditorApplication.Exit(1); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int sources = BakeInto(set);
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssets();
            Debug.Log($"[FLOW] baked {set.tiles.Length} tiles x 2 layouts, {set.flowCols}x{set.flowRows} texels ({Texel} m), {sources} eddy sources, {sw.ElapsedMilliseconds} ms");
        }

        public static int BakeInto(BankTileSet set)
        {
            float hw = GameTuning.Current.riverWidth * 0.5f;
            set.flowTexel = Texel;
            set.flowU0 = -hw - Centre;
            set.flowCols = Mathf.RoundToInt((hw + Centre + Land) / Texel);
            set.flowRows = Mathf.RoundToInt(set.length / Texel);
            int n = 0;
            for (int t = 0; t < set.tiles.Length; t++)
            {
                set.tiles[t].flow = BakeTile(set, t, false, hw, ref n);
                set.tiles[t].flowMirror = BakeTile(set, t, true, hw, ref n);
            }
            return n;
        }

        static float SS(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

        struct Src { public float u, z, r; }

        static byte[] BakeTile(BankTileSet set, int t, bool mirror, float hw, ref int nSources)
        {
            int cols = set.flowCols, rows = set.flowRows;
            float L = set.length;
            var h = new float[cols * rows];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    float u = set.flowU0 + (i + 0.5f) * Texel, zl = (j + 0.5f) * Texel;
                    h[j * cols + i] = u < set.u[0] ? FlowField.BedHeight(u + hw) : set.Height(t, u, mirror ? L - zl : zl);
                }
            bool Dry(int i, int j) => i >= cols || h[Mathf.Clamp(j, 0, rows - 1) * cols + Mathf.Max(i, 0)] > -0.02f;

            // distance to the shore (dry texels; the land beyond the last column counts as dry)
            var d = new float[cols * rows];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    if (Dry(i, j)) { d[j * cols + i] = 0f; continue; }
                    float best = Win * Texel;
                    for (int dj = -Win; dj <= Win; dj++)
                        for (int di = -Win; di <= Win; di++)
                        {
                            if (!Dry(i + di, j + dj)) continue;
                            float dd = Mathf.Sqrt(di * di + dj * dj) * Texel;
                            if (dd < best) best = dd;
                        }
                    d[j * cols + i] = best;
                }

            // eddy sources: rocks at the waterline and shore points sticking into the river
            var src = new System.Collections.Generic.List<Src>();
            foreach (var p in set.tiles[t].scatter)
            {
                if ((int)p.w != (int)Flora.Rock || p.x < -1.2f || p.x > 1.5f) continue;
                if (set.Height(t, p.x, p.z) > 0.15f) continue;
                float z = mirror ? L - p.z : p.z;
                src.Add(new Src { u = p.x, z = z, r = 0.35f * (0.5f + 1.5f * (p.w - (int)p.w) / 0.999f) });
            }
            var shore = new float[rows];
            for (int j = 0; j < rows; j++)
            {
                int i = 0;
                while (i < cols && !Dry(i, j)) i++;
                shore[j] = set.flowU0 + i * Texel;
            }
            const int K = 6;
            for (int j = K; j < rows - K; j++)
            {
                float lo = float.MaxValue, hiA = float.MinValue, hiB = float.MinValue;
                for (int k = -K; k <= K; k++) lo = Mathf.Min(lo, shore[j + k]);
                if (shore[j] > lo) continue;
                for (int k = 1; k <= K; k++) { hiA = Mathf.Max(hiA, shore[j - k]); hiB = Mathf.Max(hiB, shore[j + k]); }
                float prom = Mathf.Min(hiA, hiB) - shore[j];
                if (prom < 0.35f) continue;
                src.Add(new Src { u = shore[j] - 0.2f, z = (j + 0.5f) * Texel, r = Mathf.Clamp(prom * 1.5f, 0.4f, 1.5f) });
            }
            src.RemoveAll(s => s.z < 2f || s.z > L - 14f);
            nSources += src.Count;

            var o = new byte[cols * rows * 4];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    int k = j * cols + i;
                    float u = set.flowU0 + (i + 0.5f) * Texel, zl = (j + 0.5f) * Texel;
                    float depth = Mathf.Max(0f, -h[k]);
                    bool wet = h[k] <= -0.02f;
                    float dist = d[k];
                    float speed = wet ? 1.15f * (0.35f + 0.65f * SS(0f, 7f, dist)) * (0.8f + 0.2f * SS(0f, 1.5f, depth)) : 0f;
                    // follow the shoreline: tangent of the distance field, oriented downstream
                    float gu = (d[j * cols + Mathf.Min(i + 1, cols - 1)] - d[j * cols + Mathf.Max(i - 1, 0)]) / (2f * Texel);
                    float gz = (d[Mathf.Min(j + 1, rows - 1) * cols + i] - d[Mathf.Max(j - 1, 0) * cols + i]) / (2f * Texel);
                    Vector2 T = new Vector2(gz, -gu);
                    if (T.sqrMagnitude < 0.0025f) T = Vector2.up; else T.Normalize();
                    if (T.y < 0f) T = -T;
                    Vector2 dir = Vector2.Lerp(Vector2.up, T, 1f - SS(2f, 8f, dist)).normalized;
                    float turb = wet ? 0.25f * (1f - SS(0f, 1.2f, dist)) + 0.15f * SS(4f, 9f, dist) : 0f;
                    Vector2 v = dir * speed;
                    if (wet)
                        foreach (var s in src)
                        {
                            float a = u - s.u, b = zl - s.z;
                            // slow lee behind the source, one clockwise eddy (bank on the +u side) recirculating upstream
                            float lee = b > 0f ? Mathf.Exp(-Mathf.Pow(Mathf.Max(0f, -a - s.r) / (s.r + 1.5f), 2f)) * Mathf.Exp(-b / (6f * s.r + 5f)) * (a < s.r + 1f ? 1f : 0f) : 0f;
                            v *= 1f - 0.6f * lee;
                            float cu = s.u - 0.5f * s.r - 0.9f, cz = s.z + s.r + 2.2f, R = 1.6f + 1.5f * s.r;
                            float ra = u - cu, rb = zl - cz;
                            float g = Mathf.Exp(-(ra * ra + rb * rb) / (R * R));
                            float G = -1.2f * 1.15f * 0.6f / R * g; // clockwise
                            v.x += -rb * G; v.y += ra * G;
                            turb = Mathf.Max(turb, 0.6f * g + 0.4f * lee);
                        }
                    o[k * 4] = Enc(v.x / 8f + 0.5f);
                    o[k * 4 + 1] = Enc(v.y / 8f + 0.5f);
                    o[k * 4 + 2] = Enc(depth / 3f);
                    o[k * 4 + 3] = Enc(Mathf.Clamp01(turb));
                }
            return o;
        }

        static byte Enc(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
    }
}
