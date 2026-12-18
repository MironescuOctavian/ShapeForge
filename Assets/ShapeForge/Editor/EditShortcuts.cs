#if UNITY_2023_1_OR_NEWER
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace ShapeForge
{
    // Ctrl+Z and Ctrl+Y belong to the cloth edits while editing. A window only sees a key when something in it has
    // keyboard focus; without these shortcuts Unity's own undo would take the rest and change the scene instead.
    // Unity 2022 has no public shortcut contexts: there the keys undo cloth edits while the Scene View or the
    // ShapeForge window has focus.
    internal sealed class EditShortcuts : IShortcutContext
    {
        private readonly FitPreview session;

        internal EditShortcuts(FitPreview session) => this.session = session;

        public bool active => session.TakesShortcuts;

        [Shortcut("ShapeForge/Undo Edit", typeof(EditShortcuts), KeyCode.Z, ShortcutModifiers.Action)]
        private static void Undo(ShortcutArguments arguments) => ((EditShortcuts)arguments.context).session.UndoEdit();

        [Shortcut("ShapeForge/Redo Edit", typeof(EditShortcuts), KeyCode.Y, ShortcutModifiers.Action)]
        private static void Redo(ShortcutArguments arguments) => ((EditShortcuts)arguments.context).session.RedoEdit();
    }
}
#endif
