using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// One instanced mesh chain (up to 3 LODs, null = culled) + one material. Producers Clear/Add matrices
    /// whenever they move; Instancer draws the batch for every camera with frustum culling and per-instance LOD.
    /// Static batches (baked scatter) are culled per 24 m chunk; dynamic ones per instance.
    public sealed class InstanceBatch
    {
        public readonly string Name;
        public readonly Mesh[] Lods;
        public readonly Material Material;
        public Behaviour Owner;                 // skipped while the owner is inactive
        public float Radius = 3f;               // culling sphere at scale 1
        public float[] LodDistances = { 35f, 80f, 160f }; // LOD i is used below LodDistances[i] (metres, scaled by lodBias)
        public int Submesh = -1;                // -1 = every submesh with the same material
        public bool Static;                     // chunked culling; set for scatter that only changes when tiles stream
        public ShadowCastingMode Shadows = ShadowCastingMode.Off;
        public bool ReceiveShadows;
        public int Layer;
        public bool NoReflection;               // skipped by the mirror-lake planar reflection camera (small or grazing detail)

        Matrix4x4[] mats = new Matrix4x4[64];
        Vector4[] sph = new Vector4[64];          // position + culling radius
        int count;
        readonly Matrix4x4[][] lodBuf = { new Matrix4x4[64], new Matrix4x4[64], new Matrix4x4[64] };
        readonly int[] lodCount = new int[3];
        struct Chunk { public Bounds b; public int start, count; }
        readonly List<Chunk> chunks = new List<Chunk>();
        int[] keys = new int[64];
        bool dirty;

        public InstanceBatch(string name, Mesh[] lods, Material mat) { Name = name; Lods = lods; Material = mat; }

        public int Count => count;
        public void Clear() { count = 0; dirty = true; }

        public void Add(in Matrix4x4 m, float maxScale = 1f)
        {
            if (count == mats.Length) { System.Array.Resize(ref mats, count * 2); System.Array.Resize(ref sph, count * 2); }
            mats[count] = m;
            sph[count] = new Vector4(m.m03, m.m13, m.m23, Radius * maxScale);
            count++; dirty = true;
        }

        public void Add(Vector3 pos, float yawDeg, Vector3 scale) =>
            Add(Matrix4x4.TRS(pos, Quaternion.Euler(0f, yawDeg, 0f), scale), Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)));

        void BuildChunks()
        {
            dirty = false;
            chunks.Clear();
            if (keys.Length < count) keys = new int[mats.Length];
            for (int i = 0; i < count; i++) keys[i] = Mathf.FloorToInt(sph[i].z / 24f) * 2 + (sph[i].x >= 0f ? 1 : 0);
            System.Array.Sort(keys, mats, 0, count);
            for (int i = 0; i < count; i++) sph[i] = new Vector4(mats[i].m03, mats[i].m13, mats[i].m23, sph[i].w);
            // radii were reordered with the keys: recompute the max radius per chunk conservatively
            float rMax = 0f; for (int i = 0; i < count; i++) rMax = Mathf.Max(rMax, sph[i].w);
            int s = 0;
            while (s < count)
            {
                int e = s + 1;
                while (e < count && keys[e] == keys[s]) e++;
                var b = new Bounds(new Vector3(sph[s].x, sph[s].y, sph[s].z), Vector3.zero);
                for (int i = s + 1; i < e; i++) b.Encapsulate(new Vector3(sph[i].x, sph[i].y, sph[i].z));
                b.Expand(rMax * 2f);
                chunks.Add(new Chunk { b = b, start = s, count = e - s });
                s = e;
            }
        }

        void Push(int l, int i)
        {
            var buf = lodBuf[l];
            if (lodCount[l] == buf.Length) { System.Array.Resize(ref buf, buf.Length * 2); lodBuf[l] = buf; }
            buf[lodCount[l]++] = mats[i];
        }

        internal int Draw(Camera cam, Plane[] planes, float[] pl, Vector3 camPos, float lodScale)
        {
            if (count == 0 || Material == null || (Owner != null && !Owner.isActiveAndEnabled)) return 0;
            int nl = Mathf.Min(3, Lods.Length);
            lodCount[0] = lodCount[1] = lodCount[2] = 0;
            float d0 = LodDistances[0] / lodScale, d1 = nl > 1 ? LodDistances[1] / lodScale : 0f, d2 = nl > 2 ? LodDistances[2] / lodScale : 0f;
            d0 *= d0; d1 *= d1; d2 *= d2;
            float cx = camPos.x, cy = camPos.y, cz = camPos.z;
            if (Static)
            {
                if (dirty) BuildChunks();
                foreach (var c in chunks)
                {
                    if (!GeometryUtility.TestPlanesAABB(planes, c.b)) continue;
                    for (int i = c.start, e = c.start + c.count; i < e; i++)
                    {
                        var p = sph[i];
                        float dx = p.x - cx, dy = p.y - cy, dz = p.z - cz, dd = dx * dx + dy * dy + dz * dz;
                        int l = dd < d0 ? 0 : nl > 1 && dd < d1 ? 1 : nl > 2 && dd < d2 ? 2 : -1;
                        if (l >= 0 && Lods[l] != null) Push(l, i);
                    }
                }
            }
            else
                for (int i = 0; i < count; i++)
                {
                    var p = sph[i];
                    bool inside = true;
                    for (int k = 0; k < 24; k += 4)
                        if (pl[k] * p.x + pl[k + 1] * p.y + pl[k + 2] * p.z + pl[k + 3] < -p.w) { inside = false; break; }
                    if (!inside) continue;
                    float dx = p.x - cx, dy = p.y - cy, dz = p.z - cz, dd = dx * dx + dy * dy + dz * dz;
                    int l = dd < d0 ? 0 : nl > 1 && dd < d1 ? 1 : nl > 2 && dd < d2 ? 2 : -1;
                    if (l >= 0 && Lods[l] != null) Push(l, i);
                }
            int calls = 0;
            var rp = new RenderParams(Material)
            {
                camera = cam,
                layer = Layer,
                shadowCastingMode = Shadows,
                receiveShadows = ReceiveShadows,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                worldBounds = new Bounds(camPos, Vector3.one * 2000f),
            };
            for (int l = 0; l < nl; l++)
            {
                int n = lodCount[l];
                if (n == 0) continue;
                var mesh = Lods[l];
                int s0 = Submesh < 0 ? 0 : Submesh, s1 = Submesh < 0 ? mesh.subMeshCount : Mathf.Min(mesh.subMeshCount, Submesh + 1);
                for (int sub = s0; sub < s1; sub++)
                    for (int s = 0; s < n; s += 1023)
                    {
                        Graphics.RenderMeshInstanced(rp, mesh, sub, lodBuf[l], Mathf.Min(1023, n - s), s);
                        calls++;
                    }
            }
            return calls;
        }
    }

    /// Graphics.RenderMeshInstanced for scenery, submitted at beginCameraRendering (per camera: gameplay, shot rig,
    /// planar reflection), so LOD and culling follow the camera that renders. Replaces thousands of GameObjects.
    public static class Instancer
    {
        static readonly List<InstanceBatch> batches = new List<InstanceBatch>();
        public static IReadOnlyList<InstanceBatch> All => batches;
        static readonly Plane[] planes = new Plane[6];
        static readonly float[] planeArr = new float[24];
        static bool hooked;
        public static int LastCalls { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { batches.Clear(); Unhook(); }

        public static InstanceBatch Create(string name, Mesh[] lods, Material mat, Behaviour owner)
        {
            var b = new InstanceBatch(name, lods, mat) { Owner = owner };
            batches.Add(b);
            if (!hooked) { RenderPipelineManager.beginCameraRendering += OnCamera; hooked = true; }
            return b;
        }

        public static void Remove(InstanceBatch b)
        {
            batches.Remove(b);
            if (batches.Count == 0) Unhook();
        }

        static void Unhook()
        {
            if (!hooked) return;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            hooked = false;
        }

        static readonly Unity.Profiling.ProfilerMarker Marker = new Unity.Profiling.ProfilerMarker("Mottainai.Instancer");

        static void OnCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView && cam.cameraType != CameraType.Reflection) return;
            using var _ = Marker.Auto();
            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            for (int k = 0; k < 6; k++) { var n = planes[k].normal; planeArr[k * 4] = n.x; planeArr[k * 4 + 1] = n.y; planeArr[k * 4 + 2] = n.z; planeArr[k * 4 + 3] = planes[k].distance; }
            // same rule as LODGroup: distance scaled by FOV and the tier's lodBias
            float lodScale = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(25f * Mathf.Deg2Rad) / Mathf.Max(0.1f, QualitySettings.lodBias);
            var camPos = cam.transform.position;
            InstancedProxies.Refresh();
            int calls = 0;
            bool refl = cam == PlanarReflection.Cam;
            if (refl) lodScale /= PlanarReflection.ReflectionLod;
            for (int i = 0; i < batches.Count; i++) if (!(refl && batches[i].NoReflection)) calls += batches[i].Draw(cam, planes, planeArr, camPos, lodScale);
            if (cam.cameraType == CameraType.Game && !refl) LastCalls = calls;
        }
    }

    /// GameObject parts (pooled waste, obstacles, power-ups) drawn through instancing: the MeshRenderer is disabled and the
    /// transform keeps animating (WasteFloat, spawn/despawn via SetActive). One batch per mesh + submesh + material.
    public static class InstancedProxies
    {
        struct Part { public Transform t; public GameObject go; public float scale; }
        sealed class Group { public InstanceBatch batch; public readonly List<Part> parts = new List<Part>(); }
        static readonly Dictionary<(Mesh, int, Material, ShadowCastingMode), Group> groups = new Dictionary<(Mesh, int, Material, ShadowCastingMode), Group>();
        static int lastFrame = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { groups.Clear(); lastFrame = -1; }

        public static void Adopt(GameObject root)
        {
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mesh = mf.sharedMesh;
                var mats = mr.sharedMaterials;
                bool ok = mats.Length > 0;
                foreach (var m in mats) if (m == null || !m.enableInstancing) ok = false;
                if (!ok) continue;
                var b = mesh.bounds;
                for (int sub = 0; sub < Mathf.Min(mats.Length, mesh.subMeshCount); sub++)
                {
                    var key = (mesh, sub, mats[sub], mr.shadowCastingMode);
                    if (!groups.TryGetValue(key, out var g))
                    {
                        g = new Group();
                        g.batch = Instancer.Create("proxy_" + mesh.name, new[] { mesh }, mats[sub], null);
                        g.batch.Submesh = sub;
                        g.batch.Radius = b.center.magnitude + b.extents.magnitude;
                        g.batch.LodDistances = new[] { 1000f };
                        g.batch.Shadows = mr.shadowCastingMode;
                        g.batch.ReceiveShadows = mr.receiveShadows;
                        g.batch.Layer = mr.gameObject.layer;
                        groups[key] = g;
                    }
                    var ls = mr.transform.lossyScale;
                    g.parts.Add(new Part { t = mr.transform, go = mr.gameObject, scale = 1.25f * Mathf.Max(Mathf.Abs(ls.x), Mathf.Max(Mathf.Abs(ls.y), Mathf.Abs(ls.z))) });
                }
                mr.enabled = false;
            }
        }

        /// Gathers the matrices of active parts once per frame (after LateUpdate, before the first camera renders).
        /// Force a rebuild before the next draw (visibility toggled mid-frame, e.g. QA renders).
        public static void MarkDirty() => lastFrame = -1;

        internal static void Refresh()
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            foreach (var g in groups.Values)
            {
                g.batch.Clear();
                var parts = g.parts;
                for (int i = parts.Count - 1; i >= 0; i--)
                {
                    var p = parts[i];
                    if (p.go == null) { parts.RemoveAt(i); continue; }
                    if (!p.go.activeInHierarchy) continue;
                    g.batch.Add(p.t.localToWorldMatrix, p.scale); // scale taken at adoption (+25% for pulses/bob)
                }
            }
        }
    }
}
