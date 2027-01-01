using System.Collections.Generic;
using Mottainai.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 4 checks. Batch (needs a GPU, no -nographics, no -quit):
    /// -executeMethod Mottainai.EditorTools.WaterQA.Validate  -> exit 0 = all PASS. Lines tagged [WATERQA].
    public static class WaterQA
    {
        static bool allOk = true;
        static readonly List<string> lines = new List<string>();

        static void Check(string name, bool ok, string detail)
        {
            allOk &= ok;
            string l = $"[WATERQA] {name}: {detail} -> {(ok ? "PASS" : "FAIL")}";
            lines.Add(l);
            Debug.Log(l);
        }

        [MenuItem("Mottainai/Graphics/Validate Water (QA)")]
        public static void Validate()
        {
            allOk = true; lines.Clear();
            try
            {
                WaveParity();
                WaveDamping();
                LakeGeometry();
                FlowBake();
                FlowRuntime();
                Assets();
                Tiers();
            }
            catch (System.Exception e) { Check("exception", false, e.ToString()); }
            Debug.Log($"[WATERQA] {(allOk ? "ALL PASS" : "FAILED")}");
            if (Application.isBatchMode) EditorApplication.Exit(allOk ? 0 : 1);
        }

        // CPU raft bobbing == GPU water surface: same displacement, normal and lake widening for 64 random points
        static void WaveParity()
        {
            var sh = Shader.Find("Hidden/Mottainai/WaveProbe");
            if (sh == null) { Check("wave parity", false, "probe shader missing"); return; }
            WaterSim.Push(300f);
            var rnd = new System.Random(7);
            var pts = new Vector4[64];
            for (int i = 0; i < 64; i++)
                pts[i] = new Vector4((float)rnd.NextDouble() * 50f - 25f, (float)rnd.NextDouble() * 800f, i % 4 == 0 ? 0.2f : i % 4 == 1 ? 0.55f : 1f, 0f);
            var mat = new Material(sh);
            mat.SetVectorArray("_Pts", pts);
            var gpuA = Run(mat, 0f); var gpuB = Run(mat, 1f);
            Object.DestroyImmediate(mat);
            float maxD = 0f, maxN = 0f, maxW = 0f;
            for (int i = 0; i < 64; i++)
            {
                var d = WaterSim.Displace(pts[i].x, pts[i].y, pts[i].z, out var n);
                maxD = Mathf.Max(maxD, Mathf.Max(Mathf.Abs(d.x - gpuA[i].r), Mathf.Max(Mathf.Abs(d.y - gpuA[i].g), Mathf.Abs(d.z - gpuA[i].b))));
                maxN = Mathf.Max(maxN, Mathf.Max(Mathf.Abs(n.y - gpuA[i].a), Mathf.Abs(n.x - gpuB[i].a)));
                maxW = Mathf.Max(maxW, Mathf.Max(Mathf.Abs(WaterSim.Widen(pts[i].x, pts[i].y) - gpuB[i].r), Mathf.Abs(WaterSim.Unwiden(pts[i].x, pts[i].y) - gpuB[i].g)));
                maxW = Mathf.Max(maxW, Mathf.Abs(WaterSim.LakeF(pts[i].y) - gpuB[i].b));
            }
            Check("wave parity CPU vs GPU", maxD < 1e-3f && maxN < 2e-3f && maxW < 1e-3f, $"max |d| {maxD * 1000f:F3} mm, max |n| {maxN:E1}, max widen/unwiden/lakeF {maxW:E1} over 64 points (4 waves, damp 0.2..1)");
        }

        static Color[] Run(Material mat, float mode)
        {
            mat.SetFloat("_Mode", mode);
            var rt = RenderTexture.GetTemporary(64, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(null, rt, mat);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(64, 1, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, 64, 1), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var c = tex.GetPixels();
            Object.DestroyImmediate(tex);
            return c;
        }

        static float Rms(float z0, float x0, float x1)
        {
            double s = 0; int n = 0;
            for (int i = 0; i < 16; i++)
                for (int j = 0; j < 160; j++)
                {
                    float x = Mathf.Lerp(x0, x1, i / 15f), z = z0 + j * 0.53f;
                    float h = WaterSim.Displace(x, z, WaterSim.WaveDamp(FlowField.Depth(WaterSim.Unwiden(x, z), z), z), out _).y;
                    s += h * h; n++;
                }
            return Mathf.Sqrt((float)(s / n));
        }

        static void WaveDamping()
        {
            FlowField.Create(null); // analytic depth: deterministic, independent of the tile picker
            float lakeZ = WaterSim.LakeStart + WaterSim.LakeRamp + 30f;
            float river = Rms(150f, -3f, 3f), lake = Rms(lakeZ, -3f, 3f), shore = Rms(150f, 12.3f, 12.6f);
            FlowField.Instance.Dispose();
            float damp = WaterSim.WaveDamp(2f, lakeZ) / WaterSim.WaveDamp(2f, 150f);
            Check("lake waves x0.2", Mathf.Abs(damp - WaterSim.LakeDamp) < 1e-4f && lake / river < 0.23f && lake / river > 0.17f, $"amplitude factor {damp:F3}; rms over 85 m: river {river * 100f:F1} cm, lake {lake * 100f:F1} cm, ratio {lake / river:F3}");
            Check("shallow damping", shore < river * 0.15f, $"rms at the shoreline {shore * 100f:F2} cm vs channel {river * 100f:F1} cm");
        }

        static void LakeGeometry()
        {
            float hw = GameTuning.Current.riverWidth * 0.5f, zl = WaterSim.LakeStart + WaterSim.LakeRamp + 10f;
            float before = Mathf.Abs(WaterSim.Widen(hw, WaterSim.LakeStart - 1f) - hw), open = WaterSim.Widen(hw, zl);
            float inv = 0f;
            for (float x = -40f; x <= 40f; x += 0.7f) inv = Mathf.Max(inv, Mathf.Abs(WaterSim.Unwiden(WaterSim.Widen(x, zl), zl) - x));
            Check("lake opening", before < 1e-5f && Mathf.Abs(open - (hw + WaterSim.LakeWiden)) < 1e-3f && inv < 1e-3f,
                $"lake starts at z {WaterSim.LakeStart:F0} m (course {GameTuning.Current.courseLength:F0} m), bank at |x| {hw} -> {open:F1} m on the lake, river unchanged before it ({before:E1}), widen/unwiden error {inv:E1}");
        }

        static void FlowBake()
        {
            var set = AssetDatabase.LoadAssetAtPath<BankTileSet>(BankTileBaker.AssetPath);
            if (set == null || !set.HasFlow) { Check("flow bake", false, "BankTiles.asset has no flow maps (run RiverFlowBaker.Bake)"); return; }
            int cols = set.flowCols, rows = set.flowRows, reverse = 0, lateral = 0, worstRatio = 0;
            float hw = GameTuning.Current.riverWidth * 0.5f, minRatio = 99f;
            foreach (var t in set.tiles)
                foreach (var d in new[] { t.flow, t.flowMirror })
                {
                    double centre = 0, bank = 0; int nc = 0, nb = 0;
                    for (int j = 0; j < rows; j++)
                        for (int i = 0; i < cols; i++)
                        {
                            int k = (j * cols + i) * 4;
                            float u = set.flowU0 + (i + 0.5f) * set.flowTexel, vz = (d[k + 1] / 255f - 0.5f) * 8f, vx = (d[k] / 255f - 0.5f) * 8f, dep = d[k + 2] / 255f * 3f;
                            if (dep < 0.05f) continue;
                            if (u + hw < 3f) { centre += vz; nc++; }
                            if (u > -1.5f && u < 0f) { bank += vz; nb++; }
                            if (vz < -0.02f) reverse++;
                            if (Mathf.Abs(vx) > 0.15f) lateral++;
                        }
                    float ratio = (float)(centre / Mathf.Max(1, nc)) / Mathf.Max(0.01f, (float)(bank / Mathf.Max(1, nb)));
                    if (ratio < minRatio) minRatio = ratio;
                    if (ratio < 1.6f) worstRatio++;
                }
            Check("flow: fast centre, slow banks", worstRatio == 0, $"min centre/bank speed ratio {minRatio:F2} over {set.tiles.Length * 2} layouts ({cols}x{rows} texels, {set.flowTexel} m)");
            Check("flow: swirls", reverse > 0 && lateral > 0, $"{reverse} recirculating texels (eddies behind rocks/points), {lateral} texels bending along the shore");
            // seams: the runtime picker joins tiles whose rows must agree (no flow jumps along the river)
            float worst = 0f;
            for (int seed = 1; seed <= 12; seed++)
                for (int side = 0; side < 2; side++)
                    for (int c = 0; c < 20; c++)
                    {
                        BankTiles.Pick(set, seed * 7919, side, c, out int ta, out bool ma);
                        BankTiles.Pick(set, seed * 7919, side, c + 1, out int tb, out bool mb);
                        var a = ma ? set.tiles[ta].flowMirror : set.tiles[ta].flow; var b = mb ? set.tiles[tb].flowMirror : set.tiles[tb].flow;
                        double diff = 0; int n = 0;
                        for (int i = 0; i < cols; i++)
                        {
                            int ka = ((rows - 1) * cols + i) * 4, kb = i * 4;
                            if (a[ka + 2] < 4 || b[kb + 2] < 4) continue;
                            diff += Mathf.Abs(a[ka + 1] - b[kb + 1]) / 255f * 8f; n++;
                        }
                        worst = Mathf.Max(worst, (float)(diff / Mathf.Max(1, n)));
                    }
            Check("flow: tile seams", worst < 0.2f, $"worst mean |dv| across a seam {worst:F3} (units of the current) over 480 picks");
        }

        static void FlowRuntime()
        {
            var set = AssetDatabase.LoadAssetAtPath<BankTileSet>(BankTileBaker.AssetPath);
            var f = FlowField.Create(set);
            f.Follow(200f, 4242);
            float jump = 0f;
            for (float z = 170f; z < 380f; z += 1.3f)
                for (float x = -2.5f; x < 2.5f; x += 0.5f)
                    jump = Mathf.Max(jump, Mathf.Abs(FlowField.Sample(x + 0.5f, z).y - FlowField.Sample(x, z).y));
            Check("flow: centre-line join", jump < 0.12f, $"max change between neighbouring texels across the two banks {jump:F3}");
            float baseVz = FlowField.Sample(0f, 250f).y;
            f.BeginObstacles(); f.Obstacle(1, 0f, 250f, 1.2f); f.EndObstacles();
            float behind = FlowField.Sample(0f, 252f).y;
            float l = FlowField.Sample(-0.9f, 252.6f).x, r = FlowField.Sample(0.9f, 252.6f).x, side = FlowField.Sample(1.9f, 250f).y;
            f.BeginObstacles(); f.EndObstacles();
            float restored = FlowField.Sample(0f, 252f).y;
            f.Dispose();
            Check("flow: obstacle wake + eddies", behind < baseVz * 0.4f && side > baseVz && Mathf.Abs(restored - baseVz) < 0.1f,
                $"base {baseVz:F2}, behind the rock {behind:F2}, beside it {side:F2} (faster), eddy lateral {l:F2}/{r:F2}, restored after removal {restored:F2}");
        }

        static void Assets()
        {
            foreach (var n in new[] { "water_detail_a", "water_detail_b", "water_foam" })
            {
                string path = TextureImportRules.WaterRoot + n + ".png";
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                bool normal = n.Contains("detail");
                var pc = ti != null ? ti.GetPlatformTextureSettings("Standalone") : null;
                var an = ti != null ? ti.GetPlatformTextureSettings("Android") : null;
                bool ok = tex != null && tex.width == 512 && !ti.sRGBTexture && pc.format == (normal ? TextureImporterFormat.BC5 : TextureImporterFormat.DXT1) && an.format == (normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6);
                Check("texture " + n, ok, tex != null ? $"{tex.width}px linear, PC {pc.format}, Android {an.format}" : "missing");
            }
            foreach (var s in new[] { "Mottainai/Water", "Mottainai/Terrain", "Hidden/Mottainai/WaveProbe" })
            {
                var sh = Shader.Find(s);
                Check("shader " + s, sh != null && !ShaderUtil.ShaderHasError(sh), sh == null ? "missing" : ShaderUtil.ShaderHasError(sh) ? "compile errors" : "compiles");
            }
        }

        static void Tiers()
        {
            var low = GraphicsTiersSetup.Renderer(0);
            for (int t = 0; t < 3; t++)
            {
                var rp = GraphicsTiersSetup.Asset(t);
                var list = rp.rendererDataList;
                bool hq = t > 0;
                bool ok = rp.supportsCameraDepthTexture == hq && rp.supportsCameraOpaqueTexture == hq && list.Length == (hq ? 2 : 1) && (!hq || list[1] == low);
                Check($"tier {(GfxTier)t} URP", ok, $"depth tex {rp.supportsCameraDepthTexture}, opaque tex {rp.supportsCameraOpaqueTexture} ({rp.opaqueDownsampling}), renderers {list.Length}, planar scale {PlanarReflection.Scale((GfxTier)t)}");
            }
            int cur = QualitySettings.GetQualityLevel();
            QualitySettings.SetQualityLevel(0, false);
            bool probes = QualitySettings.realtimeReflectionProbes;
            QualitySettings.SetQualityLevel(cur, false);
            Check("Low lake probe allowed", probes, "realtime reflection probes enabled on Low (rendered once, time-sliced)");
        }
    }
}
