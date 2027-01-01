using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mottainai.Client
{
    /// Riverbed under the (now transparent / refracting) water: one streamed mesh over 5 bank cells, rebuilt per cell step.
    /// Shared bed profile with the flow bake (FlowField.BedHeight); sand ripples + pebble patches via the terrain shader,
    /// which also stretches it into the lake floor.
    public sealed class RiverBed
    {
        const int Cells = 5, Cols = 30, RowsPerCell = 24;
        readonly Mesh mesh;
        readonly float len;
        int cell0 = int.MinValue;
        readonly Vector3[] v;
        readonly Color32[] col;

        public RiverBed(Transform parent, Material mat, float cellLength)
        {
            len = cellLength;
            var go = new GameObject("RiverBed");
            go.transform.SetParent(parent, false);
            mesh = new Mesh { name = "RiverBed", indexFormat = IndexFormat.UInt32 };
            mesh.MarkDynamic();
            int rows = Cells * RowsPerCell;
            v = new Vector3[(Cols + 1) * (rows + 1)];
            col = new Color32[v.Length];
            var tris = new int[Cols * rows * 6];
            int k = 0;
            for (int z = 0; z < rows; z++)
                for (int x = 0; x < Cols; x++)
                {
                    int i = z * (Cols + 1) + x;
                    tris[k++] = i; tris[k++] = i + Cols + 1; tris[k++] = i + 1;
                    tris[k++] = i + 1; tris[k++] = i + Cols + 1; tris[k++] = i + Cols + 2;
                }
            mesh.vertices = v;
            mesh.triangles = tris;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        public void Follow(float raftZ)
        {
            int c0 = Mathf.FloorToInt((raftZ - 45f) / len);
            if (c0 == cell0) return;
            cell0 = c0;
            float hx = FlowField.BedEdge + 0.6f, z0 = c0 * len;
            int rows = Cells * RowsPerCell;
            for (int j = 0; j <= rows; j++)
                for (int i = 0; i <= Cols; i++)
                {
                    float x = -hx + 2f * hx * i / Cols, z = z0 + Cells * len * j / rows, ax = Mathf.Abs(x);
                    float inner = 1f - Mathf.Clamp01((ax - (FlowField.BedEdge - 2.5f)) / 2.5f); // no bumps at the tile joint
                    float n1 = Noise.Fbm(x * 0.18f, z * 0.18f, 3, 2f, 0.5f, 71u), n2 = Noise.Fbm(x * 0.07f, z * 0.07f, 2, 2f, 0.5f, 73u);
                    float ripple = Mathf.Sin(z * 1.3f + x * 0.35f + n2 * 4f) * 0.025f;
                    float y = FlowField.BedHeight(ax) + (n1 * 0.16f + ripple) * inner;
                    v[j * (Cols + 1) + i] = new Vector3(x, Mathf.Min(y, -1.02f), z);
                    float rock = Mathf.Clamp01((n2 - 0.18f) * 4f) * inner;
                    col[j * (Cols + 1) + i] = new Color32((byte)(170 + 85 * Mathf.Clamp01(0.5f + n1)), (byte)(255 * (0.55f + 0.45f * (1f - rock))), (byte)(255 * rock), 0);
                }
            mesh.vertices = v;
            mesh.colors32 = col;
            mesh.RecalculateNormals();
            mesh.bounds = new Bounds(new Vector3(0f, -1.5f, z0 + Cells * len * 0.5f), new Vector3(120f, 4f, Cells * len));
        }
    }

    /// Floating leaves drifting with the flow map, bobbing on the same Gerstner waves (instanced, count per tier).
    public sealed class FloatingLeaves
    {
        readonly InstanceBatch batch;
        Vector3[] p = new Vector3[0];
        float[] yaw = new float[0], scale = new float[0], spin = new float[0];
        uint rng = 0x51ED27u;

        public FloatingLeaves(Behaviour owner)
        {
            var kit = new MeshKit { Mat = Surf.Leaf };
            Color a = ArtV3.Hex("#E0A43A"), b = ArtV3.Hex("#B8D86A");
            // folded leaf (midrib along z), both faces
            for (int side = 0; side < 2; side++)
            {
                float s = side == 0 ? 1f : -1f;
                var up = new Vector3(0f, s, 0f);
                int i0 = kit.Vert(new Vector3(0f, 0.004f, -0.13f), up, a), i1 = kit.Vert(new Vector3(0.065f, 0.016f, -0.01f), up, b),
                    i2 = kit.Vert(new Vector3(0f, 0.004f, 0.13f), up, a), i3 = kit.Vert(new Vector3(-0.065f, 0.016f, -0.01f), up, b);
                if (side == 0) { kit.Idx(i0, i3, i2); kit.Idx(i0, i2, i1); }
                else { kit.Idx(i0, i2, i3); kit.Idx(i0, i1, i2); }
            }
            var mesh = kit.Build("floatingLeaf");
            batch = Instancer.Create("leaves", new[] { mesh, mesh, null }, FoliageMeshes.SharedMaterial, owner);
            batch.LodDistances = new[] { 30f, 70f, 90f };
            batch.Radius = 0.3f;
            batch.NoReflection = true;
        }

        float Rand() { rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return (rng & 0xFFFFFF) / 16777216f; }

        void Spawn(int i, Vector3 raft, bool anywhere)
        {
            float z = raft.z + (anywhere ? -12f + Rand() * 95f : 60f + Rand() * 25f);
            float hw = WaterSim.OpenHalfWidth(z) - 0.8f;
            p[i] = new Vector3((Rand() * 2f - 1f) * hw, 0f, z);
            yaw[i] = Rand() * 360f; scale[i] = 1f + Rand() * 0.7f; spin[i] = (Rand() - 0.5f) * 40f;
        }

        public void Update(Vector3 raft, float dt)
        {
            int want = GraphicsTier.Current == GfxTier.Low ? 30 : GraphicsTier.Current == GfxTier.High ? 70 : 110;
            if (p.Length != want)
            {
                p = new Vector3[want]; yaw = new float[want]; scale = new float[want]; spin = new float[want];
                for (int i = 0; i < want; i++) Spawn(i, raft, true);
            }
            batch.Clear();
            for (int i = 0; i < p.Length; i++)
            {
                var f = WaterSim.Flow(p[i].x, p[i].z);
                p[i].x += f.x * dt; p[i].z += f.y * dt;
                yaw[i] += (spin[i] + f.x * 35f) * dt;
                if (p[i].z < raft.z - 14f || p[i].z > raft.z + 100f || Mathf.Abs(p[i].x) > WaterSim.OpenHalfWidth(p[i].z) - 0.4f) Spawn(i, raft, false);
                p[i].y = WaterSim.Height(p[i].x, p[i].z, out var n) + 0.01f;
                var rot = Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(0f, yaw[i], 0f);
                batch.Add(Matrix4x4.TRS(p[i], rot, Vector3.one * scale[i]), scale[i]);
            }
        }
    }

    /// Lane buoys on the lake: the banks open up but the playable river stays 24 m wide, so a buoy line marks it.
    public sealed class LakeBuoys
    {
        readonly InstanceBatch batch;
        const float Spacing = 3.2f;

        public LakeBuoys(Behaviour owner)
        {
            var kit = new MeshKit { Mat = Surf.Plastic };
            kit.Blob(new Vector3(0f, 0.12f, 0f), new Vector3(0.22f, 0.2f, 0.22f), 1, 3, 0f, ArtV3.Hex("#E8432E"), 0f);
            kit.Blob(new Vector3(0f, 0.15f, 0f), new Vector3(0.235f, 0.06f, 0.235f), 1, 5, 0f, ArtV3.Hex("#F4F1E8"), 0f);
            var mesh = kit.Build("lakeBuoy");
            batch = Instancer.Create("lakeBuoys", new[] { mesh, mesh, null }, FoliageMeshes.SharedMaterial, owner);
            batch.LodDistances = new[] { 60f, 140f, 160f };
            batch.Radius = 0.4f;
        }

        public void Update(Vector3 raft)
        {
            batch.Clear();
            float hw = GameTuning.Current.riverWidth * 0.5f + 0.5f, start = WaterSim.LakeStart + 45f;
            int c0 = Mathf.CeilToInt(Mathf.Max(start, raft.z - 20f) / Spacing), c1 = Mathf.FloorToInt((raft.z + 150f) / Spacing);
            for (int c = c0; c <= c1; c++)
                for (int s = -1; s <= 1; s += 2)
                {
                    float x = s * hw, z = c * Spacing;
                    float y = WaterSim.Height(x, z, out var n);
                    batch.Add(Matrix4x4.TRS(new Vector3(x, y - 0.02f, z), Quaternion.FromToRotation(Vector3.up, n), Vector3.one), 1f);
                }
        }
    }

    /// Mirror lake planar reflection (High half res, Ultra full res): the gameplay camera mirrored under the water plane
    /// as a proper rotation (the image is flipped horizontally and unflipped in the water shader), oblique near plane on
    /// the water, no post/shadows/SSAO (renderer 1 = Low renderer). Renders sky, valley, trees, raft, crew and garbage.
    [DefaultExecutionOrder(10000)]
    public sealed class PlanarReflection : MonoBehaviour
    {
        public static PlanarReflection Instance { get; private set; }
        public static Camera Cam => Instance != null ? Instance.rc : null;
        public const int WaterLayer = 4, UiLayer = 5;
        static readonly int TexId = Shader.PropertyToID("_MN_PlanarTex");
        public Camera Target;
        public RenderTexture Texture => rt;
        public bool Rendering { get; private set; }
        public int Renders { get; private set; }
        Camera rc;
        RenderTexture rt;

        public static PlanarReflection Create(Transform parent, Camera target)
        {
            var go = new GameObject("PlanarReflection");
            go.transform.SetParent(parent, false);
            var p = go.AddComponent<PlanarReflection>();
            p.Target = target;
            p.rc = go.AddComponent<Camera>();
            p.rc.enabled = false;
            p.rc.cullingMask = ~((1 << WaterLayer) | (1 << UiLayer));
            p.rc.allowMSAA = false;
            p.rc.allowHDR = true;
            p.rc.useOcclusionCulling = false;
            var d = p.rc.GetUniversalAdditionalCameraData();
            d.renderPostProcessing = false;
            d.renderShadows = false;
            d.requiresColorOption = CameraOverrideOption.Off;
            d.requiresDepthOption = CameraOverrideOption.Off;
            d.antialiasing = AntialiasingMode.None;
            d.volumeLayerMask = 0;
            Instance = p;
            return p;
        }

        void OnDestroy()
        {
            if (rt != null) { rt.Release(); Destroy(rt); }
            if (Instance == this) Instance = null;
            WaterSim.PlanarOn = false;
        }

        public static bool ForceOff, Manual;
        public const float ReflectionFar = 190f, ReflectionLod = 0.6f; // metres; LOD distances x0.6 for the mirror
        static readonly int TierId = Shader.PropertyToID("_MottainaiTier");
        public static float Scale(GfxTier t) => t == GfxTier.Ultra ? 1f : t == GfxTier.High ? 0.5f : 0f;

        void LateUpdate()
        {
            if (Target != null && !Manual) Render(Target, Target.pixelWidth, Target.pixelHeight);
        }

        /// Render the reflection for a camera about to draw at w x h (gameplay frame, shot capture or bench).
        public void Render(Camera cam, int w, int h)
        {
            float scale = Scale(GraphicsTier.Current);
            bool want = scale > 0f && !ForceOff && cam != null && cam.transform.position.z + cam.farClipPlane > WaterSim.LakeStart;
            Rendering = want;
            if (!want) { SetOn(false); return; }
            int rw = Mathf.Max(64, Mathf.RoundToInt(w * scale)), rh = Mathf.Max(64, Mathf.RoundToInt(h * scale));
            if (rt == null || rt.width != rw || rt.height != rh)
            {
                if (rt != null) { rt.Release(); Destroy(rt); }
                var fmt = SystemInfo.IsFormatSupported(UnityEngine.Experimental.Rendering.GraphicsFormat.B10G11R11_UFloatPack32, UnityEngine.Experimental.Rendering.GraphicsFormatUsage.Render)
                    ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.ARGB32;
                rt = new RenderTexture(rw, rh, 24, fmt) { name = "PlanarReflection", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, useMipMap = false };
                rt.Create();
            }
            var d = rc.GetUniversalAdditionalCameraData();
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp != null && urp.rendererDataList.Length > 1) d.SetRenderer(1);
            var ct = cam.transform;
            Vector3 pos = ct.position, f = ct.forward, u = ct.up;
            pos.y = -pos.y; f.y = -f.y; u.y = -u.y;
            rc.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(f, u)); // = mirror image flipped in x
            rc.fieldOfView = cam.fieldOfView;
            rc.aspect = (float)rw / rh;
            rc.nearClipPlane = cam.nearClipPlane;
            rc.farClipPlane = Mathf.Min(cam.farClipPlane, ReflectionFar);
            rc.clearFlags = CameraClearFlags.SolidColor;
            rc.backgroundColor = cam.backgroundColor;
            rc.ResetWorldToCameraMatrix();
            rc.ResetProjectionMatrix();
            rc.ResetCullingMatrix();
            var proj = rc.projectionMatrix;
            var m = rc.worldToCameraMatrix;
            Vector3 cp = m.MultiplyPoint(new Vector3(0f, 0.03f, 0f)), cn = m.MultiplyVector(Vector3.up).normalized;
            rc.projectionMatrix = rc.CalculateObliqueMatrix(new Vector4(cn.x, cn.y, cn.z, -Vector3.Dot(cp, cn)));
            rc.cullingMatrix = proj * m;
            // the mirror is seen through ripples and fog: render it with the Low shading path (single triplanar projection)
            Shader.SetGlobalFloat(TierId, 0f);
            var req = new RenderPipeline.StandardRequest { destination = rt };
            if (RenderPipeline.SupportsRenderRequest(rc, req)) RenderPipeline.SubmitRenderRequest(rc, req);
            else { rc.targetTexture = rt; rc.Render(); rc.targetTexture = null; }
            Shader.SetGlobalFloat(TierId, (int)GraphicsTier.Current);
            Renders++;
            Shader.SetGlobalTexture(TexId, rt);
            SetOn(true);
        }

        static void SetOn(bool on)
        {
            if (WaterSim.PlanarOn == on) return;
            WaterSim.PlanarOn = on;
            WaterSim.PushFlags();
        }
    }

    /// Low tier mirror lake: a realtime reflection probe rendered once (time-sliced) near the lake, sampled box-projected
    /// by the water shader; plus the fake raft reflection smear written into the effects map.
    public sealed class LakeProbe
    {
        readonly ReflectionProbe probe;
        int renderId = -1, seed = int.MinValue;
        bool requested;
        public bool Ready { get; private set; }
        public Texture Cube => probe.realtimeTexture;
        static readonly int CubeId = Shader.PropertyToID("_MN_LakeCube"), PosId = Shader.PropertyToID("_MN_LakeCubePos"),
            MinId = Shader.PropertyToID("_MN_LakeBoxMin"), MaxId = Shader.PropertyToID("_MN_LakeBoxMax");

        public LakeProbe(Transform parent, Color background)
        {
            var go = new GameObject("LakeProbe");
            go.transform.SetParent(parent, false);
            probe = go.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            probe.resolution = 64;
            probe.hdr = false;
            probe.size = Vector3.one * 0.1f; // influences nothing: only the water samples it (explicitly)
            probe.cullingMask = ~((1 << PlanarReflection.WaterLayer) | (1 << PlanarReflection.UiLayer));
            probe.clearFlags = ReflectionProbeClearFlags.SolidColor;
            probe.backgroundColor = background;
            probe.nearClipPlane = 0.3f;
            probe.farClipPlane = 260f;
            probe.shadowDistance = 0f;
        }

        public void Update(float raftZ, int courseSeed)
        {
            if (courseSeed != seed) { seed = courseSeed; requested = false; Ready = false; }
            bool low = GraphicsTier.Current == GfxTier.Low;
            float z = WaterSim.LakeStart + 110f;
            if (low && !requested && raftZ > WaterSim.LakeStart - 10f)
            {
                probe.transform.position = new Vector3(0f, 3f, z);
                renderId = probe.RenderProbe();
                requested = true;
            }
            if (requested && !Ready && probe.IsFinishedRendering(renderId) && probe.realtimeTexture != null)
            {
                Ready = true;
                Shader.SetGlobalTexture(CubeId, probe.realtimeTexture);
                float hw = WaterSim.OpenHalfWidth(z) + 6f;
                Shader.SetGlobalVector(PosId, probe.transform.position);
                Shader.SetGlobalVector(MinId, new Vector4(-hw, -1f, WaterSim.LakeStart, 0f));
                Shader.SetGlobalVector(MaxId, new Vector4(hw, 14f, WaterSim.LakeStart + 400f, 0f));
            }
            bool on = low && Ready;
            if (WaterSim.LakeCubeOn != on) { WaterSim.LakeCubeOn = on; WaterSim.PushFlags(); }
        }
    }
}
