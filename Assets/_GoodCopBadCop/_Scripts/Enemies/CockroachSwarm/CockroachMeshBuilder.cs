using System.Collections.Generic;
using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Builds a low-poly cockroach, 1 unit long, +Z forward, +Y up, feet at y = 0.
    /// Vertex encoding read by CockroachInstanced.shader:
    ///   UV0 = (part, weight along limb 0..1, side -1/+1, limb index)
    ///         part: 0 body, 1 leg tripod A, 2 leg tripod B, 3 antenna, 4 ground splatter
    ///   UV1 = (pivot xyz in object space, 0) - hip / antenna root
    ///   Color = shading multiplier
    /// </summary>
    public static class CockroachMeshBuilder
    {
        private static readonly List<Vector3> Verts = new();
        private static readonly List<Vector3> Normals = new();
        private static readonly List<Color> Colors = new();
        private static readonly List<Vector4> Uv0 = new();
        private static readonly List<Vector4> Uv1 = new();
        private static readonly List<int> Tris = new();

        public static Mesh Build()
        {
            Verts.Clear(); Normals.Clear(); Colors.Clear(); Uv0.Clear(); Uv1.Clear(); Tris.Clear();

            Color head = new Color(0.55f, 0.42f, 0.32f);
            Color shield = new Color(0.85f, 0.62f, 0.42f);
            Color wings = new Color(1f, 0.78f, 0.55f);
            Color belly = new Color(0.6f, 0.45f, 0.32f);
            Color leg = new Color(0.9f, 0.6f, 0.4f);

            // Body
            AddEllipsoid(new Vector3(0f, 0.075f, 0.43f), new Vector3(0.11f, 0.065f, 0.08f), 8, 5, head);
            AddEllipsoid(new Vector3(0f, 0.105f, 0.27f), new Vector3(0.22f, 0.06f, 0.13f), 10, 5, shield);
            AddEllipsoid(new Vector3(0f, 0.1f, -0.1f), new Vector3(0.25f, 0.075f, 0.42f), 12, 6, wings);
            AddEllipsoid(new Vector3(0f, 0.07f, -0.05f), new Vector3(0.2f, 0.05f, 0.36f), 10, 4, belly);
            // Cerci
            AddLimb(new[] { new Vector3(0.06f, 0.09f, -0.5f), new Vector3(0.1f, 0.1f, -0.62f) }, 0.012f, 0, 1f, 6, belly, false);
            AddLimb(new[] { new Vector3(-0.06f, 0.09f, -0.5f), new Vector3(-0.1f, 0.1f, -0.62f) }, 0.012f, 0, -1f, 6, belly, false);

            // Legs: (hip z, knee dx/dy/dz, foot dx/dz). Tripod A = L-front, R-mid, L-rear.
            AddLegPair(0, 0.24f, new Vector3(0.2f, 0.12f, 0.1f), new Vector3(0.4f, 0f, 0.3f), leg);
            AddLegPair(1, 0.1f, new Vector3(0.22f, 0.13f, 0f), new Vector3(0.48f, 0f, -0.02f), leg);
            AddLegPair(2, -0.04f, new Vector3(0.22f, 0.14f, -0.18f), new Vector3(0.5f, 0f, -0.48f), leg);

            // Antennae
            for (int s = -1; s <= 1; s += 2)
            {
                Vector3 root = new Vector3(0.04f * s, 0.09f, 0.49f);
                AddLimb(new[]
                {
                    root,
                    new Vector3(0.14f * s, 0.16f, 0.72f),
                    new Vector3(0.3f * s, 0.15f, 0.98f),
                    new Vector3(0.42f * s, 0.11f, 1.2f),
                }, 0.008f, 3, s, 7, head, true, root);
            }

            // Part 4 collapses to a point while alive. The same draw places the stain
            // on the contact plane, so mass kills never allocate individual decal objects.
            int stain = Verts.Count;
            for (int i = 0; i < 4; i++)
            {
                var pos = new Vector3((i & 1) == 0 ? -.85f : .85f, 0, i < 2 ? -.85f : .85f);
                AddVert(pos, Vector3.up, Color.white, 4, 0, 0, 0, Vector3.zero);
            }
            Tris.AddRange(new[] { stain, stain + 2, stain + 1, stain + 1, stain + 2, stain + 3 });

            Mesh mesh = new Mesh { name = "Cockroach (Procedural)" };
            mesh.SetVertices(Verts);
            mesh.SetNormals(Normals);
            mesh.SetColors(Colors);
            mesh.SetUVs(0, Uv0);
            mesh.SetUVs(1, Uv1);
            mesh.SetTriangles(Tris, 0);
            mesh.bounds = new Bounds(new Vector3(0f, 0.1f, 0.2f), new Vector3(2.5f, 0.5f, 2.9f));
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static void AddLegPair(int pairIndex, float hipZ, Vector3 knee, Vector3 foot, Color color)
        {
            for (int s = -1; s <= 1; s += 2)
            {
                // Tripod A = left front (pair 0, s=-1), right middle (pair 1, s=+1), left rear (pair 2, s=-1).
                bool tripodA = (pairIndex == 1) ? s > 0 : s < 0;
                int part = tripodA ? 1 : 2;
                Vector3 hip = new Vector3(0.1f * s, 0.07f, hipZ);
                Vector3 k = new Vector3(knee.x * s, knee.y, hipZ + knee.z);
                Vector3 f = new Vector3(foot.x * s, foot.y, hipZ + foot.z);
                Vector3 tip = f + new Vector3(0.06f * s, -0.005f, (f.z - hipZ) * 0.15f);
                AddLimb(new[] { hip, k, f, tip }, 0.018f, part, s, pairIndex, color, true, hip);
            }
        }

        private static void AddLimb(Vector3[] points, float radius, int part, float side, int limbIndex, Color color,
            bool taper, Vector3? pivotOverride = null)
        {
            Vector3 pivot = pivotOverride ?? points[0];
            float total = 0f;
            for (int i = 1; i < points.Length; i++) total += Vector3.Distance(points[i - 1], points[i]);

            float acc = 0f;
            for (int i = 1; i < points.Length; i++)
            {
                Vector3 a = points[i - 1];
                Vector3 b = points[i];
                float segLen = Vector3.Distance(a, b);
                float wa = acc / total;
                float wb = (acc + segLen) / total;
                acc += segLen;
                float ra = taper ? radius * Mathf.Lerp(1f, 0.45f, wa) : radius;
                float rb = taper ? radius * Mathf.Lerp(1f, 0.45f, wb) : radius;
                AddPrism(a, b, ra, rb, wa, wb, part, side, limbIndex, pivot, color);
            }
        }

        /// <summary>Square prism between a and b with flat-shaded sides and caps.</summary>
        private static void AddPrism(Vector3 a, Vector3 b, float ra, float rb, float wa, float wb,
            int part, float side, int limbIndex, Vector3 pivot, Color color)
        {
            Vector3 dir = (b - a).normalized;
            Vector3 up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 r = Vector3.Cross(up, dir).normalized;
            Vector3 u = Vector3.Cross(dir, r).normalized;
            Vector3[] offs = { r + u, -r + u, -r - u, r - u };

            for (int f = 0; f < 4; f++)
            {
                Vector3 o0 = offs[f] * 0.7071f;
                Vector3 o1 = offs[(f + 1) % 4] * 0.7071f;
                Vector3 n = (o0 + o1).normalized;
                int baseIndex = Verts.Count;
                AddVert(a + o0 * ra, n, color, part, wa, side, limbIndex, pivot);
                AddVert(a + o1 * ra, n, color, part, wa, side, limbIndex, pivot);
                AddVert(b + o1 * rb, n, color, part, wb, side, limbIndex, pivot);
                AddVert(b + o0 * rb, n, color, part, wb, side, limbIndex, pivot);
                Tris.Add(baseIndex); Tris.Add(baseIndex + 1); Tris.Add(baseIndex + 2);
                Tris.Add(baseIndex); Tris.Add(baseIndex + 2); Tris.Add(baseIndex + 3);
            }

            // End cap at b
            int cap = Verts.Count;
            for (int f = 0; f < 4; f++)
                AddVert(b + offs[f] * 0.7071f * rb, dir, color, part, wb, side, limbIndex, pivot);
            Tris.Add(cap); Tris.Add(cap + 1); Tris.Add(cap + 2);
            Tris.Add(cap); Tris.Add(cap + 2); Tris.Add(cap + 3);
        }

        private static void AddEllipsoid(Vector3 center, Vector3 radii, int segU, int segV, Color color)
        {
            int start = Verts.Count;
            for (int v = 0; v <= segV; v++)
            {
                float phi = Mathf.PI * v / segV; // 0 = top
                for (int uIdx = 0; uIdx <= segU; uIdx++)
                {
                    float theta = 2f * Mathf.PI * uIdx / segU;
                    Vector3 unit = new Vector3(Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta));
                    Vector3 p = center + Vector3.Scale(unit, radii);
                    Vector3 n = new Vector3(unit.x / radii.x, unit.y / radii.y, unit.z / radii.z).normalized;
                    // Darken the underside a touch for cheap contact shading.
                    Color c = color * Mathf.Lerp(0.55f, 1f, unit.y * 0.5f + 0.5f);
                    c.a = 1f;
                    AddVert(p, n, c, 0, 0f, 0f, 0, Vector3.zero);
                }
            }

            int row = segU + 1;
            for (int v = 0; v < segV; v++)
            for (int uIdx = 0; uIdx < segU; uIdx++)
            {
                int i0 = start + v * row + uIdx;
                int i1 = i0 + 1;
                int i2 = i0 + row;
                int i3 = i2 + 1;
                Tris.Add(i0); Tris.Add(i1); Tris.Add(i2);
                Tris.Add(i1); Tris.Add(i3); Tris.Add(i2);
            }
        }

        private static void AddVert(Vector3 p, Vector3 n, Color c, int part, float weight, float side, int limbIndex, Vector3 pivot)
        {
            Verts.Add(p);
            Normals.Add(n);
            Colors.Add(c);
            Uv0.Add(new Vector4(part, weight, side, limbIndex));
            Uv1.Add(new Vector4(pivot.x, pivot.y, pivot.z, 0f));
        }
    }
}
