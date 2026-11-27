using System.Collections.Generic;
using UnityEngine;

namespace ShapeForge.Drape
{
    // The garment as one connected surface. Vertices split at seams are welded into one node so the seam cannot open.
    internal sealed class DrapeGarment
    {
        internal readonly int Count;
        // Node of each garment vertex.
        internal readonly int[] Node;
        internal readonly Vector3[] Rest, Normal;
        internal readonly float[] Area;
        // Neighbors of node i are Neighbor[Start[i]] up to Neighbor[Start[i + 1]]. Weight holds their mean-value
        // weights, which sum to one per node and reproduce any linear field even on an irregular mesh.
        internal readonly int[] Start, Neighbor;
        internal readonly float[] Weight;
        // For the slot of neighbor j in node i's list, the slot of i in j's list.
        internal readonly int[] Reverse;
        internal readonly int[] EdgeA, EdgeB;
        internal readonly float[] Length;
        // Scale that turns the neighbor average into a Laplacian: 4 over the mean squared edge length.
        internal readonly float[] Curvature;

        internal DrapeGarment(Vector3[] vertices, int[] triangles, int[] weld)
        {
            Node = new int[vertices.Length];
            var root = Roots(vertices, weld);
            var nodeOfRoot = new Dictionary<int, int>();
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!nodeOfRoot.TryGetValue(root[i], out int node))
                    nodeOfRoot.Add(root[i], node = nodeOfRoot.Count);
                Node[i] = node;
            }
            Count = nodeOfRoot.Count;
            Rest = new Vector3[Count];
            for (int i = 0; i < vertices.Length; i++)
                Rest[Node[i]] = vertices[root[i]];

            Normal = new Vector3[Count];
            Area = new float[Count];
            var edges = new HashSet<(int, int)>();
            var a = new List<int>();
            var b = new List<int>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int i = Node[triangles[t]], j = Node[triangles[t + 1]], k = Node[triangles[t + 2]];
                if (i == j || j == k || k == i)
                    continue;
                var cross = Vector3.Cross(Rest[j] - Rest[i], Rest[k] - Rest[i]);
                float third = cross.magnitude / 6;
                foreach (int n in new[] { i, j, k })
                {
                    Normal[n] += cross;
                    Area[n] += third;
                }
                AddEdge(i, j);
                AddEdge(j, k);
                AddEdge(k, i);
            }
            for (int n = 0; n < Count; n++)
                Normal[n] = Normal[n].normalized;

            EdgeA = a.ToArray();
            EdgeB = b.ToArray();
            Length = new float[EdgeA.Length];
            var degree = new int[Count];
            var squared = new float[Count];
            for (int e = 0; e < EdgeA.Length; e++)
            {
                Length[e] = (Rest[EdgeA[e]] - Rest[EdgeB[e]]).magnitude;
                float l2 = Length[e] * Length[e];
                degree[EdgeA[e]]++;
                degree[EdgeB[e]]++;
                squared[EdgeA[e]] += l2;
                squared[EdgeB[e]] += l2;
            }
            Start = new int[Count + 1];
            for (int n = 0; n < Count; n++)
                Start[n + 1] = Start[n] + degree[n];
            Neighbor = new int[Start[Count]];
            var fill = (int[])Start.Clone();
            for (int e = 0; e < EdgeA.Length; e++)
            {
                Neighbor[fill[EdgeA[e]]++] = EdgeB[e];
                Neighbor[fill[EdgeB[e]]++] = EdgeA[e];
            }
            Curvature = new float[Count];
            for (int n = 0; n < Count; n++)
                Curvature[n] = degree[n] > 0 && squared[n] > 0 ? 4 * degree[n] / squared[n] : 0;

            // Mean-value weights (Floater 2003): for edge ij, tan of half of each adjacent corner angle at i, over |ij|.
            var slot = new Dictionary<(int, int), int>(Neighbor.Length);
            for (int n = 0; n < Count; n++)
                for (int s = Start[n]; s < Start[n + 1]; s++)
                    slot[(n, Neighbor[s])] = s;
            Reverse = new int[Neighbor.Length];
            for (int n = 0; n < Count; n++)
                for (int s = Start[n]; s < Start[n + 1]; s++)
                    Reverse[s] = slot[(Neighbor[s], n)];
            Weight = new float[Neighbor.Length];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int i = Node[triangles[t]], j = Node[triangles[t + 1]], k = Node[triangles[t + 2]];
                if (i == j || j == k || k == i)
                    continue;
                Corner(i, j, k);
                Corner(j, k, i);
                Corner(k, i, j);
            }
            for (int n = 0; n < Count; n++)
            {
                float sum = 0;
                for (int s = Start[n]; s < Start[n + 1]; s++)
                    sum += Weight[s];
                for (int s = Start[n]; s < Start[n + 1]; s++)
                    Weight[s] = sum > 0 ? Weight[s] / sum : 1f / (Start[n + 1] - Start[n]);
            }

            void Corner(int i, int j, int k)
            {
                Vector3 u = Rest[j] - Rest[i], v = Rest[k] - Rest[i];
                float lu = u.magnitude, lv = v.magnitude;
                if (lu <= 0 || lv <= 0)
                    return;
                float angle = Vector3.Angle(u, v) * Mathf.Deg2Rad;
                float half = Mathf.Tan(Mathf.Clamp(angle, 0, Mathf.PI * .98f) * .5f);
                Weight[slot[(i, j)]] += half / lu;
                Weight[slot[(i, k)]] += half / lv;
            }

            void AddEdge(int i, int j)
            {
                var key = i < j ? (i, j) : (j, i);
                if (!edges.Add(key))
                    return;
                a.Add(Mathf.Min(i, j));
                b.Add(Mathf.Max(i, j));
            }
        }

        // The vertex each one is welded to. A weld map from the caller wins; otherwise exact duplicates are welded.
        private static int[] Roots(Vector3[] vertices, int[] weld)
        {
            var root = new int[vertices.Length];
            if (weld != null && weld.Length == vertices.Length)
            {
                for (int i = 0; i < root.Length; i++)
                {
                    int r = weld[i];
                    root[i] = r >= 0 && r < root.Length && weld[r] == r ? r : i;
                }
                return root;
            }
            var first = new Dictionary<(int, int, int), int>(vertices.Length);
            for (int i = 0; i < vertices.Length; i++)
            {
                var key = DrapeBody.PositionKey(vertices[i]);
                if (!first.TryGetValue(key, out int r))
                    first.Add(key, r = i);
                root[i] = r;
            }
            return root;
        }
    }
}
