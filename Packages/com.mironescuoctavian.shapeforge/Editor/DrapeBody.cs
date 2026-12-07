using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ShapeForge.Drape
{
    // The body near the region its shape moves: the surface at rest and shaped, smooth normals, and the shape's motion.
    internal sealed class DrapeBody
    {
        // One millimeter in body units.
        internal readonly float Millimeter;
        // How far from the body a garment vertex can still be matched to it.
        internal readonly float Reach;
        // Garment vertices outside this box are left in place.
        internal readonly Bounds Region;
        internal readonly SurfaceGrid RestSurface, ShapedSurface;

        private readonly int[] triangles;
        private readonly Vector3[] rest, delta, restNormals, shapedNormals;
        private readonly float[] area;
        // The motion per body vertex at each blur level.
        private readonly Vector3[][] blurred;

        internal DrapeBody(DrapeInput input, float peak, float reachMillimeters)
        {
            rest = input.BodyRest;
            delta = input.BodyDelta;
            triangles = input.BodyTriangles;
            Millimeter = ScaleOf(rest);

            var moving = new Bounds();
            bool any = false;
            for (int i = 0; i < rest.Length; i++)
            {
                if (delta[i].magnitude <= peak * 1e-3f)
                    continue;
                if (!any) moving = new Bounds(rest[i], Vector3.zero);
                else moving.Encapsulate(rest[i]);
                any = true;
            }
            Reach = Mathf.Max(peak * 2, reachMillimeters * Millimeter);
            Region = moving;
            Region.Expand(Reach * 2);
            // Faces a little beyond the region still count, so cloth near its edge finds the closest surface.
            var faceRegion = Region;
            faceRegion.Expand(Reach * 2);

            var shaped = new Vector3[rest.Length];
            for (int i = 0; i < rest.Length; i++)
                shaped[i] = rest[i] + delta[i];
            var faces = new List<int>();
            var used = new bool[rest.Length];
            area = new float[rest.Length];
            restNormals = new Vector3[rest.Length];
            shapedNormals = new Vector3[rest.Length];
            double edges = 0;
            for (int f = 0; f < triangles.Length / 3; f++)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                if (!faceRegion.Contains(rest[a]) && !faceRegion.Contains(rest[b]) && !faceRegion.Contains(rest[c]))
                    continue;
                var cross = Vector3.Cross(rest[b] - rest[a], rest[c] - rest[a]);
                float doubled = cross.magnitude;
                if (!(doubled > 1e-12f))
                    continue;
                faces.Add(f);
                var shapedCross = Vector3.Cross(shaped[b] - shaped[a], shaped[c] - shaped[a]);
                Accumulate(a);
                Accumulate(b);
                Accumulate(c);

                void Accumulate(int v)
                {
                    used[v] = true;
                    area[v] += doubled / 6;
                    restNormals[v] += cross;
                    shapedNormals[v] += shapedCross;
                }
                edges += (rest[b] - rest[a]).magnitude + (rest[c] - rest[b]).magnitude + (rest[a] - rest[c]).magnitude;
            }
            var ids = new List<int>();
            for (int i = 0; i < rest.Length; i++)
                if (used[i]) ids.Add(i);
            WeldNormals(rest, ids, restNormals);
            WeldNormals(rest, ids, shapedNormals);

            float edge = faces.Count > 0 ? (float)(edges / (faces.Count * 3)) : Millimeter;
            fieldPoints = new PointGrid(rest, ids, Mathf.Max(edge * 2, 15 * Millimeter));
            float cell = Mathf.Max(edge * 2, Reach / 4);
            RestSurface = new SurfaceGrid(rest, triangles, faces, cell);
            ShapedSurface = new SurfaceGrid(shaped, triangles, faces, cell);
            // Gaussian blurs of the motion over the body near each vertex. Surfaces facing another way, like the far
            // side of a gap, do not leak in.
            var points = new PointGrid(rest, ids, Mathf.Max(edge * 2, 4 * Millimeter));
            blurred = new Vector3[BlurLevels.Length][];
            blurred[0] = delta;
            for (int l = 1; l < BlurLevels.Length; l++)
            {
                var level = blurred[l] = new Vector3[rest.Length];
                float sigma = BlurLevels[l] * Millimeter;
                Parallel.For(0, ids.Count, k =>
                {
                    int v = ids[k];
                    var value = points.Blur(rest[v], restNormals[v], sigma, area, restNormals, delta, out float total);
                    level[v] = total > 0 ? value : delta[v];
                });
            }
        }

        // The body's motion around a point in space: the area-weighted Gaussian average of the motion of body vertices
        // within three sigma, whichever way they face. False where no body vertex is that close.
        internal bool FieldMotion(Vector3 p, float sigma, out Vector3 motion)
        {
            motion = fieldPoints.Blur(p, Vector3.zero, sigma, area, null, delta, out float total);
            return total > 0;
        }

        private readonly PointGrid fieldPoints;

        // Blur widths in millimeters. The first is the raw motion.
        internal static readonly float[] BlurLevels = { 0, 2.5f, 5, 10 };

        // Avatars are a few units tall in meters, a few hundred in centimeters.
        private static float ScaleOf(Vector3[] points)
        {
            if (points.Length == 0) return .001f;
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (var point in points) bounds.Encapsulate(point);
            float size = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            return size > 20 ? .1f : .001f;
        }

        // Split vertices at UV seams share a position, so they get one smooth normal.
        private static void WeldNormals(Vector3[] positions, List<int> ids, Vector3[] normals)
        {
            var sums = new Dictionary<(int, int, int), Vector3>(ids.Count);
            foreach (int i in ids)
            {
                var key = PositionKey(positions[i]);
                sums.TryGetValue(key, out var sum);
                sums[key] = sum + normals[i];
            }
            foreach (int i in ids)
                normals[i] = sums[PositionKey(positions[i])].normalized;
        }

        // An exact position as a dictionary key. Vector3's own hash collides heavily on regular meshes.
        internal static (int, int, int) PositionKey(Vector3 p) =>
            (System.BitConverter.SingleToInt32Bits(p.x), System.BitConverter.SingleToInt32Bits(p.y),
                System.BitConverter.SingleToInt32Bits(p.z));

        internal Vector3 RestNormal(int face, Vector3 bary) => Interpolate(restNormals, face, bary).normalized;

        internal Vector3 ShapedNormal(int face, Vector3 bary) => Interpolate(shapedNormals, face, bary).normalized;

        private Vector3 Interpolate(Vector3[] values, int face, Vector3 bary) =>
            values[triangles[face * 3]] * bary.x + values[triangles[face * 3 + 1]] * bary.y + values[triangles[face * 3 + 2]] * bary.z;

        // The body's motion at a surface point, blurred over about sigma: the face's corners at the two nearest blur
        // levels, blended, then interpolated across the face.
        internal Vector3 Motion(int face, Vector3 bary, float sigma)
        {
            float level = Mathf.Clamp(sigma / Millimeter, 0, BlurLevels[BlurLevels.Length - 1]);
            int l = 0;
            while (l < BlurLevels.Length - 2 && level > BlurLevels[l + 1])
                l++;
            float t = Mathf.InverseLerp(BlurLevels[l], BlurLevels[l + 1], level);
            Vector3 Corner(int v) => Vector3.LerpUnclamped(blurred[l][v], blurred[l + 1][v], t);
            return Corner(triangles[face * 3]) * bary.x + Corner(triangles[face * 3 + 1]) * bary.y +
                Corner(triangles[face * 3 + 2]) * bary.z;
        }
    }
}
