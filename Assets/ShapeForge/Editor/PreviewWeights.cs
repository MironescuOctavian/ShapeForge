using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ShapeForge
{
    // Edit mode moves the slider of outfit pieces that already carry the edited shape, so they match the preview.
    // Those weights belong to the scene: they are put back before every scene save, and the original values are
    // listed in a file until they are restored, so a crash while editing cannot leave them changed.
    internal static class PreviewWeights
    {
        private const string FilePath = "Library/ShapeForgePreviewWeights.txt";
        private static readonly List<(SkinnedMeshRenderer Renderer, int Index, float Original)> tracked = new();
        private static float current;

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            EditorSceneManager.sceneSaving += (_, _) => Apply(original: true);
            EditorSceneManager.sceneSaved += _ => Apply(original: false);
            EditorApplication.delayCall += RestoreLeftovers;
        }

        internal static void Track(IEnumerable<(SkinnedMeshRenderer Renderer, int Index)> renderers, float weight)
        {
            var lines = new List<string>(Read());
            foreach (var (renderer, index) in renderers)
            {
                if (tracked.Exists(item => item.Renderer == renderer && item.Index == index)) continue;
                float original = renderer.GetBlendShapeWeight(index);
                tracked.Add((renderer, index, original));
                lines.Add(string.Join("\t", GlobalObjectId.GetGlobalObjectIdSlow(renderer).ToString(),
                    renderer.sharedMesh.GetBlendShapeName(index), original.ToString("R", CultureInfo.InvariantCulture)));
            }
            Write(lines);
            Set(weight);
        }

        internal static void Set(float weight)
        {
            current = weight;
            Apply(original: false);
        }

        internal static void RestoreAll()
        {
            Apply(original: true);
            tracked.Clear();
            Write(new List<string>());
        }

        private static void Apply(bool original)
        {
            foreach (var (renderer, index, value) in tracked)
                if (renderer && renderer.sharedMesh && index < renderer.sharedMesh.blendShapeCount)
                    renderer.SetBlendShapeWeight(index, original ? value : current);
        }

        // Weights left over from a session that did not end are restored on the next start. Entries of scenes that
        // are not open stay listed for later.
        internal static void RestoreLeftovers()
        {
            if (tracked.Count > 0) return;
            var left = new List<string>();
            foreach (string line in Read())
            {
                var parts = line.Split('\t');
                if (parts.Length != 3 || !GlobalObjectId.TryParse(parts[0], out var id) ||
                    !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) continue;
                if (GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is SkinnedMeshRenderer renderer && renderer && renderer.sharedMesh)
                {
                    int index = renderer.sharedMesh.GetBlendShapeIndex(parts[1]);
                    if (index >= 0 && renderer.GetBlendShapeWeight(index) != value)
                    {
                        renderer.SetBlendShapeWeight(index, value);
                        EditorSceneManager.MarkSceneDirty(renderer.gameObject.scene);
                    }
                }
                else
                    left.Add(line);
            }
            Write(left);
        }

        private static string[] Read() => File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Array.Empty<string>();

        private static void Write(List<string> lines)
        {
            if (lines.Count > 0) File.WriteAllLines(FilePath, lines);
            else File.Delete(FilePath);
        }
    }
}
