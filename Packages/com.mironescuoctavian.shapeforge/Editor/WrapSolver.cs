using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace ShapeForge.Drape
{
    // Lengths are in millimeters.
    public sealed class WrapSettings
    {
        public static WrapSettings Default = new();
        // Presets for garments that should keep their shape: Smooth for hems, edges and thin straps, Stiff for belts,
        // harnesses and other rigid parts.
        public static WrapSettings Smooth = new() { Relax = 20 };
        public static WrapSettings Stiff = new() { Relax = 40 };

        // The body's motion is averaged over about this much around cloth on the skin, and over this much more for
        // every millimeter of gap, so loose cloth follows the overall shape under it and not every crease.
        public float BlurBase = 6;
        public float BlurPerGap = .6f;
        // Motion is then averaged over garment vertices this close together, so layers, seams and small parts lying
        // together move as one.
        public float Cohere = 3;
        // The motion is then smoothed over garment positions this far apart, so the garment keeps its own shape where the
        // skin under it slides unevenly: edges, bands and belts stay straight. Zero keeps the motion close to the skin's.
        public float Relax = 0;
        // Cloth farther than this from the moving part of the body is left in place.
        public float Reach = 60;

        public WrapSettings Clone() => (WrapSettings)MemberwiseClone();
    }

    public struct WrapReport
    {
        public int Vertices, Moved, Pushed;
        // Deepest point left inside the shaped body, in millimeters.
        public float Penetration;
        public double Milliseconds, SetupMilliseconds, FieldMilliseconds, ContactMilliseconds;

        public readonly string Summary =>
            $"Wrap moved {Moved} of {Vertices} positions and pushed {Pushed} clear of the body " +
            $"({Milliseconds:F0} ms: setup {SetupMilliseconds:F0}, field {FieldMilliseconds:F0}, contact {ContactMilliseconds:F0})." +
            (Penetration > .5f ? $" Up to {Penetration:F1} mm is still inside the body." : "");
    }

    // Transfers a body shape to a garment by moving it with a smooth motion field around the body.
    // Field: each garment position takes the area-weighted Gaussian average of the body's motion around it in 3D. The
    // average is narrow for cloth on the skin, so tight cloth follows the body closely, and widens with the gap, so loose
    // cloth follows the overall shape. Because the field is smooth in space, cloth across a crease cannot fold into a
    // flap, and anything lying close together moves together.
    // Cohere: the motion is averaged once more over nearby garment positions, whatever piece or layer they belong to.
    // Relax (optional): the motion is smoothed over a wider distance, so stiff garments keep their shape.
    // Contact: cloth that would end up inside the shaped body is pushed out to its surface, and the push is smoothed
    // into the cloth around it.
    public static class WrapSolver
    {
        // Millimeters.
        private const float Clearance = .5f, ContactReach = 30;
        private const int ContactRounds = 3;

        public static Vector3[] Solve(DrapeInput input, WrapSettings settings, out WrapReport report)
        {
            if (input?.BodyRest == null || input.BodyDelta == null || input.BodyTriangles == null ||
                input.GarmentRest == null || input.GarmentTriangles == null)
                throw new ArgumentException("The transfer is missing mesh data.");
            if (input.BodyRest.Length != input.BodyDelta.Length)
                throw new ArgumentException("The body shape does not match the body's vertex count.");
            foreach (var point in input.GarmentRest)
                if (!float.IsFinite(point.sqrMagnitude))
                    throw new ArgumentException("The garment contains an invalid vertex.");
            settings = (settings ?? WrapSettings.Default).Clone();
            var watch = Stopwatch.StartNew();
            var garment = new DrapeGarment(input.GarmentRest, input.GarmentTriangles, input.Weld);
            report = new WrapReport { Vertices = garment.Count };
            var result = new Vector3[input.GarmentRest.Length];
            float peak = 0;
            foreach (var d in input.BodyDelta)
                peak = Mathf.Max(peak, d.magnitude);
            if (peak <= 0 || garment.Count == 0)
                return result;

            var body = new DrapeBody(input, peak, Mathf.Max(settings.Reach, 1));
            float mm = body.Millimeter;
            int n = garment.Count;
            var rest = garment.Rest;
            var free = new bool[n];
            var restGap = new float[n];
            var motion = new Vector3[n];
            report.SetupMilliseconds = watch.Elapsed.TotalMilliseconds;

            // Field.
            Parallel.For(0, n, i =>
            {
                var p = rest[i];
                if (!body.Region.Contains(p) || !body.RestSurface.Closest(p, body.Reach, out int face, out var point, out var bary))
                    return;
                free[i] = true;
                var offset = p - point;
                float gap = offset.magnitude;
                restGap[i] = Vector3.Dot(offset, body.RestNormal(face, bary));
                float sigma = (settings.BlurBase + settings.BlurPerGap * gap / mm) * mm;
                // On a coarse body no vertex may be that close, so the motion of the closest surface point stands in.
                if (!body.FieldMotion(p, Mathf.Max(sigma, .1f * mm), out motion[i]))
                    motion[i] = body.Motion(face, bary, 0);
            });

            // Cohere.
            PointGrid grid = null;
            var area = new float[n];
            for (int i = 0; i < n; i++)
                area[i] = Mathf.Max(garment.Area[i], 1e-12f);
            if (settings.Cohere > 0)
            {
                var all = new List<int>(n);
                for (int i = 0; i < n; i++) all.Add(i);
                float sigma = settings.Cohere * mm;
                grid = new PointGrid(rest, all, sigma * 3);
                motion = Smooth(grid, rest, area, motion, free, sigma);
            }
            // Relax.
            if (settings.Relax > 0)
            {
                float sigma = settings.Relax * mm;
                var all = new List<int>(n);
                for (int i = 0; i < n; i++) all.Add(i);
                motion = Smooth(new PointGrid(rest, all, sigma * 3), rest, area, motion, free, sigma);
            }
            report.FieldMilliseconds = watch.Elapsed.TotalMilliseconds - report.SetupMilliseconds;

            // Contact. Cloth that was clear of the body at rest keeps at least its rest gap, up to the clearance.
            var pushed = new bool[n];
            for (int round = 0; round < ContactRounds; round++)
            {
                var push = new Vector3[n];
                int count = 0;
                Parallel.For(0, n, () => 0, (i, _, local) =>
                {
                    if (!free[i] || restGap[i] <= -Clearance * mm)
                        return local;
                    var p = rest[i] + motion[i];
                    if (!body.ShapedSurface.Closest(p, ContactReach * mm, out int face, out var point, out var bary))
                        return local;
                    var normal = body.ShapedNormal(face, bary);
                    float required = Mathf.Clamp(restGap[i], 0, Clearance * mm);
                    float gap = Vector3.Dot(p - point, normal);
                    if (gap >= required)
                        return local;
                    push[i] = normal * (required - gap);
                    pushed[i] = true;
                    return local + 1;
                }, local => System.Threading.Interlocked.Add(ref count, local));
                if (count == 0)
                    break;
                for (int i = 0; i < n; i++)
                    motion[i] += push[i];
                // Spread the push into the cloth around it, except in the last round, which leaves nothing inside.
                if (round < ContactRounds - 1 && grid != null)
                {
                    var spread = Smooth(grid, rest, area, push, free, settings.Cohere * mm);
                    for (int i = 0; i < n; i++)
                        if (push[i] == Vector3.zero)
                            motion[i] += spread[i];
                }
            }
            for (int i = 0; i < n; i++)
            {
                if (pushed[i]) report.Pushed++;
                if (motion[i].sqrMagnitude > 1e-6f * mm * mm) report.Moved++;
                if (!free[i] || restGap[i] <= -Clearance * mm) continue;
                var p = rest[i] + motion[i];
                if (body.ShapedSurface.Closest(p, ContactReach * mm, out int face, out var point, out var bary))
                {
                    float required = Mathf.Clamp(restGap[i], 0, Clearance * mm);
                    float depth = required - Vector3.Dot(p - point, body.ShapedNormal(face, bary));
                    report.Penetration = Mathf.Max(report.Penetration, depth / mm);
                }
            }
            report.ContactMilliseconds = watch.Elapsed.TotalMilliseconds - report.SetupMilliseconds - report.FieldMilliseconds;

            for (int i = 0; i < result.Length; i++)
                result[i] = motion[garment.Node[i]];
            foreach (var m in result)
                if (!float.IsFinite(m.sqrMagnitude))
                    throw new InvalidOperationException("The transfer produced invalid motion. Check the meshes for broken geometry.");
            report.Milliseconds = watch.Elapsed.TotalMilliseconds;
            return result;
        }

        // Gaussian average of values over nearby positions, for the positions marked free.
        private static Vector3[] Smooth(PointGrid grid, Vector3[] positions, float[] weights, Vector3[] values, bool[] free,
            float sigma)
        {
            var smoothed = new Vector3[values.Length];
            Parallel.For(0, values.Length, i =>
            {
                if (free[i])
                    smoothed[i] = grid.Blur(positions[i], Vector3.zero, sigma, weights, null, values, out _);
            });
            return smoothed;
        }
    }
}
