using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShapeForge
{
    // Fabric is the field solver in ShapeTransfer.Field.cs. Drape and the Wrap methods are solvers in the ShapeForge
    // package. The others are the classic per-vertex transfers. New methods go at the end so saved choices keep theirs.
    internal enum TransferMethod { Barycentric, Weighted, RBF, Fabric, Drape, Wrap, WrapSmooth, WrapStiff }

    // Names and descriptions shown in the window. The menu lists the Wrap methods from closest to the skin to stiffest,
    // then Fabric for loose clothing. Drape and the classic transfers scored well below these against creator-made
    // shapes, so the window no longer offers them; the validation checks still run them.
    internal static class TransferMethods
    {
        internal static readonly TransferMethod[] Listed =
        {
            TransferMethod.Wrap, TransferMethod.WrapSmooth, TransferMethod.WrapStiff, TransferMethod.Fabric,
        };

        // A method the window offers: saved choices of methods it no longer lists become Wrap.
        internal static TransferMethod Offered(TransferMethod method) =>
            Array.IndexOf(Listed, method) >= 0 ? method : TransferMethod.Wrap;

        // What each method is for, in a few words, using the names avatar outfit buyers know.
        internal static string Purpose(TransferMethod method) => method switch
        {
            TransferMethod.Wrap => "Most clothes (recommended)",
            TransferMethod.WrapSmooth => "Bra bands, straps, necklines",
            TransferMethod.WrapStiff => "Belts, harnesses, chokers",
            TransferMethod.Fabric => "Loose hoodies, jackets, tops",
            _ => "",
        };

        internal static string MenuPath(TransferMethod method) => Label(method) + "  ·  " + Purpose(method);

        // A separator goes before Fabric, apart from the Wrap methods.
        internal static bool StartsGroup(TransferMethod method) => method == TransferMethod.Fabric;

        // Words in piece names that say what a piece is, in English and Japanese. Belts and other hard parts keep
        // their shape; bras, bands and straps keep straight edges.
        private static readonly string[] StiffWords = { "belt", "harness", "choker", "collar", "ring", "oring", "buckle", "chain", "cuff" };
        private static readonly string[] SmoothWords = { "bra", "bralette", "bikini", "bandeau", "band", "strap" };
        private static readonly System.Text.RegularExpressions.Regex StiffJapanese =
            new("ベルト|ハーネス|チョーカー|首輪|リング|バックル|チェーン");
        // ブラ but not ブラウス (blouse).
        private static readonly System.Text.RegularExpressions.Regex SmoothJapanese = new("ブラ(?!ウ)|ビキニ|ストラップ");
        private static readonly System.Text.RegularExpressions.Regex WordPattern = new("[A-Z]?[a-z]+|[A-Z]+(?![a-z])");

        // The method a piece's name suggests, or null when the name does not say. Whole words only, so "Earring"
        // and "String" do not count as rings.
        internal static TransferMethod? Suggest(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var words = new List<string>();
            foreach (System.Text.RegularExpressions.Match match in WordPattern.Matches(name))
            {
                var word = match.Value.ToLowerInvariant();
                words.Add(word);
                if (word.Length > 3 && word.EndsWith("s")) words.Add(word.Substring(0, word.Length - 1));
            }
            if (StiffJapanese.IsMatch(name) || words.Any(w => Array.IndexOf(StiffWords, w) >= 0))
                return TransferMethod.WrapStiff;
            if (SmoothJapanese.IsMatch(name) || words.Any(w => Array.IndexOf(SmoothWords, w) >= 0))
                return TransferMethod.WrapSmooth;
            return null;
        }

        // The method a piece starts with, and why, from its name and then its shape. Null when neither says.
        internal static (TransferMethod Method, string Reason)? Detect(SkinnedMeshRenderer renderer, float millimeter)
        {
            var named = Suggest(renderer.name);
            if (named == TransferMethod.WrapStiff)
                return (named.Value, "its name says it is a belt, harness, choker or ring");
            if (named == TransferMethod.WrapSmooth)
                return (named.Value, "its name says it is a bra, bikini, band or strap");
            var shaped = ShapeOf(renderer.sharedMesh, ShapeTransfer.MeshToWorld(renderer).ToWorld.lossyScale, millimeter);
            return shaped == null ? null : (TransferMethod.WrapStiff, shaped);
        }

        private static readonly Dictionary<(Mesh, Vector3), string> shapes = new();

        // Thin bands such as belts, straps, chains and chokers keep their shape: every point lies within 12 mm of an open
        // edge and the piece is long rather than a patch, unlike pasties and bra cups. So do small closed parts such as
        // rings and buckles. Measured once per mesh and scale.
        private static string ShapeOf(Mesh mesh, Vector3 scale, float millimeter)
        {
            if (!mesh || millimeter <= 0 || !mesh.isReadable)
                return null;
            var key = (mesh, scale);
            if (shapes.TryGetValue(key, out var known))
                return known;
            var points = mesh.vertices;
            for (int i = 0; i < points.Length; i++)
                points[i] = Vector3.Scale(points[i], scale) / millimeter;
            var triangles = mesh.triangles;

            // Weld split vertices so UV seams do not count as open edges.
            var weld = new int[points.Length];
            var cells = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < points.Length; i++)
            {
                var cell = Vector3Int.RoundToInt(points[i] * 100);
                if (!cells.TryGetValue(cell, out int first)) cells[cell] = first = i;
                weld[i] = first;
            }
            var edges = new Dictionary<(int, int), int>();
            double area = 0;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var a = points[triangles[t]];
                area += Vector3.Cross(points[triangles[t + 1]] - a, points[triangles[t + 2]] - a).magnitude * .5;
                for (int e = 0; e < 3; e++)
                {
                    int u = weld[triangles[t + e]], v = weld[triangles[t + (e + 1) % 3]];
                    if (u == v) continue;
                    var edge = u < v ? (u, v) : (v, u);
                    edges.TryGetValue(edge, out int count);
                    edges[edge] = count + 1;
                }
            }
            var open = new HashSet<int>();
            foreach (var edge in edges)
                if (edge.Value == 1) { open.Add(edge.Key.Item1); open.Add(edge.Key.Item2); }

            string result = null;
            if (open.Count == 0)
            {
                var bounds = new Bounds(points[0], Vector3.zero);
                foreach (var point in points) bounds.Encapsulate(point);
                if (bounds.size.magnitude <= 60)
                    result = "it is a small solid part, like a ring or buckle";
            }
            else
            {
                var edgePoints = open.Select(i => points[i]).ToArray();
                var welded = weld.Distinct().ToArray();
                int stride = Mathf.Max(1, welded.Length / 1500);
                var reach = new List<float>();
                for (int i = 0; i < welded.Length; i += stride)
                {
                    var point = points[welded[i]];
                    float nearest = float.MaxValue;
                    foreach (var edgePoint in edgePoints)
                        nearest = Mathf.Min(nearest, (edgePoint - point).sqrMagnitude);
                    reach.Add(Mathf.Sqrt(nearest));
                }
                reach.Sort();
                float halfWidth = Mathf.Max(reach[(int)(reach.Count * .95f)], 1);
                if (halfWidth <= 12 && area >= 20 * halfWidth * halfWidth)
                    result = "it is a thin band, like a belt, strap or choker";
            }
            shapes[key] = result;
            return result;
        }

        internal static bool IsWrap(TransferMethod method) =>
            method == TransferMethod.Wrap || method == TransferMethod.WrapSmooth || method == TransferMethod.WrapStiff;

        internal static string Label(TransferMethod method) => method switch
        {
            TransferMethod.WrapSmooth => "Wrap Smooth",
            TransferMethod.WrapStiff => "Wrap Stiff",
            _ => method.ToString(),
        };

        internal static string Description(TransferMethod method) => method switch
        {
            TransferMethod.Wrap =>
                "Recommended for most clothes. The clothing hugs the body the way the outfit creator's own shape keys do. " +
                "Use it for tops, bodysuits, leotards, dresses, sleeves and pants.",
            TransferMethod.WrapSmooth =>
                "Like Wrap, but keeps lines straight. Try it when a bra band, the strip between the cups, a neckline or a " +
                "strap looks wavy or bent after the shape. The piece hugs the body slightly less tightly.",
            TransferMethod.WrapStiff =>
                "Keeps the piece's own shape and only moves it along with the body. Use it for belts, harnesses, chokers, " +
                "O-rings, buckles and other hard parts that should not bend.",
            TransferMethod.Fabric =>
                "Lets loose clothing hang instead of sticking to the body, like an open hoodie's front panels. Use it for " +
                "loose hoodies, jackets and tops. On tight pieces, edges under the bust stay lower than with Wrap.",
            _ => "",
        };
    }

    // Estimate motion on the contacted body patch. The downstream fit and clearance
    // solve are shared so method comparisons only change the starting displacement.
    internal sealed class TransferField
    {
        private const int SampleLimit = 12;
        private readonly Vector3[] positions, deltas;
        private readonly List<int>[] adjacent;
        private readonly TransferMethod method;
        private readonly Dictionary<(int, int, int), Patch> patches = new();

        private sealed class Patch
        {
            internal int[] Indices;
            internal Vector3[] Coefficients;
            internal Vector3 Mean, Min, Max;
            internal float ScaleSquared;
        }

        internal TransferField(Mesh mesh, Vector3[] positions, Vector3[] deltas, TransferMethod method)
        {
            this.positions = positions;
            this.deltas = deltas;
            this.method = method;
            adjacent = new List<int>[positions.Length];
            var edges = new HashSet<(int, int)>();
            for (int part = 0; part < mesh.subMeshCount; part++)
            {
                if (mesh.GetTopology(part) != MeshTopology.Triangles)
                    continue;
                var indices = mesh.GetTriangles(part);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Add(indices[i], indices[i + 1]);
                    Add(indices[i + 1], indices[i + 2]);
                    Add(indices[i + 2], indices[i]);
                }
            }

            void Add(int a, int b)
            {
                if (a == b || !edges.Add(a < b ? (a, b) : (b, a)))
                    return;
                (adjacent[a] ??= new List<int>()).Add(b);
                (adjacent[b] ??= new List<int>()).Add(a);
            }
        }

        internal Vector3 Sample(ShapeTransfer.TriangleSurface.Triangle face, Vector3 point, Vector3 original)
        {
            var key = (face.A, face.B, face.C);
            if (!patches.TryGetValue(key, out var patch))
                patches.Add(key, patch = BuildPatch(face));
            if (patch.Indices.Length < 3)
                return original;

            Vector3 motion = Vector3.zero;
            if (patch.Coefficients != null)
            {
                motion = patch.Mean;
                for (int i = 0; i < patch.Indices.Length; i++)
                    motion += patch.Coefficients[i] * Kernel(positions[patch.Indices[i]], point, patch.ScaleSquared);
                // Keep an extrapolated result within the displacement range supported by this patch.
                motion = Vector3.Max(patch.Min, Vector3.Min(patch.Max, motion));
            }
            else if (method == TransferMethod.Weighted)
            {
                float sum = 0;
                foreach (int index in patch.Indices)
                {
                    float weight = 1f / ((positions[index] - point).sqrMagnitude + patch.ScaleSquared * .04f);
                    motion += deltas[index] * weight;
                    sum += weight;
                }
                motion /= sum;
            }
            else
                return original;

            return float.IsFinite(motion.sqrMagnitude) ? Vector3.Lerp(original, motion, .7f) : original;
        }

        private Patch BuildPatch(ShapeTransfer.TriangleSurface.Triangle face)
        {
            var indices = new List<int>(SampleLimit);
            var locations = new HashSet<Vector3>();
            var center = (positions[face.A] + positions[face.B] + positions[face.C]) / 3f;
            float faceSize = Mathf.Max((positions[face.A] - center).sqrMagnitude,
                Mathf.Max((positions[face.B] - center).sqrMagnitude, (positions[face.C] - center).sqrMagnitude));
            float reachSquared = faceSize * 16f;
            Add(face.A);
            Add(face.B);
            Add(face.C);
            for (int i = 0; i < indices.Count && indices.Count < SampleLimit; i++)
            {
                var neighbors = adjacent[indices[i]];
                if (neighbors == null)
                    continue;
                foreach (int neighbor in neighbors)
                    if ((positions[neighbor] - center).sqrMagnitude <= reachSquared)
                        Add(neighbor);
            }

            var patch = new Patch
            {
                Indices = indices.ToArray(),
                Min = deltas[face.A],
                Max = deltas[face.A],
                ScaleSquared = Mathf.Max(faceSize * 4f, 1e-12f)
            };
            foreach (int index in indices)
            {
                var delta = deltas[index];
                patch.Min = Vector3.Min(patch.Min, delta);
                patch.Max = Vector3.Max(patch.Max, delta);
                patch.Mean += delta;
            }
            if (indices.Count > 0)
                patch.Mean /= indices.Count;
            if (method == TransferMethod.RBF && indices.Count >= 3)
                patch.Coefficients = Solve(patch);
            return patch;

            void Add(int vertex)
            {
                if (indices.Count < SampleLimit && locations.Add(positions[vertex]))
                    indices.Add(vertex);
            }
        }

        private Vector3[] Solve(Patch patch)
        {
            int count = patch.Indices.Length;
            var matrix = new float[count, count];
            var values = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int index = patch.Indices[i];
                values[i] = deltas[index] - patch.Mean;
                for (int j = 0; j < count; j++)
                    matrix[i, j] = Kernel(positions[index], positions[patch.Indices[j]], patch.ScaleSquared);
                matrix[i, i] += .015f;
            }

            for (int column = 0; column < count; column++)
            {
                int pivot = column;
                for (int row = column + 1; row < count; row++)
                    if (Mathf.Abs(matrix[row, column]) > Mathf.Abs(matrix[pivot, column]))
                        pivot = row;
                if (Mathf.Abs(matrix[pivot, column]) < 1e-6f)
                    return null;
                if (pivot != column)
                {
                    for (int j = column; j < count; j++)
                        (matrix[pivot, j], matrix[column, j]) = (matrix[column, j], matrix[pivot, j]);
                    (values[pivot], values[column]) = (values[column], values[pivot]);
                }
                for (int row = column + 1; row < count; row++)
                {
                    float factor = matrix[row, column] / matrix[column, column];
                    for (int j = column + 1; j < count; j++)
                        matrix[row, j] -= factor * matrix[column, j];
                    values[row] -= values[column] * factor;
                }
            }
            for (int i = count - 1; i >= 0; i--)
            {
                for (int j = i + 1; j < count; j++)
                    values[i] -= values[j] * matrix[i, j];
                values[i] /= matrix[i, i];
            }
            return values;
        }

        private static float Kernel(Vector3 a, Vector3 b, float scaleSquared) =>
            Mathf.Exp(-(a - b).sqrMagnitude / scaleSquared);
    }
}
