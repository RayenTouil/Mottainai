using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// gfx v3 phase 5 Low-tier volumetric stand-in: additive light-ray cards through the gaps of the sun-side forest,
    /// along the sun direction (camera-facing around the beam axis, MottainaiLightCard.shader). One mesh, one draw call,
    /// rebuilt with the scatter. High/Ultra use SunShaftsFeature instead.
    public class LightCards : MonoBehaviour
    {
        const int MaxCards = 64, PerCell = 10;
        const float NearBank = 40f;
        Mesh mesh;
        MeshRenderer mr;
        readonly List<Vector3> pos = new List<Vector3>();
        readonly List<Vector2> uv0 = new List<Vector2>();
        readonly List<Vector4> uv1 = new List<Vector4>();
        readonly List<int> idx = new List<int>();

        public static LightCards Create(Transform parent)
        {
            var sh = Shader.Find("Mottainai/LightCard");
            if (sh == null) return null;
            var go = new GameObject("LightCards");
            go.transform.SetParent(parent, false);
            var c = go.AddComponent<LightCards>();
            c.mesh = new Mesh { name = "LightCards" };
            c.mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = c.mesh;
            c.mr = go.AddComponent<MeshRenderer>();
            c.mr.sharedMaterial = new Material(sh) { name = "LightCards" };
            c.mr.shadowCastingMode = ShadowCastingMode.Off;
            c.mr.receiveShadows = false;
            c.mr.lightProbeUsage = LightProbeUsage.Off;
            c.mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            c.mr.enabled = false;
            return c;
        }

        void OnDestroy() { if (mesh != null) Destroy(mesh); }

        public int Count { get; private set; }

        public void Rebuild(List<BankLight.Caster> casters, GfxTier tier, float hw)
        {
            Count = 0;
            mr.enabled = tier == GfxTier.Low && SkyProfile.Loaded && SkyProfile.SunDir.y > 0.02f;
            if (!mr.enabled) return;
            var s = SkyProfile.SunDir;
            float sinEl = Mathf.Max(0.08f, s.y), side = Mathf.Sign(s.x);
            var hd = new Vector3(s.x, 0f, s.z).normalized; var perp = new Vector3(-hd.z, 0f, hd.x);
            pos.Clear(); uv0.Clear(); uv1.Clear(); idx.Clear();
            var perCell = new Dictionary<int, int>();
            foreach (var c in casters)
            {
                if (Count >= MaxCards) break;
                if (c.kind != Flora.Pine && c.kind != Flora.Round) continue;
                float ax = Mathf.Abs(WaterSim.Unwiden(c.p.x, c.p.z));
                if (Mathf.Sign(c.p.x) != side || ax > hw + NearBank) continue;
                uint h = Noise.Hash((int)(c.p.x * 7f), (int)(c.p.z * 7f), 0x51A7u);
                if (Noise.Hash01(h) > 0.5f) continue;
                int cell = Mathf.FloorToInt(c.p.z / 48f);
                perCell.TryGetValue(cell, out int n);
                if (n >= PerCell) continue;
                perCell[cell] = n + 1;
                float crown = (c.kind == Flora.Pine ? 3.6f : 3.1f) * c.scale, rh = (c.kind == Flora.Pine ? 1.0f : 1.45f) * c.scale;
                var start = c.p + Vector3.up * crown + perp * (rh * (Noise.Hash01(h * 3u) > 0.5f ? 1.6f : -1.6f));
                float len = Mathf.Clamp((start.y - 0.4f) / sinEl, 14f, 36f);
                float width = Mathf.Lerp(1.6f, 3.2f, Noise.Hash01(h * 5u));
                var p1 = new Vector4(len, width, Mathf.Lerp(0.6f, 1f, Noise.Hash01(h * 7u)), Noise.Hash01(h * 11u));
                int b = pos.Count;
                for (int k = 0; k < 4; k++)
                {
                    pos.Add(start);
                    uv0.Add(new Vector2(k == 0 || k == 3 ? -1f : 1f, k < 2 ? 0f : 1f));
                    uv1.Add(p1);
                }
                idx.Add(b); idx.Add(b + 1); idx.Add(b + 2); idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);
                Count++;
            }
            mesh.Clear();
            mesh.SetVertices(pos);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetTriangles(idx, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(1e5f, 1e3f, 1e5f));
        }
    }
}
