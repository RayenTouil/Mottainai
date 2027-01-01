using System;
using System.IO;
using Mottainai.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Mottainai.EditorTools
{
    /// gfx v3 phase 5: derives the runtime sky from the CC0 Poly Haven HDRI (tools/fetch_hdri.sh -> Builds/hdri/, not committed).
    /// Outputs: sky dome EXR (sun disc removed, HDR-clamped), reflection cube with roughness mips, sky_profile.json
    /// (sun direction/colour/intensity measured on the HDRI sun, SH ambient of the sky hemisphere + warm ground bounce).
    public static class SkyBaker
    {
        public const string HdriId = "hilly_terrain_01_puresky";
        static string SrcPath => Path.GetFullPath(Path.Combine(Application.dataPath, "../../Builds/hdri/" + HdriId + "_2k.hdr"));
        public const string SkyPath = TextureImportRules.SkyRoot + "sky_hdri.exr";
        public const string CubePath = "Assets/_Mottainai/Resources/Generated/SkyReflection.asset";
        public const string ProfilePath = "Assets/_Mottainai/Resources/Generated/sky_profile.json";
        public const float SunAzimuthDeg = 55f;      // world azimuth from +z (downriver) toward +x (right bank): side-front evening light
        const float AmbientTarget = 0.38f;           // SH luminance for an up-facing surface (exposure anchor; low enough that golden-hour shadows read)
        const float SkyClamp = 6f, ReflClamp = 4f;   // HDR ceiling: the sun itself is the directional light + analytic disc
        const float SunIntensityMin = 2.6f, SunIntensityMax = 3.0f; // the HDRI sun is haze-dimmed (raw ~0.3): keep readable golden-hour shadows
        static readonly Color RayleighShift = new Color(0.78f, 0.95f, 1.30f); // anti-sun haze pushed toward blue (luminance kept)
        const float BounceWeak = 0.55f;
        static readonly Color GroundAlbedo = new Color(0.20f, 0.24f, 0.09f); // linear mean of the grass / earth bank layers
        const int CubeSize = 128;
        const float DiscDeg = 2.5f, RingIn = 3f, RingOut = 5f, RemoveDeg = 1.8f;

        [MenuItem("Mottainai/Graphics/Bake Sky (HDRI)")]
        public static void Bake()
        {
            var t0 = DateTime.Now;
            if (!File.Exists(SrcPath)) { Debug.LogError("[SKY] missing " + SrcPath + " (run tools/fetch_hdri.sh)"); Exit(1); return; }
            var src = ReadHdr(SrcPath, out int W, out int H);

            // sun = brightest texel of the upper hemisphere
            int best = 0; float bl = -1f;
            for (int y = 0; y < H / 2; y++) for (int x = 0; x < W; x++) { float l = Lum(src[y * W + x]); if (l > bl) { bl = l; best = y * W + x; } }
            Vector3 sunT = TexDir((best % W + 0.5f) / W, (best / W + 0.5f) / H);
            float elev = Mathf.Asin(sunT.y) * Mathf.Rad2Deg;

            // background ring + disc energy (texels within 6 deg only)
            Color ring = Color.black; int rn = 0; Color eSun = Color.black;
            float cIn = Mathf.Cos(RingIn * Mathf.Deg2Rad), cOut = Mathf.Cos(RingOut * Mathf.Deg2Rad), cDisc = Mathf.Cos(DiscDeg * Mathf.Deg2Rad);
            int y0 = Mathf.Max(0, best / W - H / 20), y1 = Mathf.Min(H - 1, best / W + H / 20);
            for (int y = y0; y <= y1; y++)
                for (int x = 0; x < W; x++)
                {
                    float c = Vector3.Dot(TexDir((x + 0.5f) / W, (y + 0.5f) / H), sunT);
                    if (c < cOut || c > cIn) continue;
                    ring += src[y * W + x]; rn++;
                }
            ring = rn > 0 ? ring / rn : Color.black; ring.a = 1f;
            for (int y = y0; y <= y1; y++)
            {
                float dw = (2f * Mathf.PI / W) * (Mathf.PI / H) * Mathf.Cos((0.5f - (y + 0.5f) / H) * Mathf.PI);
                for (int x = 0; x < W; x++)
                {
                    if (Vector3.Dot(TexDir((x + 0.5f) / W, (y + 0.5f) / H), sunT) < cDisc) continue;
                    Color d = src[y * W + x] - ring;
                    eSun += new Color(Mathf.Max(0f, d.r), Mathf.Max(0f, d.g), Mathf.Max(0f, d.b)) * dw;
                }
            }
            float eMax = Mathf.Max(eSun.r, Mathf.Max(eSun.g, eSun.b));
            var sunColor = eMax > 0f ? new Color(eSun.r / eMax, eSun.g / eMax, eSun.b / eMax) : Color.white;
            float yawDeg = SunAzimuthDeg - Mathf.Atan2(sunT.x, sunT.z) * Mathf.Rad2Deg;
            float yaw = yawDeg * Mathf.Deg2Rad, cy = Mathf.Cos(yaw), sy = Mathf.Sin(yaw);
            Vector3 ToWorld(Vector3 t) => new Vector3(t.x * cy + t.z * sy, t.y, -t.x * sy + t.z * cy);

            // sun disc removed (smoothly replaced by the ring colour) -> sky radiance without the sun
            float cRem = Mathf.Cos(RemoveDeg * Mathf.Deg2Rad), cRem2 = Mathf.Cos(RemoveDeg * 1.6f * Mathf.Deg2Rad);
            var sky = new Color[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x; Color c = src[i];
                    if (y >= y0 && y <= y1)
                    {
                        float d = Vector3.Dot(TexDir((x + 0.5f) / W, (y + 0.5f) / H), sunT);
                        if (d > cRem2) c = Color.Lerp(c, ring, Mathf.InverseLerp(cRem2, cRem, d));
                    }
                    sky[i] = c;
                }

            // SH of the sky hemisphere (k = 1), exposure k from the up-facing ambient
            const int SW = 256, SH = 128;
            var small = Downsample(sky, W, H, SW, SH);
            var skySH = new SphericalHarmonicsL2();
            for (int y = 0; y < SH / 2; y++)
            {
                float el = (0.5f - (y + 0.5f) / SH) * Mathf.PI, dw = (2f * Mathf.PI / SW) * (Mathf.PI / SH) * Mathf.Cos(el);
                for (int x = 0; x < SW; x++) skySH.AddDirectionalLight(ToWorld(TexDir((x + 0.5f) / SW, (y + 0.5f) / SH)), small[y * SW + x], dw / Mathf.PI);
            }
            float upLum = Lum(Eval(skySH, Vector3.up));
            float k = AmbientTarget / Mathf.Max(1e-4f, upLum);
            float sunRaw = k * Lum(eSun) / Mathf.PI, sunI = Mathf.Clamp(sunRaw, SunIntensityMin, SunIntensityMax);

            // warm ground bounce: lower hemisphere radiance of the lit bank terrain (weak fill, zero runtime cost)
            Color gnd = GroundAlbedo * (sunI * Mathf.Sin(elev * Mathf.Deg2Rad) + AmbientTarget) * BounceWeak;
            var gSH = new SphericalHarmonicsL2();
            for (int y = SH / 2; y < SH; y++)
            {
                float el = (0.5f - (y + 0.5f) / SH) * Mathf.PI, dw = (2f * Mathf.PI / SW) * (Mathf.PI / SH) * Mathf.Cos(el);
                for (int x = 0; x < SW; x++) gSH.AddDirectionalLight(TexDir((x + 0.5f) / SW, (y + 0.5f) / SH), gnd, dw / Mathf.PI);
            }
            var amb = skySH * k + gSH;

            // sky dome EXR (Unity rows bottom-up), k-scaled, luminance-clamped
            var tex = new Texture2D(W, H, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None);
            var outPx = new Color[W * H];
            Color hz = Color.black; int hn = 0;
            for (int y = 0; y < H; y++)
            {
                float el = (0.5f - (y + 0.5f) / H) * 180f;
                for (int x = 0; x < W; x++)
                {
                    var c = ClampLum(sky[y * W + x] * k, SkyClamp); c.a = 1f;
                    outPx[(H - 1 - y) * W + x] = c;
                    if (el >= 0f && el <= 6f) { hz += c; hn++; }
                }
            }
            hz /= Mathf.Max(1, hn);
            // haze tints: horizon band (0..8 deg) weighted toward / away from the sun; away side Rayleigh-blue at equal luminance
            Color hS = Color.black, hA = Color.black; float wS = 0f, wA = 0f;
            for (int y = 0; y < H / 2; y++)
            {
                float el = (0.5f - (y + 0.5f) / H) * 180f;
                if (el < 0f || el > 8f) continue;
                for (int x = 0; x < W; x += 2)
                {
                    float mu = Vector3.Dot(TexDir((x + 0.5f) / W, (y + 0.5f) / H), sunT), ws = Mathf.Pow(Mathf.Max(0f, mu), 4f), wa = Mathf.Max(0f, -mu);
                    var c = ClampLum(sky[y * W + x] * k, SkyClamp);
                    hS += c * ws; wS += ws; hA += c * wa; wA += wa;
                }
            }
            hS /= Mathf.Max(1e-4f, wS); hA /= Mathf.Max(1e-4f, wA);
            var hAb = hA * RayleighShift; hAb *= Lum(hA) / Mathf.Max(1e-4f, Lum(hAb));
            tex.SetPixels(outPx); tex.Apply(false);
            Directory.CreateDirectory(Path.GetDirectoryName(SkyPath));
            File.WriteAllBytes(SkyPath, tex.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(SkyPath, ImportAssetOptions.ForceUpdate);

            // reflection cube (same mapping as the dome), roughness mips for URP (mip = pr * (1.7 - 0.7 pr) * 6)
            var cube = BuildCube(Downsample(sky, W, H, 512, 256), 512, 256, Downsample(sky, W, H, 128, 64), k, ToWorldInv(yaw));
            if (AssetDatabase.LoadAssetAtPath<Cubemap>(CubePath) != null) AssetDatabase.DeleteAsset(CubePath);
            AssetDatabase.CreateAsset(cube, CubePath);

            var sunW = ToWorld(sunT).normalized;
            var data = new SkyProfileData
            {
                hdri = HdriId + " (Poly Haven, CC0)", license = "CC0 1.0 - polyhaven.com/a/" + HdriId,
                yawDeg = yawDeg, skyScale = k, sunIntensity = sunI, sunElevationDeg = elev, sunAzimuthDeg = SunAzimuthDeg, sunRadiusDeg = 0.55f,
                sunDir = new[] { sunW.x, sunW.y, sunW.z }, sunColor = new[] { sunColor.r, sunColor.g, sunColor.b },
                horizon = new[] { hz.r, hz.g, hz.b }, groundBounce = new[] { gnd.r, gnd.g, gnd.b },
                hazeSun = new[] { hS.r, hS.g, hS.b }, hazeAway = new[] { hAb.r, hAb.g, hAb.b },
            };
            for (int c = 0; c < 3; c++) for (int i = 0; i < 9; i++) data.sh[c * 9 + i] = amb[c, i];
            File.WriteAllText(ProfilePath, JsonUtility.ToJson(data, true));
            AssetDatabase.ImportAsset(ProfilePath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.SaveAssets();
            Debug.Log($"[SKY] {HdriId} {W}x{H}: sun elev {elev:F1} deg, tex azimuth {Mathf.Atan2(sunT.x, sunT.z) * Mathf.Rad2Deg:F1} -> world {SunAzimuthDeg} (yaw {yawDeg:F1}), colour ({sunColor.r:F2},{sunColor.g:F2},{sunColor.b:F2}), " +
                      $"exposure k {k:F3}, sun intensity {sunI:F2} (raw {sunRaw:F2}), ambient up {Lum(Eval(amb, Vector3.up)):F2} down {Lum(Eval(amb, Vector3.down)):F2}, bounce ({gnd.r:F3},{gnd.g:F3},{gnd.b:F3}), " +
                      $"horizon ({hz.r:F2},{hz.g:F2},{hz.b:F2}), haze sun ({hS.r:F2},{hS.g:F2},{hS.b:F2}) away ({hAb.r:F2},{hAb.g:F2},{hAb.b:F2}), {(DateTime.Now - t0).TotalSeconds:F1} s");
            Exit(0);
        }

        static Func<Vector3, Vector3> ToWorldInv(float yaw)
        {
            float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
            return w => new Vector3(w.x * c - w.z * s, w.y, w.x * s + w.z * c); // world -> texture (same as the shaders)
        }

        static Cubemap BuildCube(Color[] eq0, int w0, int h0, Color[] eqLow, float k, Func<Vector3, Vector3> toTex)
        {
            int mips = 1 + (int)Mathf.Log(CubeSize, 2);
            var cube = new Cubemap(CubeSize, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.MipChain) { name = "MN_SkyReflection" };
            for (int i = 0; i < eq0.Length; i++) eq0[i] = ClampLum(eq0[i] * k, ReflClamp);
            for (int i = 0; i < eqLow.Length; i++) eqLow[i] = ClampLum(eqLow[i] * k, ReflClamp);
            const int LW = 128, LH = 64;
            var lowDir = new Vector3[LW * LH]; var lowW = new float[LW * LH];
            for (int y = 0; y < LH; y++) for (int x = 0; x < LW; x++)
            {
                lowDir[y * LW + x] = TexDir((x + 0.5f) / LW, (y + 0.5f) / LH);
                lowW[y * LW + x] = Mathf.Cos((0.5f - (y + 0.5f) / LH) * Mathf.PI);
            }
            Color[][] prev = null;
            for (int m = 0; m < mips; m++)
            {
                int s = CubeSize >> m;
                float pr = m == 0 ? 0f : Mathf.Min(1f, (1.7f - Mathf.Sqrt(Mathf.Max(0f, 2.89f - 2.8f * m / 6f))) / 1.4f);
                float a = pr * pr, n = Mathf.Clamp(2f / Mathf.Max(1e-4f, a * a) - 2f, 1f, 50000f);
                float lobe = Mathf.Acos(Mathf.Pow(0.5f, 1f / n)) * Mathf.Rad2Deg, texel = 90f / s;
                var faces = new Color[6][];
                for (int f = 0; f < 6; f++)
                {
                    var px = new Color[s * s];
                    for (int y = 0; y < s; y++)
                        for (int x = 0; x < s; x++)
                        {
                            Color c;
                            if (m == 0) c = SampleEq(eq0, w0, h0, toTex(Dir((CubemapFace)f, (x + 0.5f) / s * 2f - 1f, (y + 0.5f) / s * 2f - 1f).normalized));
                            else if (lobe < texel * 1.5f)
                            {
                                var p = prev[f]; int ps = s * 2;
                                c = (p[(2 * y) * ps + 2 * x] + p[(2 * y) * ps + 2 * x + 1] + p[(2 * y + 1) * ps + 2 * x] + p[(2 * y + 1) * ps + 2 * x + 1]) * 0.25f;
                            }
                            else
                            {
                                Vector3 N = toTex(Dir((CubemapFace)f, (x + 0.5f) / s * 2f - 1f, (y + 0.5f) / s * 2f - 1f).normalized);
                                float cut = Mathf.Pow(1e-3f, 1f / n);
                                Color acc = Color.black; float ws = 0f;
                                for (int i = 0; i < lowDir.Length; i++)
                                {
                                    float d = Vector3.Dot(N, lowDir[i]);
                                    if (d <= cut) continue;
                                    float wgt = Mathf.Pow(d, n) * lowW[i];
                                    acc += eqLow[i] * wgt; ws += wgt;
                                }
                                c = ws > 0f ? acc / ws : SampleEq(eqLow, LW, LH, N);
                            }
                            c.a = 1f;
                            px[y * s + x] = c;
                        }
                    cube.SetPixels(px, (CubemapFace)f, m);
                    faces[f] = px;
                }
                prev = faces;
            }
            cube.Apply(false, false);
            return cube;
        }

        /// Texture-space direction of equirect (u, v from the top row): u = atan2(x, z) / 2pi + 0.5, v = 0.5 - asin(y) / pi.
        public static Vector3 TexDir(float u, float vTop)
        {
            float phi = (u - 0.5f) * 2f * Mathf.PI, el = (0.5f - vTop) * Mathf.PI, ce = Mathf.Cos(el);
            return new Vector3(Mathf.Sin(phi) * ce, Mathf.Sin(el), Mathf.Cos(phi) * ce);
        }

        static Color SampleEq(Color[] img, int w, int h, Vector3 d)
        {
            float u = Mathf.Atan2(d.x, d.z) / (2f * Mathf.PI) + 0.5f, v = 0.5f - Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) / Mathf.PI;
            float fx = u * w - 0.5f, fy = Mathf.Clamp(v * h - 0.5f, 0f, h - 1.001f);
            int x0 = Mathf.FloorToInt(fx), yy = (int)fy; float tx = fx - x0, ty = fy - yy;
            int xa = ((x0 % w) + w) % w, xb = (xa + 1) % w, yb = Mathf.Min(h - 1, yy + 1);
            return Color.Lerp(Color.Lerp(img[yy * w + xa], img[yy * w + xb], tx), Color.Lerp(img[yb * w + xa], img[yb * w + xb], tx), ty);
        }

        static Color[] Downsample(Color[] src, int w, int h, int dw, int dh)
        {
            int bx = w / dw, by = h / dh; var o = new Color[dw * dh];
            for (int y = 0; y < dh; y++) for (int x = 0; x < dw; x++)
            {
                Color a = Color.black;
                for (int j = 0; j < by; j++) for (int i = 0; i < bx; i++) a += src[(y * by + j) * w + x * bx + i];
                o[y * dw + x] = a / (bx * by);
            }
            return o;
        }

        static Color Eval(SphericalHarmonicsL2 sh, Vector3 d)
        {
            var r = new Color[1]; sh.Evaluate(new[] { d }, r); return r[0];
        }

        static float Lum(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
        static Color ClampLum(Color c, float max) { float l = Lum(c); return l > max ? c * (max / l) : c; }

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

        /// Radiance .hdr (RGBE, new-style RLE or flat), row 0 = top.
        static Color[] ReadHdr(string path, out int w, out int h)
        {
            var b = File.ReadAllBytes(path); int p = 0;
            string Line() { int s = p; while (b[p] != '\n') p++; var str = System.Text.Encoding.ASCII.GetString(b, s, p - s); p++; return str; }
            while (Line().Length > 0) { }
            var res = Line().Split(' ');
            h = int.Parse(res[1]); w = int.Parse(res[3]);
            var px = new Color[w * h]; var sl = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                if (b[p] == 2 && b[p + 1] == 2 && (b[p + 2] & 0x80) == 0)
                {
                    p += 4;
                    for (int c = 0; c < 4; c++)
                    {
                        int x = 0;
                        while (x < w)
                        {
                            int n = b[p++];
                            if (n > 128) { n -= 128; byte v = b[p++]; for (int i = 0; i < n; i++) sl[(x++) * 4 + c] = v; }
                            else for (int i = 0; i < n; i++) sl[(x++) * 4 + c] = b[p++];
                        }
                    }
                }
                else { Buffer.BlockCopy(b, p, sl, 0, w * 4); p += w * 4; }
                for (int x = 0; x < w; x++)
                {
                    int e = sl[x * 4 + 3]; float f = e == 0 ? 0f : Mathf.Pow(2f, e - 136);
                    px[y * w + x] = new Color(sl[x * 4] * f, sl[x * 4 + 1] * f, sl[x * 4 + 2] * f, 1f);
                }
            }
            return px;
        }

        static void Exit(int code) { if (Application.isBatchMode) EditorApplication.Exit(code); }
    }
}
