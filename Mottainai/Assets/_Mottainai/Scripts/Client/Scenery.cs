using System.Collections.Generic;
using UnityEngine;

namespace Mottainai.Client
{
    /// Recycled river-side decor around the raft: reeds + shore rocks, recycling-bin stations,
    /// distant faceted hills and a small flock of birds. Purely visual, deterministic per z-cell.
    public class Scenery : MonoBehaviour
    {
        const int ReedCount = 32; const float ReedSpacing = 5f;
        const int HillCount = 8; const float HillSpacing = 34f;
        const int BinGroups = 4; const float BinSpacing = 55f;

        readonly Transform[] reeds = new Transform[ReedCount];
        readonly Transform[] shoreRocks = new Transform[ReedCount];
        readonly Transform[] hills = new Transform[HillCount];

        class Bird { public Vector3 offset; public float phase; }
        readonly List<Bird> birds = new List<Bird>();
        Vector3 flock;
        float flockDir = 1f;

        public static Scenery Create(Transform parent)
        {
            var go = new GameObject("Scenery");
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<Scenery>();
            s.Build();
            return s;
        }

        bool tiles;
        InstanceBatch binB, fenceB, cottageB, dockB, birdB, wingLB, wingRB;

        void OnDestroy()
        {
            foreach (var b in new[] { binB, fenceB, cottageB, dockB, birdB, wingLB, wingRB }) if (b != null) Instancer.Remove(b);
        }

        InstanceBatch Kit(string name, Mesh m, float radius, float far)
        {
            var b = Instancer.Create(name, new[] { m }, FoliageMeshes.SharedMaterial, this);
            b.Radius = radius; b.LodDistances = new[] { far };
            return b;
        }

        void Build()
        {
            tiles = BankTiles.Instance != null;
            if (!tiles) // v3 fallback when the baked tiles are missing
            {
                var reedA = ReedClump(1); var reedB = ReedClump(2);
                var matA = VisualFactory.Lit(ArtV3.GrassDark, Surf.Blade);
                var matB = VisualFactory.Lit(ArtV3.Grass, Surf.Blade);
                var rockMat = VisualFactory.Lit(ArtV3.RockTop, Surf.Rock);
                var rockMatB = VisualFactory.Lit(ArtV3.RockSide, Surf.Rock);
                for (int i = 0; i < ReedCount; i++)
                {
                    reeds[i] = VisualFactory.Part(transform, i % 2 == 0 ? reedA : reedB, i % 2 == 0 ? matA : matB, Vector3.zero, Vector3.one, default, "reeds").transform;
                    shoreRocks[i] = VisualFactory.Part(transform, ProceduralMeshes.Rock(30 + i % 5), i % 2 == 0 ? rockMat : rockMatB, Vector3.zero, new Vector3(1.8f, 1.5f, 1.6f), default, "shoreRock").transform;
                }
                var hillMats = new[] { VisualFactory.Lit(ArtV3.HillsFar), VisualFactory.Lit(ArtV3.HillsFar * 0.95f + ArtV3.Fog * 0.05f), VisualFactory.Lit(ArtV3.HillsFar * 0.9f + ArtV3.Fog * 0.1f) };
                for (int i = 0; i < HillCount; i++)
                    hills[i] = VisualFactory.Part(transform, ProceduralMeshes.Rock(40 + i % 6), hillMats[i % 3], Vector3.zero, Vector3.one, default, "hill").transform;
            }

            // recycling stations: one bin per waste stream, bin colors match the game's waste colors
            var binColors = new[] { WasteCatalog.Colors[(int)WasteType.Plastic], WasteCatalog.Colors[(int)WasteType.Paper], WasteCatalog.Colors[(int)WasteType.Glass], WasteCatalog.Colors[(int)WasteType.Organic] };
            binB = Kit("kit_bins", FoliageMeshes.BinStation(binColors), 2f, 140f);
            fenceB = Kit("kit_fence", FoliageMeshes.Fence(), 3.5f, 120f);
            cottageB = Kit("kit_cottage", FoliageMeshes.Cottage(), 3.5f, 170f);
            dockB = Kit("kit_dock", FoliageMeshes.Dock(), 2.5f, 150f);
            birdB = Kit("birds", FoliageMeshes.BirdBody(), 0.5f, 170f);
            wingLB = Kit("wingL", FoliageMeshes.Wing(-1), 0.8f, 170f);
            wingRB = Kit("wingR", FoliageMeshes.Wing(1), 0.8f, 170f);
            for (int i = 0; i < 5; i++)
            {
                int row = (i + 1) / 2;
                float side = i == 0 ? 0f : (i % 2 == 0 ? 1f : -1f);
                birds.Add(new Bird { offset = new Vector3(-row * 1.3f, row * 0.2f, side * row * 1.4f), phase = i * 0.7f });
            }
            flock = new Vector3(-70f, 16f, 60f);
        }

