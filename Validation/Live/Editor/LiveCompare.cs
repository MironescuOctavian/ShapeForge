using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using ShapeForge.Drape;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ShapeForge.Live
{
    // Development only. Loads a body and a garment from the open scene, transfers a body shape to the garment, scores it
    // against the shape the creator authored on the garment, and renders both side by side. Nothing in the scene or the
    // project is changed: preview objects are temporary and never saved.
    public static class LiveCompare
    {
        public sealed class Case
        {
            public string Name;
            public Transform Avatar, Body;
            public Vector3[] BodyRest, BodyDelta;
            public int[] BodyTriangles;
            public Vector3[] GarmentRest, Authored;
            public int[] GarmentTriangles;
            // One millimeter in body units.
            public float Millimeter;
            public Vector3[] Generated;
            public string Summary;
        }

        static readonly Dictionary<string, Case> cases = new();

        // Solvers by name. Each returns the garment's motion in body space.
        public static readonly Dictionary<string, Func<DrapeInput, (Vector3[] motion, string summary)>> Solvers = new()
        {
            ["drape"] = input =>
            {
                var motion = DrapeSolver.Solve(input, null, out var report);
                return (motion, report.Summary);
            },
            ["wrap"] = input =>
            {
                var motion = WrapSolver.Solve(input, Wrap, out var report);
                return (motion, report.Summary);
            },
        };

        // Settings the "wrap" solver runs with; change them between runs to compare.
        public static WrapSettings Wrap = new();

        static Transform FindRoot(string name)
        {
            for (int s = 0; s < SceneManager.sceneCount; s++)
                if (SceneManager.GetSceneAt(s).isLoaded)
                foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                    if (root.name == name)
                        return root.transform;
            throw new ArgumentException($"No root object named {name} in the open scenes.");
        }

        static SkinnedMeshRenderer FindRenderer(Transform root, string name)
        {
            foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r.name == name && r.sharedMesh != null)
                    return r;
            throw new ArgumentException($"No skinned mesh named {name} under {root.name}.");
        }

        static int[] Triangles(Mesh mesh)
        {
            var all = new List<int>();
            for (int part = 0; part < mesh.subMeshCount; part++)
                if (mesh.GetTopology(part) == MeshTopology.Triangles)
                    all.AddRange(mesh.GetTriangles(part));
            return all.ToArray();
        }

        static Vector3[] Frame(Mesh mesh, string shape)
        {
            int index = mesh.GetBlendShapeIndex(shape);
            if (index < 0)
                return null;
            var delta = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(index, mesh.GetBlendShapeFrameCount(index) - 1, delta, null, null);
            return delta;
        }

        // Loads one garment. The body is the renderer named body under the same avatar root.
        public static string Load(string avatar, string garment, string shape, string body = "Milltina_body")
        {
            var root = FindRoot(avatar);
            var b = FindRenderer(root, body);
            var g = FindRenderer(root, garment);
            var bodyDelta = Frame(b.sharedMesh, shape) ?? throw new ArgumentException($"{body} has no shape {shape}.");
            var authored = Frame(g.sharedMesh, shape);
            var toBody = MeshToBody(b, g);
            var c = new Case
            {
                Name = $"{avatar}/{garment}",
                Avatar = root,
                Body = b.transform,
                BodyRest = b.sharedMesh.vertices,
                BodyDelta = bodyDelta,
                BodyTriangles = Triangles(b.sharedMesh),
                GarmentRest = Array.ConvertAll(g.sharedMesh.vertices, toBody.MultiplyPoint3x4),
                GarmentTriangles = Triangles(g.sharedMesh),
                Authored = authored == null ? null : Array.ConvertAll(authored, toBody.MultiplyVector),
            };
            var bounds = new Bounds(c.BodyRest[0], Vector3.zero);
            foreach (var p in c.BodyRest) bounds.Encapsulate(p);
            c.Millimeter = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) > 20 ? .1f : .001f;
            cases[garment] = c;
            return $"{c.Name}: {c.GarmentRest.Length} vertices, creator shape {(authored != null ? "present" : "missing")}.";
        }

        // The same bind-pose mapping ShapeForge uses, so outfits whose object is scaled while their bones put them in
        // place land on the body.
        public static Matrix4x4 MeshToBody(SkinnedMeshRenderer body, SkinnedMeshRenderer piece)
        {
            var (bone, pieceToWorld) = MeshToWorld(piece, null);
            var (_, bodyToWorld) = MeshToWorld(body, bone ? bone.name : null);
            return bodyToWorld.inverse * pieceToWorld;
        }

        static (Transform Bone, Matrix4x4 ToWorld) MeshToWorld(SkinnedMeshRenderer renderer, string boneName)
        {
            var mesh = renderer.sharedMesh;
            var bones = renderer.bones;
            var bindposes = mesh.bindposes;
            if (bindposes.Length == 0 || bindposes.Length != bones.Length) return (null, renderer.transform.localToWorldMatrix);
            int chosen = -1;
            if (boneName != null)
                for (int i = 0; i < bones.Length && chosen < 0; i++)
                    if (bones[i] && bones[i].name == boneName) chosen = i;
            if (chosen < 0)
            {
                var total = new float[bones.Length];
                foreach (var w in mesh.boneWeights)
                {
                    total[w.boneIndex0] += w.weight0; total[w.boneIndex1] += w.weight1;
                    total[w.boneIndex2] += w.weight2; total[w.boneIndex3] += w.weight3;
                }
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] && total[i] > 0 && (chosen < 0 || total[i] > total[chosen])) chosen = i;
            }
            return chosen < 0 ? (null, renderer.transform.localToWorldMatrix) : (bones[chosen], bones[chosen].localToWorldMatrix * bindposes[chosen]);
        }

        // The wider set: the six reference garments plus the outfits added to the testing avatar with their own shapes.
        public static string LoadWide(string s = "(No bra)Breasts_Small")
        {
            LoadReference(s);
            const string testing = "Milltina Octa TESTING";
            foreach (var garment in new[] { "TopTierTank_TankTop2", "9.T-Shirt", "Sweater_Suit", "Shuwa_Fuwa_Shirts_Sleeveless",
                         "Shuwa_Fuwa_Shirts_Wedge", "ID Strap", "Body Cross Ornament", "Pin", "TopTierTank_Hearts", "NP_bandaid_top" })
                Load(testing, garment, s);
            // Tight pieces without a creator shape, for edge stretch only.
            foreach (var garment in new[] { "Leotard", "Bikini", "Belt Chest" })
                Load(testing, garment, s);
            return $"{cases.Count} garments loaded.";
        }

        // Motions from the last Sweep, by "variant|garment", in body space.
        public static readonly Dictionary<string, Vector3[]> Results = new();

        // Runs ShapeForge's own pipeline on every loaded garment for each variant and returns a table: accuracy against
        // the creator's shape where there is one, the 99th-percentile edge stretch, edge waviness, how much cloth lifts off the
        // skin, and unwelded points split over 2 mm.
        // Variants are separated by ';' and read "Method" or "Method:Field=value,Type.Field=value", where a bare field
        // belongs to SolverTuning. Every changed field is restored afterwards.
        public static string Sweep(string variants, string shape = "(No bra)Breasts_Small", string only = null)
        {
            Type Find(string name)
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (assembly.GetType("ShapeForge." + name) is { } type) return type;
                throw new ArgumentException($"No type ShapeForge.{name}.");
            }
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var fitType = Find("LayerFit");
            var methodType = Find("TransferMethod");
            var referenceType = Find("BodyReference");
            var saved = new List<(System.Reflection.FieldInfo Field, object Value)>();
            var text = new StringBuilder();
            var rows = new Dictionary<string, StringBuilder>();
            var copies = new Dictionary<string, Mesh>();
            Results.Clear();
            try
            {
                foreach (var variant in variants.Split(';'))
                {
                    foreach (var (field, value) in saved) field.SetValue(null, value);
                    var parts = variant.Split(':');
                    var method = Enum.Parse(methodType, parts[0].Trim());
                    if (parts.Length > 1)
                        foreach (var setting in parts[1].Split(','))
                        {
                            var pair = setting.Split('=');
                            var path = pair[0].Trim();
                            var type = Find(path.Contains(".") ? path.Substring(0, path.IndexOf('.')) : "SolverTuning");
                            var field = type.GetField(path.Substring(path.IndexOf('.') + 1), any | System.Reflection.BindingFlags.Static)
                                ?? throw new ArgumentException($"No field {path}.");
                            if (!saved.Exists(x => x.Field == field)) saved.Add((field, field.GetValue(null)));
                            field.SetValue(null, Convert.ChangeType(pair[1].Trim(), field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                        }
                    double accuracy = 0;
                    int scored = 0;
                    float worstTear = 0;
                    var watch = Stopwatch.StartNew();
                    foreach (var pair in cases)
                    {
                        if (only != null && Array.IndexOf(only.Split(','), pair.Key) < 0) continue;
                        var c = pair.Value;
                        var g = FindRenderer(c.Avatar, pair.Key);
                        var body = c.Body.GetComponent<SkinnedMeshRenderer>();
                        var original = g.sharedMesh;
                        if (!copies.TryGetValue(pair.Key, out var copy))
                        {
                            // A copy without the creator's shape, so the pipeline generates it fresh.
                            copies[pair.Key] = copy = UnityEngine.Object.Instantiate(original);
                            copy.ClearBlendShapes();
                            var dv = new Vector3[original.vertexCount];
                            var dn = new Vector3[original.vertexCount];
                            var dt = new Vector3[original.vertexCount];
                            for (int b = 0; b < original.blendShapeCount; b++)
                            {
                                if (original.GetBlendShapeName(b) == shape) continue;
                                for (int f = 0; f < original.GetBlendShapeFrameCount(b); f++)
                                {
                                    original.GetBlendShapeFrameVertices(b, f, dv, dn, dt);
                                    copy.AddBlendShapeFrame(original.GetBlendShapeName(b), original.GetBlendShapeFrameWeight(b, f), dv, dn, dt);
                                }
                            }
                        }
                        var weights = new float[original.blendShapeCount];
                        for (int i = 0; i < weights.Length; i++) weights[i] = g.GetBlendShapeWeight(i);
                        Vector3[] motion;
                        try
                        {
                            g.sharedMesh = copy;
                            var fit = Activator.CreateInstance(fitType, any | System.Reflection.BindingFlags.Instance, null,
                                new object[] { body, new[] { g }, shape, method, Enum.Parse(referenceType, "Neutral"), null }, null);
                            var mesh = (Mesh)fitType.GetMethod("Build", any | System.Reflection.BindingFlags.Instance)
                                .Invoke(fit, new object[] { g, null, null, false, null });
                            motion = Frame(mesh, shape);
                            UnityEngine.Object.DestroyImmediate(mesh);
                        }
                        finally
                        {
                            g.sharedMesh = original;
                            for (int i = 0; i < weights.Length; i++) g.SetBlendShapeWeight(i, weights[i]);
                        }
                        var toBody = MeshToBody(body, g);
                        motion = Array.ConvertAll(motion, toBody.MultiplyVector);
                        Results[variant + "|" + pair.Key] = motion;
                        c.Generated = motion;

                        if (!rows.TryGetValue(pair.Key, out var row)) rows[pair.Key] = row = new StringBuilder(pair.Key + (c.Authored != null ? $" (creator {LiftText(c, c.Authored)})" : ""));
                        float tear = Tear(c, motion), split = Splits(c, motion), wave = Wave(c, motion);
                        worstTear = Mathf.Max(worstTear, tear);
                        if (c.Authored != null)
                        {
                            double error = 0, total = 0;
                            for (int i = 0; i < c.Authored.Length; i++)
                            {
                                error += (motion[i] - c.Authored[i]).magnitude;
                                total += c.Authored[i].magnitude;
                            }
                            double score = 100 * (1 - error / total);
                            accuracy += score;
                            scored++;
                            row.Append($" | {score:F1}%");
                        }
                        else row.Append(" | -");
                        row.Append($" t{tear:F2} w{wave:F1} {LiftText(c, motion)}");
                        if (split > 0) row.Append($" s{split:F0}");
                    }
                    text.AppendLine($"{variant}: average {(scored > 0 ? accuracy / scored : 0):F1}% over {scored}, worst stretch {worstTear:F2}, {watch.ElapsedMilliseconds} ms");
                }
            }
            finally
            {
                foreach (var (field, value) in saved) field.SetValue(null, value);
                foreach (var copy in copies.Values) UnityEngine.Object.DestroyImmediate(copy);
            }
            foreach (var row in rows.Values) text.AppendLine(row.ToString());
            return text.ToString();
        }

        // Cloth points outside the body at rest that end inside the shaped body, by generalized winding number, counted
        // only near the part of the body that moves. Returns the count and the deepest one in mm.
        public static (int Count, float Depth) Inside(Case c, Vector3[] motion)
        {
            var moved = new Vector3[c.BodyRest.Length];
            Bounds region = default;
            bool any = false;
            for (int i = 0; i < moved.Length; i++)
            {
                moved[i] = c.BodyRest[i] + c.BodyDelta[i];
                if (c.BodyDelta[i].magnitude < c.Millimeter * .5f) continue;
                if (!any) { region = new Bounds(c.BodyRest[i], Vector3.zero); any = true; }
                region.Encapsulate(c.BodyRest[i]);
                region.Encapsulate(moved[i]);
            }
            if (!any) return (0, 0);
            region.Expand(c.Millimeter * 40);
            var t = c.BodyTriangles;
            float Winding(Vector3[] v, Vector3 q)
            {
                double sum = 0;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    var a = v[t[i]] - q; var b = v[t[i + 1]] - q; var d = v[t[i + 2]] - q;
                    float la = a.magnitude, lb = b.magnitude, ld = d.magnitude;
                    float det = Vector3.Dot(a, Vector3.Cross(b, d));
                    float div = la * lb * ld + Vector3.Dot(a, b) * ld + Vector3.Dot(b, d) * la + Vector3.Dot(d, a) * lb;
                    sum += Math.Atan2(det, div);
                }
                return (float)(sum / (2 * Math.PI));
            }
            int count = 0;
            float depth = 0;
            for (int i = 0; i < c.GarmentRest.Length; i++)
            {
                var end = c.GarmentRest[i] + motion[i];
                if (!region.Contains(end)) continue;
                if (Winding(moved, end) < .5f || Winding(c.BodyRest, c.GarmentRest[i]) >= .5f) continue;
                count++;
                float nearest = float.MaxValue;
                foreach (var p in moved) nearest = Mathf.Min(nearest, (p - end).sqrMagnitude);
                depth = Mathf.Max(depth, Mathf.Sqrt(nearest) / c.Millimeter);
            }
            return (count, depth);
        }

        // How far each moving garment point lifts off the skin, in mm beyond where it rested, by the rule of the Edit Fit
        // heatmap: one and a half times its distance at rest is free, and so is a gap left by other skin moving away.
        public static float[] Lift(Case c, Vector3[] motion)
        {
            var shaped = Add(c.BodyRest, c.BodyDelta);
            var rest = new FaceGrid(c.BodyRest, c.BodyTriangles, c.Millimeter * 8);
            var moved = new FaceGrid(shaped, c.BodyTriangles, c.Millimeter * 8);
            var lift = new float[motion.Length];
            float reach = c.Millimeter * 40;
            System.Threading.Tasks.Parallel.For(0, motion.Length, i =>
            {
                if (motion[i].magnitude < c.Millimeter * .5f) return;
                var p = c.GarmentRest[i];
                if (!rest.Closest(p, reach, out _, out var before)) return;
                float far = reach;
                float free = (p - before).magnitude * 1.5f;
                if (moved.Closest(p + motion[i], reach, out int face, out var after))
                {
                    far = (p + motion[i] - after).magnitude;
                    int a = c.BodyTriangles[face], b = c.BodyTriangles[face + 1], d = c.BodyTriangles[face + 2];
                    var normal = Vector3.Cross(c.BodyRest[b] - c.BodyRest[a], c.BodyRest[d] - c.BodyRest[a]);
                    normal /= Mathf.Max(normal.magnitude, 1e-30f);
                    free = Mathf.Max(free, Mathf.Abs(Vector3.Dot(normal, p - c.BodyRest[a])) * 1.5f);
                    var side = Vector3.Cross(shaped[b] - shaped[a], shaped[d] - shaped[a]);
                    if (Vector3.Dot(side, p + motion[i] - after) < 0) return;
                }
                lift[i] = Mathf.Max(0, far - free) / c.Millimeter;
            });
            return lift;
        }

        // The share of moving points that lift more than 2 mm, in percent, and the 99th percentile in mm.
        static string LiftText(Case c, Vector3[] motion)
        {
            var lift = new List<float>();
            var all = Lift(c, motion);
            for (int i = 0; i < all.Length; i++)
                if (motion[i].magnitude >= c.Millimeter * .5f) lift.Add(all[i]);
            if (lift.Count == 0) return "f0";
            lift.Sort();
            return $"f{100f * lift.FindAll(x => x > 2).Count / lift.Count:F0}%/{lift[(int)(lift.Count * .99f)]:F1}";
        }

        private sealed class FaceGrid
        {
            private readonly Dictionary<(int, int, int), List<int>> cells = new();
            private readonly Vector3[] points;
            private readonly int[] triangles;
            private readonly float cell;

            public FaceGrid(Vector3[] points, int[] triangles, float cell)
            {
                (this.points, this.triangles, this.cell) = (points, triangles, cell);
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    var b = new Bounds(points[triangles[t]], Vector3.zero);
                    b.Encapsulate(points[triangles[t + 1]]);
                    b.Encapsulate(points[triangles[t + 2]]);
                    for (int x = Mathf.FloorToInt(b.min.x / cell); x <= Mathf.FloorToInt(b.max.x / cell); x++)
                    for (int y = Mathf.FloorToInt(b.min.y / cell); y <= Mathf.FloorToInt(b.max.y / cell); y++)
                    for (int z = Mathf.FloorToInt(b.min.z / cell); z <= Mathf.FloorToInt(b.max.z / cell); z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out var list)) cells[(x, y, z)] = list = new List<int>();
                        list.Add(t);
                    }
                }
            }

            public bool Closest(Vector3 p, float reach, out int face, out Vector3 point)
            {
                face = -1;
                point = default;
                float best = reach * reach;
                int cx = Mathf.FloorToInt(p.x / cell), cy = Mathf.FloorToInt(p.y / cell), cz = Mathf.FloorToInt(p.z / cell);
                for (int ring = 0; ring <= Mathf.CeilToInt(reach / cell) && (ring < 2 || best > (ring - 1) * cell * ((ring - 1) * cell)); ring++)
                    for (int x = -ring; x <= ring; x++)
                    for (int y = -ring; y <= ring; y++)
                    for (int z = -ring; z <= ring; z++)
                    {
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != ring) continue;
                        if (!cells.TryGetValue((cx + x, cy + y, cz + z), out var list)) continue;
                        foreach (int t in list)
                        {
                            var q = ClosestOnTriangle(p, points[triangles[t]], points[triangles[t + 1]], points[triangles[t + 2]]);
                            float distance = (q - p).sqrMagnitude;
                            if (distance >= best) continue;
                            (best, face, point) = (distance, t, q);
                        }
                    }
                return face >= 0;
            }
        }

        // 99th-percentile relative change in length of edges that move.
        static float Tear(Case c, Vector3[] motion)
        {
            var p = c.GarmentRest;
            var t = c.GarmentTriangles;
            var stretch = new List<float>();
            for (int i = 0; i + 2 < t.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = t[i + k], b = t[i + (k + 1) % 3];
                    float rest = (p[a] - p[b]).magnitude;
                    if (rest < c.Millimeter * .05f || (motion[a].magnitude < c.Millimeter * .5f && motion[b].magnitude < c.Millimeter * .5f)) continue;
                    stretch.Add(Mathf.Abs((p[a] + motion[a] - p[b] - motion[b]).magnitude / rest - 1));
                }
            if (stretch.Count == 0) return 0;
            stretch.Sort();
            return stretch[(int)(stretch.Count * .99f)];
        }

        // How far open edges bend out of line, in mm: for each edge point between two edge neighbors, the change from rest
        // of its offset from their midpoint, at the 95th percentile of edge points that move.
        public static float Wave(Case c, Vector3[] motion)
        {
            var weld = new int[c.GarmentRest.Length];
            var cells = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < weld.Length; i++)
            {
                var key = Vector3Int.RoundToInt(c.GarmentRest[i] / (c.Millimeter * .01f));
                if (!cells.TryGetValue(key, out int first)) cells[key] = first = i;
                weld[i] = first;
            }
            var edges = new Dictionary<(int, int), int>();
            var t = c.GarmentTriangles;
            for (int i = 0; i + 2 < t.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = weld[t[i + k]], b = weld[t[i + (k + 1) % 3]];
                    if (a == b) continue;
                    var e = a < b ? (a, b) : (b, a);
                    edges.TryGetValue(e, out int n);
                    edges[e] = n + 1;
                }
            var neighbors = new Dictionary<int, List<int>>();
            foreach (var e in edges)
            {
                if (e.Value != 1) continue;
                if (!neighbors.TryGetValue(e.Key.Item1, out var l1)) neighbors[e.Key.Item1] = l1 = new List<int>();
                if (!neighbors.TryGetValue(e.Key.Item2, out var l2)) neighbors[e.Key.Item2] = l2 = new List<int>();
                l1.Add(e.Key.Item2);
                l2.Add(e.Key.Item1);
            }
            var bends = new List<float>();
            foreach (var pair in neighbors)
            {
                if (pair.Value.Count != 2) continue;
                int i = pair.Key, a = pair.Value[0], b = pair.Value[1];
                if (motion[i].magnitude < c.Millimeter * .5f) continue;
                var p = c.GarmentRest;
                var rest = (p[a] + p[b]) * .5f - p[i];
                var moved = (p[a] + motion[a] + p[b] + motion[b]) * .5f - p[i] - motion[i];
                bends.Add((moved - rest).magnitude / c.Millimeter);
            }
            if (bends.Count == 0) return 0;
            bends.Sort();
            return bends[(int)(bends.Count * .95f)];
        }

        // Unwelded vertices at the same place that the motion pulls more than 2 mm apart.
        static float Splits(Case c, Vector3[] motion)
        {
            var groups = new Dictionary<Vector3Int, List<int>>();
            for (int i = 0; i < c.GarmentRest.Length; i++)
            {
                var key = Vector3Int.RoundToInt(c.GarmentRest[i] / (c.Millimeter * .01f));
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<int>();
                list.Add(i);
            }
            int count = 0;
            foreach (var list in groups.Values)
                for (int a = 0; a < list.Count; a++)
                    for (int b = a + 1; b < list.Count; b++)
                        if ((motion[list[a]] - motion[list[b]]).magnitude > 2 * c.Millimeter) count++;
            return count;
        }

        public static Case Get(string garment) =>
            cases.TryGetValue(garment, out var c) ? c : throw new ArgumentException($"Load {garment} first.");

        // Runs a solver on a loaded garment and scores it against the creator's shape.
        public static string Run(string garment, string solver = "drape")
        {
            var c = Get(garment);
            var input = new DrapeInput
            {
                BodyRest = c.BodyRest,
                BodyDelta = c.BodyDelta,
                BodyTriangles = c.BodyTriangles,
                GarmentRest = c.GarmentRest,
                GarmentTriangles = c.GarmentTriangles,
            };
            var watch = Stopwatch.StartNew();
            // "k15" is the Gaussian probe with sigma 15 mm.
            var (motion, summary) = solver.StartsWith("k") && float.TryParse(solver.Substring(1), out float sigma)
                ? (Kernel(c, sigma), "kernel probe")
                : Solvers[solver](input);
            c.Generated = motion;
            c.Summary = summary;
            return $"{garment} [{solver}] {watch.ElapsedMilliseconds} ms. {Score(c)}\n  {summary}";
        }

        // Pooled accuracy 1 - sum|generated - authored| / sum|authored|, the gain (how far the generated motion goes
        // along the authored one), and the error at the 95th percentile of moving vertices.
        public static string Score(Case c)
        {
            if (c.Authored == null || c.Generated == null)
                return "No creator shape to compare with.";
            double error = 0, total = 0, along = 0, square = 0;
            var errors = new List<float>();
            float largest = 0;
            for (int i = 0; i < c.Authored.Length; i++)
            {
                var a = c.Authored[i];
                var g = c.Generated[i];
                float e = (g - a).magnitude;
                error += e;
                total += a.magnitude;
                along += Vector3.Dot(g, a);
                square += a.sqrMagnitude;
                largest = Mathf.Max(largest, a.magnitude);
                if (a.magnitude > c.Millimeter * .1f || g.magnitude > c.Millimeter * .1f)
                    errors.Add(e / c.Millimeter);
            }
            errors.Sort();
            float p95 = errors.Count > 0 ? errors[(int)(errors.Count * .95f)] : 0;
            var (mean, p95Surface) = SurfaceGap(c);
            return $"accuracy {100 * (1 - error / Math.Max(total, 1e-12)):F1}%, gain {along / Math.Max(square, 1e-12):F2}, " +
                   $"p95 error {p95:F1} mm, surface gap mean {mean:F2} p95 {p95Surface:F1} mm, largest authored motion {largest / c.Millimeter:F1} mm";
        }

        // How far apart the generated and the authored surfaces are, whatever way vertices slid along them: for moving
        // vertices of each, the distance to the closest point of the other, in millimeters. Returns mean and 95th percentile.
        public static (float mean, float p95) SurfaceGap(Case c)
        {
            var generated = Add(c.GarmentRest, c.Generated);
            var authored = Add(c.GarmentRest, c.Authored);
            var gaps = new List<float>();
            float threshold = c.Millimeter * .5f;
            Collect(generated, authored, c.Generated);
            Collect(authored, generated, c.Authored);
            if (gaps.Count == 0) return (0, 0);
            gaps.Sort();
            float sum = 0;
            foreach (var g in gaps) sum += g;
            return (sum / gaps.Count, gaps[(int)(gaps.Count * .95f)]);

            void Collect(Vector3[] from, Vector3[] to, Vector3[] motion)
            {
                var tri = c.GarmentTriangles;
                // A grid of triangles by their bounding boxes.
                float cell = c.Millimeter * 20;
                var grid = new Dictionary<(int, int, int), List<int>>();
                for (int t = 0; t + 2 < tri.Length; t += 3)
                {
                    var b = new Bounds(to[tri[t]], Vector3.zero);
                    b.Encapsulate(to[tri[t + 1]]);
                    b.Encapsulate(to[tri[t + 2]]);
                    var lo = b.min / cell;
                    var hi = b.max / cell;
                    for (int x = Mathf.FloorToInt(lo.x); x <= Mathf.FloorToInt(hi.x); x++)
                    for (int y = Mathf.FloorToInt(lo.y); y <= Mathf.FloorToInt(hi.y); y++)
                    for (int z = Mathf.FloorToInt(lo.z); z <= Mathf.FloorToInt(hi.z); z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var list)) grid[(x, y, z)] = list = new List<int>();
                        list.Add(t);
                    }
                }
                var local = new float[from.Length];
                System.Threading.Tasks.Parallel.For(0, from.Length, i =>
                {
                    local[i] = -1;
                    if (motion[i].magnitude < threshold) return;
                    var p = from[i];
                    var k = p / cell;
                    float best = float.MaxValue;
                    for (int ring = 1; ring <= 3 && best == float.MaxValue; ring++)
                        for (int x = Mathf.FloorToInt(k.x) - ring; x <= Mathf.FloorToInt(k.x) + ring; x++)
                        for (int y = Mathf.FloorToInt(k.y) - ring; y <= Mathf.FloorToInt(k.y) + ring; y++)
                        for (int z = Mathf.FloorToInt(k.z) - ring; z <= Mathf.FloorToInt(k.z) + ring; z++)
                        {
                            if (!grid.TryGetValue((x, y, z), out var list)) continue;
                            foreach (int t in list)
                                best = Mathf.Min(best, (ClosestOnTriangle(p, to[tri[t]], to[tri[t + 1]], to[tri[t + 2]]) - p).sqrMagnitude);
                        }
                    if (best < float.MaxValue) local[i] = Mathf.Sqrt(best) / c.Millimeter;
                });
                foreach (var g in local)
                    if (g >= 0) gaps.Add(g);
            }
        }

        // Ericson, Real-Time Collision Detection 5.1.5.
        public static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
            float denom = 1 / (va + vb + vc);
            float v = vb * denom, w = vc * denom;
            return a + ab * v + ac * w;
        }

        // Rows: rest, creator, generated, generated colored by its error (white 0, yellow 2 mm, red 5 mm or more).
        // Columns: front, three-quarter, side, from below. Saves a PNG and returns its path.
        public static string Render(string garment, string path, int tile = 360, string rows = "rest,creator,generated,error",
            float zoom = 1)
        {
            var c = Get(garment);
            var rowNames = rows.Split(',');
            var hidden = HideFlags.HideAndDontSave;
            var holder = new GameObject("ShapeForge Live Compare") { hideFlags = hidden };
            var shader = Shader.Find("Hidden/ShapeForgeLiveShade");
            var material = new Material(shader) { hideFlags = hidden };
            var created = new List<UnityEngine.Object> { holder, material };
            try
            {
                // Placed far above the scene, with the body's own rotation and scale, so nothing else is in view.
                var offset = Vector3.up * 1000;
                holder.transform.SetPositionAndRotation(c.Body.position + offset, c.Body.rotation);
                holder.transform.localScale = c.Body.lossyScale;

                var bodyShaped = Add(c.BodyRest, c.BodyDelta);
                var rowObjects = new List<GameObject>();
                foreach (var row in rowNames)
                {
                    var go = new GameObject(row) { hideFlags = hidden };
                    go.transform.SetParent(holder.transform, false);
                    bool shaped = row != "rest";
                    var bodyColor = new Color(.93f, .78f, .68f);
                    MakeMesh(go, shaped ? bodyShaped : c.BodyRest, c.BodyTriangles, _ => bodyColor);
                    Vector3[] motion = row switch
                    {
                        "rest" => null,
                        "creator" => c.Authored,
                        _ => c.Generated,
                    };
                    var garmentPositions = motion == null ? c.GarmentRest : Add(c.GarmentRest, motion);
                    var cloth = new Color(.55f, .68f, .85f);
                    Func<int, Color> color = _ => cloth;
                    if (row == "error" && c.Authored != null)
                        color = i => Heat((c.Generated[i] - c.Authored[i]).magnitude / c.Millimeter);
                    MakeMesh(go, garmentPositions, c.GarmentTriangles, color);
                    go.SetActive(false);
                    rowObjects.Add(go);
                }

                // Frame the part of the body the shape moves.
                float peak = 0;
                foreach (var d in c.BodyDelta) peak = Mathf.Max(peak, d.magnitude);
                Bounds moving = default;
                bool any = false;
                for (int i = 0; i < c.BodyRest.Length; i++)
                {
                    if (c.BodyDelta[i].magnitude < peak * .1f) continue;
                    var w = holder.transform.TransformPoint(c.BodyRest[i]);
                    if (!any) moving = new Bounds(w, Vector3.zero);
                    else moving.Encapsulate(w);
                    any = true;
                }
                if (!any) throw new InvalidOperationException("The shape does not move the body.");
                float radius = moving.extents.magnitude * 1.5f / Mathf.Max(zoom, .1f);
                var forward = c.Avatar.forward;
                var views = new[]
                {
                    forward,
                    Quaternion.AngleAxis(-45, Vector3.up) * forward,
                    Quaternion.AngleAxis(-90, Vector3.up) * forward,
                    (forward - Vector3.up * .8f).normalized,
                };

                var cameraObject = new GameObject("Camera") { hideFlags = hidden };
                created.Add(cameraObject);
                var camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.16f, .16f, .18f);
                camera.fieldOfView = 25;
                camera.nearClipPlane = radius * .05f;
                camera.farClipPlane = radius * 20;
                var target = new RenderTexture(tile, tile, 24) { antiAliasing = 4 };
                camera.targetTexture = target;
                var sheet = new Texture2D(tile * views.Length, tile * rowObjects.Count, TextureFormat.RGB24, false);
                var previous = RenderTexture.active;
                float distance = radius / Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad);
                for (int r = 0; r < rowObjects.Count; r++)
                {
                    rowObjects[r].SetActive(true);
                    for (int v = 0; v < views.Length; v++)
                    {
                        cameraObject.transform.position = moving.center + views[v] * distance;
                        cameraObject.transform.LookAt(moving.center, Vector3.up);
                        camera.Render();
                        RenderTexture.active = target;
                        // Rows run top to bottom in the image; texture rows start at the bottom.
                        sheet.ReadPixels(new Rect(0, 0, tile, tile), v * tile, (rowObjects.Count - 1 - r) * tile);
                    }
                    rowObjects[r].SetActive(false);
                }
                RenderTexture.active = previous;
                sheet.Apply();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, sheet.EncodeToPNG());
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(sheet);
                return path;
            }
            finally
            {
                foreach (var o in created)
                    if (o != null) UnityEngine.Object.DestroyImmediate(o);
            }

            void MakeMesh(GameObject parent, Vector3[] positions, int[] triangles, Func<int, Color> color)
            {
                var mesh = new Mesh { hideFlags = hidden, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                created.Add(mesh);
                mesh.vertices = positions;
                mesh.triangles = triangles;
                mesh.normals = SmoothNormals(positions, triangles);
                var colors = new Color[positions.Length];
                for (int i = 0; i < colors.Length; i++) colors[i] = color(i);
                mesh.colors = colors;
                var go = new GameObject("Mesh") { hideFlags = hidden };
                go.transform.SetParent(parent.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
        }

        static Vector3[] Add(Vector3[] a, Vector3[] b)
        {
            var sum = new Vector3[a.Length];
            for (int i = 0; i < a.Length; i++) sum[i] = a[i] + b[i];
            return sum;
        }

        static Color Heat(float mm)
        {
            if (mm < 2) return Color.Lerp(new Color(.9f, .9f, .9f), new Color(1, .85f, .2f), mm / 2);
            return Color.Lerp(new Color(1, .85f, .2f), new Color(.9f, .1f, .1f), Mathf.Clamp01((mm - 2) / 3));
        }

        // Area-weighted normals shared by vertices at the same position, so UV seams do not show.
        static Vector3[] SmoothNormals(Vector3[] positions, int[] triangles)
        {
            var key = new Dictionary<(int, int, int), int>(positions.Length);
            var group = new int[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var p = positions[i];
                var k = (BitConverter.SingleToInt32Bits(p.x), BitConverter.SingleToInt32Bits(p.y), BitConverter.SingleToInt32Bits(p.z));
                if (!key.TryGetValue(k, out int g)) key.Add(k, g = key.Count);
                group[i] = g;
            }
            var sums = new Vector3[key.Count];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                var n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                sums[group[a]] += n;
                sums[group[b]] += n;
                sums[group[c]] += n;
            }
            var normals = new Vector3[positions.Length];
            for (int i = 0; i < positions.Length; i++) normals[i] = sums[group[i]].normalized;
            return normals;
        }

        // Probe: each garment vertex takes the area-weighted Gaussian average of the body's motion around it in 3D, with
        // sigma in millimeters. Not a solver; it measures how smooth the creators' shapes are.
        public static Vector3[] Kernel(Case c, float sigmaMillimeters, bool facing = false)
        {
            float sigma = sigmaMillimeters * c.Millimeter, reach = sigma * 3;
            var area = new float[c.BodyRest.Length];
            var normals = new Vector3[c.BodyRest.Length];
            var tri = c.BodyTriangles;
            for (int t = 0; t + 2 < tri.Length; t += 3)
            {
                var n = Vector3.Cross(c.BodyRest[tri[t + 1]] - c.BodyRest[tri[t]], c.BodyRest[tri[t + 2]] - c.BodyRest[tri[t]]);
                for (int k = 0; k < 3; k++) { area[tri[t + k]] += n.magnitude / 6; normals[tri[t + k]] += n; }
            }
            var grid = new Dictionary<(int, int, int), List<int>>();
            (int, int, int) Cell(Vector3 p) => (Mathf.FloorToInt(p.x / reach), Mathf.FloorToInt(p.y / reach), Mathf.FloorToInt(p.z / reach));
            for (int i = 0; i < c.BodyRest.Length; i++)
            {
                if (area[i] <= 0) continue;
                var k = Cell(c.BodyRest[i]);
                if (!grid.TryGetValue(k, out var list)) grid[k] = list = new List<int>();
                list.Add(i);
            }
            var result = new Vector3[c.GarmentRest.Length];
            var gNormals = facing ? SmoothNormals(c.GarmentRest, c.GarmentTriangles) : null;
            System.Threading.Tasks.Parallel.For(0, c.GarmentRest.Length, g =>
            {
                var p = c.GarmentRest[g];
                var (x, y, z) = Cell(p);
                Vector3 sum = default;
                float total = 0;
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((x + dx, y + dy, z + dz), out var list)) continue;
                    foreach (int i in list)
                    {
                        float d2 = (c.BodyRest[i] - p).sqrMagnitude;
                        if (d2 > reach * reach) continue;
                        float w = area[i] * Mathf.Exp(-d2 / (2 * sigma * sigma));
                        if (facing && Vector3.Dot(normals[i], gNormals[g]) < 0) continue;
                        sum += c.BodyDelta[i] * w;
                        total += w;
                    }
                }
                result[g] = total > 0 ? sum / total : Vector3.zero;
            });
            return result;
        }

        // For garment vertices at most maxGap mm from the skin: how the authored motion compares with the raw motion of the
        // closest body vertex, bucketed by gap. Shows how closely creators followed this body's shape on tight cloth.
        public static string Tightness(string garment, float maxGap = 12)
        {
            var c = Get(garment);
            var buckets = new (double error, double total, int count)[6];
            for (int g = 0; g < c.GarmentRest.Length; g++)
            {
                var p = c.GarmentRest[g];
                int best = -1;
                float bestD = float.MaxValue;
                for (int i = 0; i < c.BodyRest.Length; i++)
                {
                    float d = (c.BodyRest[i] - p).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = i; }
                }
                float gap = Mathf.Sqrt(bestD) / c.Millimeter;
                if (gap > maxGap || c.BodyDelta[best].magnitude < c.Millimeter) continue;
                int b = Mathf.Min(5, (int)(gap / (maxGap / 6)));
                buckets[b].error += (c.Authored[g] - c.BodyDelta[best]).magnitude;
                buckets[b].total += c.BodyDelta[best].magnitude;
                buckets[b].count++;
            }
            var text = new StringBuilder(garment + ": raw body motion vs authored, by gap\n");
            for (int b = 0; b < 6; b++)
                text.AppendLine($"  {b * maxGap / 6:F0}-{(b + 1) * maxGap / 6:F0} mm: {buckets[b].count} vertices, " +
                                $"accuracy {100 * (1 - buckets[b].error / Math.Max(buckets[b].total, 1e-12)):F0}%");
            return text.ToString();
        }

        // Probe: Gaussian average of the body's motion with sigma = baseMm + perGap * distance to the closest body vertex.
        public static Vector3[] Field(Case c, float baseMm, float perGap, bool facing = false)
        {
            var result = new Vector3[c.GarmentRest.Length];
            var area = new float[c.BodyRest.Length];
            var normals = new Vector3[c.BodyRest.Length];
            var tri = c.BodyTriangles;
            for (int t = 0; t + 2 < tri.Length; t += 3)
            {
                var n = Vector3.Cross(c.BodyRest[tri[t + 1]] - c.BodyRest[tri[t]], c.BodyRest[tri[t + 2]] - c.BodyRest[tri[t]]);
                for (int k = 0; k < 3; k++) { area[tri[t + k]] += n.magnitude / 6; normals[tri[t + k]] += n; }
            }
            var gNormals = SmoothNormals(c.GarmentRest, c.GarmentTriangles);
            float mm = c.Millimeter;
            System.Threading.Tasks.Parallel.For(0, c.GarmentRest.Length, g =>
            {
                var p = c.GarmentRest[g];
                float closest = float.MaxValue;
                for (int i = 0; i < c.BodyRest.Length; i++)
                    if (area[i] > 0) closest = Mathf.Min(closest, (c.BodyRest[i] - p).sqrMagnitude);
                float sigma = (baseMm + perGap * Mathf.Sqrt(closest) / mm) * mm;
                float reach2 = 9 * sigma * sigma;
                Vector3 sum = default;
                float total = 0;
                for (int i = 0; i < c.BodyRest.Length; i++)
                {
                    float d2 = (c.BodyRest[i] - p).sqrMagnitude;
                    if (d2 > reach2 || area[i] <= 0) continue;
                    if (facing && Vector3.Dot(normals[i], gNormals[g]) < 0) continue;
                    float w = area[i] * Mathf.Exp(-d2 / (2 * sigma * sigma));
                    sum += c.BodyDelta[i] * w;
                    total += w;
                }
                result[g] = total > 0 ? sum / total : Vector3.zero;
            });
            return result;
        }

        public static string FieldSweep(string bases = "2,4,8", string perGaps = "0.3,0.6,1", bool facing = false)
        {
            var text = new StringBuilder();
            foreach (var c in cases.Values)
            {
                text.Append(c.Name.Substring(c.Name.IndexOf('/') + 1));
                foreach (var a in bases.Split(','))
                foreach (var b in perGaps.Split(','))
                {
                    c.Generated = Field(c, float.Parse(a, System.Globalization.CultureInfo.InvariantCulture),
                        float.Parse(b, System.Globalization.CultureInfo.InvariantCulture), facing);
                    text.Append($" | {a}+{b}: {Short(c)}");
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        public static string Probe(string sigmas = "3,6,10,15,20,30,45")
        {
            var text = new StringBuilder();
            foreach (var c in cases.Values)
            {
                text.Append(c.Name);
                foreach (var s in sigmas.Split(','))
                {
                    c.Generated = Kernel(c, float.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
                    text.Append($" | {s}: {Short(c)}");
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        // Vertex accuracy and surface gap (mean / p95 mm) in one short cell.
        public static string Short(Case c)
        {
            double error = 0, total = 0;
            for (int i = 0; i < c.Authored.Length; i++)
            {
                error += (c.Generated[i] - c.Authored[i]).magnitude;
                total += c.Authored[i].magnitude;
            }
            var (mean, p95) = SurfaceGap(c);
            return $"{100 * (1 - error / Math.Max(total, 1e-12)):F0}% {mean:F1}/{p95:F1}";
        }

        // Loads the six reference garments used during development.
        public static string LoadReference(string s = "(No bra)Breasts_Small")
        {
            cases.Clear();
            Load("Milltina Octa 4.9", "DolphinDive_OpenCropHoodie", s);
            Load("Milltina Octa 4.7", "Jacket", s);
            Load("Milltina Octa 4.7", "Open Shirt", s);
            Load("Milltina Octa 4.8", "216_Top", s);
            Load("Milltina Octa 4.8", "216_Leotard", s);
            Load("Milltina Octa 4.9", "TopTierTank_TankTop1_Small", s);
            return $"{cases.Count} garments loaded.";
        }

        // One table row per garment: each solver's vertex accuracy and surface gap.
        public static string Table(string solvers = "drape")
        {
            if (cases.Count == 0) LoadReference();
            var text = new StringBuilder();
            foreach (var c in cases.Values)
            {
                if (c.Authored == null)
                    continue;
                text.Append(c.Name.Substring(c.Name.IndexOf('/') + 1));
                foreach (var s in solvers.Split(','))
                {
                    Run(c.Name.Substring(c.Name.IndexOf('/') + 1), s);
                    text.Append($" | {s}: {Short(c)}");
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        // Runs every loaded garment and returns one line each.
        public static string RunAll(string solver = "drape")
        {
            var text = new StringBuilder();
            foreach (var name in cases.Keys)
                text.AppendLine(Run(name, solver));
            return text.ToString();
        }
    }
}
