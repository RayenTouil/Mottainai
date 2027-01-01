using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mottainai.EditorTools
{
    /// Graphics v3: 3 URP assets + renderers + quality levels (Low / High / Ultra). Idempotent, called by SetupProject.
    public static class GraphicsTiersSetup
    {
        public const string Dir = "Assets/Settings/Tiers";
        public static readonly string[] Names = { "Low", "High", "Ultra" };
        const string SrcRp = "Assets/Settings/Mobile_RPAsset.asset", SrcLowRenderer = "Assets/Settings/Mobile_Renderer.asset", SrcHighRenderer = "Assets/Settings/PC_Renderer.asset";
        public const string WorldMipGroup = "World";

        public static string AssetPath(int t) => $"{Dir}/URP_{Names[t]}.asset";
        public static string RendererPath(int t) => $"{Dir}/URP_{Names[t]}_Renderer.asset";
        public static UniversalRenderPipelineAsset Asset(int t) => AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(AssetPath(t));
        public static UniversalRendererData Renderer(int t) => AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath(t));

        /// Later phases register per-tier renderer features here (SSAO, volumetric light, ...).
        public static readonly List<System.Action<UniversalRendererData, int>> FeatureSteps = new List<System.Action<UniversalRendererData, int>>();

        [MenuItem("Mottainai/Graphics/Setup Quality Tiers", priority = 30)]
        public static void Apply()
        {
            Directory.CreateDirectory(Dir);
            var assets = new UniversalRenderPipelineAsset[3];
            for (int t = 0; t < 3; t++)
            {
                if (!File.Exists(RendererPath(t))) AssetDatabase.CopyAsset(t == 0 ? SrcLowRenderer : SrcHighRenderer, RendererPath(t));
                if (!File.Exists(AssetPath(t))) AssetDatabase.CopyAsset(SrcRp, AssetPath(t));
                AssetDatabase.ImportAsset(RendererPath(t), ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(AssetPath(t), ImportAssetOptions.ForceSynchronousImport);
                var data = Renderer(t);
                var rp = Asset(t);
                ConfigureRenderer(data, t);
                ConfigureAsset(rp, data, t);
                assets[t] = rp;
            }
            ConfigureQuality(assets);
            GraphicsSettings.defaultRenderPipeline = assets[0];
            AssetDatabase.SaveAssets();
            Debug.Log("[GfxTiers] Low/High/Ultra URP assets + quality levels configured");
        }

        static void ConfigureRenderer(UniversalRendererData data, int t)
        {
            var so = new SerializedObject(data);
            Set(so, "m_RenderingMode", p => p.intValue = t == 0 ? 0 : 2); // Low Forward, High/Ultra Forward+
            Set(so, "m_DepthPrimingMode", p => p.intValue = 0);
            Set(so, "m_CopyDepthMode", p => p.intValue = 0); // after opaques
            so.ApplyModifiedPropertiesWithoutUndo();
            ConfigureSsao(data, t);
            ConfigureShafts(data, t);
            foreach (var step in FeatureSteps) step(data, t);
            SyncFeatureMap(data);
            data.SetDirty();
            EditorUtility.SetDirty(data);
        }

        /// Phase 3: SSAO off on Low; High = depth-only source, half res, 4 samples, Gaussian blur, applied after opaques
        /// (no extra prepass on phones); Ultra = depth-normals prepass, full res, 8 samples, bilateral blur, lit by the shaders.
        static void ConfigureSsao(UniversalRendererData data, int t)
        {
            if (t == 0)
            {
                foreach (var f in data.rendererFeatures) if (f is ScreenSpaceAmbientOcclusion) f.SetActive(false);
                return;
            }
            var ssao = EnsureFeature<ScreenSpaceAmbientOcclusion>(data, "SSAO");
            ssao.SetActive(true);
            var so = new SerializedObject(ssao);
            bool high = t == 1;
            Set(so, "m_Settings.AOMethod", p => p.enumValueIndex = 0);             // blue noise
            Set(so, "m_Settings.Downsample", p => p.boolValue = high);
            Set(so, "m_Settings.AfterOpaque", p => p.boolValue = high);
            Set(so, "m_Settings.Source", p => p.enumValueIndex = high ? 0 : 1);     // Depth / DepthNormals
            Set(so, "m_Settings.NormalSamples", p => p.enumValueIndex = high ? 0 : 1);
            Set(so, "m_Settings.Intensity", p => p.floatValue = high ? 1.1f : 1.4f);
            Set(so, "m_Settings.DirectLightingStrength", p => p.floatValue = 0.2f);
            Set(so, "m_Settings.Radius", p => p.floatValue = high ? 0.35f : 0.5f);
            Set(so, "m_Settings.Samples", p => p.enumValueIndex = high ? 2 : 1);    // Low (4) / Medium (8)
            Set(so, "m_Settings.BlurQuality", p => p.enumValueIndex = high ? 1 : 0); // Gaussian / Bilateral
            Set(so, "m_Settings.Falloff", p => p.floatValue = 80f);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(ssao);
        }

        /// Phase 5 volumetric light: Low none (light-ray cards in the scene), High screen-space shafts, Ultra shadow-map raymarch.
        static void ConfigureShafts(UniversalRendererData data, int t)
        {
            if (t == 0) { RemoveFeature<Mottainai.Client.SunShaftsFeature>(data); return; }
            var f = EnsureFeature<Mottainai.Client.SunShaftsFeature>(data, "SunShafts");
            f.SetActive(true);
            f.mode = t == 2 ? Mottainai.Client.SunShaftsFeature.Mode.Volumetric : Mottainai.Client.SunShaftsFeature.Mode.ScreenSpace;
            f.intensity = 1f;
            EditorUtility.SetDirty(f);
        }

        static void ConfigureAsset(UniversalRenderPipelineAsset rp, UniversalRendererData data, int t)
        {
            var so = new SerializedObject(rp);
            // phase 4: renderer 1 = the Low renderer (Forward, no SSAO) for the mirror-lake planar reflection camera
            var low = Renderer(0);
            Set(so, "m_RendererDataList", p =>
            {
                p.arraySize = t == 0 ? 1 : 2;
                p.GetArrayElementAtIndex(0).objectReferenceValue = data;
                if (t > 0) p.GetArrayElementAtIndex(1).objectReferenceValue = low;
            });
            Set(so, "m_DefaultRendererIndex", p => p.intValue = 0);
            Set(so, "m_MSAA", p => p.intValue = t == 2 ? 4 : 2);
            Set(so, "m_RenderScale", p => p.floatValue = 1f);
            Set(so, "m_SupportsHDR", p => p.boolValue = t >= 1);
            Set(so, "m_HDRColorBufferPrecision", p => p.intValue = 0);
            Set(so, "m_ColorGradingMode", p => p.intValue = t >= 1 ? 1 : 0);
            Set(so, "m_ColorGradingLutSize", p => p.intValue = 32);
            Set(so, "m_RequireDepthTexture", p => p.boolValue = t >= 1);
            Set(so, "m_RequireOpaqueTexture", p => p.boolValue = t >= 1);       // phase 4: water refraction on High/Ultra
            Set(so, "m_OpaqueDownsampling", p => p.intValue = t == 1 ? 1 : 0);  // High: 2x bilinear, Ultra: full res
            Set(so, "m_MainLightRenderingMode", p => p.intValue = 1);
            Set(so, "m_MainLightShadowsSupported", p => p.boolValue = t >= 1);
            Set(so, "m_MainLightShadowmapResolution", p => p.intValue = t == 2 ? 4096 : 2048);
            Set(so, "m_ShadowDistance", p => p.floatValue = t == 2 ? 120f : t == 1 ? 60f : 0f);
            Set(so, "m_ShadowCascadeCount", p => p.intValue = t == 2 ? 4 : t == 1 ? 2 : 1);
            Set(so, "m_Cascade2Split", p => p.floatValue = 0.25f);
            Set(so, "m_Cascade4Split", p => p.vector3Value = new Vector3(0.067f, 0.2f, 0.467f));
            Set(so, "m_CascadeBorder", p => p.floatValue = 0.2f);
            Set(so, "m_SoftShadowsSupported", p => p.boolValue = t >= 1);
            Set(so, "m_SoftShadowQuality", p => p.intValue = t == 2 ? 3 : 1);
            Set(so, "m_AdditionalLightsRenderingMode", p => p.intValue = 1);
            Set(so, "m_AdditionalLightShadowsSupported", p => p.boolValue = false);
            Set(so, "m_UseSRPBatcher", p => p.boolValue = true);
            Set(so, "m_SupportsDynamicBatching", p => p.boolValue = false);
            Set(so, "m_EnableLODCrossFade", p => p.boolValue = t >= 1);
            Set(so, "m_ShEvalMode", p => p.intValue = t == 0 ? 1 : t == 1 ? 0 : 3); // Low per-vertex SH, Ultra per-pixel
            Set(so, "m_GPUResidentDrawerMode", p => p.intValue = 0); // set per tier in the geometry phase
            Set(so, "m_UseAdaptivePerformance", p => p.boolValue = t < 2);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(rp);
        }

        static void ConfigureQuality(UniversalRenderPipelineAsset[] assets)
        {
            if (!TextureMipmapLimitGroups.HasGroup(WorldMipGroup)) TextureMipmapLimitGroups.CreateGroup(WorldMipGroup); // Low: world textures one mip down (2K import -> 1K)
            var qsObj = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")[0];
            var so = new SerializedObject(qsObj);
            var levels = so.FindProperty("m_QualitySettings");
            while (levels.arraySize < 3) levels.InsertArrayElementAtIndex(levels.arraySize - 1);
            while (levels.arraySize > 3) levels.DeleteArrayElementAtIndex(levels.arraySize - 1);
            for (int i = 0; i < 3; i++)
            {
                var el = levels.GetArrayElementAtIndex(i);
                el.FindPropertyRelative("name").stringValue = Names[i];
                el.FindPropertyRelative("customRenderPipeline").objectReferenceValue = assets[i];
                var ex = el.FindPropertyRelative("excludedTargetPlatforms");
                ex.arraySize = 0;
                if (i == 2) { ex.arraySize = 2; ex.GetArrayElementAtIndex(0).stringValue = "Android"; ex.GetArrayElementAtIndex(1).stringValue = "iPhone"; }
            }
            var map = so.FindProperty("m_PerPlatformDefaultQuality");
            if (map != null)
                for (int i = 0; i < map.arraySize; i++)
                {
                    var e = map.GetArrayElementAtIndex(i);
                    var k = e.FindPropertyRelative("first"); var v = e.FindPropertyRelative("second");
                    if (k == null || v == null) continue;
                    string plat = k.stringValue;
                    v.intValue = plat == "Standalone" ? 2 : plat == "Android" || plat == "iPhone" || plat == "WebGL" || plat == "Server" ? 0 : 1;
                }
            so.FindProperty("m_CurrentQuality").intValue = 2;
            so.ApplyModifiedPropertiesWithoutUndo();

            int current = QualitySettings.GetQualityLevel();
            for (int i = 0; i < 3; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = assets[i];
                QualitySettings.vSyncCount = 0;
                QualitySettings.shadows = i == 0 ? UnityEngine.ShadowQuality.Disable : UnityEngine.ShadowQuality.All;
                QualitySettings.antiAliasing = 0; // MSAA comes from the URP asset
                QualitySettings.pixelLightCount = i == 0 ? 1 : 4;
                QualitySettings.lodBias = i == 0 ? 0.7f : i == 1 ? 1f : 2f;
                QualitySettings.maximumLODLevel = 0;
                QualitySettings.enableLODCrossFade = i >= 1;
                QualitySettings.anisotropicFiltering = i == 0 ? AnisotropicFiltering.Disable : i == 1 ? AnisotropicFiltering.Enable : AnisotropicFiltering.ForceEnable;
                QualitySettings.softParticles = i == 2;
                QualitySettings.realtimeReflectionProbes = true; // phase 4: Low lake probe (rendered once, on demand)
                QualitySettings.billboardsFaceCameraPosition = i >= 1;
                QualitySettings.skinWeights = i == 0 ? SkinWeights.TwoBones : SkinWeights.FourBones;
                QualitySettings.globalTextureMipmapLimit = 0;
                QualitySettings.particleRaycastBudget = i == 0 ? 64 : 256;
                QualitySettings.streamingMipmapsActive = false;
                QualitySettings.SetTextureMipmapLimitSettings(WorldMipGroup, new TextureMipmapLimitSettings { limitBiasMode = TextureMipmapLimitBiasMode.OffsetGlobalLimit, limitBias = i == 0 ? 1 : 0 });
            }
            QualitySettings.SetQualityLevel(Mathf.Clamp(current, 0, 2), false);
        }

        /// Rebuilds m_RendererFeatureMap (local file ids) from the feature list so added/removed sub-assets stay valid.
        static void SyncFeatureMap(UniversalRendererData data)
        {
            data.rendererFeatures.RemoveAll(f => f == null);
            var so = new SerializedObject(data);
            var map = so.FindProperty("m_RendererFeatureMap");
            if (map == null) return;
            map.arraySize = data.rendererFeatures.Count;
            for (int i = 0; i < data.rendererFeatures.Count; i++)
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(data.rendererFeatures[i], out _, out long id);
                map.GetArrayElementAtIndex(i).longValue = id;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        public static T EnsureFeature<T>(UniversalRendererData data, string name) where T : ScriptableRendererFeature
        {
            foreach (var f in data.rendererFeatures) if (f is T tf) return tf;
            var nf = ScriptableObject.CreateInstance<T>();
            nf.name = name;
            AssetDatabase.AddObjectToAsset(nf, data);
            data.rendererFeatures.Add(nf);
            return nf;
        }

        public static void RemoveFeature<T>(UniversalRendererData data) where T : ScriptableRendererFeature
        {
            for (int i = data.rendererFeatures.Count - 1; i >= 0; i--)
            {
                if (!(data.rendererFeatures[i] is T)) continue;
                var f = data.rendererFeatures[i];
                data.rendererFeatures.RemoveAt(i);
                AssetDatabase.RemoveObjectFromAsset(f);
                Object.DestroyImmediate(f, true);
            }
        }

        static void Set(SerializedObject so, string name, System.Action<SerializedProperty> f)
        {
            var p = so.FindProperty(name);
            if (p != null) f(p);
            else Debug.LogWarning("[GfxTiers] missing property " + name);
        }
    }
}
