using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// Baked evening HDRI (SkyBaker): sun, SH ambient + ground bounce, reflection cube, sky texture, atmosphere globals.
    [System.Serializable]
    public class SkyProfileData
    {
        public string hdri, license;
        public float yawDeg, skyScale, sunIntensity, sunElevationDeg, sunAzimuthDeg, sunRadiusDeg;
        public float[] sunDir = new float[3], sunColor = new float[3], horizon = new float[3], groundBounce = new float[3], sh = new float[27];
        public float[] hazeSun = new float[3], hazeAway = new float[3];
    }

    public static class SkyProfile
    {
        public static SkyProfileData Data { get; private set; }
        public static Texture2D SkyTex { get; private set; }
        public static Cubemap Reflection { get; private set; }
        public static bool Loaded => Data != null && SkyTex != null;

        // atmosphere (tuned for camera far 150 m: haze hides the far clip and blends hills into the sky behind them)
        public const float FogDensity = 0.0085f, FogFalloff = 1f / 28f, FogBase = 0f, FogStart = 12f, FogClipStart = 112f, FogClipEnd = 148f;
        public const float MieG = 0.72f, MieStrength = 0.055f, HazeMip = 5f, HorizonHaze = 0.55f, HazeTint = 0.6f;

        static readonly int SkyTexId = Shader.PropertyToID("_MN_SkyTex"), SkyRotId = Shader.PropertyToID("_MN_SkyRot"),
            SunDirId = Shader.PropertyToID("_MN_SunDirW"), SunColId = Shader.PropertyToID("_MN_SunColW"),
            FogId = Shader.PropertyToID("_MN_Fog"), FogBId = Shader.PropertyToID("_MN_FogB"), HorizonId = Shader.PropertyToID("_MN_Horizon"),
            HazeSId = Shader.PropertyToID("_MN_HazeS"), HazeAId = Shader.PropertyToID("_MN_HazeA");

        public static bool Load()
        {
            if (Data != null) return Loaded;
            var ta = Resources.Load<TextAsset>("Generated/sky_profile");
            if (ta == null) return false;
            Data = JsonUtility.FromJson<SkyProfileData>(ta.text);
            SkyTex = Resources.Load<Texture2D>("Textures/Sky/sky_hdri");
            Reflection = Resources.Load<Cubemap>("Generated/SkyReflection");
            return Loaded;
        }

        public static Vector3 SunDir => new Vector3(Data.sunDir[0], Data.sunDir[1], Data.sunDir[2]);
        public static Color SunColor => new Color(Data.sunColor[0], Data.sunColor[1], Data.sunColor[2]);
        public static Color Horizon => new Color(Data.horizon[0], Data.horizon[1], Data.horizon[2]);

        public static SphericalHarmonicsL2 Ambient()
        {
            var sh = new SphericalHarmonicsL2();
            for (int c = 0; c < 3; c++) for (int k = 0; k < 9; k++) sh[c, k] = Data.sh[c * 9 + k];
            return sh;
        }

        /// Sun light, ambient probe, reflection, fog fallback colour (non-Mottainai shaders) and the atmosphere globals.
        public static void Apply(Light sun, Camera cam)
        {
            if (!Load()) return;
            var dir = SunDir;
            sun.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);
            sun.color = SunColor;
            sun.intensity = Data.sunIntensity;
            RenderSettings.sun = sun;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientProbe = Ambient();
            RenderSettings.ambientIntensity = 1f;
            if (Reflection != null)
            {
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = Reflection;
                RenderSettings.reflectionIntensity = 1f;
            }
            var hz = Horizon;
            RenderSettings.fogColor = hz.gamma;
            if (cam != null) cam.backgroundColor = hz.gamma;
            float yaw = Data.yawDeg * Mathf.Deg2Rad;
            Shader.SetGlobalTexture(SkyTexId, SkyTex);
            Shader.SetGlobalVector(SkyRotId, new Vector4(Mathf.Cos(yaw), Mathf.Sin(yaw), HazeMip, HorizonHaze));
            Shader.SetGlobalVector(SunDirId, new Vector4(dir.x, dir.y, dir.z, Mathf.Cos(Data.sunRadiusDeg * Mathf.Deg2Rad)));
            var sc = SunColor * Data.sunIntensity;
            Shader.SetGlobalVector(SunColId, new Vector4(sc.r, sc.g, sc.b, Data.sunIntensity));
            Shader.SetGlobalVector(FogId, new Vector4(FogDensity, FogFalloff, FogBase, FogStart));
            Shader.SetGlobalVector(FogBId, new Vector4(MieStrength, MieG, FogClipStart, FogClipEnd));
            Shader.SetGlobalVector(HorizonId, new Vector4(hz.r, hz.g, hz.b, 1f));
            bool hasHaze = Data.hazeSun != null && Data.hazeSun.Length == 3 && Data.hazeAway != null && Data.hazeAway.Length == 3;
            var hs = hasHaze ? new Vector4(Data.hazeSun[0], Data.hazeSun[1], Data.hazeSun[2], 0f) : new Vector4(hz.r, hz.g, hz.b, 0f);
            var ha = hasHaze ? new Vector4(Data.hazeAway[0], Data.hazeAway[1], Data.hazeAway[2], HazeTint) : new Vector4(hz.r, hz.g, hz.b, 0f);
            Shader.SetGlobalVector(HazeSId, hs);
            Shader.SetGlobalVector(HazeAId, ha);
        }
    }
}
