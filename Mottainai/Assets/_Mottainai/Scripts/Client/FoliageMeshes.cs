using System.Collections.Generic;
using UnityEngine;

namespace Mottainai.Client
{
    /// Scatter kinds baked into the bank tiles (BankTileSet scatter .w = kind + scale01 * 0.999).
    public enum Flora { Pine = 0, Round = 1, Bush = 2, Rock = 3, Grass = 4, Reed = 5, Count = 6 }

    /// Procedural vertex-coloured meshes for instanced scenery: 3 LODs per flora kind (null = culled), bank kit pieces.
    public static class FoliageMeshes
    {
        static readonly Dictionary<string, Mesh[]> cache = new Dictionary<string, Mesh[]>();
        static Material shared;

        /// One instanced vertex-colour material for all scenery (SRP Batcher + instancing).
        public static Material SharedMaterial
        {
            get
            {
                if (shared != null) return shared;
                var sh = Shader.Find("Mottainai/Foliage");
                if (sh != null) shared = new Material(sh) { enableInstancing = true, name = "Foliage" };
                return shared;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => cache.Clear();

        static Mesh[] Cached(string key, System.Func<Mesh[]> build)
        {
            if (cache.TryGetValue(key, out var m) && m[0] != null) return m;
            m = build();
            cache[key] = m;
            return m;
        }

        /// LOD switch distances (metres at FOV 50, lodBias 1) per kind.
        public static float[] Distances(Flora k) => k switch
        {
            Flora.Grass => new[] { 22f, 45f, 45f },
            Flora.Reed => new[] { 28f, 60f, 90f },
            Flora.Bush => new[] { 30f, 75f, 75f },
            Flora.Rock => new[] { 30f, 80f, 150f },
            _ => new[] { 40f, 90f, 170f },
        };

        public static float Radius(Flora k) => k switch { Flora.Grass => 0.6f, Flora.Reed => 1f, Flora.Bush => 1.5f, Flora.Rock => 1f, _ => 3.2f };

        public static Mesh[] Lods(Flora k) => Cached("flora" + (int)k, () => k switch
        {
            Flora.Pine => new[] { Pine(0), Pine(1), Pine(2) },
            Flora.Round => new[] { Round(0), Round(1), Round(2) },
            Flora.Bush => new[] { Bush(0), Bush(1), null },
            Flora.Rock => new[] { Rock(0), Rock(1), Rock(2) },
            Flora.Grass => new[] { Grass(7, "grass0"), Grass(4, "grass1"), null },
            _ => new[] { Reed(0), Reed(1), Reed(2) },
        });

        static Mesh Pine(int lod)
        {
            var k = new MeshKit();
            if (lod == 0)
            {
                k.Mat = Surf.Bark; k.Prism(Vector3.zero, 0.2f, 0.13f, 2.2f, 6, ArtV3.Bark, 0f, 0.15f); k.Mat = Surf.Leaf;
                k.Cone(new Vector3(0, 1.6f, 0), 1.12f, 1.7f, 8, ArtV3.PineA, 0.0f, 0.3f, 0.45f);
                k.Cone(new Vector3(0, 2.6f, 0), 0.85f, 1.7f, 8, ArtV3.PineB, 0.7f, 0.4f, 0.7f);
                k.Cone(new Vector3(0, 3.6f, 0), 0.58f, 1.7f, 8, ArtV3.PineA, 1.4f, 0.6f, 1f);
            }
            else if (lod == 1)
            {
                k.Mat = Surf.Bark; k.Prism(Vector3.zero, 0.2f, 0.13f, 1.8f, 4, ArtV3.Bark, 0f, 0.15f); k.Mat = Surf.Leaf;
                k.Cone(new Vector3(0, 1.6f, 0), 1.1f, 2.3f, 6, ArtV3.PineA, 0f, 0.3f, 0.6f, false);
                k.Cone(new Vector3(0, 3.0f, 0), 0.75f, 2.3f, 6, ArtV3.PineB, 0.5f, 0.5f, 1f, false);
            }
            else
            {
                k.Mat = Surf.Bark; k.Prism(Vector3.zero, 0.22f, 0.15f, 1.4f, 3, ArtV3.Bark, 0f, 0f); k.Mat = Surf.Leaf;
                k.Cone(new Vector3(0, 1.0f, 0), 1.05f, 4.3f, 4, Color.Lerp(ArtV3.PineA, ArtV3.PineB, 0.5f), 0.4f, 0.3f, 1f, false);
            }
            return k.Build("pine_lod" + lod);
        }

        static Mesh Round(int lod)
        {
            var k = new MeshKit();
            k.Mat = Surf.Bark; k.Prism(Vector3.zero, lod == 2 ? 0.24f : 0.2f, 0.14f, 2.6f, lod == 0 ? 6 : lod == 1 ? 4 : 3, ArtV3.Bark, 0f, 0.2f); // LOD2 keeps a trunk: no floating crowns
            k.Mat = Surf.Leaf;
            k.Blob(new Vector3(0, 3.1f, 0), new Vector3(1.45f, 1.25f, 1.45f), lod == 0 ? 1 : 0, 11, 0.18f, ArtV3.TreeRound, 0.8f);
            if (lod == 0) k.Blob(new Vector3(0.75f, 2.5f, 0.45f), new Vector3(0.85f, 0.72f, 0.85f), 1, 23, 0.18f, ArtV3.GrassDark, 0.6f);
            return k.Build("round_lod" + lod);
        }

        static Mesh Bush(int lod)
        {
            var k = new MeshKit();
            k.Blob(new Vector3(0, 0.35f, 0), new Vector3(0.75f, 0.5f, 0.7f), lod == 0 ? 1 : 0, 41, 0.2f, ArtV3.GrassDark, 0.5f);
            if (lod == 0) k.Blob(new Vector3(0.45f, 0.25f, -0.3f), new Vector3(0.45f, 0.35f, 0.45f), 1, 43, 0.2f, ArtV3.Grass, 0.5f);
            return k.Build("bush_lod" + lod);
        }

        static Mesh Rock(int lod)
        {
            var k = new MeshKit { Mat = Surf.Rock };
            k.Rock(new Vector3(0, 0.1f, 0), new Vector3(1.3f, 0.9f, 1.15f), 5, 2 - lod, ArtV3.RockTop, ArtV3.RockSide);
            return k.Build("rock_lod" + lod);
        }

        static Mesh Grass(int blades, string name)
        {
            var k = new MeshKit { Mat = Surf.Blade };
            var rng = new System.Random(blades * 31);
            var tip = ArtV3.Grass * 1.15f; var root = ArtV3.GrassDark * 0.75f;
            for (int i = 0; i < blades; i++)
            {
                var p = new Vector3(((float)rng.NextDouble() - 0.5f) * 0.5f, -0.03f, ((float)rng.NextDouble() - 0.5f) * 0.5f);
                k.Blade(p, (float)rng.NextDouble() * 360f, 0.35f + (float)rng.NextDouble() * 0.3f, 0.09f, 0.08f + (float)rng.NextDouble() * 0.12f, root, tip);
            }
            return k.Build(name);
        }

        static Mesh Reed(int lod)
        {
            var k = new MeshKit { Mat = Surf.Blade };
            var rng = new System.Random(77);
            int stems = lod == 0 ? 7 : lod == 1 ? 4 : 2;
            for (int i = 0; i < stems; i++)
            {
                float h = 0.8f + (float)rng.NextDouble() * 0.9f;
                var p = new Vector3(((float)rng.NextDouble() - 0.5f) * 0.9f, -0.05f, ((float)rng.NextDouble() - 0.5f) * 0.9f);
                k.Cone(p, lod == 0 ? 0.05f : 0.06f, h, lod == 0 ? 4 : 3, i % 2 == 0 ? ArtV3.GrassDark : ArtV3.Grass, i, 0f, 1f, false);
                if (lod == 0 && i % 3 == 0) { k.Mat = Surf.Cloth; k.Prism(p + Vector3.up * h * 0.62f, 0.05f, 0.05f, 0.22f, 4, ArtV3.Bark, 0.62f, 0.75f); k.Mat = Surf.Blade; }
            }
            return k.Build("reed_lod" + lod);
        }

        // ---------------- bank kit (single LOD, culled far away) ----------------
        public static Mesh Fence() => Cached("fence", () =>
        {
            var k = new MeshKit { Mat = Surf.Wood };
            for (int p = 0; p < 4; p++) k.Box(new Vector3(0, 0.45f, p * 2f - 3f), new Vector3(0.14f, 0.9f, 0.14f), Quaternion.identity, 0.03f, ArtV3.Wood);
            k.Box(new Vector3(0, 0.7f, 0), new Vector3(0.08f, 0.1f, 6.2f), Quaternion.identity, 0.02f, ArtV3.Wood * 1.05f);
            k.Box(new Vector3(0, 0.38f, 0), new Vector3(0.08f, 0.1f, 6.2f), Quaternion.identity, 0.02f, ArtV3.Wood * 0.95f);
            return new[] { k.Build("fence") };
        })[0];

        public static Mesh BinStation(Color32[] binColors) => Cached("bins", () =>
        {
            var k = new MeshKit();
            var lid = new Color(0.18f, 0.2f, 0.22f); var sign = new Color(0.95f, 0.95f, 0.9f);
            for (int b = 0; b < 4; b++)
            {
                float x = (b - 1.5f) * 0.85f;
                k.Mat = Surf.Paint; k.Box(new Vector3(x, 0.45f, 0), new Vector3(0.7f, 0.9f, 0.7f), Quaternion.identity, 0.05f, binColors[b]);
                k.Mat = Surf.Plastic; k.Box(new Vector3(x, 0.93f, -0.02f), new Vector3(0.76f, 0.08f, 0.76f), Quaternion.identity, 0.03f, lid);
                k.Box(new Vector3(x, 0.55f, 0.36f), new Vector3(0.3f, 0.3f, 0.02f), Quaternion.identity, 0.01f, sign);
            }
            return new[] { k.Build("binStation") };
        })[0];

        public static Mesh Cottage() => Cached("cottage", () =>
        {
            var k = new MeshKit();
            k.Mat = Surf.Plaster; k.Box(new Vector3(0, 1.3f, 0), new Vector3(4f, 2.6f, 3.2f), Quaternion.identity, 0.06f, ArtV3.Wall);
            k.Mat = Surf.Paint;
            k.Box(new Vector3(0, 3.05f, -0.82f), new Vector3(4.4f, 0.22f, 2.3f), Quaternion.Euler(-40f, 0, 0), 0.05f, ArtV3.Roof);
            k.Box(new Vector3(0, 3.05f, 0.82f), new Vector3(4.4f, 0.22f, 2.3f), Quaternion.Euler(40f, 0, 0), 0.05f, ArtV3.Roof);
            k.Mat = Surf.Rock; k.Box(new Vector3(1.3f, 3.4f, -0.6f), new Vector3(0.45f, 1.1f, 0.45f), Quaternion.identity, 0.04f, ArtV3.RockSide);
            k.Mat = Surf.Wood; k.Box(new Vector3(0, 0.75f, 1.61f), new Vector3(0.8f, 1.5f, 0.05f), Quaternion.identity, 0.015f, ArtV3.Wood);
            k.Mat = Surf.Glass; k.Box(new Vector3(1.2f, 1.6f, 1.61f), new Vector3(0.7f, 0.6f, 0.05f), Quaternion.identity, 0.015f, ArtV3.Hex("#8FD3FF"));
            k.Box(new Vector3(-1.2f, 1.6f, 1.61f), new Vector3(0.7f, 0.6f, 0.05f), Quaternion.identity, 0.015f, ArtV3.Hex("#8FD3FF"));
            return new[] { k.Build("cottage") };
        })[0];

        /// Plank dock: bevelled deck planks + round posts.
        public static Mesh Dock() => Cached("dock", () =>
        {
            var k = new MeshKit { Mat = Surf.Wood };
            for (int i = 0; i < 6; i++)
                k.Box(new Vector3(-1.2f, 0.45f, -0.75f + i * 0.3f), new Vector3(2.6f, 0.12f, 0.27f), Quaternion.Euler(0, (i % 3 - 1) * 0.8f, 0), 0.025f, i % 2 == 0 ? ArtV3.Wood : ArtV3.Wood * 0.9f);
            for (int p = 0; p < 3; p++)
            {
                k.Mat = Surf.Bark; k.Prism(new Vector3(-0.3f - p * 0.9f, -0.45f, 0.85f), 0.09f, 0.08f, 1.05f, 6, ArtV3.Bark, 0f, 0f);
                k.Prism(new Vector3(-0.3f - p * 0.9f, -0.45f, -0.85f), 0.09f, 0.08f, 1.05f, 6, ArtV3.Bark, 0f, 0f);
            }
            return new[] { k.Build("dock") };
        })[0];

        public static Mesh BirdBody() => Cached("birdBody", () =>
        {
            var k = new MeshKit { Mat = Surf.Cloth };
            k.Blob(Vector3.zero, new Vector3(0.09f, 0.07f, 0.18f), 1, 3, 0.05f, Color.white, 0f);
            k.Mat = Surf.Plastic; k.Cone(new Vector3(0, 0, 0.16f), 0.025f, 0.08f, 3, ArtV3.HazardOrange, 0f, 0f, 0f, false);
            return new[] { k.Build("birdBody") };
        })[0];

        /// Wing with its pivot at the root; side -1 = left.
        public static Mesh Wing(int side) => Cached("wing" + side, () =>
        {
            var k = new MeshKit { Mat = Surf.Cloth };
            k.Box(new Vector3(side * 0.32f, 0f, 0f), new Vector3(0.62f, 0.02f, 0.22f), Quaternion.identity, 0.008f, Color.white);
            return new[] { k.Build("wing" + side) };
        })[0];
    }
}
