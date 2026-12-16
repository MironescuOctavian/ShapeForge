using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    // Hand edits saved from Edit Fit, kept per original mesh and shape as offsets from the automatic fit. Restoring a
    // shape keeps them, and they return when the shape is generated or edited again, on top of the new automatic fit.
    // Users keep these assets across updates: keep the field names, and raise version with a migration when the format
    // has to change.
    internal sealed class ShapeEdits : ScriptableObject
    {
        internal const int CurrentVersion = 1;
        public int version = CurrentVersion;
        public Mesh original;
        public EditedShape[] shapes = Array.Empty<EditedShape>();

        private const float Threshold = 1e-6f;

        internal static Mesh BaseMesh(Mesh mesh) => GeneratorAssets.GetInfo(mesh) is { original: { } original } ? original : mesh;

        internal static bool Has(Mesh mesh, string shape) =>
            mesh && Find(BaseMesh(mesh)) is { } edits && edits.shapes.Any(entry => entry.name == shape);

        // Puts the saved edits on the fit of each piece. Returns the pieces that received them.
        internal static HashSet<SkinnedMeshRenderer> Apply(LayerFit fit, IEnumerable<SkinnedMeshRenderer> renderers, string shape)
        {
            var applied = new HashSet<SkinnedMeshRenderer>();
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.sharedMesh) continue;
                var edits = Find(BaseMesh(renderer.sharedMesh));
                if (!edits) continue;
                int entry = Array.FindIndex(edits.shapes, item => item.name == shape);
                if (entry < 0) continue;
                int count = renderer.sharedMesh.vertexCount;
                foreach (var frame in edits.shapes[entry].frames)
                {
                    if (Array.IndexOf(fit.Weights, frame.weight) < 0 || frame.vertices.Any(index => index >= count)) continue;
                    var motion = (Vector3[])fit.GeneratedMotion(renderer, frame.weight).Clone();
                    for (int i = 0; i < frame.vertices.Length; i++)
                        motion[frame.vertices[i]] += frame.offsets[i];
                    fit.SetCorrection(renderer, frame.weight, motion);
                    applied.Add(renderer);
                }
            }
            return applied;
        }

        // Records what the fit saved for a piece. A piece saved without hand edits clears its record.
        internal static void Save(LayerFit fit, SkinnedMeshRenderer renderer, Mesh original, string shape)
        {
            var frames = new List<EditedFrame>();
            foreach (float weight in fit.Weights)
            {
                var saved = fit.FinalMotion(renderer, weight);
                var automatic = fit.GeneratedMotion(renderer, weight);
                var vertices = new List<int>();
                var offsets = new List<Vector3>();
                for (int i = 0; i < saved.Length; i++)
                {
                    var offset = saved[i] - automatic[i];
                    if (offset.sqrMagnitude <= Threshold * Threshold) continue;
                    vertices.Add(i);
                    offsets.Add(offset);
                }
                if (vertices.Count > 0)
                    frames.Add(new EditedFrame { weight = weight, vertices = vertices.ToArray(), offsets = offsets.ToArray() });
            }

            var edits = Find(original);
            if (!edits && frames.Count == 0) return;
            if (!edits)
            {
                string output = GeneratorAssets.OutputFolder();
                if (output == null) return;
                edits = CreateInstance<ShapeEdits>();
                edits.original = original;
                string folder = output + "/Edits";
                if (!AssetDatabase.IsValidFolder(folder))
                {
                    GeneratorAssets.EnsureOutputFolder();
                    AssetDatabase.CreateFolder(output, "Edits");
                }
                AssetDatabase.CreateAsset(edits, AssetDatabase.GenerateUniqueAssetPath($"{folder}/{original.name} Edits.asset"));
            }
            var shapes = edits.shapes.Where(entry => entry.name != shape).ToList();
            if (frames.Count > 0) shapes.Add(new EditedShape { name = shape, frames = frames.ToArray() });
            if (shapes.Count == 0)
            {
                AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(edits));
                return;
            }
            edits.shapes = shapes.ToArray();
            EditorUtility.SetDirty(edits);
            AssetDatabase.SaveAssetIfDirty(edits);
        }

        private static ShapeEdits Find(Mesh original)
        {
            string output = GeneratorAssets.OutputFolder();
            if (!original || output == null || !AssetDatabase.IsValidFolder(output + "/Edits")) return null;
            string folder = output + "/Edits";
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(ShapeEdits), new[] { folder }))
                if (AssetDatabase.LoadAssetAtPath<ShapeEdits>(AssetDatabase.GUIDToAssetPath(guid)) is { } edits && edits.original == original)
                    return edits;
            return null;
        }
    }

    [Serializable]
    internal struct EditedShape
    {
        public string name;
        public EditedFrame[] frames;
    }

    [Serializable]
    internal struct EditedFrame
    {
        public float weight;
        public int[] vertices;
        public Vector3[] offsets;
    }
}
