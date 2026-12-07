using System.Collections.Generic;
using UnityEngine;

namespace ShapeForge.Drape
{
    // Radius queries on a set of points, bucketed in a uniform grid. Queries only read, so they are thread safe.
    internal sealed class PointGrid
    {
        private readonly Vector3[] points;
        private readonly Vector3 origin;
        private readonly float cell;
        private readonly int nx, ny, nz;
        private readonly int[] start, items;

        internal PointGrid(Vector3[] points, List<int> ids, float cell)
        {
            this.points = points;
            if (ids.Count == 0)
            {
                start = new int[1];
                items = new int[0];
                return;
            }
            var bounds = new Bounds(points[ids[0]], Vector3.zero);
            foreach (int id in ids)
                bounds.Encapsulate(points[id]);
            var size = bounds.size;
            while ((long)Cells(size.x, cell) * Cells(size.y, cell) * Cells(size.z, cell) > 4_000_000)
                cell *= 1.5f;
            this.cell = cell;
            origin = bounds.min;
            nx = Cells(size.x, cell);
            ny = Cells(size.y, cell);
            nz = Cells(size.z, cell);

            start = new int[nx * ny * nz + 1];
            foreach (int id in ids)
                start[Index(points[id]) + 1]++;
            for (int i = 1; i < start.Length; i++)
                start[i] += start[i - 1];
            items = new int[ids.Count];
            var fill = (int[])start.Clone();
            foreach (int id in ids)
                items[fill[Index(points[id])]++] = id;
        }

        private static int Cells(float size, float cell) => Mathf.Max(1, Mathf.CeilToInt(size / cell) + 1);

        private int Index(Vector3 p)
        {
            int x = Mathf.Clamp(Mathf.FloorToInt((p.x - origin.x) / cell), 0, nx - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt((p.y - origin.y) / cell), 0, ny - 1);
            int z = Mathf.Clamp(Mathf.FloorToInt((p.z - origin.z) / cell), 0, nz - 1);
            return (x * ny + y) * nz + z;
        }

        // Gaussian average of values around p. Each point counts by its weight and, given normals, by how closely its normal
        // agrees with the given one, so surfaces facing another way, like the far side of a gap, do not leak in.
        internal Vector3 Blur(Vector3 p, Vector3 normal, float sigma, float[] weights, Vector3[] normals, Vector3[] values,
            out float total)
        {
            total = 0;
            var sum = Vector3.zero;
            if (items.Length == 0)
                return sum;
            float radius = sigma * 3;
            float falloff = 1 / (2 * sigma * sigma);
            int x0 = Mathf.Max(0, Mathf.FloorToInt((p.x - radius - origin.x) / cell));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((p.y - radius - origin.y) / cell));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((p.z - radius - origin.z) / cell));
            int x1 = Mathf.Min(nx - 1, Mathf.FloorToInt((p.x + radius - origin.x) / cell));
            int y1 = Mathf.Min(ny - 1, Mathf.FloorToInt((p.y + radius - origin.y) / cell));
            int z1 = Mathf.Min(nz - 1, Mathf.FloorToInt((p.z + radius - origin.z) / cell));
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            for (int z = z0; z <= z1; z++)
            {
                int index = (x * ny + y) * nz + z;
                for (int i = start[index]; i < start[index + 1]; i++)
                {
                    int id = items[i];
                    float distance = (points[id] - p).sqrMagnitude;
                    if (distance > radius * radius)
                        continue;
                    // Without normals every point counts fully.
                    float facing = normals == null ? 1 : Vector3.Dot(normals[id], normal);
                    if (facing <= 0)
                        continue;
                    float w = weights[id] * facing * Mathf.Exp(-distance * falloff);
                    sum += values[id] * w;
                    total += w;
                }
            }
            return total > 0 ? sum / total : sum;
        }
    }
}
