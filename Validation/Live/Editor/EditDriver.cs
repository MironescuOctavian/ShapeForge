using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ShapeForge.Live
{
    // Drives Edit Fit from scripts: opens a session, sends mouse and key events to the Scene View and captures both
    // windows to a PNG. For checking how the editing tools look and behave on real outfits.
    public static class EditDriver
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        private static EditorWindow Window => Resources.FindObjectsOfTypeAll<EditorWindow>().First(w => w.GetType().FullName == "ShapeForge.GeneratorWindow");
        private static SceneView View => SceneView.lastActiveSceneView;
        public static object Session => Window.GetType().GetField("editSession", Flags).GetValue(Window);

        public static string Start(string avatar, string pieces, string shape)
        {
            var root = GameObject.Find(avatar).transform;
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var body = renderers.First(r => r.sharedMesh && r.sharedMesh.GetBlendShapeIndex(shape) >= 0 && r.name.EndsWith("body"));
            var outfits = pieces.Split(',').Select(name => renderers.First(r => r.name == name)).ToArray();
            var start = Window.GetType().GetMethod("StartEdit", Flags);
            var method = Enum.Parse(start.GetParameters()[3].ParameterType, "Fabric");
            start.Invoke(Window, new[] { body, outfits, shape, method, null, null });
            return "error: " + Get("error");
        }

        public static void Stop()
        {
            Call("DiscardChanges");
            Window.GetType().GetMethod("ShowGenerator", Flags).Invoke(Window, null);
        }

        public static object Get(string name)
        {
            var type = Session.GetType();
            var field = type.GetField(name, Flags);
            return field != null ? field.GetValue(Session) : type.GetProperty(name, Flags).GetValue(Session);
        }

        public static void Set(string name, object value)
        {
            var field = Session.GetType().GetField(name, Flags);
            field.SetValue(Session, field.FieldType.IsEnum ? Enum.Parse(field.FieldType, value.ToString()) : value);
        }

        public static object Call(string name, params object[] args)
        {
            var method = Session.GetType().GetMethods(Flags).First(m => m.Name == name && m.GetParameters().Length == args.Length);
            var types = method.GetParameters();
            for (int i = 0; i < args.Length; i++)
                if (types[i].ParameterType.IsEnum) args[i] = Enum.Parse(types[i].ParameterType, args[i].ToString());
            return method.Invoke(Session, args);
        }

        // Yaw 0 looks at the avatar's front.
        public static void Look(float yaw, float pitch, float size, Vector3 offset) =>
            View.LookAtDirect((Vector3)Get("focus") + offset, Quaternion.Euler(pitch, 180 + yaw, 0), size);

        // Screen position of a world point in the Scene View's own GUI space, as mouse events use it.
        public static Vector2 Screen(Vector3 world)
        {
            var point = View.camera.WorldToViewportPoint(world);
            float scale = EditorGUIUtility.pixelsPerPoint;
            return new Vector2(point.x * View.camera.pixelWidth / scale, (1 - point.y) * View.camera.pixelHeight / scale);
        }

        // Window events count from the window's corner; the Scene View's toolbar sits above its camera.
        public static void Mouse(EventType type, Vector2 position, EventModifiers modifiers = EventModifiers.None, int clicks = 1)
        {
            float top = View.position.height - View.camera.pixelHeight / EditorGUIUtility.pixelsPerPoint;
            View.SendEvent(new Event { type = type, mousePosition = position + new Vector2(0, top), button = 0, modifiers = modifiers, clickCount = clicks });
        }

        public static void Drag(Vector2 from, Vector2 to, int steps, EventModifiers modifiers = EventModifiers.None)
        {
            Mouse(EventType.MouseMove, from, modifiers);
            Mouse(EventType.MouseDown, from, modifiers);
            for (int i = 1; i <= steps; i++)
            {
                Mouse(EventType.MouseDrag, Vector2.Lerp(from, to, i / (float)steps), modifiers);
                Set("nextDragUpdate", 0.0);
                Call("Update");
            }
            Mouse(EventType.MouseUp, to, modifiers);
        }

        // Keys only reach a focused view.
        public static void Key(KeyCode key, EventModifiers modifiers = EventModifiers.None)
        {
            View.Focus();
            View.SendEvent(new Event { type = EventType.KeyDown, keyCode = key, modifiers = modifiers });
        }

        // Takes back every edit and returns how many steps are left, 0 when it worked.
        public static int UndoAll()
        {
            int Steps() => ((System.Collections.ICollection)Get("brushUndo")).Count;
            for (int i = Steps(); i > 0 && Steps() > 0; i--) Key(KeyCode.Z, EventModifiers.Control);
            return Steps();
        }

        public static void Shot(string path)
        {
            var scene = Grab(View);
            var panel = Grab(Window);
            int height = Mathf.Max(scene.height, panel.height);
            var sheet = new Texture2D(scene.width + panel.width, height, TextureFormat.RGB24, false);
            sheet.SetPixels(0, height - scene.height, scene.width, scene.height, scene.GetPixels());
            sheet.SetPixels(scene.width, height - panel.height, panel.width, panel.height, panel.GetPixels());
            File.WriteAllBytes(path, sheet.EncodeToPNG());
            foreach (var texture in new[] { scene, panel, sheet }) UnityEngine.Object.DestroyImmediate(texture);
        }

        private static Texture2D Grab(EditorWindow window)
        {
            var host = typeof(EditorWindow).GetField("m_Parent", Flags).GetValue(window);
            host.GetType().GetMethod("RepaintImmediately", Flags, null, Type.EmptyTypes, null).Invoke(host, null);
            float scale = EditorGUIUtility.pixelsPerPoint;
            int width = (int)(window.position.width * scale), height = (int)(window.position.height * scale);
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            host.GetType().GetMethod("GrabPixels", Flags).Invoke(host, new object[] { target, new Rect(0, 0, width, height) });
            var old = RenderTexture.active;
            RenderTexture.active = target;
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            RenderTexture.active = old;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            if (SystemInfo.graphicsUVStartsAtTop)
            {
                var pixels = texture.GetPixels32();
                var flipped = new Color32[pixels.Length];
                for (int y = 0; y < height; y++) Array.Copy(pixels, y * width, flipped, (height - 1 - y) * width, width);
                texture.SetPixels32(flipped);
            }
            texture.Apply();
            return texture;
        }
    }
}
