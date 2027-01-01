using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// Streams the baked valley tiles along both banks: picks and mirrors a tile per 48 m cell from the course seed
    /// (no runtime erosion), LODGroup per tile, instanced baked scatter (forest, bushes, grass, rocks, reeds).
    /// Visual only: everything sits outside the 24 m playable river.
    public class BankTiles : MonoBehaviour
    {
        public static BankTiles Instance { get; private set; }
        public BankTileSet Set => set;
        public Material TerrainMaterial => terrain;
        const int SlotsPerSide = 6;

        BankTileSet set;
        Material terrain;
        float hw, len;
        int seed = int.MinValue;
        GfxTier scatterTier = (GfxTier)(-1);
        bool scatterDirty;
        readonly Slot[] slots = new Slot[SlotsPerSide * 2];
        readonly InstanceBatch[] flora = new InstanceBatch[(int)Flora.Count];

        class Slot { public Transform t; public MeshFilter[] f = new MeshFilter[3]; public int cell = int.MinValue, tile; public bool mirror; public int side; }

        public static BankTiles Create(Transform parent)
        {
            var set = Resources.Load<BankTileSet>("Generated/BankTiles");
            var shader = Shader.Find("Mottainai/Terrain");
            if (set == null || set.tiles == null || set.tiles.Length == 0 || shader == null) return null;
            var go = new GameObject("Banks");
            go.transform.SetParent(parent, false);
            var b = go.AddComponent<BankTiles>();
            b.Build(set, shader);
            Instance = b;
            return b;
        }

        void OnDestroy()
        {
            foreach (var b in flora) if (b != null) Instancer.Remove(b);
            if (Instance == this) Instance = null;
        }

        void Build(BankTileSet s, Shader shader)
        {
            set = s; len = s.length;
            hw = GameTuning.Current.riverWidth * 0.5f;
            terrain = new Material(shader) { name = "BankTerrain" };
            terrain.SetColor("_GrassA", ArtV3.Grass);
            terrain.SetColor("_GrassB", ArtV3.GrassDark);
            terrain.SetColor("_Forest", ArtV3.PineA * 0.85f + ArtV3.GrassDark * 0.15f);
            terrain.SetColor("_Sand", ArtV3.Hex("#D8C08A"));
            terrain.SetColor("_Earth", ArtV3.Cliff);
            terrain.SetColor("_EarthDark", ArtV3.CliffShade);
            terrain.SetColor("_Rock", ArtV3.RockSide);
            for (int i = 0; i < slots.Length; i++)
            {
                var sl = new Slot { side = i < SlotsPerSide ? 0 : 1 };
                sl.t = new GameObject("bankTile").transform;
                sl.t.SetParent(transform, false);
                var lods = new LOD[3];
                for (int l = 0; l < 3; l++)
                {
                    var c = new GameObject("lod" + l);
                    c.transform.SetParent(sl.t, false);
                    sl.f[l] = c.AddComponent<MeshFilter>();
                    var r = c.AddComponent<MeshRenderer>();
                    r.sharedMaterial = terrain;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    r.receiveShadows = true; // phase 5: forest shadows on the banks (High/Ultra realtime; Low uses the baked tile light)
                    r.lightProbeUsage = LightProbeUsage.Off;
                    r.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    lods[l] = new LOD(l == 0 ? 0.3f : l == 1 ? 0.1f : 0.0001f, new Renderer[] { r });
                    var lb = s.tiles[0].lod0.bounds; // phase 4: the terrain shader shifts banks up to 30 m outward on the lake
                    lb.Expand(new Vector3(2f * WaterSim.LakeWiden, 0f, 0f));
                    r.localBounds = lb;
                }
                var g = sl.t.gameObject.AddComponent<LODGroup>();
                g.SetLODs(lods);
                g.localReferencePoint = new Vector3(20f, 4f, len * 0.5f);
                g.size = 16f; // tiles are 90 m wide: a small reference size makes LOD follow distance, not tile size
                sl.t.gameObject.SetActive(false);
                slots[i] = sl;
            }
            var mat = FoliageMeshes.SharedMaterial;
            for (int k = 0; k < flora.Length; k++)
            {
                var b = Instancer.Create("flora_" + (Flora)k, FoliageMeshes.Lods((Flora)k), mat, this);
                b.LodDistances = FoliageMeshes.Distances((Flora)k);
                b.Radius = FoliageMeshes.Radius((Flora)k);
                b.Static = true;
                b.NoReflection = (Flora)k == Flora.Grass || (Flora)k == Flora.Reed; // tiny in the mirror, a third of the instances
                if ((Flora)k != Flora.Grass && (Flora)k != Flora.Reed) b.Shadows = UnityEngine.Rendering.ShadowCastingMode.On; // trees/bushes/rocks shade banks + water
                flora[k] = b;
            }
        }

        static uint Hash(int a, int b, int c, int d) => Noise.Hash(a * 73856093 ^ b * 19349663, c * 83492791 ^ d, 0x9E37u);

        /// Edge type of seam k on one bank.
        public static int Edge(int seed, int side, int k) => (int)(Hash(seed, side, k, 11) & 1u);

        public void Pick(int side, int cell, out int tile, out bool mirror) => Pick(set, seed, side, cell, out tile, out mirror);

        /// Tile + z-mirror for a cell: edge types must match at both seams.
        public static void Pick(BankTileSet set, int seed, int side, int cell, out int tile, out bool mirror)
        {
            int e0 = Edge(seed, side, cell), e1 = Edge(seed, side, cell + 1);
            uint h = Hash(seed, side, cell, 29);
            int n = 0;
            for (int t = 0; t < set.tiles.Length; t++)
            {
                var d = set.tiles[t];
                if ((d.edgeStart == e0 && d.edgeEnd == e1) || (d.edgeStart == e1 && d.edgeEnd == e0)) n++;
            }
            int want = (int)(h % (uint)Mathf.Max(1, n));
            tile = 0; mirror = false;
            for (int t = 0; t < set.tiles.Length; t++)
            {
                var d = set.tiles[t];
                bool fwd = d.edgeStart == e0 && d.edgeEnd == e1, back = d.edgeStart == e1 && d.edgeEnd == e0;
                if (!fwd && !back) continue;
                if (want-- > 0) continue;
                tile = t;
                mirror = fwd && back ? ((h >> 8) & 1u) == 1u : back;
                return;
            }
        }

        /// Terrain height at a world position (props, reeds, docks). Inside the river returns the riverbed slope.
        public float HeightAt(float x, float z)
        {
            int side = x >= 0f ? 1 : 0;
            int cell = Mathf.FloorToInt(z / len);
            Pick(side, cell, out int tile, out bool mirror);
            float zl = z - cell * len;
            if (mirror) zl = len - zl;
            return set.Height(tile, Mathf.Abs(x) - hw, zl);
        }

        public void Follow(Vector3 raft, int courseSeed)
        {
            if (courseSeed != seed) { seed = courseSeed; foreach (var s in slots) s.cell = int.MinValue; }
            if (GraphicsTier.Current != scatterTier) { scatterTier = GraphicsTier.Current; scatterDirty = true; }
            int c0 = Mathf.FloorToInt((raft.z - 45f) / len), c1 = Mathf.FloorToInt((raft.z + 175f) / len);
            for (int side = 0; side < 2; side++)
                for (int c = c0; c <= c1 && c < c0 + SlotsPerSide; c++)
                {
                    var sl = slots[side * SlotsPerSide + (((c % SlotsPerSide) + SlotsPerSide) % SlotsPerSide)];
                    if (sl.cell == c) continue;
                    Assign(sl, c);
                    scatterDirty = true;
                }
            if (scatterDirty) RebuildScatter(c0, c1);
        }

        void Assign(Slot sl, int c)
        {
            sl.cell = c;
            Pick(sl.side, c, out sl.tile, out sl.mirror);
            var d = set.tiles[sl.tile];
            sl.f[0].sharedMesh = d.lod0; sl.f[1].sharedMesh = d.lod1; sl.f[2].sharedMesh = d.lod2;
            float sx = sl.side == 1 ? 1f : -1f;
            sl.t.localPosition = new Vector3(sx * hw, 0f, c * len + (sl.mirror ? len : 0f));
            sl.t.localScale = new Vector3(sx, 1f, sl.mirror ? -1f : 1f);
            if (!sl.t.gameObject.activeSelf) sl.t.gameObject.SetActive(true);
        }

        static float Density(Flora k, GfxTier t)
        {
            if (t == GfxTier.Ultra) return 1f;
            bool low = t == GfxTier.Low;
            return k switch
            {
                Flora.Grass => low ? 0.35f : 0.75f,
                Flora.Bush => low ? 0.5f : 0.8f,
                Flora.Pine or Flora.Round => low ? 0.6f : 0.85f,
                _ => low ? 0.7f : 1f,
            };
        }

        void RebuildScatter(int c0, int c1)
        {
            scatterDirty = false;
            foreach (var b in flora) b.Clear();
            foreach (var sl in slots)
            {
                if (sl.cell < c0 || sl.cell > c1) continue;
                var pts = set.tiles[sl.tile].scatter;
                float sx = sl.side == 1 ? 1f : -1f, z0 = sl.cell * len;
                for (int i = 0; i < pts.Length; i++)
                {
                    var p = pts[i];
                    int k = Mathf.Clamp((int)p.w, 0, flora.Length - 1);
                    uint h = Noise.Hash(i, sl.tile * 31 + sl.side, (uint)sl.cell);
                    if (Noise.Hash01(h) >= Density((Flora)k, scatterTier)) continue;
                    float scale = 0.5f + 1.5f * (p.w - (int)p.w) / 0.999f;
                    var pos = WaterSim.Widen(new Vector3(sx * (hw + p.x), p.y, z0 + (sl.mirror ? len - p.z : p.z)));
                    flora[k].Add(pos, Noise.Hash01(Noise.Hash(h)) * 360f, Vector3.one * scale);
                }
            }
        }
    }
}
