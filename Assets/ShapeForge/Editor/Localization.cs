using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    internal enum Language { English = 0, Japanese = 1 }

    // Window text is written in English and looked up in a table for other languages. Text without an entry stays
    // in English. The language is kept per user in EditorPrefs and starts from the system language.
    internal static partial class Loc
    {
        private const string PreferenceKey = "ShapeForge.Language";
        private static Language? current;

        internal static readonly GUIContent[] Names = { new("English"), new("日本語") };

        internal static Language Current
        {
            get => current ??= (Language)EditorPrefs.GetInt(PreferenceKey,
                Application.systemLanguage == SystemLanguage.Japanese ? (int)Language.Japanese : (int)Language.English);
            set
            {
                current = value;
                EditorPrefs.SetInt(PreferenceKey, (int)value);
            }
        }

        internal static string T(string english)
        {
            if (string.IsNullOrEmpty(english) || Current == Language.English) return english;
            return Japanese.TryGetValue(english, out string text) ? text : english;
        }

        // Text with {0}-style places. The English template is the key.
        internal static string F(string english, params object[] values) => string.Format(T(english), values);

        internal static GUIContent C(string text, string tooltip = null) => new(T(text), T(tooltip));

        internal static GUIContent C(string text, Texture image, string tooltip) => new(T(text), image, T(tooltip));

        internal static IReadOnlyDictionary<string, string> JapaneseTable => Japanese;
    }
}
