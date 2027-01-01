using System.IO;
using UnityEditor;
using UnityEngine;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 3: Resources/Textures/PBR/{terrain,kit}_{albedo,normal,mask}.jpg are vertical strips imported as
    /// Texture2DArrays (terrain 4 x 2K, kit 6 x 1K). Albedo sRGB; normal (RG used) and mask (R AO, G roughness, B height/metal) linear.
    /// Terrain is in the "World" mipmap limit group, so Low renders it at 1K. Nothing above 2K per layer.
    public class TextureImportRules : AssetPostprocessor
    {
        const string Root = "Assets/_Mottainai/Resources/Textures/PBR/";
        public const string WaterRoot = "Assets/_Mottainai/Resources/Textures/Water/";
        public const string SkyRoot = "Assets/_Mottainai/Resources/Textures/Sky/";

        public override uint GetVersion() => 1; // unchanged: the water rule only touches new files (no PBR re-import)

        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
            if (path.StartsWith(WaterRoot) && assetImporter is TextureImporter wi) { Water(wi, Path.GetFileNameWithoutExtension(path)); return; }
            if (path.StartsWith(SkyRoot) && assetImporter is TextureImporter si) { Sky(si); return; }
            if (!path.StartsWith(Root) || !(assetImporter is TextureImporter ti)) return;
            string name = Path.GetFileNameWithoutExtension(path);
            bool terrain = name.StartsWith("terrain_");
            string map = name.Substring(name.IndexOf('_') + 1);

            ti.textureType = TextureImporterType.Default;
            ti.textureShape = TextureImporterShape.Texture2DArray;
            var s = new TextureImporterSettings();
            ti.ReadTextureSettings(s);
            s.flipbookRows = terrain ? 4 : 6;
            s.flipbookColumns = 1;
            ti.SetTextureSettings(s);
            ti.sRGBTexture = map == "albedo";
            ti.alphaSource = TextureImporterAlphaSource.None;
            ti.mipmapEnabled = true;
            ti.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
            ti.streamingMipmaps = false;
            ti.isReadable = false;
            ti.wrapMode = TextureWrapMode.Repeat;
            ti.filterMode = FilterMode.Trilinear;
            ti.anisoLevel = 4;
            ti.ignoreMipmapLimit = false;
            ti.mipmapLimitGroupName = terrain ? GraphicsTiersSetup.WorldMipGroup : "";
            ti.maxTextureSize = 8192; // strip height (4 x 2048 / 6 x 1024); each layer stays 2K / 1K
            ti.textureCompression = TextureImporterCompression.Compressed;

            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = "Standalone", overridden = true, maxTextureSize = 8192,
                format = map == "normal" ? TextureImporterFormat.BC5 : map == "mask" ? TextureImporterFormat.BC7 : TextureImporterFormat.DXT1,
            });
            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = "Android", overridden = true, maxTextureSize = 8192,
                format = map == "normal" ? TextureImporterFormat.ASTC_5x5 : map == "mask" ? TextureImporterFormat.ASTC_8x8 : TextureImporterFormat.ASTC_6x6,
            });
        }

        /// gfx v3 phase 4: water detail normals (RG) and foam (R lace, G streak noise, B bubbles), 512 px tiles, all linear.
        /// HDR evening sky (equirect EXR, linear): 2K BC6H on PC, 1K RGB9E5 on Android (no ASTC-HDR dependency). Mips feed the fog colour.
        static void Sky(TextureImporter ti)
        {
            ti.textureType = TextureImporterType.Default;
            ti.textureShape = TextureImporterShape.Texture2D;
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.None;
            ti.mipmapEnabled = true;
            ti.mipmapFilter = TextureImporterMipFilter.BoxFilter;
            ti.isReadable = false;
            ti.wrapModeU = TextureWrapMode.Repeat;
            ti.wrapModeV = TextureWrapMode.Clamp;
            ti.filterMode = FilterMode.Trilinear;
            ti.anisoLevel = 1;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.Compressed;
            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 2048, format = TextureImporterFormat.BC6H });
            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.RGB9E5 });
        }

        static void Water(TextureImporter ti, string name)
        {
            bool normal = name.Contains("detail");
            ti.textureType = TextureImporterType.Default;
            ti.textureShape = TextureImporterShape.Texture2D;
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.None;
            ti.mipmapEnabled = true;
            ti.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
            ti.isReadable = false;
            ti.wrapMode = TextureWrapMode.Repeat;
            ti.filterMode = FilterMode.Trilinear;
            ti.anisoLevel = 4;
            ti.maxTextureSize = 512;
            ti.textureCompression = TextureImporterCompression.Compressed;
            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 512, format = normal ? TextureImporterFormat.BC5 : TextureImporterFormat.DXT1 });
            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 512, format = normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6 });
        }
    }
}
