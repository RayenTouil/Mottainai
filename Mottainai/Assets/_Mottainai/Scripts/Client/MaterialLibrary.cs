using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// Surface presets shared by Mottainai/Toon (material _Surface), Mottainai/Foliage (uv0.x) and Mottainai/Terrain.
    public enum Surf
    {
        Leaf = 0, Bark = 1, Rock = 2, Wood = 3, Paint = 4, Plaster = 5, Glass = 6, Metal = 7, Plastic = 8, Rubber = 9,
        ClearPlastic = 10, Ice = 11, Skin = 12, Blade = 13, Cloth = 14, Flat = 15, Grass = 16, Earth = 17, Sand = 18,
    }

    /// gfx v3 phase 3: binds the CC0 texture arrays (Resources/Textures/PBR) and the surface preset table as shader globals,
    /// plus a palette gradient reflection cubemap (replaced by the evening HDRI in phase 5). Idempotent.
    public static class MaterialLibrary
    {
        const int Count = 24;
        public const int KitBark = 0, KitWood = 1, KitMetal = 2, KitPaint = 3, KitPlastic = 4, KitRubber = 5;
        public const int TerGrass = 0, TerEarth = 1, TerSand = 2, TerRock = 3;
        const float None = 0, Kit = 1, Ter = 2;

        struct P
        {
            public float set, layer, scale, keep, rMin, rMax, metal, normal, sss, thick, wet, detail; public Color sssCol;
            public P(float set, float layer, float scale, float keep, float rMin, float rMax, float metal, float normal,
                     float sss = 0, float thick = 1, float wet = 0, float detail = 0.6f, Color? sssCol = null)
            {
                this.set = set; this.layer = layer; this.scale = scale; this.keep = keep; this.rMin = rMin; this.rMax = rMax;
                this.metal = metal; this.normal = normal; this.sss = sss; this.thick = thick; this.wet = wet; this.detail = detail;
                this.sssCol = sssCol ?? Color.white;
            }
        }

        static P Preset(Surf s)
        {
            switch (s)
            {
                case Surf.Leaf: return new P(Ter, TerGrass, 0.9f, 0f, 0.55f, 0.85f, 0f, 0.55f, 0.55f, 0.35f, 0f, 0.55f, new Color(0.75f, 1f, 0.35f));
                case Surf.Bark: return new P(Kit, KitBark, 1.1f, 0.3f, 0.65f, 0.95f, 0f, 1f, wet: 0.6f, detail: 0.8f);
                case Surf.Rock: return new P(Ter, TerRock, 0.35f, 0.15f, 0.5f, 0.9f, 0f, 1f, wet: 1f, detail: 0.8f);
                case Surf.Wood: return new P(Kit, KitWood, 0.9f, 0.35f, 0.45f, 0.8f, 0f, 0.8f, wet: 0.7f, detail: 0.6f);
                case Surf.Paint: return new P(Kit, KitPaint, 0.7f, 0f, 0.3f, 0.75f, -0.9f, 0.6f, wet: 0.3f, detail: 0.5f);
                case Surf.Plaster: return new P(Ter, TerSand, 2f, 0f, 0.8f, 0.95f, 0f, 0.35f, wet: 0.2f, detail: 0.3f);
                case Surf.Glass: return new P(None, 0, 1f, 0f, 0.04f, 0.04f, 0f, 0f, 0.4f, 0.25f, 0f, 0f, new Color(0.7f, 1f, 0.8f));
                case Surf.Metal: return new P(Kit, KitMetal, 1.5f, 0f, 0.2f, 0.5f, 1f, 0.5f, wet: 0.2f, detail: 0.4f);
                case Surf.Plastic: return new P(Kit, KitPlastic, 1.2f, 0f, 0.28f, 0.42f, 0f, 0.25f, 0.3f, 0.55f, 0.2f, 0.25f, new Color(1f, 0.8f, 0.7f));
                case Surf.Rubber: return new P(Kit, KitRubber, 2f, 0f, 0.3f, 0.45f, 0f, 0.2f, 0.1f, 0.7f, 1f, 0.12f, new Color(1f, 0.7f, 0.5f)); // smooth inflatable PVC
                case Surf.ClearPlastic: return new P(Kit, KitPlastic, 1.5f, 0f, 0.12f, 0.25f, 0f, 0.2f, 0.85f, 0.12f, 0.5f, 0.15f, new Color(0.85f, 0.95f, 1f));
                case Surf.Ice: return new P(Ter, TerRock, 0.5f, 0f, 0.08f, 0.25f, 0f, 0.35f, 0.7f, 0.25f, 0f, 0.15f, new Color(0.55f, 0.9f, 1f));
                case Surf.Skin: return new P(Kit, KitPlastic, 0.8f, 0f, 0.35f, 0.55f, 0f, 0.3f, 0.35f, 0.45f, 0.6f, 0.2f, new Color(1f, 0.75f, 0.65f));
                case Surf.Blade: return new P(Ter, TerGrass, 2.5f, 0f, 0.55f, 0.85f, 0f, 0.4f, 0.8f, 0.15f, 0f, 0.35f, new Color(0.8f, 1f, 0.35f));
                case Surf.Cloth: return new P(Ter, TerSand, 3f, 0f, 0.85f, 0.95f, 0f, 0.3f, 0.3f, 0.4f, 0.3f, 0.25f, new Color(1f, 0.95f, 0.85f));
                case Surf.Grass: return new P(Ter, TerGrass, 0.55f, 0.2f, 0.6f, 0.9f, 0f, 0.8f, wet: 0.5f, detail: 0.8f);
                case Surf.Earth: return new P(Ter, TerEarth, 0.35f, 0.25f, 0.55f, 0.9f, 0f, 1f, wet: 1f, detail: 0.85f);
                case Surf.Sand: return new P(Ter, TerSand, 0.3f, 0.2f, 0.6f, 0.9f, 0f, 0.8f, wet: 1f, detail: 0.7f);
                default: return new P(None, 0, 1f, 0f, 0.5f, 0.5f, 0f, 0f);
            }
        }

        static bool ready;
        public static Texture2DArray TerrainAlbedo, TerrainNormal, TerrainMask, KitAlbedo, KitNormal, KitMask;
        public static bool HasTextures { get; private set; }

        public static void Ensure()
        {
            if (ready) return;
            ready = true;
            TerrainAlbedo = Load("terrain_albedo"); TerrainNormal = Load("terrain_normal"); TerrainMask = Load("terrain_mask");
            KitAlbedo = Load("kit_albedo"); KitNormal = Load("kit_normal"); KitMask = Load("kit_mask");
            HasTextures = TerrainAlbedo != null && KitAlbedo != null && TerrainNormal != null && KitNormal != null && TerrainMask != null && KitMask != null;
            if (!HasTextures) Debug.LogWarning("[GFX] PBR texture arrays missing (tools/fetch_textures.sh): flat surfaces");
            Shader.SetGlobalTexture("_MN_TerrainAlbedo", TerrainAlbedo != null ? TerrainAlbedo : Dummy(0.5f, 0.5f, 0.5f));
            Shader.SetGlobalTexture("_MN_TerrainNormal", TerrainNormal != null ? TerrainNormal : Dummy(0.5f, 0.5f, 1f));
            Shader.SetGlobalTexture("_MN_TerrainMask", TerrainMask != null ? TerrainMask : Dummy(1f, 0.5f, 0.5f));
            Shader.SetGlobalTexture("_MN_KitAlbedo", KitAlbedo != null ? KitAlbedo : Dummy(0.5f, 0.5f, 0.5f));
            Shader.SetGlobalTexture("_MN_KitNormal", KitNormal != null ? KitNormal : Dummy(0.5f, 0.5f, 1f));
            Shader.SetGlobalTexture("_MN_KitMask", KitMask != null ? KitMask : Dummy(1f, 0.5f, 0.5f));

            var kitMean = new Vector4[8]; var terMean = new Vector4[4];
            for (int i = 0; i < 8; i++) kitMean[i] = Vector4.one * 0.5f;
            for (int i = 0; i < 4; i++) terMean[i] = Vector4.one * 0.5f;
            var json = Resources.Load<TextAsset>("Textures/PBR/library");
            if (json != null)
                foreach (Match m in Regex.Matches(json.text, "\"(kit|terrain)(\\d)\":\\s*\\[([\\d.]+),([\\d.]+),([\\d.]+)\\]"))
                {
                    int i = int.Parse(m.Groups[2].Value);
                    var c = new Vector4(Lin(m.Groups[3].Value), Lin(m.Groups[4].Value), Lin(m.Groups[5].Value), 1f);
                    if (m.Groups[1].Value == "kit") { if (i < 8) kitMean[i] = c; } else if (i < 4) terMean[i] = c;
                }
            Shader.SetGlobalVectorArray("_MN_KitMean", kitMean);
            Shader.SetGlobalVectorArray("_MN_TerrainMean", terMean);

            var a = new Vector4[Count]; var b = new Vector4[Count]; var c2 = new Vector4[Count]; var d = new Vector4[Count];
            for (int i = 0; i < Count; i++)
            {
                var p = Preset((Surf)i);
                if (!HasTextures) p.set = None;
                a[i] = new Vector4(p.set, p.layer, p.scale, p.keep);
                b[i] = new Vector4(p.rMin, p.rMax, p.metal, p.normal);
                c2[i] = new Vector4(p.sss, p.thick, p.wet, p.detail);
                var sc = p.sssCol.linear;
                d[i] = new Vector4(sc.r, sc.g, sc.b, 1f);
            }
            Shader.SetGlobalVectorArray("_MN_SurfA", a);
            Shader.SetGlobalVectorArray("_MN_SurfB", b);
            Shader.SetGlobalVectorArray("_MN_SurfC", c2);
            Shader.SetGlobalVectorArray("_MN_SurfD", d);
            Shader.SetGlobalFloat("_MN_WaterLevel", 0f);
            Shader.SetGlobalFloat("_MN_Wrap", 0.45f);
            ApplyReflection();
        }

        /// QA: per array "name layerW x layers fmt group limit MB"; maxLayer = largest rendered layer size (px).
        public static string Report()
        {
            var sb = new System.Text.StringBuilder();
            int maxLayer = 0; long total = 0;
            foreach (var t in new[] { TerrainAlbedo, TerrainNormal, TerrainMask, KitAlbedo, KitNormal, KitMask })
            {
                if (t == null) { sb.Append("missing "); continue; }
                int w = Mathf.Max(1, t.width >> t.activeMipmapLimit);
                long mem = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t);
                maxLayer = Mathf.Max(maxLayer, w);
                total += mem;
                sb.Append($"{t.name} {w}x{t.depth} {t.format} '{t.mipmapLimitGroup}' lim{t.activeMipmapLimit} {mem / 1048576f:F1}MB; ");
            }
            return $"maxLayer {maxLayer} totalMB {total / 1048576f:F1} | {sb}";
        }

        static float Lin(string s) => Mathf.GammaToLinearSpace(float.Parse(s, CultureInfo.InvariantCulture));

        static Texture2DArray Load(string name) => Resources.Load<Texture2DArray>("Textures/PBR/" + name);

        static Texture2DArray Dummy(float r, float g, float b)
        {
            var t = new Texture2DArray(4, 4, 8, TextureFormat.RGBA32, false, true) { name = "MN_Dummy" };
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = new Color(r, g, b, 1f);
            for (int s = 0; s < 8; s++) t.SetPixels32(px, s);
            t.Apply(false, true);
            return t;
        }

        static Cubemap reflection;

        /// Sky gradient cubemap for glossy surfaces (metal, wet rock, rubber, glass); sun-side warm.
        static void ApplyReflection()
        {
            if (reflection == null)
            {
                const int S = 32;
                reflection = new Cubemap(S, TextureFormat.RGBAHalf, true) { name = "MN_SkyReflection" };
                Color zen = ArtV3.SkyTop.linear, hor = ArtV3.SkyHorizon.linear, gnd = ArtV3.Hex("#4E6B45").linear;
                var px = new Color[S * S];
                for (int f = 0; f < 6; f++)
                {
                    for (int y = 0; y < S; y++)
                        for (int x = 0; x < S; x++)
                        {
                            float u = (x + 0.5f) / S * 2f - 1f, v = (y + 0.5f) / S * 2f - 1f;
                            Vector3 dir = Dir((CubemapFace)f, u, v).normalized;
                            Color c = dir.y >= 0f ? Color.Lerp(hor, zen, Mathf.Pow(dir.y, 0.6f)) : Color.Lerp(hor * 0.8f, gnd, Mathf.Clamp01(-dir.y * 3f));
                            px[y * S + x] = c;
                        }
                    reflection.SetPixels(px, (CubemapFace)f);
                }
                reflection.Apply(true, true);
            }
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = reflection;
            RenderSettings.reflectionIntensity = 1f;
        }

        static Vector3 Dir(CubemapFace f, float u, float v)
        {
            switch (f)
            {
                case CubemapFace.PositiveX: return new Vector3(1, -v, -u);
                case CubemapFace.NegativeX: return new Vector3(-1, -v, u);
                case CubemapFace.PositiveY: return new Vector3(u, 1, v);
                case CubemapFace.NegativeY: return new Vector3(u, -1, -v);
                case CubemapFace.PositiveZ: return new Vector3(u, -v, 1);
                default: return new Vector3(-u, -v, -1);
            }
        }
    }
}
