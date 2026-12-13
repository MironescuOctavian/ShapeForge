using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    // Edit mode hides the garments it previews. Unity saves what is hidden, so a crash while editing would leave them
    // invisible. The hidden objects are listed in a file until they show again, and any left over return on the next start.
    internal static class HiddenPieces
    {
        private const string FilePath = "Library/ShapeForgeHiddenPieces.txt";

        [InitializeOnLoadMethod]
        private static void RestoreOnLoad() => EditorApplication.delayCall += Restore;

        internal static void Hide(List<GameObject> objects)
        {
            var ids = new List<string>(Read());
            foreach (var item in objects)
            {
                string id = GlobalObjectId.GetGlobalObjectIdSlow(item).ToString();
                if (!ids.Contains(id)) ids.Add(id);
            }
            Write(ids);
            foreach (var item in objects) SceneVisibilityManager.instance.Hide(item, false);
            ForgetUndo();
        }

        internal static void Show(List<GameObject> objects)
        {
            foreach (var item in objects) SceneVisibilityManager.instance.Show(item, false);
            ForgetUndo();
            Restore();
        }

        // Objects of scenes that are not open stay listed for later.
        internal static void Restore()
        {
            var ids = Read();
            if (ids.Length == 0) return;
            var left = new List<string>();
            foreach (string line in ids)
            {
                if (!GlobalObjectId.TryParse(line, out var id)) continue;
                if (GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is GameObject item && item)
                    SceneVisibilityManager.instance.Show(item, false);
                else
                    left.Add(line);
            }
            Write(left);
            ForgetUndo();
        }

        // Unity records visibility for undo, so Ctrl+Z after editing would hide the garments again.
        private static void ForgetUndo()
        {
            var state = typeof(SceneVisibilityManager).Assembly.GetType("UnityEditor.SceneVisibilityState");
            if (state == null) return;
            foreach (var item in Resources.FindObjectsOfTypeAll(state)) Undo.ClearUndo(item);
        }

        private static string[] Read() => File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Array.Empty<string>();

        private static void Write(List<string> ids)
        {
            if (ids.Count > 0) File.WriteAllLines(FilePath, ids);
            else File.Delete(FilePath);
        }
    }
}
