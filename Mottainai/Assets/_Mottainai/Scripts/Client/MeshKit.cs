using System.Collections.Generic;
using UnityEngine;

namespace Mottainai.Client
{
    /// Vertex-coloured mesh builder for instanced scenery. Colours are authored in sRGB and stored linear;
    /// vertex alpha = wind sway weight (0 = rigid), uv0.x = surface preset (Surf) of the element being built.
    public sealed class MeshKit
    {
        public Surf Mat = Surf.Leaf;
        readonly List<Vector2> uv = new List<Vector2>();
        readonly List<Vector3> v = new List<Vector3>();
        readonly List<Vector3> n = new List<Vector3>();
        readonly List<Color32> c = new List<Color32>();
        readonly List<int> t = new List<int>();

        public static Color32 Lin(Color col, float sway)
        {
            var l = col.linear;
            return new Color32((byte)(Mathf.Clamp01(l.r) * 255f), (byte)(Mathf.Clamp01(l.g) * 255f), (byte)(Mathf.Clamp01(l.b) * 255f), (byte)(Mathf.Clamp01(sway) * 255f));
        }

        public int Vert(Vector3 p, Vector3 normal, Color col, float sway = 0f)
        {
            v.Add(p); n.Add(normal); c.Add(Lin(col, sway)); uv.Add(new Vector2((float)Mat, 0f));
            return v.Count - 1;
        }

        public void Idx(int a, int b, int d) { t.Add(a); t.Add(b); t.Add(d); }

        /// Flat triangle; winding flipped if needed so the normal points away from `inside`.
        public void Tri(Vector3 a, Vector3 b, Vector3 d, Color ca, Color cb, Color cd, float sa = 0f, float sb = 0f, float sd = 0f, Vector3? inside = null)
        {
            var nn = Vector3.Cross(b - a, d - a);
            if (inside.HasValue && Vector3.Dot(nn, (a + b + d) / 3f - inside.Value) < 0f) { (b, d) = (d, b); (cb, cd) = (cd, cb); (sb, sd) = (sd, sb); nn = -nn; }
            nn.Normalize();
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(d);
            n.Add(nn); n.Add(nn); n.Add(nn);
            c.Add(Lin(ca, sa)); c.Add(Lin(cb, sb)); c.Add(Lin(cd, sd));
            var m = new Vector2((float)Mat, 0f); uv.Add(m); uv.Add(m); uv.Add(m);
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 d, Vector3 e, Color col, Vector3 inside)
        {
            Tri(a, b, d, col, col, col, inside: inside);
            Tri(a, d, e, col, col, col, inside: inside);
        }

        /// Faceted cone: base ring + apex, darker base (fake AO), lighter apex.
        public void Cone(Vector3 basePos, float r, float h, int sides, Color col, float rot, float swayBase, float swayTop, bool cap = true)
        {
            var apex = basePos + Vector3.up * h;
            var dark = col * 0.72f; dark.a = 1f; var light = col * 1.12f; light.a = 1f;
            for (int i = 0; i < sides; i++)
            {
                float a0 = rot + i * Mathf.PI * 2f / sides, a1 = rot + (i + 1) * Mathf.PI * 2f / sides;
                var p0 = basePos + new Vector3(Mathf.Cos(a0) * r, 0f, Mathf.Sin(a0) * r);
                var p1 = basePos + new Vector3(Mathf.Cos(a1) * r, 0f, Mathf.Sin(a1) * r);
                Tri(p0, apex, p1, dark, light, dark, swayBase, swayTop, swayBase, basePos + Vector3.up * h * 0.3f);
                if (cap) Tri(p0, p1, basePos, dark * 0.8f, dark * 0.8f, dark * 0.8f, swayBase, swayBase, swayBase, basePos + Vector3.up);
            }
        }

