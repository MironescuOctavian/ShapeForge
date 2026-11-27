using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace ShapeForge.Drape
{
    // One transfer. Every position is in the body mesh's space.
    public sealed class DrapeInput
    {
        public Vector3[] BodyRest;
        // The shape's motion for each body vertex.
        public Vector3[] BodyDelta;
        public int[] BodyTriangles;
        public Vector3[] GarmentRest;
        public int[] GarmentTriangles;
        // Optional. For each garment vertex, the vertex it is welded to at a seam (itself for the first of a group).
        // Without it, vertices at exactly the same position are welded.
        public int[] Weld;
    }

    // Lengths are in millimeters.
    public sealed class DrapeSettings
    {
        // Used when a caller passes no settings.
        public static DrapeSettings Default = new();

        // Bumps in the motion smaller than about this are smoothed out.
        public float SmoothLength = 10;
        // Cloth this far from the body follows it at about a third of full strength.
        public float AttachGap = 8;
        // Garment vertices farther than this from the body are filled in from their neighbors.
        public float Reach = 30;
        // How strongly cloth inside the shaped body is held at its surface, against following the body.
        public float ContactWeight = 100;

        public DrapeSettings Clone() => (DrapeSettings)MemberwiseClone();
    }

    public struct DrapeReport
    {
        public int Nodes, Matched, Contacts, Rounds, Steps;
        // Largest depth any garment vertex is left inside the shaped body, in millimeters.
        public float Penetration;
        // Total time and the time spent preparing the meshes, matching and solving.
        public double Milliseconds, SetupMilliseconds, MatchMilliseconds, SolveMilliseconds;
        // Relative residual of the last solve. Below 1e-5 it converged fully.
        public double Residual;

        public readonly string Summary =>
            $"Drape matched {Matched} of {Nodes} positions to the body and held {Contacts} clear of it " +
            $"({Rounds} rounds, {Steps} steps, residual {Residual:E1}, {Milliseconds:F0} ms: setup {SetupMilliseconds:F0}, " +
            $"match {MatchMilliseconds:F0}, solve {SolveMilliseconds:F0})." +
            (Penetration > .5f ? $" Up to {Penetration:F1} mm is still inside the body." : "");
    }

    // Transfers a body shape to a garment in two stages.
    // Match: garment vertices near the body and facing the same way follow its motion, blurred a little around their
    // closest point. Vertices without a reliable match, like cloth spanning a gap, get no target and are filled in from
    // their neighbors by the first solve.
    // Settle: the garment is solved as one surface for its motion. A thin-plate term on the motion smooths out bumps
    // smaller than the smoothing length. Cloth that ends up inside the shaped body is held at its surface, and the
    // solve repeats until no more cloth is inside.
    public static class DrapeSolver
    {
        // Lengths in millimeters.
        private const float BlurBase = 1.5f, Clearance = .5f;
        // Faces within FullAngle of the garment count fully, beyond NoAngle not at all.
        private const float FullAngle = 35, NoAngle = 65;
        // Cloth with no match anywhere on its piece is held in place; everything else only very lightly.
        private const float Anchor = 1e-3f, Hold = 1e-6f;
        private const int MaxRounds = 8, MaxSteps = 400;

        public static Vector3[] Solve(DrapeInput input, DrapeSettings settings, out DrapeReport report)
        {
            Validate(input);
            settings = (settings ?? DrapeSettings.Default).Clone();
            var watch = Stopwatch.StartNew();
            var garment = new DrapeGarment(input.GarmentRest, input.GarmentTriangles, input.Weld);
            report = new DrapeReport { Nodes = garment.Count };
            var result = new Vector3[input.GarmentRest.Length];
            float peak = 0;
            foreach (var d in input.BodyDelta)
                peak = Mathf.Max(peak, d.magnitude);
            if (peak <= 0 || garment.Count == 0)
                return result;

            var body = new DrapeBody(input, peak, Mathf.Max(settings.Reach, 1));
            var state = new State(garment, body, settings);
            report.SetupMilliseconds = watch.Elapsed.TotalMilliseconds;
            report.Matched = state.Match();
            report.MatchMilliseconds = watch.Elapsed.TotalMilliseconds - report.SetupMilliseconds;
            if (report.Matched > 0)
                state.Settle(ref report);
            report.SolveMilliseconds = watch.Elapsed.TotalMilliseconds - report.SetupMilliseconds - report.MatchMilliseconds;

            for (int i = 0; i < result.Length; i++)
                result[i] = state.Motion(garment.Node[i]);
            foreach (var motion in result)
                if (!float.IsFinite(motion.sqrMagnitude))
                    throw new InvalidOperationException("The transfer produced invalid motion. Check the meshes for broken geometry.");
            report.Milliseconds = watch.Elapsed.TotalMilliseconds;
            return result;
        }

        private static void Validate(DrapeInput input)
        {
            if (input?.BodyRest == null || input.BodyDelta == null || input.BodyTriangles == null ||
                input.GarmentRest == null || input.GarmentTriangles == null)
                throw new ArgumentException("The transfer is missing mesh data.");
            if (input.BodyRest.Length != input.BodyDelta.Length)
                throw new ArgumentException("The body shape does not match the body's vertex count.");
            Check(input.BodyTriangles, input.BodyRest.Length, "body");
            Check(input.GarmentTriangles, input.GarmentRest.Length, "garment");
            foreach (var point in input.GarmentRest)
                if (!float.IsFinite(point.sqrMagnitude))
                    throw new ArgumentException("The garment contains an invalid vertex.");

            static void Check(int[] triangles, int count, string name)
            {
                if (triangles.Length % 3 != 0)
                    throw new ArgumentException($"The {name} triangle list is incomplete.");
                foreach (int index in triangles)
                    if (index < 0 || index >= count)
                        throw new ArgumentException($"The {name} triangle list points past its vertices.");
            }
        }

        private sealed class State
        {
            private readonly DrapeGarment g;
            private readonly DrapeBody body;
            private readonly int n;
            private readonly float mm, smooth4, attachGap, contactWeight;
            // Per node: whether it is solved, how strongly it follows its target, the target, the gap at rest, and
            // the direction its outside faces (zero where both sides do).
            private readonly bool[] free, judged;
            private readonly float[] attach, restGap;
            private readonly Vector3[] target, facing;
            // Current motion, three doubles per node.
            private readonly double[] x;
            // Nodes held at the shaped body's surface, and where.
            private readonly bool[] contact;
            private readonly Vector3[] contactGoal;
            private readonly double[] baseDiagonal, preconditioner;
            // Thin-plate operator: per node its Laplacian scale, per neighbor slot the factor by which the neighbor's
            // Laplacian feeds back into this node.
            private readonly double[] scale, feedback;

            internal State(DrapeGarment garment, DrapeBody body, DrapeSettings settings)
            {
                g = garment;
                this.body = body;
                n = g.Count;
                mm = body.Millimeter;
                float smoothLength = Mathf.Max(settings.SmoothLength, 0) * mm;
                smooth4 = smoothLength * smoothLength * smoothLength * smoothLength;
                attachGap = Mathf.Max(settings.AttachGap, .01f) * mm;
                contactWeight = Mathf.Max(settings.ContactWeight, 0);
                free = new bool[n];
                judged = new bool[n];
                attach = new float[n];
                restGap = new float[n];
                target = new Vector3[n];
                facing = new Vector3[n];
                x = new double[n * 3];
                contact = new bool[n];
                contactGoal = new Vector3[n];
                baseDiagonal = new double[n];
                preconditioner = new double[n];
                scale = new double[n];
                feedback = new double[g.Neighbor.Length];
                for (int i = 0; i < n; i++)
                {
                    scale[i] = smooth4 * g.Area[i] * g.Curvature[i];
                    for (int s = g.Start[i]; s < g.Start[i + 1]; s++)
                        feedback[s] = g.Curvature[g.Neighbor[s]] * g.Weight[g.Reverse[s]];
                }
            }

            internal Vector3 Motion(int node) => new((float)x[node * 3], (float)x[node * 3 + 1], (float)x[node * 3 + 2]);

            private void SetMotion(int node, Vector3 motion)
            {
                x[node * 3] = motion.x;
                x[node * 3 + 1] = motion.y;
                x[node * 3 + 2] = motion.z;
            }

            private static void ForChunks(int count, Action<int, int> each) =>
                Parallel.For(0, (count + 1023) / 1024, chunk => each(chunk * 1024, Math.Min(count, chunk * 1024 + 1024)));

            // Stage 1. Returns how many nodes follow the body.
            internal int Match()
            {
                float cosFull = Mathf.Cos(FullAngle * Mathf.Deg2Rad), cosNone = Mathf.Cos(NoAngle * Mathf.Deg2Rad);
                var faces = new int[n];
                var points = new Vector3[n];
                var barys = new Vector3[n];
                var found = new bool[n];

                // The closest surface for each node, and whether the garment's normals point the same way as the
                // body's where cloth lies just outside it. A garment exported inside out has them all reversed.
                int agree = 0, oppose = 0;
                ForChunks(n, (start, end) =>
                {
                    int a = 0, o = 0;
                    for (int i = start; i < end; i++)
                    {
                        var p = g.Rest[i];
                        if (!body.Region.Contains(p))
                            continue;
                        free[i] = true;
                        found[i] = body.RestSurface.Closest(p, body.Reach, out faces[i], out points[i], out barys[i]);
                        if (!found[i] || g.Normal[i] == Vector3.zero || (p - points[i]).magnitude > attachGap)
                            continue;
                        var bodyNormal = body.RestNormal(faces[i], barys[i]);
                        if (Vector3.Dot(p - points[i], bodyNormal) <= 0)
                            continue;
                        float d = Vector3.Dot(g.Normal[i], bodyNormal);
                        if (d > cosNone) a++;
                        else if (d < -cosNone) o++;
                    }
                    System.Threading.Interlocked.Add(ref agree, a);
                    System.Threading.Interlocked.Add(ref oppose, o);
                });
                float sign = oppose > agree ? -1 : 1;

                ForChunks(n, (start, end) =>
                {
                    for (int i = start; i < end; i++)
                    {
                        if (!found[i])
                            continue;
                        var p = g.Rest[i];
                        // Welded double-sided cloth has no single outside and matches surfaces facing either way.
                        facing[i] = g.Normal[i] * sign;
                        int face = faces[i];
                        var point = points[i];
                        var bary = barys[i];
                        var normal = body.RestNormal(face, bary);
                        if (facing[i] != Vector3.zero && Vector3.Dot(facing[i], normal) < cosNone)
                        {
                            // The closest surface faces another way, like the far side of a gap or the body behind a
                            // thin part. Look for the closest one that faces the cloth.
                            if (!body.RestSurface.Closest(p, body.Reach, out face, out point, out bary, facing[i], cosNone))
                                continue;
                            normal = body.RestNormal(face, bary);
                        }
                        var offset = p - point;
                        float gap = offset.magnitude;
                        restGap[i] = Vector3.Dot(offset, normal);
                        // Cloth that already sinks into the body at rest is not pushed out by the shape.
                        judged[i] = restGap[i] > -Clearance * mm;
                        float agreement = facing[i] == Vector3.zero ? 1 : Vector3.Dot(facing[i], normal);
                        float aligned = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(cosNone, cosFull, agreement));
                        float near = gap / attachGap;
                        attach[i] = aligned * Mathf.Exp(-near * near);
                        if (attach[i] < 1e-4f)
                        {
                            attach[i] = 0;
                            continue;
                        }
                        float sigma = BlurBase * mm + gap * .5f;
                        target[i] = body.Motion(face, bary, sigma);
                        SetMotion(i, target[i]);
                    }
                });

                int matched = 0;
                for (int i = 0; i < n; i++)
                    if (free[i] && attach[i] > 0) matched++;
                // A piece of cloth with no match anywhere is held in place. Elsewhere unmatched cloth is held only very
                // lightly, so it takes its motion from the matched cloth around it.
                var piece = new int[n];
                var queue = new Queue<int>();
                var members = new List<int>();
                for (int seed = 0; seed < n; seed++)
                {
                    if (piece[seed] != 0)
                        continue;
                    bool attached = false;
                    members.Clear();
                    piece[seed] = 1;
                    queue.Enqueue(seed);
                    while (queue.Count > 0)
                    {
                        int i = queue.Dequeue();
                        members.Add(i);
                        attached |= attach[i] > 0;
                        for (int k = g.Start[i]; k < g.Start[i + 1]; k++)
                            if (piece[g.Neighbor[k]] == 0)
                            {
                                piece[g.Neighbor[k]] = 1;
                                queue.Enqueue(g.Neighbor[k]);
                            }
                    }
                    foreach (int i in members)
                        baseDiagonal[i] = g.Area[i] * (attach[i] + (attached ? Hold : Anchor));
                }
                return matched;
            }

            // Stage 2. The first solve fills in unmatched cloth and smooths the motion. Later rounds only run while
            // cloth still sits inside the shaped body.
            internal void Settle(ref DrapeReport report)
            {
                var b = new double[n * 3];
                for (int round = 0; round < MaxRounds; round++)
                {
                    if (round > 0 && !UpdateContacts())
                        break;
                    report.Rounds = round + 1;
                    BuildSystem(b);
                    report.Steps += ConjugateGradient(b);
                    report.Residual = Residual;
                }
                report.Contacts = 0;
                report.Penetration = 0;
                for (int i = 0; i < n; i++)
                {
                    if (contact[i]) report.Contacts++;
                    report.Penetration = Mathf.Max(report.Penetration, Depth(i) / mm);
                }
            }

            private float Required(int i) => Mathf.Clamp(restGap[i], 0, Clearance * mm);

            private bool ShapedClosest(int i, out Vector3 p, out Vector3 point, out Vector3 normal)
            {
                p = g.Rest[i] + Motion(i);
                normal = default;
                if (!body.ShapedSurface.Closest(p, body.Reach, out int face, out point, out var bary, facing[i],
                        facing[i] == Vector3.zero ? -2 : 0))
                    return false;
                normal = body.ShapedNormal(face, bary);
                return true;
            }

            // How far node i sits inside the clearance it should keep from the shaped body.
            private float Depth(int i)
            {
                if (!free[i] || !judged[i] || !ShapedClosest(i, out var p, out var point, out var normal))
                    return 0;
                return Mathf.Max(0, Required(i) - Vector3.Dot(p - point, normal));
            }

            // Holds cloth that sits inside the shaped body at its surface, and lets go of cloth that is clear of it
            // again. Returns whether any node is still inside or changed state.
            private bool UpdateContacts()
            {
                int changes = 0;
                ForChunks(n, (start, end) =>
                {
                    int local = 0;
                    for (int i = start; i < end; i++)
                    {
                        if (!free[i] || !judged[i])
                            continue;
                        bool was = contact[i];
                        contact[i] = false;
                        if (ShapedClosest(i, out var p, out var point, out var normal))
                        {
                            float required = Required(i), gap = Vector3.Dot(p - point, normal);
                            bool inside = gap < required - .05f * mm;
                            // A held node stays held while it rests on the surface.
                            if (inside || was && gap < required + .1f * mm)
                            {
                                contact[i] = true;
                                contactGoal[i] = point + normal * required - g.Rest[i];
                            }
                            if (inside)
                                local++;
                        }
                        if (contact[i] != was)
                            local++;
                    }
                    if (local > 0)
                        System.Threading.Interlocked.Add(ref changes, local);
                });
                return changes > 0;
            }

            // Right-hand side and Jacobi diagonal for the current targets and contacts.
            private void BuildSystem(double[] b)
            {
                Array.Clear(b, 0, b.Length);
                // Thin-plate diagonal: each node's own Laplacian and its weighted share in its neighbors' Laplacians.
                Array.Clear(preconditioner, 0, n);
                for (int k = 0; k < n; k++)
                {
                    double c = g.Curvature[k];
                    preconditioner[k] += scale[k] * c;
                    for (int s = g.Start[k]; s < g.Start[k + 1]; s++)
                    {
                        double share = c * g.Weight[s];
                        preconditioner[g.Neighbor[s]] += smooth4 * g.Area[k] * share * share;
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    if (!free[i])
                    {
                        preconditioner[i] = 1;
                        continue;
                    }
                    double m = g.Area[i];
                    var goal = target[i] * (float)(m * attach[i]);
                    if (contact[i])
                        goal += contactGoal[i] * (float)(m * contactWeight);
                    b[i * 3] = goal.x;
                    b[i * 3 + 1] = goal.y;
                    b[i * 3 + 2] = goal.z;
                    preconditioner[i] += Diagonal(i);
                }
            }

            private double Diagonal(int i) => baseDiagonal[i] + (contact[i] ? g.Area[i] * contactWeight : 0);

            // y = K v. Fixed nodes keep zero motion, so their rows are the identity. The thin plate on the motion is
            // L = curvature * (weighted neighbor mean - self) with energy sum of area * |L v|^2. Both passes gather
            // from neighbors, so they run on worker threads.
            private void Apply(double[] v, double[] y, double[] laplacian)
            {
                ForChunks(n, (start, end) =>
                {
                    for (int i = start; i < end; i++)
                    {
                        double mx = 0, my = 0, mz = 0;
                        for (int s = g.Start[i]; s < g.Start[i + 1]; s++)
                        {
                            int j = g.Neighbor[s] * 3;
                            double w = g.Weight[s];
                            mx += w * v[j];
                            my += w * v[j + 1];
                            mz += w * v[j + 2];
                        }
                        double k = g.Start[i + 1] > g.Start[i] ? scale[i] : 0;
                        laplacian[i * 3] = k * (mx - v[i * 3]);
                        laplacian[i * 3 + 1] = k * (my - v[i * 3 + 1]);
                        laplacian[i * 3 + 2] = k * (mz - v[i * 3 + 2]);
                    }
                });
                ForChunks(n, (start, end) =>
                {
                    for (int i = start; i < end; i++)
                    {
                        int a = i * 3;
                        if (!free[i])
                        {
                            y[a] = v[a];
                            y[a + 1] = v[a + 1];
                            y[a + 2] = v[a + 2];
                            continue;
                        }
                        double d = Diagonal(i), c = g.Curvature[i];
                        double yx = d * v[a] - c * laplacian[a];
                        double yy = d * v[a + 1] - c * laplacian[a + 1];
                        double yz = d * v[a + 2] - c * laplacian[a + 2];
                        for (int s = g.Start[i]; s < g.Start[i + 1]; s++)
                        {
                            int j = g.Neighbor[s] * 3;
                            double f = feedback[s];
                            yx += f * laplacian[j];
                            yy += f * laplacian[j + 1];
                            yz += f * laplacian[j + 2];
                        }
                        y[a] = yx;
                        y[a + 1] = yy;
                        y[a + 2] = yz;
                    }
                });
            }

            // Jacobi-preconditioned conjugate gradient, warm-started from the current motion. Returns its step count.
            private int ConjugateGradient(double[] b)
            {
                int size = x.Length;
                var r = new double[size];
                var z = new double[size];
                var p = new double[size];
                var q = new double[size];
                var scratch = new double[size];
                Apply(x, q, scratch);
                double bb = 0;
                for (int i = 0; i < size; i++)
                {
                    r[i] = b[i] - q[i];
                    bb += b[i] * b[i];
                }
                // Stops at a residual of 1e-5 of the right-hand side.
                double tolerance = 1e-10 * Math.Max(bb, 1e-30);
                double rz = 0, rr = 0;
                for (int i = 0; i < size; i++)
                {
                    z[i] = r[i] / preconditioner[i / 3];
                    p[i] = z[i];
                    rz += r[i] * z[i];
                    rr += r[i] * r[i];
                }
                int step = 0;
                while (step < MaxSteps && rr > tolerance)
                {
                    Apply(p, q, scratch);
                    double pq = 0;
                    for (int i = 0; i < size; i++)
                        pq += p[i] * q[i];
                    if (pq <= 0)
                        break;
                    double alpha = rz / pq;
                    double next = 0;
                    rr = 0;
                    for (int i = 0; i < size; i++)
                    {
                        x[i] += alpha * p[i];
                        r[i] -= alpha * q[i];
                        z[i] = r[i] / preconditioner[i / 3];
                        next += r[i] * z[i];
                        rr += r[i] * r[i];
                    }
                    double beta = next / rz;
                    rz = next;
                    for (int i = 0; i < size; i++)
                        p[i] = z[i] + beta * p[i];
                    step++;
                }
                Residual = Math.Sqrt(rr / Math.Max(bb, 1e-30));
                return step;
            }

            // Relative residual the last solve stopped at.
            internal double Residual;
        }
    }
}
