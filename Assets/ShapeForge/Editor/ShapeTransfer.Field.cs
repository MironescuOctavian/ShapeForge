using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShapeForge
{
    // Settings of the Fabric transfer. Lengths are millimeters on a 1.4 m avatar; each body converts them with its own
    // size, so a scaled or differently sized avatar behaves the same. The values were fitted against shapes that outfit
    // creators made by hand (Validation/ReferenceBench.cs), which reads and writes these fields by name.
    internal static class SolverTuning
    {
        // Cloth stiffness: how far a disagreement between neighboring vertices spreads over the fabric.
        public static float Smoothing = 6f;
        // Body motion is blurred over this many mm of body surface per mm of gap, because fabric that stands off the
        // skin does not follow its small hills and hollows.
        public static float SigmaPerGap = .7f;
        // How strongly a vertex follows its body match: full at contact, falling with the gap toward the floor.
        public static float ConfidenceGap = 20f;
        public static float ConfidenceFloor = .05f;
        // Loose fabric hangs. The upward part of its motion fades as exp(-gap / Gravity), gap in mm.
        public static float Gravity = 50f;
        // Chord support for straight runs of fabric that cross a hollow. A run spans a hollow fully once its middle
        // stands SpanHollow mm further off the body than its ends.
        public static float Spans = 1f;
        public static float SpanHollow = 5f;
        // Cloth that started outside the body ends at least this far outside it, or at its rest gap if closer.
        public static float Clearance = 1f;
        // A target that would stretch or squash an edge to its neighbor by more than this fraction counts less, so the
        // fabric fills it in from around it instead of tearing where the skin under it stretches sharply, as under a
        // shrinking bust. Zero turns it off.
        public static float TearGuard = .2f;
        // Cloth lying on other cloth, like overlapping front panels, a pocket flap or a button, is tied to it this
        // strongly, fading over LayerReach mm, so the layers move as one instead of opening a gap. Zero turns it off.
        public static float LayerLink = 1f;
        public static float LayerReach = 3f;
        // Open edges, like hems and the edges of bras and straps, resist bending along their length this strongly, so
        // they keep a smooth line where the skin under them moves unevenly. Zero turns it off.
        public static float HemStiffness = .5f;
        // Cloth that rested on the skin and would end up standing off it is drawn back this strongly, fading with its gap
        // at rest over ClingGap mm. It may stand off ClingSlack mm further than at rest. Zero turns it off.
        public static float Cling = 1f;
        public static float ClingGap = 8f;
        public static float ClingSlack = 1f;
        public static float ContactWeight = 20f;
        public static int CollisionPasses = 6;
        public static int Iterations = 800;
    }

    internal static partial class ShapeTransfer
    {
        // A graph Laplacian with positive edge weights and a lumped area per node. Weights approximate the cotangent
        // Laplacian on well shaped triangles, so a smoothing length means the same distance on dense and sparse meshes.
        internal sealed class Graph
        {
            internal int Count;
            internal int[] Start, Neighbor;
            internal float[] Weight, Degree, Mass;

            // node[i] is the solver node of vertex i. Seam duplicates share one node.
            internal static Graph Build(Mesh mesh, Vector3[] points, int[] node, int count)
            {
                var weights = new Dictionary<long, float>();
                var mass = new float[count];
                for (int part = 0; part < mesh.subMeshCount; part++)
                {
                    if (mesh.GetTopology(part) != MeshTopology.Triangles) continue;
                    var indices = mesh.GetTriangles(part);
                    for (int k = 0; k < indices.Length; k += 3)
                    {
                        int ia = indices[k], ib = indices[k + 1], ic = indices[k + 2];
                        int a = node[ia], b = node[ib], c = node[ic];
                        if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue;
                        float area = Vector3.Cross(points[ib] - points[ia], points[ic] - points[ia]).magnitude * .5f;
                        if (!(area > 0)) continue;
                        mass[a] += area / 3;
                        mass[b] += area / 3;
                        mass[c] += area / 3;
                        Add(a, b, (points[ia] - points[ib]).sqrMagnitude, area);
                        Add(b, c, (points[ib] - points[ic]).sqrMagnitude, area);
                        Add(c, a, (points[ic] - points[ia]).sqrMagnitude, area);
                    }
                }

                var graph = new Graph { Count = count, Mass = mass, Degree = new float[count], Start = new int[count + 1] };
                float typical = 0;
                int massive = 0;
                foreach (float m in mass)
                    if (m > 0) { typical += m; massive++; }
                typical = massive > 0 ? typical / massive : 1;
                for (int i = 0; i < count; i++)
                    if (!(mass[i] > 0)) mass[i] = typical * 1e-3f;
                foreach (var key in weights.Keys)
                {
                    graph.Start[(int)(key >> 32) + 1]++;
                    graph.Start[(int)(key & 0xffffffff) + 1]++;
                }
                for (int i = 0; i < count; i++) graph.Start[i + 1] += graph.Start[i];
                graph.Neighbor = new int[graph.Start[count]];
                graph.Weight = new float[graph.Start[count]];
                var fill = (int[])graph.Start.Clone();
                foreach (var (key, weight) in weights)
                {
                    int u = (int)(key >> 32), v = (int)(key & 0xffffffff);
                    graph.Neighbor[fill[u]] = v;
                    graph.Weight[fill[u]++] = weight;
                    graph.Neighbor[fill[v]] = u;
                    graph.Weight[fill[v]++] = weight;
                    graph.Degree[u] += weight;
                    graph.Degree[v] += weight;
                }
                return graph;

                void Add(int u, int v, float lengthSquared, float area)
                {
                    long key = u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
                    weights.TryGetValue(key, out float prior);
                    weights[key] = prior + area / (1.5f * Mathf.Max(lengthSquared, 1e-20f));
                }
            }

            // The same graph with extra edges between the given nodes.
            internal Graph WithLinks(List<(int A, int B, float Weight)> links)
            {
                var linked = new Graph { Count = Count, Mass = Mass, Degree = (float[])Degree.Clone(), Start = new int[Count + 1] };
                var extra = new int[Count];
                foreach (var link in links) { extra[link.A]++; extra[link.B]++; }
                for (int i = 0; i < Count; i++) linked.Start[i + 1] = linked.Start[i] + (Start[i + 1] - Start[i]) + extra[i];
                linked.Neighbor = new int[linked.Start[Count]];
                linked.Weight = new float[linked.Start[Count]];
                var fill = new int[Count];
                for (int i = 0; i < Count; i++)
                {
                    fill[i] = linked.Start[i];
                    for (int k = Start[i]; k < Start[i + 1]; k++)
                    {
                        linked.Neighbor[fill[i]] = Neighbor[k];
                        linked.Weight[fill[i]++] = Weight[k];
                    }
                }
                foreach (var (a, b, weight) in links)
                {
                    linked.Neighbor[fill[a]] = b;
                    linked.Weight[fill[a]++] = weight;
                    linked.Neighbor[fill[b]] = a;
                    linked.Weight[fill[b]++] = weight;
                    linked.Degree[a] += weight;
                    linked.Degree[b] += weight;
                }
                return linked;
            }

            // Solves (diag + lambda * L) x = rhs by Jacobi-preconditioned conjugate gradients, one system per axis.
            internal Vector3[] Solve(float[] diag, float lambda, Vector3[] rhs, Vector3[] guess, int iterations = 800, float tolerance = 1e-5f)
            {
                int n = Count;
                var x = guess != null ? (Vector3[])guess.Clone() : new Vector3[n];
                var r = new Vector3[n];
                var z = new Vector3[n];
                var p = new Vector3[n];
                var q = new Vector3[n];
                var inverse = new float[n];
                for (int i = 0; i < n; i++)
                    inverse[i] = 1f / Mathf.Max(diag[i] + lambda * Degree[i], 1e-30f);

                Apply(x, q);
                double bx = 0, by = 0, bz = 0;
                for (int i = 0; i < n; i++)
                {
                    r[i] = rhs[i] - q[i];
                    z[i] = r[i] * inverse[i];
                    p[i] = z[i];
                    bx += rhs[i].x * rhs[i].x; by += rhs[i].y * rhs[i].y; bz += rhs[i].z * rhs[i].z;
                }
                double limit = tolerance * tolerance * Math.Max(bx + by + bz, 1e-30);
                Dot(r, z, out double rzx, out double rzy, out double rzz);
                for (int iteration = 0; iteration < iterations; iteration++)
                {
                    Apply(p, q);
                    Dot(p, q, out double px, out double py, out double pz);
                    float ax = px > 0 ? (float)(rzx / px) : 0, ay = py > 0 ? (float)(rzy / py) : 0, az = pz > 0 ? (float)(rzz / pz) : 0;
                    double residual = 0;
                    for (int i = 0; i < n; i++)
                    {
                        x[i] += new Vector3(ax * p[i].x, ay * p[i].y, az * p[i].z);
                        r[i] -= new Vector3(ax * q[i].x, ay * q[i].y, az * q[i].z);
                        residual += r[i].sqrMagnitude;
                        z[i] = r[i] * inverse[i];
                    }
                    if (residual < limit) break;
                    Dot(r, z, out double nx, out double ny, out double nz);
                    float gx = rzx > 0 ? (float)(nx / rzx) : 0, gy = rzy > 0 ? (float)(ny / rzy) : 0, gz = rzz > 0 ? (float)(nz / rzz) : 0;
                    for (int i = 0; i < n; i++)
                        p[i] = z[i] + new Vector3(gx * p[i].x, gy * p[i].y, gz * p[i].z);
                    (rzx, rzy, rzz) = (nx, ny, nz);
                }
                return x;

                void Apply(Vector3[] value, Vector3[] result)
                {
                    ForRange(n, (start, end) =>
                    {
                        for (int i = start; i < end; i++)
                        {
                            var sum = value[i] * (diag[i] + lambda * Degree[i]);
                            for (int k = Start[i]; k < Start[i + 1]; k++)
                                sum -= value[Neighbor[k]] * (lambda * Weight[k]);
                            result[i] = sum;
                        }
                    }, 2048);
                }
            }

            private static void Dot(Vector3[] a, Vector3[] b, out double x, out double y, out double z)
            {
                x = y = z = 0;
                for (int i = 0; i < a.Length; i++)
                {
                    x += a[i].x * b[i].x;
                    y += a[i].y * b[i].y;
                    z += a[i].z * b[i].z;
                }
            }
        }

        // Body motion blurred over the body surface at a ladder of radii. Cloth far from the skin samples a wider blur.
        internal sealed class BodyField
        {
            internal readonly float Millimeter;
            private static readonly float[] Radii = { 0, 2, 4, 8, 16, 32, 64, 128 };
            private readonly float[] scales;
            private readonly Vector3[][] deltas, normals;
            private readonly Vector3[] restNormals;

            internal BodyField(FitSource source)
            {
                var mesh = source.Mesh;
                var positions = source.Positions;
                var bounds = new Bounds(positions[0], Vector3.zero);
                foreach (var point in positions) bounds.Encapsulate(point);
                Millimeter = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) / 1400f;

                var weld = SeamPartners(mesh, positions);
                var node = new int[positions.Length];
                int count = 0;
                for (int i = 0; i < node.Length; i++) node[i] = weld[i] == i ? count++ : -1;
                for (int i = 0; i < node.Length; i++) node[i] = node[weld[i]];
                var graph = Graph.Build(mesh, positions, node, count);

                var compact = new Vector3[count];
                for (int i = 0; i < positions.Length; i++)
                    if (weld[i] == i) compact[node[i]] = source.Deltas[i];
                var rhs = new Vector3[count];
                for (int i = 0; i < count; i++) rhs[i] = compact[i] * graph.Mass[i];

                scales = new float[Radii.Length];
                deltas = new Vector3[Radii.Length][];
                normals = new Vector3[Radii.Length][];
                restNormals = source.RestNormals;
                deltas[0] = source.Deltas;
                normals[0] = source.FittedNormals;
                var guess = compact;
                for (int level = 1; level < Radii.Length; level++)
                {
                    // One implicit diffusion step of the given radius: (M + r^2 L) x = M d.
                    scales[level] = Radii[level] * Millimeter;
                    var solved = graph.Solve(graph.Mass, scales[level] * scales[level], rhs, guess, 1500);
                    guess = solved;
                    var expanded = new Vector3[positions.Length];
                    var moved = new Vector3[positions.Length];
                    for (int i = 0; i < positions.Length; i++)
                    {
                        expanded[i] = solved[node[i]];
                        moved[i] = positions[i] + expanded[i];
                    }
                    deltas[level] = expanded;
                    normals[level] = VertexNormals(mesh, moved);
                }
            }

            // Motion at a point of a body face blurred over the given radius, and the turn of the blurred surface there.
            internal (Vector3 Delta, Quaternion Turn) Sample(TriangleSurface.Triangle face, Vector3 weights, float radius)
            {
                int level = 0;
                float t = 0;
                if (radius >= scales[^1]) { level = scales.Length - 2; t = 1; }
                else if (radius > 0)
                {
                    while (scales[level + 1] <= radius) level++;
                    t = (radius - scales[level]) / (scales[level + 1] - scales[level]);
                }
                int next = Mathf.Min(level + 1, scales.Length - 1);
                var delta = Vector3.Lerp(At(deltas[level]), At(deltas[next]), t);
                var rest = At(restNormals).normalized;
                var moved = Vector3.Lerp(At(normals[level]).normalized, At(normals[next]).normalized, t).normalized;
                var turn = rest == Vector3.zero || moved == Vector3.zero ? Quaternion.identity : Quaternion.FromToRotation(rest, moved);
                return (delta, turn);

                Vector3 At(Vector3[] values) => values[face.A] * weights.x + values[face.B] * weights.y + values[face.C] * weights.z;
            }
        }

        // The blurred body field depends only on the body and its motion, so fits of several outfits share it.
        private static readonly List<(Mesh Mesh, Vector3[] Positions, Vector3[] Deltas, BodyField Field)> fieldCache = new();

        private static BodyField FieldFor(FitSource body)
        {
            lock (fieldCache)
            {
                foreach (var entry in fieldCache)
                    if (entry.Mesh == body.Mesh && Same(entry.Positions, body.Positions) && Same(entry.Deltas, body.Deltas))
                        return entry.Field;
            }
            var field = new BodyField(body);
            lock (fieldCache)
            {
                if (fieldCache.Count >= 6) fieldCache.RemoveAt(0);
                fieldCache.Add((body.Mesh, (Vector3[])body.Positions.Clone(), (Vector3[])body.Deltas.Clone(), field));
            }
            return field;

            static bool Same(Vector3[] a, Vector3[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != b[i]) return false;
                return true;
            }
        }

        // Ties cloth points that lie on other cloth, so the solve moves them together: another piece, like a button, or
        // another layer of the same piece, like overlapping front panels or a pocket flap. A layer of the same piece is a
        // point straight above or below along the surface normal that cannot be reached along the cloth without leaving
        // the small ball the link reaches over; points nearby on one surface are already tied by the surface itself.
        private static Graph LinkLayers(Graph graph, Mesh outfit, int[] partners, int[] node, Vector3[] points, float mm)
        {
            int count = points.Length;
            var normals = new Vector3[count];
            var triangles = outfit.triangles;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = node[triangles[t]], b = node[triangles[t + 1]], c = node[triangles[t + 2]];
                var normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                normals[a] += normal; normals[b] += normal; normals[c] += normal;
            }
            for (int n = 0; n < count; n++) normals[n] = normals[n].normalized;
            var vertexIslands = FindIslands(outfit, partners, out _);
            var islands = new int[count];
            for (int i = 0; i < node.Length; i++) islands[node[i]] = vertexIslands[i];

            float sigma = SolverTuning.LayerReach * mm, reach = 3 * sigma;
            var cells = new Dictionary<Vector3Int, List<int>>();
            for (int n = 0; n < count; n++)
            {
                var key = Vector3Int.FloorToInt(points[n] / reach);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                list.Add(n);
            }

            // inBall[j] == n: j lies within reach of n. connected[j] == n: j is also reachable from n inside that ball.
            var inBall = new int[count];
            var connected = new int[count];
            for (int n = 0; n < count; n++) inBall[n] = connected[n] = -1;
            var ball = new List<int>();
            var stack = new Stack<int>();
            var links = new List<(int A, int B, float Weight)>();
            var linked = new HashSet<long>();
            var nearest = new List<(float Distance, int Node)>();
            for (int n = 0; n < count; n++)
            {
                ball.Clear();
                var key = Vector3Int.FloorToInt(points[n] / reach);
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    if (!cells.TryGetValue(key + new Vector3Int(x, y, z), out var list)) continue;
                    foreach (int j in list)
                        if ((points[j] - points[n]).sqrMagnitude <= reach * reach)
                        {
                            inBall[j] = n;
                            ball.Add(j);
                        }
                }

                connected[n] = n;
                stack.Push(n);
                while (stack.Count > 0)
                {
                    int current = stack.Pop();
                    for (int k = graph.Start[current]; k < graph.Start[current + 1]; k++)
                    {
                        int next = graph.Neighbor[k];
                        if (inBall[next] != n || connected[next] == n) continue;
                        connected[next] = n;
                        stack.Push(next);
                    }
                }

                // Only the closest few per point: on finely meshed stacked layers the ball holds hundreds, which would
                // slow the solve without tying the layers any better.
                nearest.Clear();
                foreach (int j in ball)
                {
                    if (j == n) continue;
                    var offset = points[j] - points[n];
                    float distance = offset.magnitude;
                    // Points at the same place that the seam weld left apart, like the two lips of a pocket slit that
                    // folds back on itself, are always tied, and much harder, since any gap between them shows.
                    if (distance < mm * .01f)
                    {
                        if (linked.Add(Math.Min(n, j) * (long)count + Math.Max(n, j)))
                            links.Add((n, j, SolverTuning.LayerLink * 16));
                        continue;
                    }
                    if (connected[j] == n) continue;
                    if (islands[n] != islands[j] ||
                        Mathf.Abs(Vector3.Dot(offset, normals[n])) > .7f * distance ||
                        Mathf.Abs(Vector3.Dot(offset, normals[j])) > .7f * distance)
                        nearest.Add((distance, j));
                }
                nearest.Sort((p, q) => p.Distance.CompareTo(q.Distance));
                for (int i = 0; i < Mathf.Min(nearest.Count, 4); i++)
                {
                    var (distance, j) = nearest[i];
                    if (linked.Add(Math.Min(n, j) * (long)count + Math.Max(n, j)))
                        links.Add((n, j, SolverTuning.LayerLink * Mathf.Exp(-distance * distance / (2 * sigma * sigma))));
                }
            }
            return links.Count > 0 ? graph.WithLinks(links) : graph;
        }

        // Ties each open-edge point to its neighbors along the edge and to the next ones beyond, so a hem keeps a smooth
        // line where the body under it moves unevenly.
        private static Graph StiffenHems(Graph graph, Mesh outfit, int[] node, float stiffness)
        {
            var uses = new Dictionary<(int, int), int>();
            var triangles = outfit.triangles;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = node[triangles[t + k]], b = node[triangles[t + (k + 1) % 3]];
                    if (a == b) continue;
                    var edge = a < b ? (a, b) : (b, a);
                    uses.TryGetValue(edge, out int n);
                    uses[edge] = n + 1;
                }
            var along = new Dictionary<int, List<int>>();
            var links = new List<(int A, int B, float Weight)>();
            foreach (var (edge, n) in uses)
            {
                if (n != 1) continue;
                links.Add((edge.Item1, edge.Item2, stiffness));
                if (!along.TryGetValue(edge.Item1, out var first)) along[edge.Item1] = first = new List<int>();
                if (!along.TryGetValue(edge.Item2, out var second)) along[edge.Item2] = second = new List<int>();
                first.Add(edge.Item2);
                second.Add(edge.Item1);
            }
            foreach (var (_, next) in along)
                if (next.Count == 2)
                    links.Add((next[0], next[1], stiffness * .5f));
            return links.Count > 0 ? graph.WithLinks(links) : graph;
        }

        // The Fabric transfer. Each cloth vertex takes the body motion at its foot point, blurred by its distance from
        // the skin; loose cloth rises less than the body under it; one global solve spreads the targets over the fabric
        // with a stiffness that is the same on dense and sparse meshes; runs that bridge a hollow follow their ends; and
        // cloth that would end inside the moved body is pinned outside it, snug cloth that would stand off it is drawn
        // back, and both are solved again.
        private static Vector3[] FitField(FitSource body, Mesh outfit, Vector3[] vertices, Matrix4x4 outfitToBody, out string warning,
            bool allowStationary, int[] weld)
        {
            var field = body.Smoothed ??= FieldFor(body);
            float mm = field.Millimeter;
            var partners = weld ?? SeamPartners(outfit, vertices);
            var hints = NeighborMotionHints(outfit, vertices, outfitToBody, body, partners, out var matches);

            var node = new int[vertices.Length];
            int count = 0;
            for (int i = 0; i < node.Length; i++) node[i] = partners[i] == i ? count++ : -1;
            for (int i = 0; i < node.Length; i++) node[i] = node[partners[i]];
            var all = new Vector3[vertices.Length];
            for (int i = 0; i < all.Length; i++) all[i] = outfitToBody.MultiplyPoint3x4(vertices[i]);

            var points = new Vector3[count];
            var target = new Vector3[count];
            var rigid = new Vector3[count];
            var confidence = new float[count];
            var restGap = new float[count];
            var restDistance = new float[count];
            var judged = new bool[count];
            var found = new bool[count];
            var up = body.Up.sqrMagnitude > 0 ? body.Up.normalized : Vector3.up;
            int matched = 0;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (partners[i] != i) continue;
                int n = node[i];
                points[n] = all[i];
                var (isMatched, face, weights, offset) = matches[i];
                if (!isMatched)
                {
                    // Cloth away from the moving region stays put. Cloth inside it with no body nearby is left to its neighbors.
                    if (!body.QueryRegion.Contains(points[n])) confidence[n] = 1;
                    continue;
                }
                // Near a tie between surfaces, prefer the face whose motion agrees with the neighboring cloth.
                if (hints[i].Count >= 2)
                {
                    var hint = hints[i].Sum / hints[i].Count;
                    var local = body.Deltas[face.A] * weights.x + body.Deltas[face.B] * weights.y + body.Deltas[face.C] * weights.z;
                    float variance = Mathf.Max(0, hints[i].Squares / hints[i].Count - hint.sqrMagnitude);
                    if ((local - hint).sqrMagnitude > Mathf.Max(variance * 4, body.Peak * body.Peak * .04f))
                    {
                        float range = Mathf.Min(body.Radius, offset.magnitude + body.Radius * .08f);
                        if (body.OriginalSurface.FindClosest(points[n], range, out var better, out var betterWeights, out var betterOffset,
                            body.Deltas, hint, hints[i].Normal.normalized))
                            (face, weights, offset) = (better, betterWeights, betterOffset);
                    }
                }
                matched++;
                float gap = offset.magnitude / mm;
                var (delta, turn) = field.Sample(face, weights, SolverTuning.SigmaPerGap * gap * mm);
                var bodyNormal = body.OriginalSurface.Normal(face);
                restGap[n] = Vector3.Dot(offset, bodyNormal);
                restDistance[n] = offset.magnitude;
                judged[n] = restGap[n] >= 0;
                found[n] = true;
                float falloff = gap / Mathf.Max(SolverTuning.ConfidenceGap, 1e-3f);
                confidence[n] = SolverTuning.ConfidenceFloor + (1 - SolverTuning.ConfidenceFloor) * Mathf.Exp(-falloff * falloff);

                // Fabric keeps its own direction rather than turning its offset with the skin. Small rigid parts do turn
                // with the surface they sit on; they are handled after the solve.
                target[n] = delta;
                rigid[n] = delta + (turn * offset - offset);

                // Loose fabric hangs: where the body rises under it, it rises less, fading with the gap. Cloth resting on
                // a surface that faces up is carried by it instead. Collision still lifts any cloth the body pushes into.
                float lift = Vector3.Dot(delta, up);
                if (SolverTuning.Gravity > 0 && lift > 0)
                {
                    float rise = Mathf.Exp(-Mathf.Max(restGap[n], 0) / (SolverTuning.Gravity * mm));
                    float hanging = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.4f, .8f, Vector3.Dot(bodyNormal, up)));
                    target[n] -= up * (lift * (1 - rise) * hanging);
                }
            }
            if (matched == 0 && !allowStationary)
                throw new InvalidOperationException("No outfit vertices matched the deforming body surface. Check the outfit fit, rest pose, and scale.");

            var graph = Graph.Build(outfit, all, node, count);
            if (SolverTuning.TearGuard > 0)
            {
                // Judged on the targets as matched, before any is lowered, so the order of vertices does not matter.
                var guarded = (float[])confidence.Clone();
                for (int n = 0; n < count; n++)
                {
                    if (!found[n]) continue;
                    float worst = 0;
                    for (int k = graph.Start[n]; k < graph.Start[n + 1]; k++)
                    {
                        int j = graph.Neighbor[k];
                        if (!found[j]) continue;
                        float rest = (points[j] - points[n]).magnitude;
                        if (rest < mm * .05f) continue;
                        float moved = (points[j] + target[j] - points[n] - target[n]).magnitude;
                        worst = Mathf.Max(worst, Mathf.Abs(moved / rest - 1));
                    }
                    float excess = worst / SolverTuning.TearGuard;
                    if (excess > 1) guarded[n] = confidence[n] / (excess * excess);
                }
                confidence = guarded;
            }
            var solver = SolverTuning.LayerLink > 0 ? LinkLayers(graph, outfit, partners, node, points, mm) : graph;
            if (SolverTuning.HemStiffness > 0) solver = StiffenHems(solver, outfit, node, SolverTuning.HemStiffness);
            float lambda = SolverTuning.Smoothing * mm * SolverTuning.Smoothing * mm;
            var diag = new float[count];
            var rhs = new Vector3[count];
            var contacts = new Dictionary<int, Vector3>();
            var clingTarget = new Vector3[count];
            var clingWeight = new float[count];
            var spanTarget = new Vector3[count];
            var spanWeight = new float[count];
            Assemble();
            var motion = solver.Solve(diag, lambda, rhs, target, SolverTuning.Iterations);

            if (SolverTuning.Spans > 0)
            {
                // A straight run of fabric across a hollow, like a strap over a valley, is carried by its two ends rather
                // than by the body under its middle. Only a run whose middle stands further off the body than its ends
                // counts, so fabric that follows the surface, like a shirt down a torso, keeps following it.
                var neighbors = new List<(int Index, float Weight, Vector3 Direction)>[count];
                var proximity = new float[count];
                for (int n = 0; n < count; n++)
                {
                    proximity[n] = found[n] ? 1 : 0;
                    if (graph.Start[n + 1] == graph.Start[n]) continue;
                    neighbors[n] = new List<(int, float, Vector3)>();
                    for (int k = graph.Start[n]; k < graph.Start[n + 1]; k++)
                    {
                        int j = graph.Neighbor[k];
                        neighbors[n].Add((j, graph.Weight[k], (points[j] - points[n]).normalized));
                    }
                }
                var spans = FindStraightSpans(points, neighbors, proximity, body.Peak);
                for (int pass = 0; pass < 3; pass++)
                {
                    int carried = 0;
                    for (int n = 0; n < count; n++)
                    {
                        var span = spans[n];
                        float ends = Mathf.Max(restGap[span.A], restGap[span.B]);
                        float hollow = Mathf.Clamp01((restGap[n] - ends) / (SolverTuning.SpanHollow * mm));
                        float weight = span.Strength * (1 - confidence[n]) * hollow * SolverTuning.Spans;
                        if (weight <= 0) continue;
                        spanTarget[n] = Vector3.Lerp(motion[span.A], motion[span.B], span.T);
                        spanWeight[n] = weight;
                        carried++;
                    }
                    if (carried == 0) break;
                    Assemble();
                    motion = solver.Solve(diag, lambda, rhs, motion, SolverTuning.Iterations);
                }
            }

            var surface = body.FittedSurface;
            float clearance = SolverTuning.Clearance * mm;
            for (int pass = 0; pass < SolverTuning.CollisionPasses; pass++)
            {
                int added = 0;
                for (int n = 0; n < count; n++)
                {
                    if (!judged[n]) continue;
                    var point = points[n] + motion[n];
                    if (!surface.FindClosest(point, body.Radius, out var face, out _, out var offset)) continue;
                    var normal = surface.Normal(face);
                    float gap = Vector3.Dot(offset, normal);
                    if (SolverTuning.Cling > 0 && gap > 0)
                    {
                        // Other skin may have left the cloth, as the bust does above a belt on the ribs, so the distance to
                        // the skin that is nearest now counts too.
                        float before = Mathf.Max(restDistance[n],
                            Mathf.Abs(Vector3.Dot(body.OriginalSurface.Normal(face), points[n] - body.Positions[face.A])));
                        float distance = offset.magnitude;
                        float excess = distance - before - SolverTuning.ClingSlack * mm;
                        if (excess > 0)
                        {
                            float snug = restDistance[n] / (SolverTuning.ClingGap * mm);
                            clingWeight[n] = SolverTuning.Cling * Mathf.Exp(-snug * snug);
                            clingTarget[n] = motion[n] - offset * (excess / distance);
                            if (excess > mm * .1f && clingWeight[n] > .05f) added++;
                        }
                    }
                    float required = Mathf.Min(restGap[n], clearance);
                    if (gap >= required - mm * .05f) continue;
                    contacts[n] = motion[n] + normal * Mathf.Min(required - gap, body.Peak);
                    added++;
                }
                if (added == 0) break;
                Assemble();
                motion = solver.Solve(diag, lambda, rhs, motion, SolverTuning.Iterations);
            }

            var bodyToOutfit = outfitToBody.inverse;
            var deltas = new Vector3[vertices.Length];
            for (int i = 0; i < deltas.Length; i++)
                deltas[i] = bodyToOutfit.MultiplyVector(motion[node[i]]);

            // Small closed parts take the rigid motion that best fits their surface-turning targets, because the fabric
            // solve resists rotation inside a part that small. Each keeps the position the solve gave it.
            var islands = FindIslands(outfit, partners, out var closed);
            var rigidDeltas = new Vector3[vertices.Length];
            for (int i = 0; i < rigidDeltas.Length; i++)
                rigidDeltas[i] = bodyToOutfit.MultiplyVector(found[node[i]] ? rigid[node[i]] : motion[node[i]]);
            var adjusted = new HashSet<int>();
            int compactDetails = PreserveCompactDetails(vertices, rigidDeltas, islands, closed, outfitToBody, body.Extent, adjusted);
            if (adjusted.Count > 0)
            {
                var shift = new Dictionary<int, (Vector3 Sum, int Count)>();
                for (int i = 0; i < deltas.Length; i++)
                {
                    if (!adjusted.Contains(islands[i])) continue;
                    shift.TryGetValue(islands[i], out var s);
                    shift[islands[i]] = (s.Sum + deltas[i] - rigidDeltas[i], s.Count + 1);
                }
                for (int i = 0; i < deltas.Length; i++)
                    if (shift.TryGetValue(islands[i], out var s))
                        deltas[i] = rigidDeltas[i] + s.Sum / s.Count;
            }
            warning = $"Matched {matched} positions to the body. Held {contacts.Count} clear of it. Check the fit at 50 and 100.";
            if (compactDetails > 0)
                warning += $" Kept {compactDetails} small details intact.";
            return deltas;

            void Assemble()
            {
                for (int n = 0; n < count; n++)
                {
                    float m = graph.Mass[n];
                    diag[n] = m * (confidence[n] + 1e-4f + spanWeight[n] + clingWeight[n]);
                    rhs[n] = target[n] * (m * confidence[n]) + spanTarget[n] * (m * spanWeight[n]) + clingTarget[n] * (m * clingWeight[n]);
                    if (contacts.TryGetValue(n, out var pinned))
                    {
                        diag[n] += m * SolverTuning.ContactWeight;
                        rhs[n] += pinned * (m * SolverTuning.ContactWeight);
                    }
                }
            }
        }
    }
}