        /// Faceted prism / tapered trunk.
        public void Prism(Vector3 basePos, float r0, float r1, float h, int sides, Color col, float sway0, float sway1, float rot = 0f)
        {
            var dark = col * 0.75f; dark.a = 1f;
            var centre = basePos + Vector3.up * h * 0.5f;
            for (int i = 0; i < sides; i++)
            {
                float a0 = rot + i * Mathf.PI * 2f / sides, a1 = rot + (i + 1) * Mathf.PI * 2f / sides;
                var d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)); var d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                var b0 = basePos + d0 * r0; var b1 = basePos + d1 * r0;
                var t0 = basePos + Vector3.up * h + d0 * r1; var t1 = basePos + Vector3.up * h + d1 * r1;
                Tri(b0, t0, t1, dark, col, col, sway0, sway1, sway1, centre);
                Tri(b0, t1, b1, dark, col, dark, sway0, sway1, sway0, centre);
                Tri(t0, t1, basePos + Vector3.up * h, col, col, col, sway1, sway1, sway1, centre);
            }
        }

        /// Faceted blob (displaced icosphere), darker underside.
        public void Blob(Vector3 centre, Vector3 radii, int subdiv, int seed, float jitter, Color col, float sway)
        {
            var verts = Geo.Icosphere(subdiv, out var faces);
            var rng = new System.Random(seed);
            for (int i = 0; i < verts.Count; i++)
                verts[i] = Vector3.Scale(verts[i] * 2f * (1f + ((float)rng.NextDouble() - 0.5f) * jitter * 2f), radii);
            for (int i = 0; i < faces.Count; i += 3)
            {
                var a = verts[faces[i]]; var b = verts[faces[i + 1]]; var d = verts[faces[i + 2]];
                Color Shade(Vector3 p) { float k = Mathf.Lerp(0.7f, 1.1f, Mathf.InverseLerp(-radii.y, radii.y, p.y)); var s = col * k; s.a = 1f; return s; }
                float Sway(Vector3 p) => sway * Mathf.InverseLerp(-radii.y, radii.y, p.y) * 0.5f + sway * 0.5f;
                Tri(centre + a, centre + b, centre + d, Shade(a), Shade(b), Shade(d), Sway(a), Sway(b), Sway(d), centre);
            }
        }

        /// Bevelled rock: smooth union of random planes (flat faces, rounded edges), smooth normals.
        public void Rock(Vector3 centre, Vector3 scale, int seed, int subdiv, Color top, Color side)
        {
            Geo.BevelRock(seed, subdiv, scale, out var pos, out var nor, out var faces);
            int b = v.Count;
            for (int i = 0; i < pos.Length; i++)
            {
                float up = Mathf.Clamp01(nor[i].y * 1.4f - 0.2f);
                var col = Color.Lerp(side, top, up);
                if (pos[i].y < 0.02f) col *= Mathf.Lerp(0.7f, 1f, Mathf.InverseLerp(-0.25f, 0.02f, pos[i].y)); // wet base
                col.a = 1f;
                Vert(centre + pos[i], nor[i], col);
            }
            for (int i = 0; i < faces.Length; i += 3) Idx(b + faces[i], b + faces[i + 1], b + faces[i + 2]);
        }

        /// Chamfered box (bevelled plank): 6 inset faces, 12 bevel strips, 8 corner triangles.
        public void Box(Vector3 centre, Vector3 size, Quaternion rot, float bevel, Color col)
        {
            var h = size * 0.5f;
            float bv = Mathf.Min(bevel, Mathf.Min(h.x, Mathf.Min(h.y, h.z)) * 0.8f);
            Vector3 P(int axis, int sx, int sy, int sz)
            {
                var p = new Vector3(sx * (h.x - (axis == 0 ? 0f : bv)), sy * (h.y - (axis == 1 ? 0f : bv)), sz * (h.z - (axis == 2 ? 0f : bv)));
                return centre + rot * p;
            }
            var edge = col * 0.9f; edge.a = 1f;
            int[] s = { -1, 1 };
            foreach (int a in s)
            {
                Quad(P(0, a, -1, -1), P(0, a, 1, -1), P(0, a, 1, 1), P(0, a, -1, 1), col, centre);
                Quad(P(1, -1, a, -1), P(1, 1, a, -1), P(1, 1, a, 1), P(1, -1, a, 1), col, centre);
                Quad(P(2, -1, -1, a), P(2, 1, -1, a), P(2, 1, 1, a), P(2, -1, 1, a), col, centre);
            }
            if (bv <= 0f) return;
            foreach (int a in s)
                foreach (int b in s)
                {
                    Quad(P(0, a, b, -1), P(1, a, b, -1), P(1, a, b, 1), P(0, a, b, 1), edge, centre); // edge along z
                    Quad(P(0, a, -1, b), P(2, a, -1, b), P(2, a, 1, b), P(0, a, 1, b), edge, centre); // edge along y
                    Quad(P(1, -1, a, b), P(2, -1, a, b), P(2, 1, a, b), P(1, 1, a, b), edge, centre); // edge along x
                }
            foreach (int a in s) foreach (int b in s) foreach (int d in s)
                Tri(P(0, a, b, d), P(1, a, b, d), P(2, a, b, d), edge, edge, edge, inside: centre);
        }

        /// Double-sided grass blade / leaf strip.
        public void Blade(Vector3 root, float yaw, float height, float width, float lean, Color rootCol, Color tipCol)
        {
            var right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right * width * 0.5f;
            var fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            var tip = root + Vector3.up * height + fwd * lean;
            var nrm = Vector3.Cross(right, tip - root).normalized;
            int a = Vert(root - right, nrm, rootCol, 0f), b = Vert(root + right, nrm, rootCol, 0f), d = Vert(tip, nrm, tipCol, 1f);
            Idx(a, b, d); // front = Cross(b-a, d-a) = +nrm
            int a2 = Vert(root - right, -nrm, rootCol, 0f), b2 = Vert(root + right, -nrm, rootCol, 0f), d2 = Vert(tip, -nrm, tipCol, 1f);
            Idx(a2, d2, b2);
        }

        public Mesh Build(string name)
        {
            var m = new Mesh { name = name, indexFormat = v.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetUVs(0, uv); m.SetTriangles(t, 0);
            m.RecalculateBounds();
            m.UploadMeshData(true);
            return m;
        }
    }

    /// Shared geometry helpers (icosphere, bevelled rock SDF).
    public static class Geo
    {
        public static List<Vector3> Icosphere(int subdiv, out List<int> faces)
        {
            float t = (1f + Mathf.Sqrt(5f)) / 2f;
            var verts = new List<Vector3>
            {
                new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
                new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
                new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1)
            };
            for (int i = 0; i < verts.Count; i++) verts[i] = verts[i].normalized * 0.5f;
            faces = new List<int>
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
            };
            var mid = new Dictionary<long, int>();
            for (int s = 0; s < subdiv; s++)
            {
                var nf = new List<int>(faces.Count * 4);
                for (int i = 0; i < faces.Count; i += 3)
                {
                    int a = faces[i], b = faces[i + 1], c = faces[i + 2];
                    int ab = Mid(verts, mid, a, b), bc = Mid(verts, mid, b, c), ca = Mid(verts, mid, c, a);
                    nf.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
                }
                faces = nf;
            }
            return verts;
        }

        static int Mid(List<Vector3> v, Dictionary<long, int> cache, int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (cache.TryGetValue(key, out int i)) return i;
            v.Add(((v[a] + v[b]) * 0.5f).normalized * 0.5f);
            cache[key] = v.Count - 1;
            return v.Count - 1;
        }

        /// Rounded convex polytope: SDF = smooth-max of (n_i.p - o_i). Surface found per icosphere direction by bisection.
        /// Output is scaled by `scale`; the same seed always gives the same rock.
        public static void BevelRock(int seed, int subdiv, Vector3 scale, out Vector3[] pos, out Vector3[] nor, out int[] tris)
        {
            var rng = new System.Random(seed * 7919 + 17);
            int count = 8 + rng.Next(4);
            var pn = new Vector3[count]; var po = new float[count];
            pn[0] = new Vector3(((float)rng.NextDouble() - 0.5f) * 0.5f, 1f, ((float)rng.NextDouble() - 0.5f) * 0.5f).normalized; po[0] = 0.36f + (float)rng.NextDouble() * 0.08f;
            pn[1] = Vector3.down; po[1] = 0.3f;
            for (int i = 2; i < count; i++)
            {
                float a = (float)rng.NextDouble() * Mathf.PI * 2f, y = Mathf.Lerp(-0.35f, 0.75f, (float)rng.NextDouble());
                pn[i] = new Vector3(Mathf.Cos(a), y, Mathf.Sin(a)).normalized;
                po[i] = 0.4f + (float)rng.NextDouble() * 0.1f;
            }
            const float k = 16f;
            float Sdf(Vector3 p, out Vector3 g)
            {
                float m = float.MinValue;
                for (int i = 0; i < count; i++) m = Mathf.Max(m, Vector3.Dot(pn[i], p) - po[i]);
                float s = 0f; g = Vector3.zero;
                for (int i = 0; i < count; i++) { float w = Mathf.Exp(k * (Vector3.Dot(pn[i], p) - po[i] - m)); s += w; g += pn[i] * w; }
                g /= s;
                return m + Mathf.Log(s) / k;
            }
            var dirs = Icosphere(subdiv, out var faces);
            pos = new Vector3[dirs.Count]; nor = new Vector3[dirs.Count];
            var inv = new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z);
            for (int i = 0; i < dirs.Count; i++)
            {
                var d = dirs[i].normalized;
                float lo = 0f, hi = 1.5f;
                for (int it = 0; it < 24; it++) { float mid = (lo + hi) * 0.5f; if (Sdf(d * mid, out _) < 0f) lo = mid; else hi = mid; }
                var p = d * lo;
                Sdf(p, out var g);
                pos[i] = Vector3.Scale(p, scale);
                nor[i] = Vector3.Scale(g, inv).normalized;
            }
            tris = faces.ToArray();
        }
    }
}
