using System.Collections.Generic;
using UnityEngine;

namespace ShapeForge.Drape
{
    // Closest-point queries on a set of triangles, bucketed in a uniform grid. Queries only read, so they are thread safe.
    internal sealed class SurfaceGrid
    {
        private readonly Vector3[] points;
        private readonly int[] triangles;
        private readonly Vector3 origin, min, max;
        private readonly float cell;
        private readonly int nx, ny, nz;
        private readonly int[] start, items;
        private readonly Vector3[] faceNormals;

        internal SurfaceGrid(Vector3[] points, int[] triangles, List<int> faces, float cell)
        {
            this.points = points;
            this.triangles = triangles;
            faceNormals = new Vector3[triangles.Length / 3];
            foreach (int f in faces)
                faceNormals[f] = Vector3.Cross(points[triangles[f * 3 + 1]] - points[triangles[f * 3]],
                    points[triangles[f * 3 + 2]] - points[triangles[f * 3]]).normalized;
            if (faces.Count == 0)
            {
                start = new int[1];
                items = new int[0];
                return;
            }

            var bounds = FaceBounds(faces[0]);
            foreach (int face in faces)
                bounds.Encapsulate(FaceBounds(face));
            min = bounds.min;
            max = bounds.max;
            // Keep the grid to a few million cells even for a large body region.
            var size = bounds.size;
            while ((long)Cells(size.x, cell) * Cells(size.y, cell) * Cells(size.z, cell) > 4_000_000)
                cell *= 1.5f;
            this.cell = cell;
            origin = min;
            nx = Cells(size.x, cell);
            ny = Cells(size.y, cell);
            nz = Cells(size.z, cell);

            start = new int[nx * ny * nz + 1];
            foreach (int face in faces)
                Visit(face, index => start[index + 1]++);
            for (int i = 1; i < start.Length; i++)
                start[i] += start[i - 1];
            items = new int[start[start.Length - 1]];
            var fill = (int[])start.Clone();
            foreach (int face in faces)
                Visit(face, index => items[fill[index]++] = face);
        }

        private static int Cells(float size, float cell) => Mathf.Max(1, Mathf.CeilToInt(size / cell) + 1);

        private Bounds FaceBounds(int face)
        {
            var bounds = new Bounds(points[triangles[face * 3]], Vector3.zero);
            bounds.Encapsulate(points[triangles[face * 3 + 1]]);
            bounds.Encapsulate(points[triangles[face * 3 + 2]]);
            return bounds;
        }

        private void Visit(int face, System.Action<int> add)
        {
            var bounds = FaceBounds(face);
            var lo = Index(bounds.min);
            var hi = Index(bounds.max);
            for (int x = lo.x; x <= hi.x; x++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int z = lo.z; z <= hi.z; z++)
                add((x * ny + y) * nz + z);
        }

        private Vector3Int Index(Vector3 p) => new(
            Mathf.Clamp(Mathf.FloorToInt((p.x - origin.x) / cell), 0, nx - 1),
            Mathf.Clamp(Mathf.FloorToInt((p.y - origin.y) / cell), 0, ny - 1),
            Mathf.Clamp(Mathf.FloorToInt((p.z - origin.z) / cell), 0, nz - 1));

        // Finds the closest point within reach. Bary holds the weights of the face's three corners. With a facing
        // direction, faces whose normal turns further than minDot from it are skipped.
        internal bool Closest(Vector3 p, float reach, out int face, out Vector3 point, out Vector3 bary,
            Vector3 facing = default, float minDot = -2)
        {
            face = -1;
            point = default;
            bary = default;
            if (items.Length == 0)
                return false;
            var clamped = Vector3.Max(min, Vector3.Min(max, p));
            if ((clamped - p).sqrMagnitude > reach * reach)
                return false;

            float best = reach * reach;
            int cx = Mathf.FloorToInt((p.x - origin.x) / cell);
            int cy = Mathf.FloorToInt((p.y - origin.y) / cell);
            int cz = Mathf.FloorToInt((p.z - origin.z) / cell);
            int shells = Mathf.CeilToInt(reach / cell) + 1;
            for (int k = 0; k <= shells; k++)
            {
                // Cells in shell k and beyond lie at least (k - 1) cells away from p.
                float near = (k - 1) * cell;
                if (k > 1 && best <= near * near)
                    break;
                for (int dx = -k; dx <= k; dx++)
                {
                    int x = cx + dx;
                    if (x < 0 || x >= nx) continue;
                    for (int dy = -k; dy <= k; dy++)
                    {
                        int y = cy + dy;
                        if (y < 0 || y >= ny) continue;
                        bool side = dx == -k || dx == k || dy == -k || dy == k;
                        for (int dz = -k; dz <= k; dz += side || k == 0 ? 1 : 2 * k)
                        {
                            int z = cz + dz;
                            if (z < 0 || z >= nz) continue;
                            int index = (x * ny + y) * nz + z;
                            for (int i = start[index]; i < start[index + 1]; i++)
                            {
                                int f = items[i];
                                if (minDot > -2 && Vector3.Dot(faceNormals[f], facing) < minDot)
                                    continue;
                                var q = ClosestOnTriangle(p, points[triangles[f * 3]], points[triangles[f * 3 + 1]],
                                    points[triangles[f * 3 + 2]], out var weights);
                                float distance = (q - p).sqrMagnitude;
                                if (distance < best || (distance == best && face >= 0 && f < face))
                                {
                                    best = distance;
                                    face = f;
                                    point = q;
                                    bary = weights;
                                }
                            }
                        }
                    }
                }
            }
            return face >= 0;
        }

        // Closest point on triangle abc (Ericson, Real-Time Collision Detection, 5.1.5).
        internal static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 bary)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) { bary = new Vector3(1, 0, 0); return a; }
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) { bary = new Vector3(0, 1, 0); return b; }
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0)
            {
                float v = d1 / (d1 - d3);
                bary = new Vector3(1 - v, v, 0);
                return a + v * ab;
            }
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) { bary = new Vector3(0, 0, 1); return c; }
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0)
            {
                float w = d2 / (d2 - d6);
                bary = new Vector3(1 - w, 0, w);
                return a + w * ac;
            }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            {
                float w = (d4 - d3) / (d4 - d3 + (d5 - d6));
                bary = new Vector3(0, 1 - w, w);
                return b + w * (c - b);
            }
            float denominator = 1 / (va + vb + vc);
            float vv = vb * denominator, ww = vc * denominator;
            bary = new Vector3(1 - vv - ww, vv, ww);
            return a + ab * vv + ac * ww;
        }
    }
}
