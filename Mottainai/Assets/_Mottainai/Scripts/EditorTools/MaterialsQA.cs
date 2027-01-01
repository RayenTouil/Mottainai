using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Mottainai.Client;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 3 QA (batch: -executeMethod Mottainai.EditorTools.MaterialsQA.Validate, no -quit; exit 0 = all pass).
    public static class MaterialsQA
    {
        const string Root = "Assets/_Mottainai/Resources/Textures/PBR/";
        static readonly string[] Shaders = { "Mottainai/Toon", "Mottainai/Foliage", "Mottainai/Terrain" };

        [MenuItem("Mottainai/Graphics/Validate Materials", priority = 41)]
        public static void ValidateMenu() => Run();

        public static void Validate() => EditorApplication.Exit(Run() ? 0 : 1);

        static bool Run()
        {
            var fails = new List<string>();
            void Check(bool ok, string what) { Debug.Log($"[MATQA] {(ok ? "PASS" : "FAIL")} {what}"); if (!ok) fails.Add(what); }

            // 1. texture arrays: shape, layers, per-layer size (Low <= 1K, High/Ultra <= 2K), colour space, mip group, platform formats
            int lowBias = LowWorldBias();
            foreach (var set in new[] { "terrain", "kit" })
                foreach (var map in new[] { "albedo", "normal", "mask" })
                {
                    string path = Root + set + "_" + map + ".jpg";
                    var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                    var tex = AssetDatabase.LoadAssetAtPath<Texture2DArray>(path);
                    bool terrain = set == "terrain";
                    if (ti == null || tex == null) { Check(false, $"{set}_{map} imported as Texture2DArray"); continue; }
                    int low = tex.width >> (terrain ? lowBias : 0);
                    var android = ti.GetPlatformTextureSettings("Android");
                    Check(tex.depth == (terrain ? 4 : 6) && tex.width <= 2048 && low <= 1024 && ti.sRGBTexture == (map == "albedo")
                          && ti.mipmapLimitGroupName == (terrain ? GraphicsTiersSetup.WorldMipGroup : "") && android.overridden && android.format.ToString().StartsWith("ASTC"),
                          $"{set}_{map}: {tex.width}px x {tex.depth} layers (Low {low}px) {tex.format} sRGB={ti.sRGBTexture} group='{ti.mipmapLimitGroupName}' android={android.format}");
                }
            Check(!Directory.Exists(Path.Combine(Application.dataPath, "../../Builds/texsrc")), "downloaded zips / raw maps deleted (Builds/texsrc gone)");

            // 2. shaders compile and carry the passes SSAO / shadows / depth texture need
            foreach (var n in Shaders)
            {
                var sh = Shader.Find(n);
                if (sh == null) { Check(false, n + " found"); continue; }
                var modes = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < sh.passCount; i++) modes.Add(sh.FindPassTagValue(i, new ShaderTagId("LightMode")).name);
                bool passes = modes.Contains("UniversalForward") && modes.Contains("ShadowCaster") && modes.Contains("DepthOnly") && modes.Contains("DepthNormals");
                Check(!ShaderUtil.ShaderHasError(sh) && passes, $"{n}: no errors, passes [{string.Join(",", modes)}]");
            }

            // 3. SSAO: off on Low, High half-res after-opaque depth-only, Ultra full-res depth-normals
            for (int t = 0; t < 3; t++)
            {
                var data = GraphicsTiersSetup.Renderer(t);
                ScreenSpaceAmbientOcclusion ssao = null;
                if (data != null) foreach (var f in data.rendererFeatures) if (f is ScreenSpaceAmbientOcclusion s) ssao = s;
                if (t == 0) { Check(ssao == null || !ssao.isActive, "Low: SSAO off"); continue; }
                if (ssao == null || !ssao.isActive) { Check(false, GraphicsTiersSetup.Names[t] + ": SSAO active"); continue; }
                var so = new SerializedObject(ssao);
                bool half = so.FindProperty("m_Settings.Downsample").boolValue;
                int src = so.FindProperty("m_Settings.Source").enumValueIndex;
                bool after = so.FindProperty("m_Settings.AfterOpaque").boolValue;
                Check(t == 1 ? half && src == 0 && after : !half && src == 1 && !after, $"{GraphicsTiersSetup.Names[t]}: SSAO half={half} source={(src == 0 ? "Depth" : "DepthNormals")} afterOpaque={after}");
            }

            // 4. palette means + CC0 credits
            var json = AssetDatabase.LoadAssetAtPath<TextAsset>(Root + "library.json");
            int means = json == null ? 0 : System.Text.RegularExpressions.Regex.Matches(json.text, "\"(kit|terrain)\\d\"").Count;
            Check(means == 10, $"library.json: {means}/10 layer means");
            var credits = AssetDatabase.LoadAssetAtPath<TextAsset>(Root + "CREDITS.md");
            int sets = credits == null ? 0 : System.Text.RegularExpressions.Regex.Matches(credits.text, "ambientcg.com/view").Count;
            Check(sets == 10, $"CREDITS.md: {sets}/10 CC0 sets credited");

            // 5. procedural meshes carry a surface preset per vertex (uv0.x in 0..23), sways only on foliage
            int meshes = 0, bad = 0;
            for (int k = 0; k < (int)Flora.Count; k++)
                foreach (var m in FoliageMeshes.Lods((Flora)k)) { if (m == null) continue; meshes++; if (!SurfOk(m)) bad++; }
            foreach (var m in new[] { FoliageMeshes.Fence(), FoliageMeshes.Cottage(), FoliageMeshes.Dock(), FoliageMeshes.BirdBody(), FoliageMeshes.Wing(1) }) { meshes++; if (!SurfOk(m)) bad++; }
            Check(bad == 0, $"MeshKit meshes with valid per-vertex surface: {meshes - bad}/{meshes}");

            Debug.Log($"[MATQA] {(fails.Count == 0 ? "ALL PASS" : fails.Count + " FAILED")}");
            return fails.Count == 0;
        }

        static bool SurfOk(Mesh m)
        {
            // meshes are uploaded non-readable at runtime; rebuilt here in the editor they are readable until UploadMeshData
            if (!m.isReadable) return m.HasVertexAttribute(VertexAttribute.TexCoord0);
            var uv = new List<Vector2>(); m.GetUVs(0, uv);
            if (uv.Count != m.vertexCount) return false;
            foreach (var u in uv) if (u.x < 0f || u.x > 23f) return false;
            return true;
        }

        static int LowWorldBias()
        {
            int cur = QualitySettings.GetQualityLevel();
            QualitySettings.SetQualityLevel(0, false);
            var s = QualitySettings.GetTextureMipmapLimitSettings(GraphicsTiersSetup.WorldMipGroup);
            QualitySettings.SetQualityLevel(cur, false);
            return s.limitBias;
        }
    }
}
