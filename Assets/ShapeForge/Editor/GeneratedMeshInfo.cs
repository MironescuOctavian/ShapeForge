using UnityEngine;

namespace ShapeForge
{
    // Stored inside every generated mesh asset, so Restore finds the original mesh. Users keep these assets across
    // updates: keep the field names, and raise version with a migration when the format has to change.
    internal sealed class GeneratedMeshInfo : ScriptableObject
    {
        internal const int CurrentVersion = 1;
        public int version = CurrentVersion;
        public Mesh original;
        public string diagnostic;
        public GeneratedShape[] shapes;

        internal GeneratedShape[] Entries => shapes ?? System.Array.Empty<GeneratedShape>();
    }

    [System.Serializable]
    internal struct GeneratedShape
    {
        public string name;
        public bool reverse;
        public SyncChange syncChange;
        public string bodyPath;
    }

    internal enum SyncChange
    {
        None = 0,
        AddedBinding = 1,
        AddedComponent = 2
    }
}