        float Ground(float x, float z) => tiles && BankTiles.Instance != null ? BankTiles.Instance.HeightAt(x, z) : 2f;

        // ---------------- v3 bank kit: fence runs, cottages, one dock (pooled, recycled by z-cell) ----------------
        const int FenceCount = 10; const float FenceSpacing = 9f;
        const int CottageCount = 3; const float CottageSpacing = 60f;

        void FollowKit(Vector3 raft, float hw)
        {
            fenceB.Clear(); cottageB.Clear(); dockB.Clear(); binB.Clear();
            int fc = Mathf.FloorToInt((raft.z - 15f) / FenceSpacing);
            for (int c = fc; c < fc + FenceCount; c++)
            {
                uint h = Hash(c * 13 + 5);
                float side = (h & 1) == 0 ? -1f : 1f;
                if (((h >> 4) % 10) >= 6) continue;
                float x = side * (hw + 2.2f), z = c * FenceSpacing;
                fenceB.Add(WaterSim.Widen(new Vector3(x, Ground(x, z) - 0.05f, z)), 0f, Vector3.one);
            }
            int cc = Mathf.FloorToInt((raft.z - 20f) / CottageSpacing);
            for (int c = cc; c < cc + CottageCount; c++)
            {
                uint h = Hash(c * 31 + 9);
                float side = (c & 1) == 0 ? 1f : -1f;
                float x = side * (hw + 14f + (h % 8)), z = c * CottageSpacing + 25f + (h >> 6) % 15;
                cottageB.Add(WaterSim.Widen(new Vector3(x, Ground(x, z) - 0.1f, z)), side > 0f ? -90f + (h >> 10) % 30 : 90f - (h >> 10) % 30, Vector3.one);
            }
            int dc = Mathf.FloorToInt((raft.z + 10f) / 140f);
            float dside = (dc & 1) == 0 ? -1f : 1f;
            dockB.Add(WaterSim.Widen(new Vector3(dside * hw, 0f, dc * 140f + 70f)), dside < 0f ? 180f : 0f, Vector3.one);
            int bc = Mathf.FloorToInt((raft.z - 20f) / BinSpacing);
            for (int c = bc; c < bc + BinGroups; c++)
            {
                float side = (c & 1) == 0 ? -1f : 1f;
                float x = side * (hw + 3.4f), z = c * BinSpacing + 12f;
                binB.Add(WaterSim.Widen(new Vector3(x, Ground(x, z), z)), side < 0f ? 90f : -90f, Vector3.one);
            }
        }

        static Mesh ReedClump(int seed)
        {
            var rng = new System.Random(seed);
            var parts = new List<CombineInstance>();
            for (int k = 0; k < 7; k++)
            {
                float h = 0.8f + (float)rng.NextDouble() * 0.9f;
                var pos = new Vector3(((float)rng.NextDouble() - 0.5f) * 0.9f, -0.05f, ((float)rng.NextDouble() - 0.5f) * 0.9f);
                var rot = Quaternion.Euler(((float)rng.NextDouble() - 0.5f) * 18f, (float)rng.NextDouble() * 360f, ((float)rng.NextDouble() - 0.5f) * 18f);
                parts.Add(new CombineInstance { mesh = VisualFactory.Cone, transform = Matrix4x4.TRS(pos, rot, new Vector3(0.09f, h, 0.09f)) });
            }
            var m = new Mesh { name = "ReedClump" + seed };
            m.CombineMeshes(parts.ToArray(), true, true);
            m.RecalculateBounds();
            return m;
        }

