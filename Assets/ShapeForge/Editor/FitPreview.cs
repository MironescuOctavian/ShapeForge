using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ShapeForge
{
    internal sealed partial class FitPreview
    {
        private static readonly Unity.Profiling.ProfilerMarker FitSample = new("ShapeForge.Edit.ComputeFit");
        private static readonly Unity.Profiling.ProfilerMarker MeshSample = new("ShapeForge.Edit.BuildMesh");
        private static readonly Unity.Profiling.ProfilerMarker BakeSample = new("ShapeForge.Preview.Bake");
        private static readonly Unity.Profiling.ProfilerMarker BrushSample = new("ShapeForge.Preview.Brush");
        private static readonly Unity.Profiling.ProfilerMarker ClippingSample = new("ShapeForge.Preview.Clipping");

        private sealed class Piece
        {
            internal bool[] Protection;
            internal bool[] Selection;
            internal int[] SelectedVertices = Array.Empty<int>();
            internal sbyte[] Visibility;
            internal int VisibilityVersion = -1;
            internal int SelectionCount;
            internal bool[] BrushBoundary;
            internal Vector3[] RestWorld;
            internal SkinnedMeshRenderer Renderer;
            internal Mesh Baked;
            internal SkinnedMeshRenderer Source;
            internal Mesh Original;
            internal Vector3[] Draft;
            internal Material[] Materials;
            internal MaterialPropertyBlock[] MaterialProperties;
            internal Vector3[] World;
            internal Vector3[] WorldNormals;
            internal ShapeTransfer.TriangleSurface PickSurface;
            internal bool PickSurfaceDirty;
            internal int[] BrushWeld;
            internal ShapeTransfer.TriangleSurface BrushSurface;
            internal Vector3[] BrushRest;
            internal List<(int Target, float Length)>[] BrushEdges;
            internal bool SceneVisible = true;
            internal bool HiddenBySession;
            internal (int A, int B, int First, int Second)[] OutlineEdges;
            internal (int A, int B, int C)[] Faces;
        }

        private readonly List<Piece> pieces = new();
        private readonly List<Mesh> generated = new();
        // Outfit pieces that already carry the shape are not edited, but they follow the preview weight so they match the edited pieces.
        private readonly List<(SkinnedMeshRenderer Renderer, int Index, float Original)> companions = new();
        private PreviewRenderUtility preview;
        private Vector3 focus;
        private float size;
        private SkinnedMeshRenderer body;
        private string targetShape = "";
        private enum Brush { Grab, PushOut, Smooth, Multiply, ClearSkin, ElasticDeform, Protect, Unprotect, Restore, Relax }
        private static readonly Brush[] SculptBrushes = { Brush.Grab, Brush.ElasticDeform, Brush.PushOut, Brush.Smooth, Brush.Multiply };
        private static readonly string[] SculptBrushNames = { "Grab", "Elastic Deform", "Push Out", "Smooth Transfer", "Multiply" };
        private enum Tool { Inspect, Sculpt, Vertices, Clipping, Restore, Relax }
        private Tool tool;
        private Brush sculptBrush;
        private Tool cleanupTool = Tool.Relax;
        private bool clippingBrush = true;
        private Brush brushMode;
        private float brushStrength = .5f;
        private float brushGapMm = .5f;
        private int brushReference;
        private bool restoreOriginal;
        private bool boxMode;
        private bool showAllVertices;
        private bool boxDragging;
        private int boxControl;
        private Vector2 boxStart, boxEnd;
        private bool stampQueued;
        private Rect stampViewport;
        private Vector2 stampPosition, lastStampPosition;
        private bool stampThroughBody;
        private bool SurfaceBrush => brushMode is Brush.ClearSkin or Brush.Restore or Brush.Relax;
        private bool PaintBrush => SurfaceBrush || brushMode is Brush.Multiply or Brush.Protect or Brush.Unprotect;
        private float transferMultiplier = 1.2f;
        private Vector3[] strokeNormals;
        private Vector3[] strokeSmooth;
        private bool sculpt;
        private float vertexSize = 4;
        private bool showClipMarkers = true;
        private float brushRadius = .015f;
        private readonly Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask)> brushUndo = new();
        private readonly Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask)> brushRedo = new();
        private SceneView editView;
        private bool sceneEditing;
        private double meshPulseStarted = -1;
        private double lastScenePulse;
        private Camera EditCamera => editView ? editView.camera : preview.camera;
        private bool movingSelection;
        private Vector3[] priorCorrection;
        private Vector3[] priorDraft;
        private bool[] priorProtection;
        private bool priorUnsaved;
        private float[] strokeFalloff;
        private float relaxStrength = .2f;
        private float BrushStrength
        {
            get => brushMode == Brush.Relax ? relaxStrength : brushStrength;
            set { if (brushMode == Brush.Relax) relaxStrength = value; else brushStrength = value; }
        }
        private const float ControlHeight = 25;
        private static readonly Color Chrome = new(.15f, .15f, .15f);
        private static readonly Color RuleColor = new(.31f, .31f, .31f);
        private static readonly Color Gold = new(.93f, .72f, .39f);
        private GUIStyle floatingButton;
        private GUIStyle floatingLabel;
        private string controlHelp;
        private int selectedMesh = -1;
        private GUIContent[] scopeNames;
        private Piece ScopedPiece => selectedMesh < 0 ? null : pieces[selectedMesh + 1];
        private string ScopeName => scopeNames[selectedMesh + 1].text;
        private IEnumerable<Piece> ScopedCloth()
        {
            for (int i = 1; i < pieces.Count; i++)
                if ((selectedMesh < 0 || i == selectedMesh + 1) && IsVisible(pieces[i])) yield return pieces[i];
        }
        private int ScopeSelectionCount
        {
            get
            {
                int count = 0;
                foreach (var piece in ScopedCloth()) count += piece.SelectionCount;
                return count;
            }
        }
        private bool isolateMesh;
        private GUIContent[] editableNames;
        private bool cullBackfaces = true;
        private bool zTest = true;
        private bool[] strokeVisible;
        private bool strokeThroughBody;
        private bool hoverThroughBody;
        private Piece hoverBrushPiece;
        private Vector3 hoverBrushCenter;
        private (int A, int B, int C) hoverBrushFace;
        private float hoverBrushRadius;
        private int hoverBrushAxes;
        private List<(float[] Distances, Vector3 Sign)> hoverBrushes;
        private bool visibilityThroughBody;
        private IEnumerator<int> clippingWork;
        private int visibilityVersion;
        private Vector3 visibilityOrigin;
        private Quaternion visibilityRotation;
        private bool visibilityOrthographic;
        private static readonly int[] Presets = { 0, 50, 100 };
        private sealed class ClippingPatch
        {
            internal Vector3 Point;
            internal Color Color;
            internal int Other;
            internal int Target;
            internal int Samples;
            internal float Depth;
            internal bool Existing;
        }

        private readonly List<ClippingPatch> crossings = new();
        private int activePatch = -1;
        private string[] patchLabels = Array.Empty<string>();
        private Mesh patchBaseMesh;
        private Piece patchPiece;
        private Mesh patchPreviewMesh;
        private Vector3[] patchMotion;
        private string patchFeedback;
        private bool unsavedEdits;
        private bool PreviewingPatch => patchBaseMesh != null;
        private string status;
        private Piece strokePiece;
        private bool straighten;
        private Piece spanPiece;
        private Vector3 spanStart;
        private Vector3 spanEnd;
        private Vector3 spanMiddle;
        private bool spanHasMiddle;
        private bool spanHasEnd;
        private float spanWidthMm = 6;
        private (int A, int B, int C) spanMiddleFace, spanEndFace;
        private (int A, int B, int C) spanSeed;
        private Vector3[] spanOffsets;
        private float spanStrength = .75f;
        private Vector3[] strokeStart;
        private List<(float[] Distances, Vector3 Sign)> strokeBrushes;
        private int symmetryAxes;
        private Vector3 strokeCenter;
        private (int A, int B, int C) strokeFace;
        private Vector2 strokeCurrent;
        private bool strokeInDepth;
        private Vector2 hoverMouse;
        private Vector2 strokeMouse;
        private float strokeDepth;
        private int strokeControl;
        private bool strokeMoved;
        private bool pendingDrag;
        private float dragHeight;
        private double nextDragUpdate;
        private float weight = 100;
        private float[] frameWeights = { 100 };
        private bool EditableFrame => weight > 0 && Array.IndexOf(frameWeights, weight) >= 0;
        private string error;

        private readonly GeneratorWindow host;
        internal bool Active => preview != null;
        internal bool HasEdits => unsavedEdits;

        internal FitPreview(GeneratorWindow host = null) => this.host = host;

        internal void Start(SkinnedMeshRenderer body, SkinnedMeshRenderer[] outfits, string shape,
            TransferMethod method = TransferMethod.Fabric, BodyReference mode = BodyReference.Neutral,
            SkinnedMeshRenderer[] existing = null, IReadOnlyDictionary<SkinnedMeshRenderer, TransferMethod> pieceMethods = null)
        {
            settingsScroll = Vector2.zero;
            try
            {
                Build(body, outfits, shape, method, mode, pieceMethods);
                if (Active) TrackCompanions(existing);
                SelectTool(Tool.Inspect);
                if (!Application.isBatchMode && Active)
                {
                    ShowPreparation("Opening Scene View…", .95f);
                    BeginSceneEditing();
                }
            }
            finally
            {
                if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
            }
        }

        private void Repaint()
        {
            if (host) host.EditChanged();
        }

        private LayerFit previewFit;

        private static void ShowPreparation(string message, float progress)
        {
            if (!Application.isBatchMode)
                EditorUtility.DisplayProgressBar("ShapeForge · Preparing Edit", message, progress);
        }

        private void Build(SkinnedMeshRenderer body, SkinnedMeshRenderer[] outfits, string shape, TransferMethod method, BodyReference mode,
            IReadOnlyDictionary<SkinnedMeshRenderer, TransferMethod> pieceMethods)
        {
            Release();
            error = null;
            status = null;
            this.body = body;
            targetShape = shape;
            try
            {
                ShowPreparation("Reading the body shape…", .05f);
                preview = new PreviewRenderUtility();
                weight = 100;
                var region = ShapeTransfer.ShapeBounds(body, targetShape, mode);
                focus = region.center;
                size = Mathf.Max(region.size.magnitude * 0.6f, 0.02f);

                AddPiece(body, body.sharedMesh);
                if (mode == BodyReference.Neutral)
                    for (int i = 0; i < body.sharedMesh.blendShapeCount; i++) pieces[0].Renderer.SetBlendShapeWeight(i, 0);
                ShowPreparation("Calculating the cloth fit…", .2f);
                using (FitSample.Auto())
                    previewFit = new LayerFit(body, outfits, targetShape, method, mode, pieceMethods);
                frameWeights = previewFit.Weights;
                for (int i = 0; i < outfits.Length; i++)
                {
                    var outfit = outfits[i];
                    ShowPreparation($"Building {outfit.name}…", .5f + .35f * i / outfits.Length);
                    Mesh mesh;
                    using (MeshSample.Auto())
                        mesh = previewFit.Build(outfit, out _);
                    generated.Add(mesh);
                    AddPiece(outfit, mesh);
                }
                editableNames = Array.ConvertAll(outfits, outfit => new GUIContent(outfit.name));
                scopeNames = new GUIContent[editableNames.Length + 1];
                scopeNames[0] = new GUIContent("All Cloth");
                Array.Copy(editableNames, 0, scopeNames, 1, editableNames.Length);
                selectedMesh = -1;
                isolateMesh = false;
                ShowPreparation("Preparing meshes for Scene View…", .85f);
                Bake();
            }
            catch (Exception exception)
            {
                Release();
                error = exception.Message;
            }
            Repaint();
        }

        private void AddPiece(SkinnedMeshRenderer source, Mesh mesh)
        {
            var go = new GameObject("Fit Preview") { hideFlags = HideFlags.HideAndDontSave };
            preview.AddSingleGO(go);
            go.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            go.transform.localScale = source.transform.lossyScale;
            var renderer = go.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh;
            renderer.rootBone = source.rootBone;
            renderer.bones = source.bones;
            renderer.sharedMaterials = source.sharedMaterials;
            renderer.enabled = false;
            for (int i = 0; i < source.sharedMesh.blendShapeCount; i++)
                renderer.SetBlendShapeWeight(i, source.GetBlendShapeWeight(i));
            var materials = renderer.sharedMaterials;
            var properties = new MaterialPropertyBlock[materials.Length];
            var rendererProperties = new MaterialPropertyBlock();
            source.GetPropertyBlock(rendererProperties);
            for (int i = 0; i < properties.Length; i++)
            {
                var block = new MaterialPropertyBlock();
                source.GetPropertyBlock(block, i);
                properties[i] = block.isEmpty ? (rendererProperties.isEmpty ? null : rendererProperties) : block;
            }
            pieces.Add(new Piece
            {
                Renderer = renderer, Source = source, Original = source.sharedMesh,
                Materials = materials, MaterialProperties = properties, Baked = new Mesh { hideFlags = HideFlags.HideAndDontSave }
            });
        }

        private void Bake()
        {
            InvalidateVertexVisibility();
            ClearClipping();
            foreach (var piece in pieces)
                BakePiece(piece);
            SyncCompanions();
        }

        private void TrackCompanions(SkinnedMeshRenderer[] existing)
        {
            if (existing == null) return;
            foreach (var renderer in existing)
            {
                int index = renderer && renderer.sharedMesh ? renderer.sharedMesh.GetBlendShapeIndex(targetShape) : -1;
                if (index < 0 || pieces.Exists(piece => piece.Source == renderer)) continue;
                companions.Add((renderer, index, renderer.GetBlendShapeWeight(index)));
            }
            SyncCompanions();
        }

        private void SyncCompanions()
        {
            foreach (var companion in companions)
                if (companion.Renderer) companion.Renderer.SetBlendShapeWeight(companion.Index, weight);
        }

        private void RestoreCompanions()
        {
            foreach (var companion in companions)
                if (companion.Renderer) companion.Renderer.SetBlendShapeWeight(companion.Index, companion.Original);
            companions.Clear();
        }

        private void BakePiece(Piece piece)
        {
            using var sample = BakeSample.Auto();
            var renderer = piece.Renderer;
            renderer.SetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(targetShape), piece.Source == body && previewFit.Reverse ? 100 - weight : weight);
            renderer.BakeMesh(piece.Baked, true);
            var toWorld = renderer.localToWorldMatrix;
            piece.World = Array.ConvertAll(piece.Baked.vertices, toWorld.MultiplyPoint3x4);
            var normalsToWorld = renderer.worldToLocalMatrix.transpose;
            piece.WorldNormals = Array.ConvertAll(piece.Baked.normals, normalsToWorld.MultiplyVector);
            piece.PickSurfaceDirty = true;
            if (outlinePiece == piece) outlinePiece = null;
            if (sceneEditing) SceneView.RepaintAll();
            piece.Faces ??= new List<(int A, int B, int C)>(Triangles(piece.Baked)).ToArray();
        }

        internal void DrawSettings(float width)
        {
            using (new EditorGUILayout.VerticalScope(settingsPadding, GUILayout.ExpandHeight(false)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(30)))
                    {
                        GUILayout.Space(4);
                        if (OverlayButton(new GUIContent("‹", "Back: return to the Generator and keep the current draft."), false,
                            GUILayout.Width(26)))
                        {
                            host.ShowGenerator();
                            GUIUtility.ExitGUI();
                        }
                    }
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        GUILayout.Label("Edit fit", EditorStyles.largeLabel);
                        GUILayout.Label($"{(body ? body.name : "Body")} / {targetShape}", EditorStyles.miniLabel);
                    }
                    if (Active)
                    {
                        if (OverlayButton(new GUIContent(unsavedEdits ? "Discard" : "End Edit",
                            unsavedEdits ? "End Edit Mode and discard unsaved corrections." : "End Edit Mode."),
                            false, GUILayout.Width(68)))
                        {
                            if (!unsavedEdits || EditorUtility.DisplayDialog("Discard ShapeForge edits?",
                                "Discard corrections from this session?", "Discard", "Keep editing"))
                            {
                                DiscardChanges();
                                host.ShowGenerator();
                            }
                            GUIUtility.ExitGUI();
                        }
                        using (new EditorGUI.DisabledScope(!unsavedEdits || strokePiece != null || PreviewingPatch))
                            if (ToolbarButton(new GUIContent("Save Corrections", "Save the corrected fit as restorable meshes."),
                                true, ButtonStyle.Primary, GUILayout.Width(126))) { FinishSaving(); GUIUtility.ExitGUI(); }
                    }
                }
                if (error != null) EditorGUILayout.HelpBox(error, MessageType.Warning);
                if (!Active)
                {
                    if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, MessageType.Info);
                    return;
                }

                HandleEditKeys();
                if (Event.current.type == EventType.Repaint) controlHelp = null;
                DrawRowDivider();
                float bodyHeight = Mathf.Min(settingsContentHeight + 4, Mathf.Max(110, host.position.height - 120));
                using (var scroll = new EditorGUILayout.ScrollViewScope(settingsScroll, GUILayout.Height(bodyHeight)))
                {
                    settingsScroll = scroll.scrollPosition;
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(false)))
                    {
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label("Cloth & Fit", EditorStyles.boldLabel);
                            DrawSettingsBody(width - 53);
                        }
                        DrawRowDivider();
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            using (new EditorGUI.DisabledScope(PreviewingPatch)) DrawHistory();
                            GUILayout.Label(unsavedEdits ? "Unsaved corrections" : "No unsaved corrections", EditorStyles.miniLabel);
                        }
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label("Tools", EditorStyles.boldLabel);
                            using (new EditorGUI.DisabledScope(PreviewingPatch))
                                using (new EditorGUILayout.HorizontalScope()) DrawEditTools();
                        }
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label("Tool settings", EditorStyles.boldLabel);
                            DrawToolControls(width - 53);
                            if (!string.IsNullOrEmpty(status)) EditorGUILayout.LabelField(status, EditorStyles.wordWrappedMiniLabel);
                        }
                    }
                    if (Event.current.type == EventType.Repaint)
                    {
                        float measured = GUILayoutUtility.GetLastRect().height;
                        if (measured > 0 && !Mathf.Approximately(settingsContentHeight, measured))
                        {
                            settingsContentHeight = measured;
                            Repaint();
                        }
                    }
                }

            }
            if (GUI.changed && sceneEditing) SceneView.RepaintAll();
        }

        private Vector2 settingsScroll;
        private float settingsContentHeight = 245;
        private readonly GUIStyle settingsPadding = new() { padding = new RectOffset(12, 12, 10, 10) };

        private void DrawSettingsBody(float width)
        {
            if (width < 535)
            {
                DrawOutfitPieces(compact: true);
                DrawRowDivider();
                DrawFitPanel();
                return;
            }
            float listWidth = Mathf.Clamp(width * .26f, 150, 215);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(listWidth))) DrawOutfitPieces(compact: false);
                if (Event.current.type == EventType.Repaint)
                {
                    var list = GUILayoutUtility.GetLastRect();
                    EditorGUI.DrawRect(new Rect(list.xMax + 6, list.y, 1, list.height), RuleColor);
                }
                GUILayout.Space(14);
                using (new EditorGUILayout.VerticalScope()) DrawFitPanel();
            }
        }

        private void DrawOutfitPieces(bool compact)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Cloth pieces", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{editableNames.Length} editable", EditorStyles.miniLabel);
            }
            using (new EditorGUI.DisabledScope(PreviewingPatch))
            {
                DrawOutfitPiece(-1);
                if (compact)
                {
                    for (int i = 0; i < editableNames.Length; i += 2)
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            DrawOutfitPiece(i);
                            if (i + 1 < editableNames.Length) DrawOutfitPiece(i + 1);
                        }
                }
                else
                    for (int i = 0; i < editableNames.Length; i++) DrawOutfitPiece(i);
                using (new EditorGUI.DisabledScope(ScopedPiece == null))
                {
                    bool isolate = EditorGUILayout.ToggleLeft("Isolate cloth", isolateMesh);
                    if (isolate != isolateMesh) SetIsolateMesh(isolate);
                }
            }
        }

        private void DrawOutfitPiece(int index)
        {
            bool active = index == selectedMesh;
            string name = scopeNames[index + 1].text;
            if (ToolbarButton(new GUIContent(active ? $"◆  {name}" : name, $"Select {name} in Scene View."),
                active, ButtonStyle.Row, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true)) && !active)
                SelectMesh(index);
        }

        private void DrawFitPanel()
        {
            using (new EditorGUILayout.HorizontalScope()) DrawSceneWeight();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(PreviewingPatch)) DrawFramePicker();
                if (!EditableFrame)
                    GUILayout.Label("Inspection only at this weight.", EditorStyles.wordWrappedMiniLabel, GUILayout.MinWidth(0));
            }
            using (new EditorGUI.DisabledScope(PreviewingPatch))
                DrawToolButton(Tool.Inspect, "Select Cloth", "Pick cloth in Scene View without applying an edit.");

        }

        private void HandleEditKeys()
        {
            var input = Event.current;
            if (input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape)
            {
                if (PreviewingPatch) CancelPatchPreview();
                else if (strokePiece != null) CancelStroke();
                else if (straighten) ClearSpan();
                else { HandleBoxShortcut(); return; }
                input.Use();
            }
            if (PreviewingPatch) return;
            HandleHistoryShortcut();
            HandleBoxShortcut();
            HandleSpanShortcut();
        }
        private void LastControlHelp(string tip) => SetControlHelp(GUILayoutUtility.GetLastRect(), tip);

        private void SetControlHelp(Rect rect, string tip)
        {
            if (Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(tip) && rect.Contains(Event.current.mousePosition))
                controlHelp = tip;
        }

        private void DrawToolControls(float width)
        {
            int selectedCount = ScopeSelectionCount;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(ScopeName, EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                if (selectedCount > 0)
                {
                    GUILayout.Label($"{selectedCount} selected", EditorStyles.miniLabel);
                    if (!PreviewingPatch && OverlayButton(new GUIContent("Clear", "Clear vertex selection."))) ClearScopedSelection();
                }
            }
            if (PreviewingPatch)
            {
                DrawPatchControls();
                return;
            }
            if (tool is Tool.Restore or Tool.Relax)
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawToolButton(Tool.Relax, "Relax", "Even out vertex spacing.");
                    DrawToolButton(Tool.Restore, "Restore Brush", "Recover the generated fit or original cloth shape.");
                }
            if (tool == Tool.Clipping) DrawClippingActions();
            if (sculpt)
            {
                DrawBrushSettings();
                using (new EditorGUILayout.HorizontalScope()) DrawMirror();
                if (SurfaceBrush) DrawSurfaceBrushSettings(width);
            }
            if (tool == Tool.Vertices)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (OverlayButton(new GUIContent("Straighten Span", "Pick each attachment and the middle of the cloth strip."), straighten))
                    {
                        SetVertexMode(!straighten);
                        GUIUtility.ExitGUI();
                    }
                    DrawVertexSize();
                    if (!straighten) showAllVertices = EditorGUILayout.ToggleLeft("Show all vertices", showAllVertices, GUILayout.Width(118));
                }
                if (straighten)
                    DrawSpanSettings();
                using (new EditorGUI.DisabledScope(!EditableFrame || selectedCount == 0 || strokePiece != null))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (OverlayButton(new GUIContent("Lock Transfer", "Keep selected vertices at their original positions."))) foreach (var piece in ScopedCloth()) if (piece.SelectionCount > 0) SetSelectionProtection(piece, true);
                    if (OverlayButton(new GUIContent("Unlock Transfer", "Allow transfer on selected vertices."))) foreach (var piece in ScopedCloth()) if (piece.SelectionCount > 0) SetSelectionProtection(piece, false);
                }
            }
            if (tool == Tool.Clipping && !clippingBrush && crossings.Count > 0)
            {
                DrawPatchControls();
            }
            if (tool == Tool.Vertices || sculpt)
                using (new EditorGUILayout.HorizontalScope()) DrawVisibility();
            EditorGUILayout.LabelField(controlHelp ?? ToolHint(), EditorStyles.wordWrappedMiniLabel);
        }

        private static void DrawOutline(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1, rect.y, 1, rect.height), color);
        }

        private static void DrawRowDivider()
        {
            var rect = GUILayoutUtility.GetRect(1, 9, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(rect.x, Mathf.Floor(rect.center.y), rect.width, 1), RuleColor);
        }

        private static void ToolbarLabel(string text, float width) =>
            GUILayout.Label(text, EditorStyles.whiteMiniLabel, GUILayout.Width(width), GUILayout.Height(ControlHeight));

        private string ToolHint()
        {
            if (!EditableFrame && (sculpt || straighten)) return "Choose an authored frame to edit.";
            if (sculpt) return BrushHint();
            if (straighten) return spanPiece == null ? "Click the first attachment point." :
                !spanHasMiddle ? "Click the middle of the strip." :
                !spanHasEnd ? "Click the other attachment point." : "Adjust width and strength, then apply.";
            if (boxMode) return ScopeSelectionCount > 0 ? "Drag a Move handle to reposition that cloth patch." : "Click or box-select. Shift adds, Ctrl or Cmd removes.";
            if (tool == Tool.Clipping) return "Scan the cloth in scope against the body and visible cloth pieces.";
            return "Click a visible cloth piece to select it. Choose a tool to edit.";
        }

        private void DrawPatchControls()
        {
            if (!PreviewingPatch)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label($"Clipping patches ({crossings.Count})", EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    showClipMarkers = EditorGUILayout.ToggleLeft("Show markers", showClipMarkers, GUILayout.Width(93));
                    using (new EditorGUI.DisabledScope(activePatch < 0 || !EditableFrame || strokePiece != null))
                        if (OverlayButton(new GUIContent("Preview Fix", "Preview a local correction. Apply to keep it.")))
                        {
                            BeginPatchPreview();
                            GUIUtility.ExitGUI();
                        }
                }
                for (int index = 0; index < crossings.Count; index++)
                {
                    if (!ToolbarButton(new GUIContent(patchLabels[index + 1], "Focus this patch in Scene View."),
                        index == activePatch, ButtonStyle.Row, GUILayout.ExpandWidth(true))) continue;
                    activePatch = index;
                    if (editView)
                    {
                        editView.pivot = crossings[index].Point;
                        editView.Repaint();
                    }
                    Repaint();
                }
                return;
            }

            GUILayout.Label(patchLabels[activePatch + 1], EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            brushGapMm = EditorGUILayout.Slider("Gap (mm)", brushGapMm, 0, 10);
            brushStrength = EditorGUILayout.Slider("Strength", brushStrength, .05f, 1f);
            if (EditorGUI.EndChangeCheck()) UpdatePatchPreview();
            if (!string.IsNullOrEmpty(patchFeedback))
                OverlayLabel(patchFeedback, EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (OverlayButton(new GUIContent("Cancel", "Discard this preview (Esc).")))
                {
                    CancelPatchPreview();
                    GUIUtility.ExitGUI();
                }
                using (new EditorGUI.DisabledScope(patchMotion == null))
                    if (ToolbarButton(new GUIContent("Apply Fix", "Keep this correction."), true, ButtonStyle.Primary))
                    {
                        ApplyPatchPreview();
                        GUIUtility.ExitGUI();
                    }
            }
        }

        private void DrawVertexSize()
        {
            GUILayout.Label("Vertex size", EditorStyles.whiteMiniLabel, GUILayout.Width(64));
            vertexSize = EditorGUILayout.Slider(vertexSize, 2, 10, GUILayout.Width(106));
            LastControlHelp("Set the displayed size of vertex markers.");
        }

        private enum ButtonStyle { Standard, Primary, Row }

        private bool OverlayButton(GUIContent content, bool active = false, params GUILayoutOption[] options) =>
            ToolbarButton(content, active, ButtonStyle.Standard, options);

        private bool ToolbarButton(GUIContent content, bool active, ButtonStyle style, params GUILayoutOption[] options) =>
            ToolbarButton(content, active, style, out _, options);

        private bool ToolbarButton(GUIContent content, bool active, ButtonStyle style, out Rect button, params GUILayoutOption[] options)
        {
            if (floatingButton == null)
            {
                floatingButton = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(9, 9, 0, 0),
                    fixedHeight = ControlHeight,
                    margin = new RectOffset(2, 2, 0, 0),
                    stretchWidth = false
                };
                floatingButton.normal.textColor = new Color(.93f, .96f, 1f);
                floatingButton.hover.textColor = Color.white;
                floatingButton.active.textColor = Color.white;
            }
            floatingButton.alignment = style == ButtonStyle.Row ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            var oldColor = floatingButton.normal.textColor;
            var oldHover = floatingButton.hover.textColor;
            var oldActive = floatingButton.active.textColor;
            bool primary = style == ButtonStyle.Primary && GUI.enabled;
            if (primary) floatingButton.normal.textColor = new Color(.13f, .13f, .13f);
            else if (active) floatingButton.normal.textColor = Color.white;
            if (primary) floatingButton.hover.textColor = floatingButton.active.textColor = floatingButton.normal.textColor;
            // Give cloth rows the same layout width regardless of their label or selection icon.
            var layoutContent = style == ButtonStyle.Row ? GUIContent.none : content;
            button = GUILayoutUtility.GetRect(layoutContent, floatingButton, options);
            if (Event.current.type == EventType.Repaint)
            {
                bool hover = GUI.enabled && button.Contains(Event.current.mousePosition);
                var fill = primary ? new Color(.76f, .76f, .76f) : active ? new Color(.30f, .30f, .30f) : new Color(.21f, .21f, .21f);
                if (!GUI.enabled) fill = new Color(.125f, .125f, .135f);
                else if (hover) fill = Color.Lerp(fill, Color.white, .075f);
                EditorGUI.DrawRect(button, fill);
                DrawOutline(button, active && GUI.enabled ? new Color(.58f, .58f, .58f) : RuleColor);
            }
            SetControlHelp(button, content.tooltip);
            bool clicked = GUI.Button(button, new GUIContent(content.text, content.image), floatingButton);
            floatingButton.normal.textColor = oldColor;
            floatingButton.hover.textColor = oldHover;
            floatingButton.active.textColor = oldActive;
            return clicked;
        }

        private void OverlayLabel(string label, GUIStyle source)
        {
            floatingLabel ??= new GUIStyle(EditorStyles.wordWrappedMiniLabel);
            if (floatingLabel.fontStyle != source.fontStyle || floatingLabel.fontSize != source.fontSize)
            {
                floatingLabel.fontStyle = source.fontStyle;
                floatingLabel.fontSize = source.fontSize;
            }
            floatingLabel.normal.textColor = new Color(.93f, .96f, 1f);
            EditorGUILayout.LabelField(label, floatingLabel);
        }

        private void SetFitWeight(float next)
        {
            EndStroke();
            ClearSpan();
            weight = next;
            Bake();
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }
        private void DrawHistory()
        {
            using (new EditorGUI.DisabledScope(brushUndo.Count == 0 || strokePiece != null))
                if (OverlayButton(new GUIContent("↶ Undo", "Undo the last preview edit (Ctrl+Z)."), false, GUILayout.Width(62)))
                    MoveHistory(brushUndo, brushRedo);
            using (new EditorGUI.DisabledScope(brushRedo.Count == 0 || strokePiece != null))
                if (OverlayButton(new GUIContent("↷ Redo", "Redo the last preview edit (Ctrl+Y)."), false, GUILayout.Width(62)))
                    MoveHistory(brushRedo, brushUndo);
        }

        private void DrawEditTools()
        {
            DrawToolButton(Tool.Vertices, "◇ Vertex Control", "Select vertices, move a patch, or straighten a span.");
            DrawToolButton(Tool.Sculpt, "✎ Sculpt", "Reshape cloth with a brush.");
            DrawToolButton(Tool.Clipping, "⊙ Clipping", "Scan the cloth in scope or brush a local correction.");
            bool cleanup = tool is Tool.Relax or Tool.Restore;
            if (OverlayButton(new GUIContent("↺ Cleanup", "Relax or restore an edited area."), cleanup) && !cleanup)
            {
                SelectTool(cleanupTool);
                GUIUtility.ExitGUI();
            }
        }

        private void DrawToolButton(Tool next, string label, string hint)
        {
            if (OverlayButton(new GUIContent(label, hint), tool == next) && tool != next)
            {
                SelectTool(next);
                GUIUtility.ExitGUI();
            }
        }

        private void SelectTool(Tool next)
        {
            EndStroke();
            CancelBox();
            ClearSpan();
            tool = next;
            if (next is Tool.Restore or Tool.Relax) cleanupTool = next;
            boxMode = next == Tool.Vertices;
            straighten = false;
            sculpt = next is Tool.Sculpt or Tool.Restore or Tool.Relax || (next == Tool.Clipping && clippingBrush);
            brushMode = next switch
            {
                Tool.Restore => Brush.Restore,
                Tool.Relax => Brush.Relax,
                Tool.Clipping => Brush.ClearSkin,
                _ => sculptBrush
            };
            Repaint();
            if (sceneEditing) editView.Repaint();
        }

        private void SetVertexMode(bool span)
        {
            CancelBox();
            ClearSpan();
            straighten = span;
            boxMode = !span;
        }

        private void DrawClippingActions()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (OverlayButton(new GUIContent("Clipping Brush", "Manually lift fabric clear of its reference surface."), clippingBrush) && !clippingBrush)
                    SetClippingMode(true);
                if (OverlayButton(new GUIContent("Check Clipping", "Find clipping patches without editing the cloth."), !clippingBrush) && clippingBrush)
                    SetClippingMode(false);
            }
            if (clippingBrush) return;
            using (new EditorGUILayout.HorizontalScope())
                if (!OverlayButton(new GUIContent(clippingWork == null ? $"Scan {ScopeName}" : "Cancel Scan",
                    "Check the cloth in scope against the body and visible cloth pieces."), false, GUILayout.MaxWidth(350))) return;
            if (clippingWork == null) CheckClipping();
            else
            {
                ClearClipping();
                status = null;
            }
        }

        private void SetClippingMode(bool brush)
        {
            clippingBrush = brush;
            SelectTool(Tool.Clipping);
            GUIUtility.ExitGUI();
        }

        private void DrawSpanSettings()
        {
            EditorGUI.BeginChangeCheck();
            spanWidthMm = EditorGUILayout.Slider("Strip half-width (mm)", spanWidthMm, 1f, 40f);
            if (EditorGUI.EndChangeCheck() && spanHasEnd) RefreshSpan();
            EditorGUI.BeginChangeCheck();
            spanStrength = EditorGUILayout.Slider("Span strength", spanStrength, 0f, 1f);
            if (EditorGUI.EndChangeCheck() && editView) editView.Repaint();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!EditableFrame || spanOffsets == null || spanStrength <= 0))
                    if (OverlayButton(new GUIContent("Apply", "Apply the selected span (Enter)."))) ApplySpan();
                if (OverlayButton(new GUIContent("Reset", "Clear the three anchors (Escape)."))) ClearSpan();
            }
        }

        private void DrawBrushSettings()
        {
            if (tool == Tool.Sculpt)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    ToolbarLabel("Brush", 60);
                    if (ToolbarButton(new GUIContent($"{BrushLabel()} ▾"), false, ButtonStyle.Standard, out var button, GUILayout.MinWidth(145)))
                    {
                        var menu = new GenericMenu();
                        for (int index = 0; index < SculptBrushes.Length; index++)
                        {
                            var brush = SculptBrushes[index];
                            string path = index < 3 ? SculptBrushNames[index] : $"Advanced/{SculptBrushNames[index]}";
                            menu.AddItem(new GUIContent(path), brush == sculptBrush, () =>
                            {
                                EndStroke();
                                brushMode = sculptBrush = brush;
                                Repaint();
                                if (sceneEditing) editView.Repaint();
                            });
                        }
                        menu.DropDown(button);
                    }
                    LastControlHelp(BrushHint());
                }
                if (brushMode == Brush.Multiply)
                    transferMultiplier = EditorGUILayout.Slider("Multiplier", transferMultiplier, .5f, 1.5f);
            }
            brushRadius = EditorGUILayout.Slider("Brush radius (mm)", brushRadius * 1000, size * 15, size * 500) / 1000;
            LastControlHelp("Set the size of the brush. Shift-scroll in Scene View to resize it.");
        }

        private void DrawMirror()
        {
            ToolbarLabel("Mirror", 50);
            DrawSymmetryToggle("X", "Mirror across the avatar’s centerline (X).", 1);
            DrawSymmetryToggle("Y", "Mirror across the cloth’s vertical midpoint (Y).", 2);
            DrawSymmetryToggle("Z", "Mirror across the cloth’s front/back midpoint (Z).", 4);
        }

        private void DrawSurfaceBrushSettings(float width)
        {
            bool wrapReference = brushMode == Brush.ClearSkin && width < 520;
            using (new EditorGUILayout.HorizontalScope())
            {
                ToolbarLabel("Strength", 51);
                BrushStrength = EditorGUILayout.Slider(BrushStrength, .05f, 1f, GUILayout.Width(112));
                if (brushMode == Brush.ClearSkin)
                {
                    ToolbarLabel("Gap (mm)", 53);
                    brushGapMm = EditorGUILayout.Slider(brushGapMm, 0, 10, GUILayout.Width(105));
                    if (!wrapReference) DrawClippingReference();
                }
                if (brushMode == Brush.Restore)
                {
                    restoreOriginal = EditorGUILayout.Popup(restoreOriginal ? 1 : 0,
                        RestoreTargets, GUILayout.Width(160)) == 1;
                    LastControlHelp("Recover the generated fit or the original fabric shape.");
                }
            }
            if (wrapReference)
                using (new EditorGUILayout.HorizontalScope()) DrawClippingReference();
        }

        private void DrawClippingReference()
        {
            ToolbarLabel("Against", 43);
            var names = new List<string> { "Body" };
            var indices = new List<int> { 0 };
            for (int i = 1; i < pieces.Count; i++)
            {
                if (pieces[i] == ScopedPiece) continue;
                names.Add(editableNames[i - 1].text);
                indices.Add(i);
            }
            int choice = EditorGUILayout.Popup(Mathf.Max(0, indices.IndexOf(brushReference)), names.ToArray(), GUILayout.Width(115));
            if (choice >= 0) brushReference = indices[choice];
            LastControlHelp("Reference surface for the clipping brush. Uses the body when brushing the reference cloth.");
        }

        private static readonly string[] RestoreTargets = { "Undo local edits", "Recover original shape" };
        private Piece BrushReference(Piece target) =>
            brushReference >= pieces.Count || pieces[brushReference] == target ? pieces[0] : pieces[brushReference];

        private void DrawSymmetryToggle(string label, string help, int axis)
        {
            if (OverlayButton(new GUIContent(label, help), (symmetryAxes & axis) != 0))
                symmetryAxes ^= axis;
        }

        private string BrushHint() => brushMode switch
        {
            Brush.PushOut => "Drag up to push along the fabric normal · Alt to pick through skin",
            Brush.Smooth => "Drag to smooth the blendshape motion · Alt to pick through skin",
            Brush.Multiply => "Set the multiplier, then click to scale motion inside the brush",
            Brush.ElasticDeform => "Drag the fabric · Nearby vertices follow with a soft falloff",
            Brush.Protect => "Click to protect vertices from transferred movement and corrections",
            Brush.Unprotect => "Click protected vertices to restore their movement",
            Brush.Restore => restoreOriginal ? "Brush to recover the original fabric shape in place." : "Brush over a correction to recover the generated fit.",
            Brush.Relax => "Drag to even out vertex spacing while holding the cloth boundary",
            Brush.ClearSkin => "Drag over a poke-through to lift fabric toward the selected surface gap",
            _ => "Left-drag to grab · Alt-grab through skin · Shift-drag for depth · Scroll to resize"
        };

        private bool BrushThroughBody => hoverThroughBody || brushMode == Brush.ClearSkin;

        private void DrawMeshPicker()
        {
            var picker = GUILayoutUtility.GetRect(108, ControlHeight, GUILayout.ExpandWidth(true));
            int selection = EditorGUI.Popup(new Rect(picker.x + 1, picker.y + 1, picker.width - 2, picker.height - 2), selectedMesh + 1, scopeNames) - 1;
            if (Event.current.type == EventType.Repaint) DrawOutline(picker, GUI.enabled ? new Color(.58f, .58f, .58f) : RuleColor);
            SetControlHelp(picker, "Choose the cloth piece you want to edit. Other pieces stay visible for comparison.");
            if (selection != selectedMesh) SelectMesh(selection);
            using (new EditorGUI.DisabledScope(ScopedPiece == null))
                if (OverlayButton(new GUIContent("Isolate", "Show the selected cloth and the body."), isolateMesh, GUILayout.Width(68)))
                    SetIsolateMesh(!isolateMesh);
        }

        private void SetIsolateMesh(bool isolate)
        {
            isolateMesh = isolate;
            InvalidateVertexVisibility();
            ClearClipping();
            status = null;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private void SelectMesh(int selection)
        {
            EndStroke();
            CancelBox();
            ClearSpan();
            status = null;
            selectedMesh = selection;
            if (ScopedPiece == null) isolateMesh = false;
            ClearClipping();
            InvalidateVertexVisibility();
            outlinePiece = null;
            if (ScopedPiece != null && !IsVisible(ScopedPiece)) status = "This cloth piece is hidden in Scene View.";
            meshPulseStarted = ScopedPiece == null ? -1 : EditorApplication.timeSinceStartup;
            lastScenePulse = -1;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private bool IsVisible(Piece piece) =>
            piece.SceneVisible && (!isolateMesh || piece == pieces[0] || piece == ScopedPiece);
        private void DrawVisibility()
        {
            EditorGUI.BeginChangeCheck();
            cullBackfaces = EditorGUILayout.ToggleLeft("Cull backfaces", cullBackfaces, GUILayout.Width(115));
            LastControlHelp("Skip vertices facing away from the camera.");
            zTest = EditorGUILayout.ToggleLeft("Z-test", zTest, GUILayout.Width(64));
            LastControlHelp("Skip vertices hidden by the body or another surface.");
            if (EditorGUI.EndChangeCheck())
            {
                EndStroke();
                ClearSpan();
                InvalidateVertexVisibility();
            }
        }

        private void HandleHistoryShortcut()
        {
            var input = Event.current;
            if (input.type != EventType.KeyDown || !(input.control || input.command) || input.alt ||
                EditorGUIUtility.editingTextField || strokePiece != null)
                return;
            if (input.keyCode == KeyCode.Z && !input.shift)
                MoveHistory(brushUndo, brushRedo);
            else if (input.keyCode == KeyCode.Y || (input.keyCode == KeyCode.Z && input.shift))
                MoveHistory(brushRedo, brushUndo);
            else
                return;
            input.Use();
        }

        private void HandleSpanShortcut()
        {
            var input = Event.current;
            if (boxMode || !straighten || input.type != EventType.KeyDown || EditorGUIUtility.editingTextField)
                return;
            if (input.keyCode == KeyCode.Escape)
                ClearSpan();
            else if ((input.keyCode == KeyCode.Return || input.keyCode == KeyCode.KeypadEnter) &&
                EditableFrame && spanOffsets != null && spanStrength > 0)
                ApplySpan();
            else
                return;
            input.Use();
        }

        private void MoveHistory(Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask)> from,
            Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask)> to)
        {
            if (from.Count == 0)
                return;
            var (piece, frameWeight, prior, mask) = from.Pop();
            weight = frameWeight;
            if (prior == null)
            {
                to.Push((piece, weight, null, piece.Protection));
                ApplyProtection(piece, mask);
            }
            else
            {
                to.Push((piece, weight, CurrentMotion(piece), null));
                ApplyDraft(piece, prior);
            }
            ClearSpan();
            unsavedEdits = brushUndo.Count > 0;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private void DrawSceneMarkers(Rect rect, bool overControls)
        {
            if (!overControls && boxMode) DrawVertexDots(rect);
            if (boxMode) DrawSelection(rect);
            if (boxMode) DrawMoveHandle(rect);
            if (!boxMode && (!overControls || strokePiece != null)) DrawFootprint(rect);
            DrawSpan(rect);
            if (!boxMode && !overControls) DrawPickCandidate(rect);

            if (!showClipMarkers) return;
            for (int i = 0; i < crossings.Count; i++)
            {
                var marker = crossings[i];
                var point = EditCamera.WorldToViewportPoint(marker.Point);
                float half = i == activePatch ? 5 : 3;
                if (point.z > 0 && point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1)
                    EditorGUI.DrawRect(new Rect(rect.x + rect.width * point.x - half,
                        rect.y + rect.height * (1 - point.y) - half, half * 2, half * 2), i == activePatch ? Color.yellow : marker.Color);
            }
        }
        private void Navigate(Rect rect, bool overControls)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive, rect);
            var input = Event.current;
            if (input.isMouse) hoverMouse = input.mousePosition;
            if (input.isMouse || input.isKey) hoverThroughBody = input.alt && (!boxMode || input.shift || boxDragging);
            if (input.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (overControls && strokePiece == null && !boxDragging) return;
            // Leave Unity’s camera gestures with the Scene View.
            if (input.alt && input.button == 0 && strokePiece == null && !input.shift && !boxDragging) return;
            switch (input.GetTypeForControl(control))
            {
                case EventType.MouseDown when tool == Tool.Inspect && !PreviewingPatch && input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition):
                    int mesh = PickOutfit(SceneRay(rect, input.mousePosition));
                    if (mesh != selectedMesh) SelectMesh(mesh);
                    input.Use();
                    break;
                case EventType.MouseDown when !PreviewingPatch && boxMode && input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition):
                    if (BeginMoveSelection(rect, input, control)) break;
                    boxDragging = true;
                    boxControl = control;
                    boxStart = boxEnd = input.mousePosition;
                    GUIUtility.hotControl = control;
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag when boxDragging && GUIUtility.hotControl == control:
                    boxEnd = input.mousePosition;
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseUp when boxDragging && input.button == 0 && GUIUtility.hotControl == control:
                    boxEnd = input.mousePosition;
                    SelectBox(rect, input.shift, input.control || input.command, hoverThroughBody);
                    CancelBox();
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseMove when (sculpt || straighten || boxMode):
                    hoverMouse = input.mousePosition;
                    Repaint();
                    break;
                case EventType.ScrollWheel when sculpt && EditableFrame && (input.shift || strokePiece != null) && rect.Contains(input.mousePosition):
                    brushRadius = Mathf.Clamp(brushRadius * Mathf.Exp(-input.delta.y * .08f), size * .015f, size * .5f);
                    if (strokeMoved && !PaintBrush)
                        QueueDrag(rect, strokeCurrent, strokeInDepth);
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseDown when !PreviewingPatch && input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition) &&
                    straighten && EditableFrame:
                    SelectSpan(rect, input.mousePosition);
                    input.Use();
                    break;
                case EventType.MouseDown when !PreviewingPatch && input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition) &&
                    sculpt && EditableFrame:
                    if (BeginStroke(rect, input.mousePosition, input.alt || brushMode == Brush.ClearSkin))
                    {
                        strokeControl = control;
                        GUIUtility.hotControl = control;
                        if (PaintBrush)
                        {
                            lastStampPosition = input.mousePosition;
                            StampBrush();
                        }
                    }
                    input.Use();
                    break;
                case EventType.MouseDown when input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition):
                    input.Use();
                    break;
                case EventType.MouseDrag when strokePiece != null && GUIUtility.hotControl == control:
                    if (!movingSelection && PaintBrush)
                    {
                        stampQueued = true;
                        stampViewport = rect;
                        stampPosition = input.mousePosition;
                        stampThroughBody = input.alt || brushMode == Brush.ClearSkin;
                    }
                    else
                        QueueDrag(rect, input.mousePosition, input.shift);
                    input.Use();
                    break;
                case EventType.MouseUp when input.button == 0 && strokePiece != null && GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    EndStroke();
                    input.Use();
                    break;
            }
        }

        private void Update()
        {
            if (sceneEditing)
            {
                if (!editView || pieces.Exists(piece => !piece.Source || !StageUtility.GetStageHandle(piece.Source.gameObject).Equals(StageUtility.GetCurrentStageHandle())))
                {
                    Release();
                    Repaint();
                    return;
                }
                if (strokePiece != null && EditorWindow.focusedWindow != editView && EditorWindow.focusedWindow != host) CancelStroke();
                double now = EditorApplication.timeSinceStartup;
                if (meshPulseStarted >= 0 && now - lastScenePulse >= 1.0 / 30)
                {
                    if (now - meshPulseStarted >= .85) meshPulseStarted = -1;
                    lastScenePulse = now;
                    editView.Repaint();
                }
            }
            AdvanceClipping();
            if (stampQueued && strokePiece != null && EditorApplication.timeSinceStartup >= nextDragUpdate)
            {
                ApplyQueuedStamp();
                nextDragUpdate = EditorApplication.timeSinceStartup + 1.0 / 24;
            }
            if (pendingDrag && strokePiece != null && EditorApplication.timeSinceStartup >= nextDragUpdate)
            {
                pendingDrag = false;
                ApplyDraft(strokePiece, EvaluateDrag());
                nextDragUpdate = EditorApplication.timeSinceStartup + 1.0 / 30;
            }
        }
        private void HandleBoxShortcut()
        {
            var input = Event.current;
            if (input.type != EventType.KeyDown || EditorGUIUtility.editingTextField || input.control || input.command || input.alt)
                return;
            if (input.keyCode == KeyCode.B)
                SelectTool(tool == Tool.Vertices ? Tool.Inspect : Tool.Vertices);
            else if (input.keyCode == KeyCode.Escape && (boxMode || boxDragging || ScopeSelectionCount > 0))
            {
                if (!boxDragging) ClearScopedSelection();
                CancelBox();
            }
            else return;
            input.Use();
            Repaint();
        }

        private void CancelBox()
        {
            if (boxDragging && GUIUtility.hotControl == boxControl) GUIUtility.hotControl = 0;
            boxDragging = false;
        }

        private Rect BoxRect => Rect.MinMaxRect(Mathf.Min(boxStart.x, boxEnd.x), Mathf.Min(boxStart.y, boxEnd.y),
            Mathf.Max(boxStart.x, boxEnd.x), Mathf.Max(boxStart.y, boxEnd.y));

        private void SelectBox(Rect viewport, bool add, bool subtract, bool through)
        {
            if (!add && !subtract) ClearScopedSelection();
            var box = BoxRect;
            bool single = (boxEnd - boxStart).sqrMagnitude < 16;
            Piece nearestPiece = null;
            int nearest = -1;
            float best = Mathf.Pow(Mathf.Max(7, vertexSize + 3), 2);
            foreach (var piece in ScopedCloth())
            {
                if (piece.BrushWeld == null) BuildBrushGraph(piece);
                var selection = piece.Selection ?? new bool[piece.World.Length];
                for (int i = 0; i < piece.World.Length; i++)
                {
                    var point = EditCamera.WorldToViewportPoint(piece.World[i]);
                    var screen = ScreenPoint(viewport, point);
                    if (point.z <= 0 || !viewport.Contains(screen)) continue;
                    if (single)
                    {
                        float distance = (screen - boxEnd).sqrMagnitude;
                        if (distance >= best || (!through && !VertexVisible(piece, i))) continue;
                        best = distance;
                        nearest = piece.BrushWeld[i];
                        nearestPiece = piece;
                    }
                    else if (box.Contains(screen) && (through || VertexVisible(piece, i)))
                        selection[piece.BrushWeld[i]] = !subtract;
                }
                if (!single) UpdateSelection(piece, selection);
            }
            if (nearestPiece != null)
            {
                var selection = nearestPiece.Selection ?? new bool[nearestPiece.World.Length];
                selection[nearest] = !subtract;
                UpdateSelection(nearestPiece, selection);
            }
        }

        private static void UpdateSelection(Piece piece, bool[] selection)
        {
            var vertices = new List<int>();
            for (int i = 0; i < selection.Length; i++)
                if (selection[i]) vertices.Add(i);
            piece.SelectedVertices = vertices.ToArray();
            piece.SelectionCount = vertices.Count;
            piece.Selection = vertices.Count == 0 ? null : selection;
        }

        private void ClearScopedSelection()
        {
            foreach (var piece in ScopedCloth())
            {
                piece.Selection = null;
                piece.SelectionCount = 0;
                piece.SelectedVertices = Array.Empty<int>();
            }
        }

        private void DrawSelection(Rect viewport)
        {
            foreach (var piece in ScopedCloth())
                foreach (int i in piece.SelectedVertices)
                {
                    var point = EditCamera.WorldToViewportPoint(piece.World[i]);
                    var screen = ScreenPoint(viewport, point);
                    if (point.z <= 0 || !viewport.Contains(screen) || (!hoverThroughBody && !VertexVisible(piece, i))) continue;
                    DrawVertex(screen, piece.Protection != null && piece.Protection[i] ? Color.green : new Color(.30f, .76f, 1f, .9f));
                }
            if (boxDragging)
            {
                var box = BoxRect;
                box.xMin = Mathf.Max(box.xMin, viewport.xMin);
                box.yMin = Mathf.Max(box.yMin, viewport.yMin);
                box.xMax = Mathf.Min(box.xMax, viewport.xMax);
                box.yMax = Mathf.Min(box.yMax, viewport.yMax);
                if (box.width > 0 && box.height > 0)
                {
                    EditorGUI.DrawRect(box, new Color(.30f, .76f, 1f, .18f));
                    var border = new Color(.30f, .76f, 1f);
                    EditorGUI.DrawRect(new Rect(box.x, box.y, box.width, 1), border);
                    EditorGUI.DrawRect(new Rect(box.x, box.yMax - 1, box.width, 1), border);
                    EditorGUI.DrawRect(new Rect(box.x, box.y, 1, box.height), border);
                    EditorGUI.DrawRect(new Rect(box.xMax - 1, box.y, 1, box.height), border);
                }
            }
        }

        private static bool InSelection(Piece piece, int vertex) =>
            piece.Selection == null || piece.Selection[piece.BrushWeld[vertex]];

        private Piece Pick(Rect rect, Vector2 mouse, out Vector3 center, out (int A, int B, int C) face, bool throughBody = false)
        {
            face = default;
            center = default;
            var ray = SceneRay(rect, mouse);
            Piece picked = null;
            float nearest = float.PositiveInfinity;
            foreach (var piece in ScopedCloth())
            {
                var surface = PickSurface(piece);
                float winding = cullBackfaces ? Mathf.Sign(piece.Renderer.localToWorldMatrix.determinant) : 0;
                if (surface == null || !surface.Raycast(ray, nearest, winding, out var hit, out float distance)) continue;
                nearest = distance;
                picked = piece;
                face = (hit.A, hit.B, hit.C);
            }
            if (picked == null || (zTest && IsOccluded(ray, nearest, throughBody))) return null;
            center = ray.GetPoint(nearest);
            return picked;
        }

        private static ShapeTransfer.TriangleSurface PickSurface(Piece piece)
        {
            if (piece.Faces.Length == 0)
                return null;
            if (piece.PickSurface == null)
                piece.PickSurface = new ShapeTransfer.TriangleSurface(piece.Baked, piece.World);
            else if (piece.PickSurfaceDirty)
                piece.PickSurface.Refit(piece.World);
            piece.PickSurfaceDirty = false;
            return piece.PickSurface;
        }

        private bool IsOccluded(Ray ray, float distance, bool throughBody)
        {
            float limit = distance - Mathf.Max(.00005f, size * .0005f);
            foreach (var piece in pieces)
            {
                if (!IsVisible(piece) || (throughBody && piece == pieces[0]))
                    continue;
                var surface = PickSurface(piece);
                if (surface != null && surface.Raycast(ray, limit, 0, out _, out _))
                    return true;
            }
            return false;
        }

        private void InvalidateVertexVisibility()
        {
            visibilityVersion++;
            hoverBrushes = null;
            hoverBrushPiece = null;
        }

        private bool VertexVisible(Piece piece, int vertex, bool throughBody = false)
        {
            if (!cullBackfaces && !zTest)
                return true;
            var camera = EditCamera;
            var origin = camera.transform.position;
            var rotation = camera.transform.rotation;
            if (!visibilityOrigin.Equals(origin) || visibilityThroughBody != throughBody ||
                visibilityRotation != rotation || visibilityOrthographic != camera.orthographic)
            {
                visibilityVersion++;
                visibilityOrigin = origin;
                visibilityRotation = rotation;
                visibilityOrthographic = camera.orthographic;
                visibilityThroughBody = throughBody;
            }
            if (piece.VisibilityVersion != visibilityVersion)
            {
                piece.VisibilityVersion = visibilityVersion;
                if (piece.Visibility == null || piece.Visibility.Length != piece.World.Length)
                    piece.Visibility = new sbyte[piece.World.Length];
                else
                    Array.Clear(piece.Visibility, 0, piece.Visibility.Length);
            }

            if (piece.Visibility[vertex] == 0)
            {
                var offset = piece.World[vertex] - origin;
                var rayOrigin = origin;
                if (camera.orthographic)
                {
                    offset = Vector3.Project(offset, camera.transform.forward);
                    rayOrigin = piece.World[vertex] - offset;
                }
                bool facing = !cullBackfaces || vertex >= piece.WorldNormals.Length ||
                    Vector3.Dot(piece.WorldNormals[vertex], offset) <= 0;
                bool visible = facing && (!zTest || !IsOccluded(new Ray(rayOrigin, offset.normalized), offset.magnitude, throughBody));
                piece.Visibility[vertex] = visible ? (sbyte)1 : (sbyte)-1;
            }
            return piece.Visibility[vertex] > 0;
        }

        private void DrawPickCandidate(Rect rect)
        {
            if ((!sculpt && !straighten) || !EditableFrame || strokePiece != null ||
                !rect.Contains(hoverMouse))
                return;
            if (sculpt || Pick(rect, hoverMouse, out var center, out _, false) == null)
                return;
            var point = EditCamera.WorldToViewportPoint(center);
            float x = rect.x + rect.width * point.x;
            float y = rect.y + rect.height * (1 - point.y);
            EditorGUI.DrawRect(new Rect(x - 5, y - 1, 10, 2), Color.white);
            EditorGUI.DrawRect(new Rect(x - 1, y - 5, 2, 10), Color.white);
        }

        private void SelectSpan(Rect rect, Vector2 mouse)
        {
            var piece = Pick(rect, mouse, out var point, out var triangle);
            if (piece == null)
                return;
            if (spanPiece == null || spanHasEnd)
            {
                ClearSpan();
                spanPiece = piece;
                spanStart = point;
                spanSeed = triangle;
                spanOffsets = null;
                status = null;
                return;
            }
            if (spanPiece != piece)
            {
                status = "Pick all three points on the same cloth piece.";
                return;
            }
            if (!spanHasMiddle)
            {
                spanMiddle = point;
                spanMiddleFace = triangle;
                spanHasMiddle = true;
                return;
            }
            spanEnd = point;
            spanEndFace = triangle;
            spanHasEnd = true;
            RefreshSpan();
        }

        private void RefreshSpan()
        {
            spanOffsets = FindSpanOffsets(spanPiece, spanStart, spanMiddle, spanEnd, spanWidthMm * .001f,
                spanSeed, spanMiddleFace, spanEndFace);
            if (spanOffsets != null)
                for (int i = 0; i < spanOffsets.Length; i++)
                    if (!InSelection(spanPiece, i) || (spanPiece.Protection != null && spanPiece.Protection[i]))
                        spanOffsets[i] = Vector3.zero;
            status = spanOffsets == null ? "No connected strip joins the anchors. Widen the strip or reset and re-pick." : null;
            if (editView) editView.Repaint();
        }

        private static Vector3[] FindSpanOffsets(Piece piece, Vector3 start, Vector3 middle, Vector3 end, float width,
            (int A, int B, int C) seed, (int A, int B, int C) middleFace, (int A, int B, int C) endFace)
        {
            Vector3 chord = end - start;
            float length = chord.magnitude;
            if (length < 1e-5f)
                return null;
            if (piece.BrushWeld == null)
                BuildBrushGraph(piece);

            Vector3 axis = chord / length;
            float middleT = Vector3.Dot(middle - start, axis) / length;
            if (middleT <= .05f || middleT >= .95f) return null;
            int count = piece.World.Length;
            var positions = new float[count];
            var included = new bool[count];
            var reached = new bool[count];
            var pending = new Queue<int>();
            for (int i = 0; i < count; i++)
            {
                var offset = piece.World[i] - start;
                positions[i] = Vector3.Dot(offset, axis) / length;
                included[i] = positions[i] >= -.04f && positions[i] <= 1.04f &&
                    Mathf.Min(SegmentDistanceSquared(piece.World[i], start, middle),
                        SegmentDistanceSquared(piece.World[i], middle, end)) <= width * width;
            }
            Add(piece.BrushWeld[seed.A]);
            Add(piece.BrushWeld[seed.B]);
            Add(piece.BrushWeld[seed.C]);
            while (pending.Count > 0)
            {
                int vertex = pending.Dequeue();
                var edges = piece.BrushEdges[vertex];
                if (edges != null)
                    foreach (var edge in edges)
                        Add(edge.Target);
            }

            if (!Touches(middleFace) || !Touches(endFace)) return null;

            bool Touches((int A, int B, int C) face) =>
                reached[piece.BrushWeld[face.A]] || reached[piece.BrushWeld[face.B]] || reached[piece.BrushWeld[face.C]];

            static float SegmentDistanceSquared(Vector3 point, Vector3 a, Vector3 b)
            {
                var direction = b - a;
                float t = Mathf.Clamp01(Vector3.Dot(point - a, direction) / direction.sqrMagnitude);
                return (point - (a + direction * t)).sqrMagnitude;
            }

            // Estimate a single centerline so vertices across each cross section
            // move together. Leave the ends and their immediate surroundings fixed.
            const int stations = 9;
            var sums = new Vector3[stations];
            var weights = new float[stations];
            for (int i = 0; i < count; i++)
            {
                if (piece.BrushWeld[i] != i || !reached[i])
                    continue;
                float t = Mathf.Clamp01(positions[i]);
                var radial = piece.World[i] - Vector3.Lerp(start, end, t);
                for (int j = 0; j < stations; j++)
                {
                    float distance = Mathf.Abs(t * (stations - 1) - j);
                    float influence = Mathf.Max(0, 1.5f - distance);
                    sums[j] += radial * influence;
                    weights[j] += influence;
                }
            }
            if (weights[0] == 0 || weights[stations / 2] == 0 || weights[stations - 1] == 0)
                return null;
            for (int j = 0; j < stations; j++)
                if (weights[j] > 0)
                    sums[j] /= weights[j];

            var result = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int vertex = piece.BrushWeld[i];
                float t = positions[vertex];
                if (!reached[vertex] || t <= 0 || t >= 1)
                    continue;
                float station = t * (stations - 1);
                int left = Mathf.FloorToInt(station);
                var offset = Vector3.Lerp(sums[left], sums[left + 1], station - left);
                float taper = Mathf.SmoothStep(0, 1, Mathf.Min(t, 1 - t) * 5f);
                result[i] = -Vector3.ProjectOnPlane(offset, axis) * taper;
            }
            return result;

            void Add(int vertex)
            {
                if (reached[vertex] || !included[vertex])
                    return;
                reached[vertex] = true;
                pending.Enqueue(vertex);
            }
        }

        private void DrawSpan(Rect rect)
        {
            if (!straighten || spanPiece == null || !EditableFrame)
                return;
            Mark(spanStart, 8);
            if (spanHasMiddle) Mark(spanMiddle, 8);
            if (!spanHasEnd) return;
            Mark(spanEnd, 8);
            DrawAnchorGuide(rect);
            if (spanOffsets == null) return;
            for (int i = 0; i < spanOffsets.Length; i++)
                if (spanOffsets[i].sqrMagnitude > 1e-14f)
                    Mark(spanPiece.World[i] + spanOffsets[i] * spanStrength, (int)vertexSize);

            void Mark(Vector3 world, int size)
            {
                var screen = EditCamera.WorldToViewportPoint(world);
                if (screen.z > 0 && screen.x >= 0 && screen.x <= 1 && screen.y >= 0 && screen.y <= 1)
                    EditorGUI.DrawRect(new Rect(rect.x + rect.width * screen.x - size * .5f,
                        rect.y + rect.height * (1 - screen.y) - size * .5f, size, size), Color.yellow);
            }
        }

        private void DrawAnchorGuide(Rect rect)
        {
            var a = EditCamera.WorldToViewportPoint(spanStart);
            var b = EditCamera.WorldToViewportPoint(spanEnd);
            if (a.z <= 0 || b.z <= 0)
                return;
            var old = Handles.color;
            Handles.color = new Color(1f, .74f, .25f, .85f);
            Handles.DrawDottedLine(new Vector3(rect.x + a.x * rect.width, rect.y + (1 - a.y) * rect.height),
                new Vector3(rect.x + b.x * rect.width, rect.y + (1 - b.y) * rect.height), 4);
            Handles.color = old;
        }

        private void ApplySpan()
        {
            var piece = spanPiece;
            var previous = CurrentMotion(piece);
            var motion = (Vector3[])previous.Clone();
            var inverse = ShapeTransfer.WorldToMesh(piece.Renderer);
            for (int i = 0; i < motion.Length; i++)
                if (InSelection(piece, i) && (piece.Protection == null || !piece.Protection[i]))
                    motion[i] += inverse.MultiplyVector(spanOffsets[i]) * spanStrength;
            brushUndo.Push((piece, weight, previous, null));
            brushRedo.Clear();
            ApplyDraft(piece, motion);
            ClearSpan();
            CheckClipping();
        }

        private void ClearSpan()
        {
            spanPiece = null;
            spanHasMiddle = spanHasEnd = false;
            spanOffsets = null;
            if (editView) editView.Repaint();
        }

        private bool BeginStroke(Rect rect, Vector2 mouse, bool throughBody)
        {
            var piece = Pick(rect, mouse, out var center, out var face, throughBody);
            if (piece == null)
                return false;

            CaptureStroke(piece);
            if (brushMode == Brush.Multiply) strokeFalloff = new float[strokeStart.Length];
            strokeThroughBody = throughBody;
            strokeNormals = piece.WorldNormals;
            if (brushMode == Brush.Smooth)
                strokeSmooth = SmoothMotion(piece, strokeStart);
            strokeMouse = mouse;
            strokeDepth = EditCamera.WorldToViewportPoint(center).z;
            strokeCenter = center;
            PrepareBrushFootprint(piece, center, face, throughBody, PaintBrush ? brushRadius : size * .5f);
            return true;
        }

        private void PrepareBrushFootprint(Piece piece, Vector3 center, (int A, int B, int C) face,
            bool throughBody, float reach)
        {
            strokeCenter = center;
            strokeFace = face;
            strokeBrushes = BrushCopies(piece, center, face, reach);
            strokeVisible = new bool[piece.World.Length];
            for (int i = 0; i < strokeVisible.Length; i++)
            {
                int vertex = piece.BrushWeld[i];
                if (vertex != i)
                    continue;
                foreach (var brush in strokeBrushes)
                {
                    if (float.IsPositiveInfinity(brush.Distances[i])) continue;
                    if (brush.Sign != Vector3.one || VertexVisible(piece, i, throughBody))
                    {
                        strokeVisible[i] = true;
                        break;
                    }
                }
            }
        }

        private void ApplyQueuedStamp()
        {
            stampQueued = false;
            if ((stampPosition - lastStampPosition).sqrMagnitude < 9) return;
            var piece = Pick(stampViewport, stampPosition, out var center, out var face, stampThroughBody);
            if (piece != strokePiece) return;
            lastStampPosition = stampPosition;
            strokeThroughBody = stampThroughBody;
            PrepareBrushFootprint(piece, center, face, stampThroughBody, brushRadius);
            StampBrush();
        }

        private void DrawVertexDots(Rect rect)
        {
            if (!showAllVertices && !boxDragging)
            {
                if (ScopeSelectionCount > 0 || !rect.Contains(hoverMouse)) return;
                var piece = Pick(rect, hoverMouse, out _, out var face, hoverThroughBody);
                if (piece == null) return;
                DrawCandidate(piece, face.A, rect);
                DrawCandidate(piece, face.B, rect);
                DrawCandidate(piece, face.C, rect);
                return;
            }
            var region = boxDragging && !showAllVertices ? BoxRect : rect;
            foreach (var piece in ScopedCloth())
                for (int i = 0; i < piece.World.Length; i++)
                    DrawCandidate(piece, i, region);

            void DrawCandidate(Piece piece, int index, Rect region)
            {
                if (piece.BrushWeld != null && piece.BrushWeld[index] != index ||
                    piece.Selection != null && InSelection(piece, index)) return;
                var point = EditCamera.WorldToViewportPoint(piece.World[index]);
                var screen = ScreenPoint(rect, point);
                if (point.z <= 0 || !region.Contains(screen) || (!hoverThroughBody && !VertexVisible(piece, index))) return;
                DrawVertex(screen, new Color(.91f, .94f, 1f, .8f));
            }
        }

        private void DrawVertex(Vector2 screen, Color color) =>
            EditorGUI.DrawRect(new Rect(screen.x - vertexSize * .5f, screen.y - vertexSize * .5f, vertexSize, vertexSize), color);

        private void DrawFootprint(Rect rect)
        {
            if (!sculpt || !EditableFrame)
                return;

            if (strokePiece == null && !rect.Contains(hoverMouse))
                return;
            var center = strokeCenter;
            (int A, int B, int C) face = strokeFace;
            bool throughBody = strokePiece != null ? strokeThroughBody : BrushThroughBody;
            var piece = strokePiece ?? Pick(rect, hoverMouse, out center, out face, throughBody);
            if (piece == null)
                return;
            var brushes = strokeBrushes ?? GetHoverBrushes(piece, center, face);

            var screen = EditCamera.WorldToViewportPoint(center);
            if (screen.z > 0)
            {
                var cursor = new Vector2(rect.x + rect.width * screen.x, rect.y + rect.height * (1 - screen.y));
                float height = EditCamera.orthographic ? EditCamera.orthographicSize * 2 : 2f * screen.z * Mathf.Tan(EditCamera.fieldOfView * Mathf.Deg2Rad / 2);
                float radius = brushRadius * rect.height / height;
                GUI.BeginClip(rect);
                Color original = Handles.color;
                Handles.color = new Color(.2f, .65f, 1f, .9f);
                var circle = new Vector3[49];
                for (int i = 0; i < circle.Length; i++)
                {
                    float angle = i * (2f * Mathf.PI / (circle.Length - 1));
                    circle[i] = cursor - rect.position + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                }
                Handles.DrawAAPolyLine(2f, circle);
                Handles.color = original;
                GUI.EndClip();
            }

            if (brushMode == Brush.ClearSkin) DrawClippingArrow(rect, piece, center, face);
            for (int i = 0; i < piece.World.Length; i++)
            {
                if (!InSelection(piece, i) || (piece.Protection != null && piece.Protection[i] && brushMode != Brush.Unprotect)) continue;
                float distance = float.PositiveInfinity;
                bool mirrored = false;
                foreach (var brush in brushes)
                {
                    if (brush.Distances[i] >= distance) continue;
                    distance = brush.Distances[i];
                    mirrored = brush.Sign != Vector3.one;
                }
                if (distance >= brushRadius || (!mirrored && (strokePiece != null
                    ? !strokeVisible[piece.BrushWeld[i]] : !VertexVisible(piece, piece.BrushWeld[i], throughBody))))
                    continue;
                var point = EditCamera.WorldToViewportPoint(piece.World[i]);
                if (point.z <= 0 || point.x < 0 || point.x > 1 || point.y < 0 || point.y > 1)
                    continue;
                float remaining = 1f - distance / brushRadius;
                float influence = brushMode == Brush.ElasticDeform ? remaining * remaining * remaining * remaining * (5f - 4f * remaining) : Mathf.SmoothStep(0, 1, remaining);
                float alpha = Mathf.Lerp(.14f, .92f, influence);
                EditorGUI.DrawRect(new Rect(rect.x + rect.width * point.x - vertexSize * .5f,
                    rect.y + rect.height * (1 - point.y) - vertexSize * .5f, vertexSize, vertexSize), mirrored ? new Color(1f, .65f, .22f, alpha) : new Color(.2f, .65f, 1f, alpha));
            }
        }

        private List<(float[] Distances, Vector3 Sign)> GetHoverBrushes(Piece piece, Vector3 center, (int A, int B, int C) face)
        {
            if (hoverBrushes == null || hoverBrushPiece != piece || !hoverBrushCenter.Equals(center) ||
                hoverBrushFace != face || hoverBrushRadius != brushRadius || hoverBrushAxes != symmetryAxes)
            {
                hoverBrushes = BrushCopies(piece, center, face, brushRadius);
                hoverBrushPiece = piece;
                hoverBrushCenter = center;
                hoverBrushFace = face;
                hoverBrushRadius = brushRadius;
                hoverBrushAxes = symmetryAxes;
            }
            return hoverBrushes;
        }

        private Transform SymmetryFrame => GeneratorAssets.AvatarRoot(body) ?? body.transform.root;

        private List<(float[] Distances, Vector3 Sign)> BrushCopies(Piece piece, Vector3 center,
            (int A, int B, int C) face, float limit)
        {
            var copies = new List<(float[], Vector3)> { (SurfaceDistances(piece, center, face, limit), Vector3.one) };
            if (symmetryAxes == 0)
                return copies;

            piece.BrushRest ??= piece.Original.vertices;
            piece.BrushSurface ??= new ShapeTransfer.TriangleSurface(piece.Original, piece.BrushRest);
            var a = piece.World[face.A];
            var ab = piece.World[face.B] - a;
            var ac = piece.World[face.C] - a;
            var normal = Vector3.Cross(ab, ac);
            float denominator = normal.sqrMagnitude;
            if (denominator < 1e-24f)
                return copies;
            float b = Vector3.Dot(Vector3.Cross(center - a, ac), normal) / denominator;
            float c = Vector3.Dot(Vector3.Cross(ab, center - a), normal) / denominator;
            var rest = piece.BrushRest[face.A] * (1 - b - c) + piece.BrushRest[face.B] * b + piece.BrushRest[face.C] * c;
            var localToAvatar = SymmetryFrame.worldToLocalMatrix * ShapeTransfer.MeshToWorld(piece.Renderer).ToWorld;
            var avatarToLocal = localToAvatar.inverse;
            var avatarPoint = localToAvatar.MultiplyPoint3x4(rest);
            var meshCenter = localToAvatar.MultiplyPoint3x4(piece.Original.bounds.center);
            // Left/right follows the avatar's centerline. The other planes bisect the garment.
            var pivot = new Vector3(0, meshCenter.y, meshCenter.z);
            float tolerance = piece.Original.bounds.size.magnitude * .025f;
            for (int mask = 1; mask < 8; mask++)
            {
                if ((mask & symmetryAxes) != mask)
                    continue;
                var sign = new Vector3((mask & 1) == 0 ? 1 : -1, (mask & 2) == 0 ? 1 : -1, (mask & 4) == 0 ? 1 : -1);
                var reflected = avatarToLocal.MultiplyPoint3x4(pivot + Vector3.Scale(avatarPoint - pivot, sign));
                if (!piece.BrushSurface.FindClosest(reflected, tolerance, out var hit, out var coordinates, out _))
                    continue;
                var mirroredCenter = piece.World[hit.A] * coordinates.x + piece.World[hit.B] * coordinates.y +
                    piece.World[hit.C] * coordinates.z;
                copies.Add((SurfaceDistances(piece, mirroredCenter, (hit.A, hit.B, hit.C), limit), sign));
            }
            return copies;
        }

        private static float[] SurfaceDistances(Piece piece, Vector3 center, (int A, int B, int C) seed, float limit)
        {
            if (piece.BrushWeld == null)
                BuildBrushGraph(piece);
            var weld = piece.BrushWeld;
            var edges = piece.BrushEdges;
            var queued = new SortedSet<(float Distance, int Vertex)>();
            var distances = new float[weld.Length];
            Array.Fill(distances, float.PositiveInfinity);

            Relax(weld[seed.A], Vector3.Distance(center, piece.World[seed.A]));
            Relax(weld[seed.B], Vector3.Distance(center, piece.World[seed.B]));
            Relax(weld[seed.C], Vector3.Distance(center, piece.World[seed.C]));
            while (queued.Count > 0)
            {
                var nearest = queued.Min;
                queued.Remove(nearest);
                if (edges[nearest.Vertex] == null)
                    continue;
                foreach (var edge in edges[nearest.Vertex])
                    Relax(edge.Target, nearest.Distance + edge.Length);
            }

            for (int i = 0; i < distances.Length; i++)
                distances[i] = distances[weld[i]];
            return distances;

            void Relax(int vertex, float distance)
            {
                if (distance >= limit || distance >= distances[vertex])
                    return;
                queued.Remove((distances[vertex], vertex));
                distances[vertex] = distance;
                queued.Add((distance, vertex));
            }
        }

        private static void BuildBrushGraph(Piece piece)
        {
            // Rest edge lengths keep the brush stable as the fabric is dragged.
            var rest = piece.Original.vertices;
            var worldRest = Array.ConvertAll(rest, piece.Renderer.localToWorldMatrix.MultiplyPoint3x4);
            var weld = piece.BrushWeld = ShapeTransfer.SeamPartners(piece.Original, rest);
            var edges = piece.BrushEdges = new List<(int Target, float Length)>[rest.Length];
            var boundary = piece.BrushBoundary = new bool[rest.Length];
            var counts = new Dictionary<(int, int), int>();
            foreach (var face in piece.Faces)
            {
                AddEdge(face.A, face.B);
                AddEdge(face.B, face.C);
                AddEdge(face.C, face.A);
            }

            foreach (var edge in counts)
                if (edge.Value != 2)
                    boundary[edge.Key.Item1] = boundary[edge.Key.Item2] = true;

            void AddEdge(int a, int b)
            {
                int from = weld[a], to = weld[b];
                if (from == to)
                    return;
                var key = from < to ? (from, to) : (to, from);
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
                if (count > 0) return;
                float length = Vector3.Distance(worldRest[a], worldRest[b]);
                (edges[from] ??= new List<(int, float)>()).Add((to, length));
                (edges[to] ??= new List<(int, float)>()).Add((from, length));
            }
        }

        private void QueueDrag(Rect rect, Vector2 mouse, bool depth)
        {
            strokeCurrent = mouse;
            strokeInDepth = depth;
            dragHeight = rect.height;
            pendingDrag = true;
            strokeMoved = true;
        }

        private Vector3[] EvaluateDrag()
        {
            using var sample = BrushSample.Auto();
            var delta = strokeCurrent - strokeMouse;
            float unitsPerPixel = 2f * strokeDepth * Mathf.Tan(EditCamera.fieldOfView * Mathf.Deg2Rad / 2) / dragHeight;
            if (EditCamera.orthographic) unitsPerPixel = EditCamera.orthographicSize * 2 / dragHeight;
            var camera = EditCamera.transform;
            var world = strokeInDepth ? -camera.forward * delta.y :
                camera.right * delta.x - camera.up * delta.y;
            if (movingSelection)
                return MoveSelectedVertices(strokePiece, strokeStart, world * unitsPerPixel);
            var avatar = SymmetryFrame;
            var step = avatar.worldToLocalMatrix.MultiplyVector(world * unitsPerPixel);
            var avatarToLocal = ShapeTransfer.WorldToMesh(strokePiece.Renderer) * avatar.localToWorldMatrix;
            var motion = (Vector3[])strokeStart.Clone();
            var inverse = ShapeTransfer.WorldToMesh(strokePiece.Renderer);
            for (int i = 0; i < motion.Length; i++)
            {
                if (!InSelection(strokePiece, i) || !strokeVisible[strokePiece.BrushWeld[i]] || (strokePiece.Protection != null && strokePiece.Protection[i]))
                    continue;
                float nearest = float.PositiveInfinity;
                var direction = Vector3.zero;
                int matches = 0;
                foreach (var brush in strokeBrushes)
                {
                    float distance = brush.Distances[i];
                    if (distance >= brushRadius || distance > nearest + brushRadius * .0001f)
                        continue;
                    if (distance < nearest - brushRadius * .0001f)
                    {
                        nearest = distance;
                        direction = Vector3.zero;
                        matches = 0;
                    }
                    direction += Vector3.Scale(step, brush.Sign);
                    matches++;
                }
                if (matches == 0)
                    continue;
                float remaining = Mathf.Clamp01(1 - nearest / brushRadius);
                float falloff = brushMode == Brush.ElasticDeform
                    ? remaining * remaining * remaining * remaining * (5f - 4f * remaining)
                    : Mathf.SmoothStep(0, 1, remaining);
                int vertex = strokePiece.BrushWeld[i];
                if (brushMode == Brush.PushOut && vertex < strokeNormals.Length)
                    motion[i] += inverse.MultiplyVector(strokeNormals[vertex].normalized * (-delta.y * unitsPerPixel)) * falloff;
                else if (brushMode == Brush.Smooth)
                    motion[i] = Vector3.Lerp(strokeStart[i], strokeSmooth[i],
                        Mathf.Clamp01(delta.magnitude * unitsPerPixel / brushRadius) * falloff);
                else
                    motion[i] += avatarToLocal.MultiplyVector(direction / matches) * falloff;
            }
            return motion;
        }

        private static Vector3[] SmoothMotion(Piece piece, Vector3[] motion)
        {
            var result = (Vector3[])motion.Clone();
            for (int i = 0; i < motion.Length; i++)
            {
                var edges = piece.BrushEdges[piece.BrushWeld[i]];
                if (edges == null)
                    continue;
                var mean = Vector3.zero;
                float total = 0;
                foreach (var edge in edges)
                {
                    float weight = 1f / Mathf.Max(edge.Length, 1e-5f);
                    mean += motion[edge.Target] * weight;
                    total += weight;
                }
                if (total > 0)
                    result[i] = mean / total;
            }
            return result;
        }

        private void StampBrush()
        {
            using var sample = BrushSample.Auto();
            var original = CurrentMotion(strokePiece);
            var motion = (Vector3[])original.Clone();
            var falloff = new float[motion.Length];
            for (int i = 0; i < motion.Length; i++)
            {
                if (!InSelection(strokePiece, i) || !strokeVisible[strokePiece.BrushWeld[i]])
                    continue;
                float nearest = float.PositiveInfinity;
                foreach (var brush in strokeBrushes)
                    nearest = Mathf.Min(nearest, brush.Distances[i]);
                falloff[i] = Mathf.SmoothStep(0, 1, Mathf.Clamp01(1f - nearest / brushRadius));
            }

            if (brushMode is Brush.Protect or Brush.Unprotect)
            {
                var prior = strokePiece.Protection;
                var mask = prior == null ? new bool[motion.Length] : (bool[])prior.Clone();
                bool changed = false;
                bool protect = brushMode == Brush.Protect;
                for (int i = 0; i < mask.Length; i++)
                {
                    if (falloff[i] <= 0 || mask[i] == protect) continue;
                    mask[i] = protect;
                    changed = true;
                }
                if (changed)
                {
                    ApplyProtection(strokePiece, mask);
                    strokeMoved = true;
                }
                return;
            }
            if (brushMode == Brush.Restore)
            {
                if (restoreOriginal)
                    RestoreInPlace(strokePiece, falloff, motion);
                else
                {
                    var generatedMotion = previewFit.GeneratedMotion(strokePiece.Source, weight);
                    for (int i = 0; i < motion.Length; i++)
                        motion[i] = Vector3.Lerp(motion[i], generatedMotion[i], falloff[i] * brushStrength);
                }
            }
            else if (brushMode == Brush.Relax)
                RelaxSurface(strokePiece, falloff, motion);
            else if (brushMode == Brush.Multiply)
            {
                for (int i = 0; i < motion.Length; i++)
                {
                    strokeFalloff[i] = Mathf.Max(strokeFalloff[i], falloff[i]);
                    motion[i] = strokeStart[i] * Mathf.Lerp(1f, transferMultiplier, strokeFalloff[i]);
                }
            }
            else
            {
                var reference = BrushReference(strokePiece);
                var surface = PickSurface(reference);
                if (surface == null) return;
                float winding = Mathf.Sign(reference.Renderer.localToWorldMatrix.determinant);
                ApplyClearance(strokePiece, surface, winding, brushRadius, falloff, motion, brushGapMm * .001f, brushStrength);
            }

            for (int i = 0; i < motion.Length; i++)
            {
                if (falloff[i] <= 0 || (strokePiece.Protection != null && strokePiece.Protection[i]))
                    motion[i] = original[i];
            }
            for (int i = 0; i < motion.Length; i++)
            {
                if (motion[i].Equals(original[i])) continue;
                ApplyDraft(strokePiece, motion);
                strokeMoved = true;
                return;
            }
            status = brushMode == Brush.ClearSkin ? "No reliable intersection with the chosen reference inside the brush." :
                "No editable vertices changed inside the brush.";
        }

        private static void ApplySkinClearance(Piece piece, ShapeTransfer.TriangleSurface skin,
            float winding, float radius, float[] falloff, Vector3[] motion) =>
            ApplyClearance(piece, skin, winding, radius, falloff, motion, Mathf.Clamp(radius * .04f, .00015f, .001f), 1);

        private static void ApplyClearance(Piece piece, ShapeTransfer.TriangleSurface skin,
            float winding, float radius, float[] falloff, Vector3[] motion, float padding, float strength)
        {
            var pushes = new Vector3[motion.Length];
            float pieceWinding = Mathf.Sign(piece.Renderer.localToWorldMatrix.determinant);
            foreach (var face in piece.Faces)
            {
                int a = face.A, b = face.B, c = face.C;
                if (falloff[a] <= 0 && falloff[b] <= 0 && falloff[c] <= 0)
                    continue;
                var normal = Vector3.Cross(piece.World[b] - piece.World[a], piece.World[c] - piece.World[a]).normalized;
                normal *= pieceWinding;
                Sample(a, a, a, normal);
                Sample(a, b, b, normal);
                Sample(b, c, c, normal);
                Sample(c, a, a, normal);
                Sample(a, b, c, normal);
            }

            var inverse = ShapeTransfer.WorldToMesh(piece.Renderer);
            var expanded = (Vector3[])pushes.Clone();
            for (int i = 0; i < pushes.Length; i++)
            {
                var edges = piece.BrushEdges[i];
                if (edges == null || falloff[i] <= 0)
                    continue;
                var mean = Vector3.zero;
                foreach (var edge in edges)
                    mean += pushes[edge.Target];
                expanded[i] += mean * (.28f * falloff[i] / edges.Count);
            }
            for (int i = 0; i < motion.Length; i++)
                motion[i] += inverse.MultiplyVector(Vector3.ClampMagnitude(expanded[piece.BrushWeld[i]], radius * .35f * strength));

            void Sample(int a, int b, int c, Vector3 normal)
            {
                var point = (piece.World[a] + piece.World[b] + piece.World[c]) / 3f;
                if (!TryClearanceContact(skin, winding, point, normal, radius, padding, out var outward, out float gap)) return;
                float influence = (falloff[a] + falloff[b] + falloff[c]) / 3f;
                var correction = outward * (Mathf.Min(padding - gap, radius * .35f) * influence * strength);
                Store(a);
                Store(b);
                Store(c);

                void Store(int index)
                {
                    int vertex = piece.BrushWeld[index];
                    if (falloff[index] > 0 && correction.sqrMagnitude > pushes[vertex].sqrMagnitude)
                        pushes[vertex] = correction;
                }
            }
        }

        private static bool TryClearanceContact(ShapeTransfer.TriangleSurface reference, float winding,
            Vector3 point, Vector3 normal, float radius, float padding, out Vector3 outward, out float gap)
        {
            outward = default;
            gap = 0;
            if (!reference.FindClosest(point, radius, out var face, out _, out var offset)) return false;
            outward = reference.Normal(face) * winding;
            gap = Vector3.Dot(outward, offset);
            return gap < padding && Mathf.Abs(gap) >= offset.magnitude * .8f && Vector3.Dot(normal, outward) >= .5f;
        }

        private void EndStroke(bool rebake = true)
        {
            if (rebake && stampQueued && strokePiece != null) ApplyQueuedStamp();
            var piece = strokePiece;
            var final = rebake && pendingDrag && piece != null ? EvaluateDrag() : piece?.Draft;
            bool maskStroke = !movingSelection && (brushMode is Brush.Protect or Brush.Unprotect);
            bool changed = strokeMoved && piece != null;
            if (changed)
            {
                brushUndo.Push(maskStroke ? (piece, weight, null, priorProtection) : (piece, weight, strokeStart, null));
                brushRedo.Clear();
            }
            ResetStroke();
            if (rebake && changed && preview != null && final != null)
            {
                if (maskStroke) RefreshDraft(piece, true);
                else ApplyDraft(piece, final);
            }
        }

        private void ResetStroke()
        {
            if (strokePiece != null && GUIUtility.hotControl == strokeControl) GUIUtility.hotControl = 0;
            strokePiece = null;
            stampQueued = pendingDrag = strokeMoved = movingSelection = false;
            nextDragUpdate = 0;
            strokeStart = priorCorrection = priorDraft = null;
            priorProtection = null;
            strokeFalloff = null;
            strokeBrushes = null;
            strokeVisible = null;
            strokeNormals = null;
            strokeSmooth = null;
        }

        private void CancelStroke()
        {
            var piece = strokePiece;
            if (piece == null) return;
            if (piece.Draft != priorDraft || piece.Protection != priorProtection)
            {
                previewFit.SetCorrection(piece.Source, weight, priorCorrection);
                piece.Protection = priorProtection;
                previewFit.SetProtection(piece.Source, priorProtection);
                RefreshDraft(piece, true);
                piece.Draft = priorDraft;
                unsavedEdits = priorUnsaved;
            }
            ResetStroke();
            status = "Stroke canceled.";
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }
        private void RestoreInPlace(Piece piece, float[] falloff, Vector3[] motion)
        {
            if (piece.RestWorld == null)
            {
                var renderer = piece.Renderer;
                int shape = renderer.sharedMesh.GetBlendShapeIndex(targetShape);
                var neutral = new Mesh();
                try
                {
                    renderer.SetBlendShapeWeight(shape, 0);
                    renderer.BakeMesh(neutral, true);
                    piece.RestWorld = Array.ConvertAll(neutral.vertices, renderer.localToWorldMatrix.MultiplyPoint3x4);
                }
                finally
                {
                    renderer.SetBlendShapeWeight(shape, weight);
                    UnityEngine.Object.DestroyImmediate(neutral);
                }
            }
            if (!PreviewBrushGeometry.AlignPatch(piece.RestWorld, piece.World, falloff, out var rotation, out var offset))
                return;

            var inverse = ShapeTransfer.WorldToMesh(piece.Renderer);
            for (int i = 0; i < motion.Length; i++)
            {
                if (falloff[i] <= 0) continue;
                var correction = rotation * piece.RestWorld[i] + offset - piece.World[i];
                motion[i] += inverse.MultiplyVector(Vector3.ClampMagnitude(correction, brushRadius * .25f)) * falloff[i] * brushStrength;
            }
        }

        private void RelaxSurface(Piece piece, float[] falloff, Vector3[] motion)
        {
            if (piece.WorldNormals.Length != motion.Length) return;
            var skin = PickSurface(pieces[0]);
            var skinWinding = Mathf.Sign(pieces[0].Renderer.localToWorldMatrix.determinant);
            var inverse = ShapeTransfer.WorldToMesh(piece.Renderer);
            for (int i = 0; i < motion.Length; i++)
            {
                int representative = piece.BrushWeld[i];
                var neighbors = piece.BrushEdges[representative];
                if (falloff[i] <= 0 || piece.BrushBoundary[representative] || neighbors == null) continue;
                var center = Vector3.zero;
                foreach (var edge in neighbors)
                    center += piece.World[edge.Target];
                var point = piece.World[i];
                var shift = PreviewBrushGeometry.RelaxShift(point, center / neighbors.Count,
                    piece.WorldNormals[i], brushRadius * .12f, falloff[i] * relaxStrength);
                if (skin != null && skin.FindClosest(point + shift, brushRadius, out var face, out _, out var gap))
                {
                    var normal = skin.Normal(face) * skinWinding;
                    float newGap = Vector3.Dot(gap, normal);
                    float oldGap = Vector3.Dot(gap - shift, normal);
                    if (newGap < 0 && newGap < oldGap)
                        shift += normal * (Mathf.Min(0, oldGap) - newGap);
                }
                motion[i] += inverse.MultiplyVector(shift);
            }
        }

        private Vector3[] CurrentMotion(Piece piece) =>
            previewFit.Correction(piece.Source, weight) ?? previewFit.GeneratedMotion(piece.Source, weight);

        private void SetSelectionProtection(Piece piece, bool locked)
        {
            if (piece.Selection == null) return;
            var prior = piece.Protection;
            var mask = prior == null ? new bool[piece.World.Length] : (bool[])prior.Clone();
            bool changed = false;
            for (int i = 0; i < mask.Length; i++)
            {
                if (!InSelection(piece, i) || mask[i] == locked) continue;
                mask[i] = locked;
                changed = true;
            }
            if (!changed) return;
            brushUndo.Push((piece, weight, null, prior));
            brushRedo.Clear();
            ApplyProtection(piece, mask);
        }

        private void ApplyProtection(Piece piece, bool[] mask)
        {
            piece.Protection = mask;
            previewFit.SetProtection(piece.Source, mask);
            RefreshDraft(piece, strokePiece != piece);
        }

        private void ApplyDraft(Piece piece, Vector3[] deltas)
        {
            previewFit.SetCorrection(piece.Source, weight, deltas);
            RefreshDraft(piece, strokePiece != piece);
        }

        private void RefreshDraft(Piece piece, bool calculateShading)
        {
            var previous = piece.Renderer.sharedMesh;
            var mesh = previewFit.Build(piece.Source, out _, calculateShading: calculateShading, shadingSource: previous);
            generated.Remove(previous);
            generated.Add(mesh);
            SwapPreviewMesh(piece, mesh);
            UnityEngine.Object.DestroyImmediate(previous);
            piece.Draft = CurrentMotion(piece);
            unsavedEdits = true;
            if (strokePiece == piece)
            {
                ClearClipping();
                InvalidateVertexVisibility();
                BakePiece(piece);
            }
            else
                Bake();
            Repaint();
        }

        private static void SwapPreviewMesh(Piece piece, Mesh mesh)
        {
            var weights = new float[piece.Original.blendShapeCount];
            for (int i = 0; i < weights.Length; i++)
                weights[i] = piece.Renderer.GetBlendShapeWeight(i);
            piece.Renderer.sharedMesh = mesh;
            for (int i = 0; i < weights.Length; i++)
                piece.Renderer.SetBlendShapeWeight(i, weights[i]);
        }

        private void SaveCorrections()
        {
            var changed = new List<SkinnedMeshRenderer>();
            foreach (var piece in pieces)
                if (piece.Draft != null)
                    changed.Add(piece.Source);
            if (changed.Count == 0)
                return;
            // The layer fit was computed together. Save the companion pieces as well.
            for (int i = 1; i < pieces.Count; i++)
                if (!changed.Contains(pieces[i].Source))
                    changed.Add(pieces[i].Source);
            var results = GeneratorAssets.ApplyToPieces("Save Outfit Corrections", changed.ToArray(), renderer =>
            {
                var piece = pieces.Find(candidate => candidate.Source == renderer);
                if (!renderer || renderer.sharedMesh != piece.Original)
                    throw new InvalidOperationException("The source mesh changed. Reopen the Fit Editor before saving.");
                return GeneratorAssets.Generate(renderer, body, GeneratorAssets.AvatarRoot(body), fit: previewFit, shape: targetShape);
            });
            var messages = new List<string>();
            foreach (var result in results)
                messages.Add(result.Message);
            status = string.Join("\n", messages);
            unsavedEdits = Array.Exists(results, result => result.Failed);
        }

        private void ClearClipping()
        {
            if (clippingWork != null)
            {
                clippingWork.Dispose();
                clippingWork = null;
                status = null;
            }
            crossings.Clear();
            patchLabels = Array.Empty<string>();
            activePatch = -1;
        }

        private void BeginPatchPreview()
        {
            if (activePatch < 0 || !EditableFrame) return;
            patchPiece = pieces[crossings[activePatch].Target];
            patchBaseMesh = patchPiece.Renderer.sharedMesh;
            UpdatePatchPreview();
        }

        private void UpdatePatchPreview()
        {
            var patch = crossings[activePatch];
            var piece = patchPiece;
            var reference = pieces[patch.Other];
            var surface = PickSurface(reference);
            RestorePatchMesh(piece);
            patchMotion = null;
            patchFeedback = $"Preview only · {piece.Source.name} against {reference.Source.name}";
            if (surface == null)
            {
                patchFeedback = "The reference surface has no usable triangles.";
                return;
            }
            if (piece.BrushWeld == null) BuildBrushGraph(piece);
            var original = CurrentMotion(piece);
            var motion = (Vector3[])original.Clone();
            float radius = Mathf.Clamp(brushRadius, size * .035f, size * .15f);
            var falloff = new float[motion.Length];
            for (int i = 0; i < falloff.Length; i++)
                if (InSelection(piece, i) && (piece.Protection == null || !piece.Protection[i]))
                    falloff[i] = Mathf.SmoothStep(0, 1, Mathf.Clamp01(1 - Vector3.Distance(piece.World[i], patch.Point) / radius));
            ApplyClearance(piece, surface, Mathf.Sign(reference.Renderer.localToWorldMatrix.determinant), radius, falloff, motion, brushGapMm * .001f, brushStrength);
            bool changed = false;
            for (int i = 0; i < motion.Length; i++)
            {
                if (falloff[i] <= 0) motion[i] = original[i];
                changed |= !motion[i].Equals(original[i]);
            }
            if (!changed)
            {
                patchFeedback = piece.Selection != null
                    ? "No movable contact in the current selection. Cancel and check the selection."
                    : "No reliable outward move here. Try the Clipping Brush.";
                return;
            }

            var saved = previewFit.Correction(piece.Source, weight);
            try
            {
                previewFit.SetCorrection(piece.Source, weight, motion);
                patchPreviewMesh = previewFit.Build(piece.Source, out _);
                SwapPreviewMesh(piece, patchPreviewMesh);
                InvalidateVertexVisibility();
                BakePiece(piece);
                patchMotion = motion;
            }
            finally
            {
                previewFit.SetCorrection(piece.Source, weight, saved);
            }
            Repaint();
        }

        private void RestorePatchMesh(Piece piece, bool rebake = true)
        {
            if (!patchPreviewMesh) return;
            SwapPreviewMesh(piece, patchBaseMesh);
            UnityEngine.Object.DestroyImmediate(patchPreviewMesh);
            patchPreviewMesh = null;
            if (rebake)
            {
                InvalidateVertexVisibility();
                BakePiece(piece);
            }
        }

        private void CancelPatchPreview(bool rebake = true)
        {
            if (!PreviewingPatch) return;
            RestorePatchMesh(patchPiece, rebake);
            patchPiece = null;
            patchBaseMesh = null;
            patchMotion = null;
            patchFeedback = null;
            Repaint();
        }

        private void ApplyPatchPreview()
        {
            var motion = patchMotion;
            if (motion == null) return;
            var piece = patchPiece;
            var original = CurrentMotion(piece);
            CancelPatchPreview();
            brushUndo.Push((piece, weight, original, null));
            brushRedo.Clear();
            ApplyDraft(piece, motion);
            CheckClipping();
        }

        private void CheckClipping()
        {
            ClearClipping();
            int selected = selectedMesh + 1;
            if (selected >= pieces.Count) return;
            status = $"Checking {ScopeName}…";
            clippingWork = ScanClipping(selected).GetEnumerator();
            Repaint();
        }

        private void AdvanceClipping()
        {
            if (clippingWork == null)
                return;
            using var sample = ClippingSample.Auto();
            double limit = EditorApplication.timeSinceStartup + .004;
            try
            {
                do
                {
                    if (clippingWork.MoveNext())
                        continue;
                    clippingWork.Dispose();
                    clippingWork = null;
                    Repaint();
                    return;
                } while (EditorApplication.timeSinceStartup < limit);
            }
            catch (Exception exception)
            {
                ClearClipping();
                status = exception.Message;
                Repaint();
            }
        }

        private IEnumerable<int> ScanClipping(int selected)
        {
            float reach = size * .15f;
            float threshold = Mathf.Max(.0001f, size * .001f);
            var surfaces = new ShapeTransfer.TriangleSurface[pieces.Count];
            var rest = new ShapeTransfer.TriangleSurface[pieces.Count];
            var restPositions = new Vector3[pieces.Count][];
            var winding = new float[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                if (!IsVisible(piece) || piece.Faces.Length == 0)
                    continue;
                surfaces[i] = PickSurface(piece);
                var toWorld = piece.Renderer.localToWorldMatrix;
                winding[i] = Mathf.Sign(toWorld.determinant);
                int shape = piece.Renderer.sharedMesh.GetBlendShapeIndex(targetShape);
                var temporary = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    piece.Renderer.SetBlendShapeWeight(shape, piece.Source == body && previewFit.Reverse ? 100 : 0);
                    piece.Renderer.BakeMesh(temporary, true);
                    restPositions[i] = Array.ConvertAll(temporary.vertices, toWorld.MultiplyPoint3x4);
                    rest[i] = new ShapeTransfer.TriangleSurface(surfaces[i], restPositions[i]);
                }
                finally
                {
                    piece.Renderer.SetBlendShapeWeight(shape, piece.Source == body && previewFit.Reverse ? 100 - weight : weight);
                    UnityEngine.Object.DestroyImmediate(temporary);
                }
                yield return 0;
            }

            const int markerLimit = 200;
            int found = 0;
            float cellSize = Mathf.Max(.001f, size * .009f);
            float patchSize = Mathf.Max(.008f, size * .065f);
            var patches = new Dictionary<(int Target, int Other, Vector3Int Cell, bool Existing), ClippingPatch>();
            var marked = new HashSet<(int Piece, Vector3Int Cell, int Other)>();
            for (int i = 0; i < pieces.Count; i++)
            {
                if (surfaces[i] == null)
                    continue;
                var points = pieces[i].World;
                var authored = restPositions[i];
                var edges = new HashSet<(int, int)>();
                for (int j = 0; i != 0 && j < points.Length; j++)
                {
                    Mark(points[j], authored[j]);
                    if ((j & 31) == 31)
                        yield return 0;
                }
                int triangleCount = 0;
                foreach (var face in pieces[i].Faces)
                {
                    Midpoint(face.A, face.B);
                    Midpoint(face.B, face.C);
                    Midpoint(face.C, face.A);
                    if (i != 0) Mark((points[face.A] + points[face.B] + points[face.C]) / 3f,
                        (authored[face.A] + authored[face.B] + authored[face.C]) / 3f);
                    if ((++triangleCount & 15) == 0)
                        yield return 0;
                }

                void Midpoint(int a, int b)
                {
                    if (!edges.Add(a < b ? (a,b) : (b,a))) return;
                    if (i != 0) Mark((points[a] + points[b]) * .5f, (authored[a] + authored[b]) * .5f);
                    var edge = points[b] - points[a];
                    var prior = authored[b] - authored[a];
                    float length = edge.magnitude;
                    if (length <= threshold) return;
                    var ray = new Ray(points[a], edge / length);
                    for (int other = 0; other < surfaces.Length; other++)
                    {
                        if (other == i || (selected != 0 && i != selected && other != selected) || surfaces[other] == null ||
                            !surfaces[other].Raycast(ray, length, 0, out _, out float hit) || hit <= threshold || length - hit <= threshold) continue;
                        if (prior.sqrMagnitude > 0 && rest[other].Raycast(new Ray(authored[a], prior.normalized), prior.magnitude, 0, out _, out _)) continue;
                        var point = ray.GetPoint(hit);
                        if (!marked.Add((i, Vector3Int.FloorToInt(point / cellSize), other))) continue;
                        found++;
                        AddPatch(i, other, point, 0, false);
                    }
                }

                void Mark(Vector3 point, Vector3 original)
                {
                    for (int other = 0; other < surfaces.Length; other++)
                    {
                        if (other == i || (selected != 0 && i != selected && other != selected) || surfaces[other] == null ||
                            !surfaces[other].FindClosest(point, reach, out var face, out _, out var offset))
                            continue;
                        var normal = surfaces[other].Normal(face) * winding[other];
                        float depth = -Vector3.Dot(normal, offset);
                        if (depth < threshold || depth < offset.magnitude * .9f ||
                            (other != 0 && depth > reach * .3f))
                            continue;
                        if (!rest[other].FindClosest(original, reach, out var prior, out _, out var oldOffset))
                            continue;
                        var oldNormal = rest[other].Normal(prior) * winding[other];
                        float oldGap = Vector3.Dot(oldNormal, oldOffset);
                        if (Vector3.Dot(oldNormal, normal) < .55f)
                            continue;
                        // A garment deliberately worn below another layer already starts behind it.
                        if (other != 0 && oldGap < 0)
                            continue;

                        var cell = Vector3Int.FloorToInt(point / cellSize);
                        if (!marked.Add((i, cell, other)))
                            continue;
                        found++;
                        AddPatch(i, other, point, depth, oldGap < -threshold);
                    }
                }
            }

            crossings.AddRange(patches.Values);
            crossings.Sort((a, b) =>
            {
                int existing = a.Existing.CompareTo(b.Existing);
                if (existing != 0) return existing;
                int depth = b.Depth.CompareTo(a.Depth);
                return depth != 0 ? depth : b.Samples.CompareTo(a.Samples);
            });
            int newPatches = crossings.FindAll(patch => !patch.Existing).Count;
            int existingPatches = crossings.Count - newPatches;
            if (crossings.Count > markerLimit) crossings.RemoveRange(markerLimit, crossings.Count - markerLimit);
            patchLabels = new string[crossings.Count + 1];
            patchLabels[0] = "Choose a patch";
            for (int i = 0; i < crossings.Count; i++)
            {
                var patch = crossings[i];
                patchLabels[i + 1] = $"{i + 1}. {(patch.Existing ? "Existing" : "New")} · {pieces[patch.Target].Source.name} / {pieces[patch.Other].Source.name}";
            }
            status = $"{ScopeName}: {newPatches} new, {existingPatches} existing patches ({found} contact samples) at {weight:g}%";
            if (patches.Count > markerLimit) status += $" · Showing {markerLimit} patches";

            void AddPatch(int first, int second, Vector3 position, float depth, bool existing)
            {
                int target = selected != 0 ? selected : first != 0 ? first : second;
                int other = target == first ? second : first;
                var key = (target, other, Vector3Int.FloorToInt(position / patchSize), existing);
                if (!patches.TryGetValue(key, out var patch))
                {
                    patch = new ClippingPatch { Point = position, Target = target, Other = other, Existing = existing,
                        Color = existing ? Color.gray : other == 0 ? Color.red : new Color(1f, .55f, .12f) };
                    patches.Add(key, patch);
                }
                patch.Samples++;
                if (depth > patch.Depth)
                {
                    patch.Depth = depth;
                    patch.Point = position;
                }
            }
        }

        private static IEnumerable<(int A, int B, int C)> Triangles(Mesh mesh)
        {
            for (int section = 0; section < mesh.subMeshCount; section++)
            {
                if (mesh.GetTopology(section) != MeshTopology.Triangles)
                    continue;
                var indices = mesh.GetTriangles(section);
                for (int i = 0; i < indices.Length; i += 3)
                    yield return (indices[i], indices[i + 1], indices[i + 2]);
            }
        }

        internal void Release()
        {
            EndSceneEditing();
            RestoreCompanions();
            CancelBox();
            EndStroke(rebake: false);
            CancelPatchPreview(rebake: false);
            ClearClipping();
            previewFit = null;
            ClearSpan();
            preview?.Cleanup();
            preview = null;
            foreach (var piece in pieces)
                UnityEngine.Object.DestroyImmediate(piece.Baked);
            pieces.Clear();
            InvalidateVertexVisibility();
            crossings.Clear();
            brushUndo.Clear();
            brushRedo.Clear();
            unsavedEdits = false;
            foreach (var mesh in generated)
                UnityEngine.Object.DestroyImmediate(mesh);
            generated.Clear();
        }
    }
}
