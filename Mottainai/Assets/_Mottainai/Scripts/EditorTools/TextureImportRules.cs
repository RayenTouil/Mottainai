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

        public override uint GetVersion() => 1;

        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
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
    }
}