        static uint Hash(int c)
        {
            uint h = (uint)c * 2654435761u;
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return h;
        }

        static void Show(Transform t, bool on) { if (t.gameObject.activeSelf != on) t.gameObject.SetActive(on); }

        public void Follow(Vector3 raft)
        {
            float hw = GameTuning.Current.riverWidth * 0.5f;

            if (!tiles) FollowFallback(raft, hw);
            FollowKit(raft, hw);
            FollowBirds(raft);
        }

        void FollowFallback(Vector3 raft, float hw)
        {
            int rc = Mathf.FloorToInt((raft.z - 20f) / ReedSpacing);
            for (int c = rc; c < rc + ReedCount; c++)
            {
                int idx = ((c % ReedCount) + ReedCount) % ReedCount;
                uint h = Hash(c);
                float side = (h & 1) == 0 ? -1f : 1f;
                float x = side * (hw + 0.15f + ((h >> 3) % 100) / 100f * 0.7f);
                float z = c * ReedSpacing + ((h >> 9) % 100) / 100f * 3f;
                bool reed = ((h >> 15) % 10) < 7;
                Show(reeds[idx], reed);
                if (reed) { reeds[idx].localPosition = new Vector3(x, 0f, z); reeds[idx].localRotation = Quaternion.Euler(0f, (h >> 7) % 360, 0f); }
                bool rock = ((h >> 19) % 10) < 6; // rocks break the bank line every 5-10 m
                Show(shoreRocks[idx], rock);
                if (rock) { shoreRocks[idx].localPosition = new Vector3(x - side * 0.2f, -0.1f, z + 1.3f); shoreRocks[idx].localRotation = Quaternion.Euler(0f, (h >> 5) % 360, 0f); }
            }

            int hc = Mathf.FloorToInt((raft.z - 30f) / HillSpacing);
            for (int c = hc; c < hc + HillCount; c++)
            {
                int idx = ((c % HillCount) + HillCount) % HillCount;
                uint h = Hash(c * 7 + 3);
                float side = (c & 1) == 0 ? -1f : 1f;
                var t = hills[idx];
                t.localPosition = new Vector3(side * (46f + (h % 22)), -2.5f, c * HillSpacing + (h >> 8) % 12);
                t.localScale = new Vector3(34f + (h >> 4) % 18, 12f + (h >> 12) % 12, 34f + (h >> 16) % 18);
                t.localRotation = Quaternion.Euler(0f, (h >> 20) % 360, 0f);
            }

        }

        void FollowBirds(Vector3 raft)
        {
            // birds: V formation crossing the sky ahead of the raft
            float dt = Time.deltaTime;
            flock.x += flockDir * 6f * dt;
            if (Mathf.Abs(flock.x) > 75f)
            {
                flockDir = -flockDir;
                flock.x = -flockDir * 75f;
                flock.y = 13f + Random.Range(0f, 6f);
                flock.z = Random.Range(45f, 85f);
            }
            float tt = Time.time;
            birdB.Clear(); wingLB.Clear(); wingRB.Clear();
            foreach (var b in birds)
            {
                var off = new Vector3(b.offset.x * flockDir, b.offset.y, b.offset.z);
                var pos = new Vector3(flock.x, flock.y, raft.z + flock.z) + off + Vector3.up * Mathf.Sin(tt * 1.3f + b.phase) * 0.3f;
                var body = Matrix4x4.TRS(pos, Quaternion.Euler(0f, flockDir > 0f ? 90f : -90f, 0f), Vector3.one);
                float flap = Mathf.Sin(tt * 9f + b.phase) * 38f;
                birdB.Add(body);
                wingLB.Add(body * Matrix4x4.TRS(new Vector3(-0.06f, 0f, 0f), Quaternion.Euler(0f, 0f, -flap), Vector3.one));
                wingRB.Add(body * Matrix4x4.TRS(new Vector3(0.06f, 0f, 0f), Quaternion.Euler(0f, 0f, flap), Vector3.one));
            }
        }
    }
}
