using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mottainai.Client
{
    /// gfx v3 phase 5 volumetric light (renderer feature, set per tier by GraphicsTiersSetup).
    /// Ultra: quarter-res raymarch of the main-light shadow map + bilateral upsample. High: screen-space sun shafts.
    /// Low has no feature: fake light-ray cards between the trees (LightCards).
    public class SunShaftsFeature : ScriptableRendererFeature
    {
        public enum Mode { ScreenSpace, Volumetric }
        public Mode mode = Mode.ScreenSpace;
        [Range(0f, 4f)] public float intensity = 1f;
        public static bool Enabled = true;
        public static float Boost = 1f; // gameplay / shots scaling (1 = tuned)

        Material mat;
        ShaftsPass pass;

        public override void Create() => pass = new ShaftsPass { renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing };

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var cam = renderingData.cameraData.camera;
            if (!Enabled || cam == null || (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView)) return;
            if (!SkyProfile.Loaded || SkyProfile.SunDir.y <= 0.01f) return;
            if (mat == null)
            {
                var sh = Shader.Find("Hidden/Mottainai/SunShafts");
                if (sh == null) return;
                mat = CoreUtils.CreateEngineMaterial(sh);
            }
            pass.mat = mat; pass.mode = mode; pass.intensity = intensity * Boost;
            pass.ConfigureInput(ScriptableRenderPassInput.Depth);
            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing) { CoreUtils.Destroy(mat); mat = null; }

        class ShaftsPass : ScriptableRenderPass
        {
            public Material mat;
            public Mode mode;
            public float intensity;
            static readonly int TexId = Shader.PropertyToID("_MN_ShaftTex"), ShaftId = Shader.PropertyToID("_MN_Shaft"), ShaftBId = Shader.PropertyToID("_MN_ShaftB"),
                ScaleBiasId = Shader.PropertyToID("_BlitScaleBias"), TexelId = Shader.PropertyToID("_MN_ShaftTex_TexelSize");
            // volumetric: density (1/m), height falloff, max distance, intensity; HG g, steps
            const float VolDensity = 0.026f, VolFalloff = 1f / 22f, VolMaxDist = 90f, VolG = 0.55f, VolSteps = 12f;
            const float ScreenIntensity = 0.32f;

            class PassData
            {
                public Material mat; public int pass; public TextureHandle src; public Vector4 shaft, shaftB;
                public MaterialPropertyBlock mpb;
            }
            readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();

            public override void RecordRenderGraph(RenderGraph rg, ContextContainer frameData)
            {
                var res = frameData.Get<UniversalResourceData>();
                var cam = frameData.Get<UniversalCameraData>();
                if (!res.cameraDepthTexture.IsValid() || res.isActiveTargetBackBuffer) return;
                var desc = cam.cameraTargetDescriptor;
                desc.width = Mathf.Max(1, desc.width / 4); desc.height = Mathf.Max(1, desc.height / 4);
                desc.msaaSamples = 1; desc.depthStencilFormat = GraphicsFormat.None; desc.graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat;
                var a = UniversalRenderer.CreateRenderGraphTexture(rg, desc, "_MN_ShaftsA", false, FilterMode.Bilinear);
                int frame = Time.frameCount & 63;
                var sun = SkyProfile.SunDir;
                if (mode == Mode.Volumetric)
                {
                    var shaft = new Vector4(VolDensity, VolFalloff, VolMaxDist, intensity);
                    var shaftB = new Vector4(VolG, VolSteps, frame, 1f);
                    Add(rg, res, "MN Shafts March", 0, TextureHandle.nullHandle, a, shaft, shaftB, true);
                    Add(rg, res, "MN Shafts Composite", 1, a, res.activeColorTexture, shaft, shaftB, false);
                }
                else
                {
                    var b = UniversalRenderer.CreateRenderGraphTexture(rg, desc, "_MN_ShaftsB", false, FilterMode.Bilinear);
                    var fwd = cam.camera.transform.forward;
                    float face = Mathf.Clamp01((Vector3.Dot(fwd, sun) + 0.2f) / 0.7f);
                    var shaft = new Vector4(0f, 0f, 0f, intensity * ScreenIntensity);
                    var shaftB = new Vector4(0f, 0f, frame, face * face);
                    if (face <= 0.001f) return;
                    Add(rg, res, "MN Shafts Mask", 2, TextureHandle.nullHandle, a, shaft, shaftB, false);
                    Add(rg, res, "MN Shafts Radial", 3, a, b, shaft, shaftB, false);
                    Add(rg, res, "MN Shafts Composite", 4, b, res.activeColorTexture, shaft, shaftB, false);
                }
            }

            void Add(RenderGraph rg, UniversalResourceData res, string name, int passIndex, TextureHandle src, TextureHandle dst, Vector4 shaft, Vector4 shaftB, bool shadows)
            {
                using (var builder = rg.AddRasterRenderPass<PassData>(name, out var d))
                {
                    d.mat = mat; d.pass = passIndex; d.src = src; d.shaft = shaft; d.shaftB = shaftB; d.mpb = mpb;
                    builder.UseTexture(res.cameraDepthTexture);
                    if (src.IsValid()) builder.UseTexture(src);
                    if (shadows && res.mainShadowsTexture.IsValid()) builder.UseTexture(res.mainShadowsTexture);
                    builder.SetRenderAttachment(dst, 0, AccessFlags.Write);
                    builder.SetRenderFunc(static (PassData p, RasterGraphContext ctx) =>
                    {
                        p.mpb.Clear();
                        if (p.src.IsValid())
                        {
                            RTHandle t = p.src;
                            p.mpb.SetTexture(TexId, t);
                            var rt = t.rt;
                            if (rt != null) p.mpb.SetVector(TexelId, new Vector4(1f / rt.width, 1f / rt.height, rt.width, rt.height));
                        }
                        p.mpb.SetVector(ShaftId, p.shaft);
                        p.mpb.SetVector(ShaftBId, p.shaftB);
                        p.mpb.SetVector(ScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, p.mat, p.pass, MeshTopology.Triangles, 3, 1, p.mpb);
                    });
                }
            }
        }
    }
}
