using UnityEngine;

namespace Mottainai.Client
{
    /// Baked bank/valley tiles (Editor: Mottainai/Graphics/Generate Bank Tiles). Tile frame: u = metres outward from the
    /// river edge, z = metres along the river in [0, length]. Each end carries an edge type; tiles meeting with the same
    /// edge type join without a crack or normal seam, and a tile mirrored along z swaps its two edge types.
    public class BankTileSet : ScriptableObject
    {
        public float length = 48f;
        public float[] u;            // cross-section samples
        public int rows;             // LOD0 rows along z, spacing length / (rows - 1)
        public Tile[] tiles;
        // gfx v3 phase 4 flow map (RiverFlowBaker): columns over u in [flowU0, flowU0 + cols * texel], rows over z in [0, length]
        public int flowCols, flowRows;
        public float flowU0, flowTexel = 0.5f;
        public bool HasFlow => flowCols > 0 && tiles != null && tiles.Length > 0 && tiles[0].flow != null && tiles[0].flow.Length == flowCols * flowRows * 4;

        [System.Serializable]
        public class Tile
        {
            public int edgeStart, edgeEnd;
            public Mesh lod0, lod1, lod2;
            public float[] heights;   // rows * u.Length, row-major by z
            public Vector4[] scatter; // (u, y, z, kind + scale01 * 0.999), scale = 0.5 + 1.5 * scale01
            public byte[] flow, flowMirror; // RGBA per texel (FlowField encoding, x = outward u), as laid out and z-mirrored
        }

        public float Height(int tile, float uu, float z)
        {
            var h = tiles[tile].heights;
            int nu = u.Length;
            uu = Mathf.Clamp(uu, u[0], u[nu - 1]);
            int lo = 0, hi = nu - 1;
            while (hi - lo > 1) { int mid = (lo + hi) >> 1; if (u[mid] <= uu) lo = mid; else hi = mid; }
            float fu = (uu - u[lo]) / Mathf.Max(1e-4f, u[hi] - u[lo]);
            float rz = Mathf.Clamp(z / length * (rows - 1), 0f, rows - 1.001f);
            int j = (int)rz; float fz = rz - j;
            float a = Mathf.Lerp(h[j * nu + lo], h[j * nu + hi], fu);
            float b = Mathf.Lerp(h[(j + 1) * nu + lo], h[(j + 1) * nu + hi], fu);
            return Mathf.Lerp(a, b, fz);
        }
    }
}
