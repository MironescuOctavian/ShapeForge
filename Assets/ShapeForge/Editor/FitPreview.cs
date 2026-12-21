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
            internal (int A, int B, int First, int Second)[] OutlineEdges;
            internal (int A, int B, int C)[] Faces;
            internal Mesh Dots, Wires;
            internal int[] CageVertices, CageWires;
            internal bool CageMoved, CageMarked;
            internal float[] MoveWeights;
            internal Vector3[] Rest;
            internal ShapeTransfer.TriangleSurface RestSurface;
            internal Heat[] Heat;
            internal Mesh HeatMesh;
            internal bool HeatDirty = true;

            internal void SelectionChanged()
            {
                MoveWeights = null;
                CageMarked = true;
            }
        }

        private readonly List<Piece> pieces = new();
        private readonly List<Mesh> generated = new();
        // Outfit pieces that already carry the shape are not edited, but they follow the preview weight so they match the edited pieces.
        private bool companions;
        private PreviewRenderUtility preview;
        private Vector3 focus;
        private float size;
        private SkinnedMeshRenderer body;
        private string targetShape = "";
        private enum Brush { Grab, PushOut, Smooth, Multiply, ClearSkin, ElasticDeform, Protect, Restore, Relax }
        private enum Tool { Inspect, Sculpt, Vertices, Straighten, Clipping, Restore, Relax }
        private Tool tool;
        private Brush sculptBrush;
        private bool elasticGrab;
        // Grab takes every point inside the brush ball, front and back and on separate parts, instead of only the
        // connected cloth the camera sees.
        private static bool GrabWholeBall
        {
            get => EditorPrefs.GetBool("ShapeForge.VolumeGrab", true);
            set => EditorPrefs.SetBool("ShapeForge.VolumeGrab", value);
        }
        private bool VolumeGrab => tool == Tool.Sculpt && !smoothHeld && sculptBrush is Brush.Grab or Brush.ElasticDeform && GrabWholeBall;
        private bool sculpt => tool is Tool.Sculpt or Tool.Clipping or Tool.Restore or Tool.Relax;
        private bool boxMode => tool == Tool.Vertices;
        private bool straighten => tool == Tool.Straighten;
        // Shift smooths with any brush and Ctrl turns Push and Lock around, as long as the key is held.
        private bool smoothHeld, invertHeld;
        private Brush ActiveBrush => smoothHeld ? Brush.Smooth : tool switch
        {
            Tool.Clipping => Brush.ClearSkin,
            Tool.Restore => Brush.Restore,
            Tool.Relax => Brush.Relax,
            _ => sculptBrush
        };
        private bool PaintBrush => ActiveBrush is not (Brush.Grab or Brush.ElasticDeform);
        private bool UsesStrength => PaintBrush && ActiveBrush is not (Brush.Multiply or Brush.Protect);
        private float brushStrength = .5f;
        private float brushGapMm = .5f;
        private int brushReference;
        private bool boxDragging;
        private int boxControl;
        private Vector2 boxStart, boxEnd;
        private bool stampQueued;
        private Rect stampViewport;
        private Vector2 stampPosition, lastStampPosition;
        private float transferMultiplier = 1.2f;
        private Vector3[] strokeNormals;
        private bool showClipMarkers = true;
        private float brushRadius = .025f;
        private readonly Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask, bool Linked)> brushUndo = new();
        private readonly Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask, bool Linked)> brushRedo = new();
        private SceneView editView;
        private bool sceneEditing;
        private double meshPulseStarted = -1;
        private double lastScenePulse;
        private Camera EditCamera => editView ? editView.camera : preview.camera;
        private Vector3[] priorCorrection;
        private Vector3[] priorDraft;
        private bool[] priorProtection;
        private bool priorUnsaved;
        private float[] strokeFalloff;
        private float relaxStrength = .2f;
        private float BrushStrength
        {
            get => ActiveBrush == Brush.Relax ? relaxStrength : brushStrength;
            set { if (ActiveBrush == Brush.Relax) relaxStrength = value; else brushStrength = value; }
        }
        private const float ControlHeight = 25;
        private static readonly Color Chrome = new(.15f, .15f, .15f);
        private static readonly Color RuleColor = new(.31f, .31f, .31f);
        private static readonly Color Gold = new(.93f, .72f, .39f);
        private GUIStyle floatingButton;
        private GUIStyle floatingLabel;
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
        private bool[] strokeVisible;
        private Piece hoverBrushPiece;
        private Vector3 hoverBrushCenter;
        private (int A, int B, int C) hoverBrushFace;
        private float hoverBrushRadius;
        private List<(float[] Distances, Vector3 Sign, Vector3 Center, (int A, int B, int C) Face)> hoverBrushes;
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
        private List<(float[] Distances, Vector3 Sign, Vector3 Center, (int A, int B, int C) Face)> strokeBrushes;
        private bool mirror = true;
        private bool hoverBrushMirror;
        private bool resizing;
        private float resizeFrom;
        private Vector2 resizeMouse;
        private Vector3 strokeCenter;
        private (int A, int B, int C) strokeFace;
        private Vector2 strokeCurrent;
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
            SkinnedMeshRenderer[] existing = null, IReadOnlyDictionary<SkinnedMeshRenderer, TransferMethod> pieceMethods = null,
            bool keepEdits = true)
        {
            settingsScroll = Vector2.zero;
            try
            {
                Build(body, outfits, shape, method, mode, pieceMethods, keepEdits);
                if (Active) TrackCompanions(existing);
                SelectTool(Tool.Inspect);
                if (!Application.isBatchMode && Active)
                {
                    ShowPreparation(Loc.T("Opening Scene View…"), .95f);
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
                EditorUtility.DisplayProgressBar(Loc.T("ShapeForge · Preparing Edit"), message, progress);
        }

        private void Build(SkinnedMeshRenderer body, SkinnedMeshRenderer[] outfits, string shape, TransferMethod method, BodyReference mode,
            IReadOnlyDictionary<SkinnedMeshRenderer, TransferMethod> pieceMethods, bool keepEdits)
        {
            Release();
            error = null;
            status = null;
            this.body = body;
            targetShape = shape;
            try
            {
                ShowPreparation(Loc.T("Reading the body shape…"), .05f);
                preview = new PreviewRenderUtility();
                weight = 100;
                var region = ShapeTransfer.ShapeBounds(body, targetShape, mode);
                focus = region.center;
                size = Mathf.Max(region.size.magnitude * 0.6f, 0.02f);

                // The body keeps the weights it has in the scene, like the outfits, so the preview matches the avatar and
                // the outfits that stay in the scene. Only the shape being edited follows the preview slider.
                AddPiece(body, body.sharedMesh);
                ShowPreparation(Loc.T("Calculating the cloth fit…"), .2f);
                // Pieces that already carry a generated version of the shape are fitted from a copy without it, and
                // start from the saved shape.
                var withoutShape = new Dictionary<SkinnedMeshRenderer, Mesh>();
                foreach (var outfit in outfits)
                    if (outfit.sharedMesh.GetBlendShapeIndex(shape) >= 0)
                    {
                        var copy = GeneratorAssets.WithoutShape(outfit.sharedMesh, shape);
                        generated.Add(copy);
                        withoutShape[outfit] = copy;
                    }
                using (FitSample.Auto())
                    previewFit = new LayerFit(body, outfits, targetShape, method, mode, pieceMethods, Application.isBatchMode ? null :
                        (step, fraction) => !EditorUtility.DisplayCancelableProgressBar(Loc.T("ShapeForge · Preparing Edit"), step + "…", .2f + .3f * fraction),
                        withoutShape);
                frameWeights = previewFit.Weights;
                foreach (var outfit in withoutShape.Keys)
                    foreach (float frame in frameWeights)
                        previewFit.SetCorrection(outfit, frame, ShapeTransfer.ReadSourceDeltas(outfit.sharedMesh, shape, frame));
                // Hand edits saved earlier for the other pieces start on top of the new fit.
                int kept = keepEdits ? ShapeEdits.Apply(previewFit, Array.FindAll(outfits, outfit => !withoutShape.ContainsKey(outfit)), shape).Count : 0;
                if (kept > 0)
                    status = kept == 1 ? Loc.T("Loaded the saved hand edits of 1 piece.") : Loc.F("Loaded the saved hand edits of {0} pieces.", kept);
                for (int i = 0; i < outfits.Length; i++)
                {
                    var outfit = outfits[i];
                    ShowPreparation(Loc.F("Building {0}…", outfit.name), .5f + .35f * i / outfits.Length);
                    Mesh mesh;
                    using (MeshSample.Auto())
                        mesh = previewFit.Build(outfit, out _);
                    generated.Add(mesh);
                    AddPiece(outfit, mesh);
                }
                editableNames = Array.ConvertAll(outfits, outfit => new GUIContent(outfit.name));
                scopeNames = new GUIContent[editableNames.Length + 1];
                scopeNames[0] = Loc.C("All Cloth");
                Array.Copy(editableNames, 0, scopeNames, 1, editableNames.Length);
                selectedMesh = -1;
                isolateMesh = false;
                ShowPreparation(Loc.T("Preparing meshes for Scene View…"), .85f);
                Bake();
            }
            catch (Exception exception)
            {
                Release();
                error = exception is OperationCanceledException ? "Edit Fit was cancelled." : exception.Message;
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
            // Weights follow the shape names: a generated piece's preview mesh lists its shapes in another order.
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                int index = source.sharedMesh.GetBlendShapeIndex(mesh.GetBlendShapeName(i));
                if (index >= 0) renderer.SetBlendShapeWeight(i, source.GetBlendShapeWeight(index));
            }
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
            var found = new List<(SkinnedMeshRenderer, int)>();
            foreach (var renderer in existing)
            {
                int index = renderer && renderer.sharedMesh ? renderer.sharedMesh.GetBlendShapeIndex(targetShape) : -1;
                if (index >= 0 && !pieces.Exists(piece => piece.Source == renderer)) found.Add((renderer, index));
            }
            if (found.Count == 0) return;
            companions = true;
            PreviewWeights.Track(found, weight);
        }

        private void SyncCompanions()
        {
            if (companions) PreviewWeights.Set(weight);
        }

        private void RestoreCompanions()
        {
            if (!companions) return;
            companions = false;
            PreviewWeights.RestoreAll();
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
            piece.CageMoved = true;
            piece.HeatDirty = true;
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
                        if (OverlayButton(Loc.C("‹", "Back: return to the Generator and keep the current draft."), false,
                            GUILayout.Width(26)))
                        {
                            host.ShowGenerator();
                            GUIUtility.ExitGUI();
                        }
                    }
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        GUILayout.Label(Loc.T("Edit fit"), EditorStyles.largeLabel);
                        GUILayout.Label($"{(body ? body.name : "Body")} / {targetShape}", EditorStyles.miniLabel);
                    }
                    if (Active)
                    {
                        if (OverlayButton(Loc.C(unsavedEdits ? "Discard" : "End Edit",
                            unsavedEdits ? "End Edit Mode and discard unsaved corrections." : "End Edit Mode."),
                            false, GUILayout.Width(68)))
                        {
                            if (!unsavedEdits || EditorUtility.DisplayDialog(Loc.T("Discard ShapeForge edits?"), Loc.T("Discard corrections from this session?"), Loc.T("Discard"), Loc.T("Keep editing")))
                            {
                                DiscardChanges();
                                host.ShowGenerator();
                            }
                            GUIUtility.ExitGUI();
                        }
                        using (new EditorGUI.DisabledScope(!unsavedEdits || Busy || PreviewingPatch))
                            if (ToolbarButton(Loc.C("Save Corrections", "Save the corrected fit as restorable meshes."),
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
                DrawRowDivider();
                using (var scroll = new EditorGUILayout.ScrollViewScope(settingsScroll, GUILayout.Height(Mathf.Max(110, host.position.height - 120))))
                {
                    settingsScroll = scroll.scrollPosition;
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(false)))
                    {
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label(Loc.T("Cloth & Fit"), EditorStyles.boldLabel);
                            DrawSettingsBody(width - 53);
                        }
                        DrawRowDivider();
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            using (new EditorGUI.DisabledScope(PreviewingPatch)) DrawHistory();
                            GUILayout.Label(Loc.T(unsavedEdits ? "Unsaved corrections" : "No unsaved corrections"), EditorStyles.miniLabel);
                        }
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label(Loc.T("Tools"), EditorStyles.boldLabel);
                            DrawToolPanel(width - 53);
                            GUILayout.Space(4);
                        }
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            GUILayout.Label(Loc.T(CurrentTool.Name), EditorStyles.boldLabel);
                            DrawToolControls();
                            if (!string.IsNullOrEmpty(status)) EditorGUILayout.LabelField(Loc.T(status), EditorStyles.wordWrappedMiniLabel);
                        }
                        DrawControlsHelp();
                    }
                }

            }
            if (GUI.changed && sceneEditing) SceneView.RepaintAll();
        }

        private Vector2 settingsScroll;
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
                GUILayout.Label(Loc.T("Cloth pieces"), EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label(Loc.F("{0} editable", editableNames.Length), EditorStyles.miniLabel);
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
            if (ToolbarButton(Loc.C(active ? $"◆  {name}" : name, Loc.F("Select {0} in Scene View.", name)),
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
                    GUILayout.Label(Loc.T("Inspection only at this weight."), EditorStyles.wordWrappedMiniLabel, GUILayout.MinWidth(0));
            }
        }

        private void HandleEditKeys()
        {
            var input = Event.current;
            if (input.type != EventType.KeyDown) return;
            if (input.keyCode == KeyCode.Escape)
            {
                if (PreviewingPatch) CancelPatchPreview();
                else if (resizing)
                {
                    SetBrushPixels(SceneRect, resizeFrom);
                    resizing = false;
                }
                else if (Busy) CancelStroke();
                else if (spanPiece != null) ClearSpan();
                else if (boxDragging || paintSelecting) CancelBox();
                else if (ScopeSelectionCount > 0) ClearScopedSelection();
                else return;
                input.Use();
                Repaint();
                return;
            }
            if (PreviewingPatch || EditorGUIUtility.editingTextField || Busy) return;
            HandleHistoryShortcut();
            HandleSpanShortcut();
            if (input.type == EventType.Used || input.control || input.command || input.alt || input.shift) return;
            if (input.keyCode == KeyCode.B) SelectTool(tool == Tool.Vertices ? Tool.Inspect : Tool.Vertices);
            else if (input.keyCode == KeyCode.F && (sculpt || boxMode && paintSelect))
            {
                resizing = !resizing;
                resizeMouse = hoverMouse;
                resizeFrom = BrushPixels(SceneRect);
            }
            else return;
            input.Use();
            Repaint();
        }

        private Rect SceneRect => new(0, 0, EditCamera.pixelWidth / EditorGUIUtility.pixelsPerPoint, EditCamera.pixelHeight / EditorGUIUtility.pixelsPerPoint);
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

        private void DrawPatchControls()
        {
            if (!PreviewingPatch)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(Loc.F("Clipping patches ({0})", crossings.Count), EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    showClipMarkers = EditorGUILayout.ToggleLeft("Show markers", showClipMarkers, GUILayout.Width(93));
                    using (new EditorGUI.DisabledScope(activePatch < 0 || !EditableFrame || strokePiece != null))
                        if (OverlayButton(Loc.C("Preview Fix", "Preview a local correction. Apply to keep it.")))
                        {
                            BeginPatchPreview();
                            GUIUtility.ExitGUI();
                        }
                }
                for (int index = 0; index < crossings.Count; index++)
                {
                    if (!ToolbarButton(Loc.C(patchLabels[index + 1], "Focus this patch in Scene View."),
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
            brushGapMm = EditorGUILayout.Slider(Loc.T("Gap (mm)"), brushGapMm, 0, 10);
            brushStrength = EditorGUILayout.Slider(Loc.T("Strength"), brushStrength, .05f, 1f);
            if (EditorGUI.EndChangeCheck()) UpdatePatchPreview();
            if (!string.IsNullOrEmpty(patchFeedback))
                OverlayLabel(patchFeedback, EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (OverlayButton(Loc.C("Cancel", "Discard this preview (Esc).")))
                {
                    CancelPatchPreview();
                    GUIUtility.ExitGUI();
                }
                using (new EditorGUI.DisabledScope(patchMotion == null))
                    if (ToolbarButton(Loc.C("Apply Fix", "Keep this correction."), true, ButtonStyle.Primary))
                    {
                        ApplyPatchPreview();
                        GUIUtility.ExitGUI();
                    }
            }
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
                var fill = primary ? new Color(.76f, .76f, .76f) : active ? ActiveFill : ButtonFill;
                if (!GUI.enabled) fill = new Color(.125f, .125f, .135f);
                else if (hover) fill = Color.Lerp(fill, Color.white, .075f);
                FillRounded(button, fill);
            }
            bool clicked = GUI.Button(button, content, floatingButton);
            floatingButton.normal.textColor = oldColor;
            floatingButton.hover.textColor = oldHover;
            floatingButton.active.textColor = oldActive;
            if (clicked) StopTyping();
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
            using (new EditorGUI.DisabledScope(brushUndo.Count == 0 || Busy))
                if (OverlayButton(Loc.C("↶ Undo", "Undo the last preview edit (Ctrl+Z)."), false, GUILayout.Width(62)))
                    MoveHistory(brushUndo, brushRedo);
            using (new EditorGUI.DisabledScope(brushRedo.Count == 0 || Busy))
                if (OverlayButton(Loc.C("↷ Redo", "Redo the last preview edit (Ctrl+Y)."), false, GUILayout.Width(62)))
                    MoveHistory(brushRedo, brushUndo);
        }

        private void DrawSpanSettings()
        {
            EditorGUI.BeginChangeCheck();
            spanWidthMm = EditorGUILayout.Slider(Loc.C("Width (mm)", "How wide the strap is. Widen it until the whole strap is marked."), spanWidthMm, 1f, 40f);
            if (EditorGUI.EndChangeCheck() && spanHasEnd) RefreshSpan();
            EditorGUI.BeginChangeCheck();
            spanStrength = EditorGUILayout.Slider(Loc.C("Strength", "How straight the strap becomes."), spanStrength, 0f, 1f);
            if (EditorGUI.EndChangeCheck() && editView) editView.Repaint();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!EditableFrame || spanOffsets == null || spanStrength <= 0))
                    if (OverlayButton(Loc.C("Straighten", "Straighten the marked strap (Enter)."))) ApplySpan();
                if (OverlayButton(Loc.C("Start Over", "Clear the three points (Esc)."))) ClearSpan();
            }
        }

        private Piece BrushReference(Piece target) =>
            brushReference >= pieces.Count || pieces[brushReference] == target ? pieces[0] : pieces[brushReference];

        private bool BrushThroughBody => xray || ActiveBrush == Brush.ClearSkin;

        private void DrawMeshPicker()
        {
            var picker = GUILayoutUtility.GetRect(108, ControlHeight, GUILayout.ExpandWidth(true));
            int selection = EditorGUI.Popup(new Rect(picker.x + 1, picker.y + 1, picker.width - 2, picker.height - 2), selectedMesh + 1, scopeNames) - 1;
            if (Event.current.type == EventType.Repaint) DrawOutline(picker, GUI.enabled ? new Color(.58f, .58f, .58f) : RuleColor);
            GUI.Label(picker, Loc.C("", "Choose the cloth piece you want to edit. Other pieces stay visible for comparison."));
            if (selection != selectedMesh) SelectMesh(selection);
            using (new EditorGUI.DisabledScope(ScopedPiece == null))
                if (OverlayButton(Loc.C("Isolate", "Show the selected cloth and the body."), isolateMesh, GUILayout.Width(68)))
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
            if (ScopedPiece != null && !IsVisible(ScopedPiece)) status = Loc.T("This cloth piece is hidden in Scene View.");
            meshPulseStarted = ScopedPiece == null ? -1 : EditorApplication.timeSinceStartup;
            lastScenePulse = -1;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private bool IsVisible(Piece piece) =>
            piece.SceneVisible && (!isolateMesh || piece == pieces[0] || piece == ScopedPiece);
        internal bool TakesShortcuts => sceneEditing && !EditorGUIUtility.editingTextField &&
            (EditorWindow.focusedWindow == editView || host && EditorWindow.focusedWindow == host);

        internal void UndoEdit()
        {
            if (!PreviewingPatch && !Busy) MoveHistory(brushUndo, brushRedo);
        }

        internal void RedoEdit()
        {
            if (!PreviewingPatch && !Busy) MoveHistory(brushRedo, brushUndo);
        }

        private void HandleHistoryShortcut()
        {
            var input = Event.current;
            if (!(input.control || input.command) || input.alt) return;
            if (input.keyCode == KeyCode.Z && !input.shift)
                UndoEdit();
            else if (input.keyCode == KeyCode.Y || (input.keyCode == KeyCode.Z && input.shift))
                RedoEdit();
            else
                return;
            input.Use();
        }

        private void HandleSpanShortcut()
        {
            var input = Event.current;
            if (!straighten) return;
            if ((input.keyCode == KeyCode.Return || input.keyCode == KeyCode.KeypadEnter) &&
                EditableFrame && spanOffsets != null && spanStrength > 0)
                ApplySpan();
            else
                return;
            input.Use();
        }

        // Moves one step of history. Linked entries changed together, so they also undo together.
        private void MoveHistory(Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask, bool Linked)> from,
            Stack<(Piece Piece, float Weight, Vector3[] Prior, bool[] Mask, bool Linked)> to)
        {
            if (from.Count == 0) return;
            bool linked = false, more = true;
            while (more)
            {
                var (piece, frameWeight, prior, mask, together) = from.Pop();
                weight = frameWeight;
                if (prior == null)
                {
                    to.Push((piece, weight, null, piece.Protection, linked));
                    ApplyProtection(piece, mask);
                }
                else
                {
                    to.Push((piece, weight, CurrentMotion(piece), null, linked));
                    ApplyDraft(piece, prior);
                }
                linked = true;
                more = together && from.Count > 0;
            }
            ClearSpan();
            unsavedEdits = brushUndo.Count > 0;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private void DrawSceneMarkers(Rect rect, bool overControls)
        {
            if (boxMode) DrawSelectionTools(rect, overControls);
            if (!overControls || strokePiece != null) DrawBrush(rect);
            DrawSpan(rect);
            if (!overControls) DrawPickCandidate(rect);

            if (!showClipMarkers) return;
            for (int i = 0; i < crossings.Count; i++)
            {
                var marker = crossings[i];
                var point = EditCamera.WorldToViewportPoint(marker.Point);
                if (point.z > 0 && point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1)
                    DrawDot(ScreenPoint(rect, point), i == activePatch ? 5 : 3, i == activePatch ? Color.yellow : marker.Color);
            }
        }
        private void Navigate(Rect rect, bool overControls)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive, rect);
            var input = Event.current;
            if (input.isMouse) hoverMouse = input.mousePosition;
            if (strokePiece == null)
            {
                smoothHeld = input.shift && !input.alt && (tool is Tool.Sculpt or Tool.Clipping);
                invertHeld = input.control || input.command;
            }
            if (input.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (resizing)
            {
                ResizeBrush(rect, input);
                return;
            }
            bool active = Busy || boxDragging || paintSelecting;
            if (overControls && !active) return;
            // Leave Unity’s camera gestures with the Scene View.
            if (input.alt && input.button == 0 && !active) return;
            bool hot = GUIUtility.hotControl == control;
            switch (input.GetTypeForControl(control))
            {
                case EventType.MouseDown when input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition):
                    if (!PreviewingPatch) Press(rect, input, control);
                    input.Use();
                    break;
                case EventType.MouseDrag when hot && boxDragging:
                    boxEnd = input.mousePosition;
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag when hot && paintSelecting:
                    PaintSelection(rect, input.mousePosition, input.control || input.command);
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag when hot && Busy:
                    if (!movingSelection && PaintBrush)
                    {
                        stampQueued = true;
                        stampViewport = rect;
                        stampPosition = input.mousePosition;
                    }
                    // A few pixels of play keep a click from nudging the cloth.
                    else if (strokeMoved || !movingSelection || (input.mousePosition - strokeMouse).sqrMagnitude > 9)
                        QueueDrag(rect, input.mousePosition);
                    input.Use();
                    break;
                case EventType.MouseUp when hot && input.button == 0:
                    if (boxDragging)
                    {
                        boxEnd = input.mousePosition;
                        SelectBox(rect, input.shift, input.control || input.command);
                    }
                    CancelBox();
                    GUIUtility.hotControl = 0;
                    if (Busy) EndStroke();
                    input.Use();
                    Repaint();
                    break;
                case EventType.MouseMove when tool != Tool.Inspect:
                    Repaint();
                    break;
                case EventType.ScrollWheel when input.shift && rect.Contains(input.mousePosition) && (sculpt || boxMode && paintSelect):
                    // Shift turns the wheel sideways on some systems.
                    float turn = Mathf.Abs(input.delta.y) > Mathf.Abs(input.delta.x) ? input.delta.y : input.delta.x;
                    SetBrushPixels(rect, BrushPixels(rect) * Mathf.Exp(-turn * .08f));
                    if (strokeMoved && !PaintBrush) QueueDrag(rect, strokeCurrent);
                    input.Use();
                    Repaint();
                    break;
            }
        }

        // A text field left in edit mode would keep Ctrl+Z and the tool keys to itself.
        private static void StopTyping()
        {
            if (!EditorGUIUtility.editingTextField) return;
            EditorGUIUtility.editingTextField = false;
            GUIUtility.keyboardControl = 0;
        }

        private void Press(Rect rect, Event input, int control)
        {
            StopTyping();
            GUIUtility.keyboardControl = control;
            if (tool == Tool.Inspect)
            {
                int mesh = PickOutfit(SceneRay(rect, input.mousePosition));
                if (mesh != selectedMesh) SelectMesh(mesh);
            }
            else if (boxMode)
            {
                if (BeginMoveSelection(rect, input, control)) return;
                GUIUtility.hotControl = boxControl = control;
                if (paintSelect)
                {
                    paintSelecting = true;
                    PaintSelection(rect, input.mousePosition, input.control || input.command);
                }
                else
                {
                    boxDragging = true;
                    boxStart = boxEnd = input.mousePosition;
                }
                Repaint();
            }
            else if (!EditableFrame) return;
            else if (straighten) SelectSpan(rect, input.mousePosition);
            else if (BeginStroke(rect, input.mousePosition))
            {
                GUIUtility.hotControl = strokeControl = control;
                if (PaintBrush) StampBrush();
            }
        }

        private float BrushPixels(Rect rect) => boxMode ? selectRadius :
            brushRadius / UnitsPerPixel(EditCamera.WorldToViewportPoint(focus).z, rect.height);

        private void SetBrushPixels(Rect rect, float pixels)
        {
            if (boxMode) selectRadius = Mathf.Clamp(pixels, 6, 200);
            else brushRadius = Mathf.Clamp(pixels * UnitsPerPixel(EditCamera.WorldToViewportPoint(focus).z, rect.height), size * .015f, size * .5f);
        }

        // F, then move the mouse: the ring stays in place and grows to the right until a click.
        private void ResizeBrush(Rect rect, Event input)
        {
            if (input.type == EventType.MouseMove || input.type == EventType.MouseDrag)
                SetBrushPixels(rect, resizeFrom + input.mousePosition.x - resizeMouse.x);
            else if (input.type == EventType.MouseDown)
            {
                if (input.button != 0) SetBrushPixels(rect, resizeFrom);
                resizing = false;
            }
            else return;
            input.Use();
            Repaint();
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
                if (Busy && EditorWindow.focusedWindow != editView && EditorWindow.focusedWindow != host) CancelStroke();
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
            if (pendingDrag && Busy && EditorApplication.timeSinceStartup >= nextDragUpdate)
            {
                pendingDrag = false;
                if (movingSelection) UpdateMove();
                else ApplyDraft(strokePiece, EvaluateDrag());
                nextDragUpdate = EditorApplication.timeSinceStartup + 1.0 / 30;
            }
        }
        private void CancelBox()
        {
            if ((boxDragging || paintSelecting) && GUIUtility.hotControl == boxControl) GUIUtility.hotControl = 0;
            boxDragging = paintSelecting = false;
        }

        private Rect BoxRect => Rect.MinMaxRect(Mathf.Min(boxStart.x, boxEnd.x), Mathf.Min(boxStart.y, boxEnd.y),
            Mathf.Max(boxStart.x, boxEnd.x), Mathf.Max(boxStart.y, boxEnd.y));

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
                float winding = !xray ? Mathf.Sign(piece.Renderer.localToWorldMatrix.determinant) : 0;
                if (surface == null || !surface.Raycast(ray, nearest, winding, out var hit, out float distance)) continue;
                nearest = distance;
                picked = piece;
                face = (hit.A, hit.B, hit.C);
            }
            if (picked == null || (!xray && IsOccluded(ray, nearest, throughBody))) return null;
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
            if (xray)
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
                bool facing = vertex >= piece.WorldNormals.Length ||
                    Vector3.Dot(piece.WorldNormals[vertex], offset) <= 0;
                bool visible = facing && !IsOccluded(new Ray(rayOrigin, offset.normalized), offset.magnitude, throughBody);
                piece.Visibility[vertex] = visible ? (sbyte)1 : (sbyte)-1;
            }
            return piece.Visibility[vertex] > 0;
        }

        private void DrawPickCandidate(Rect rect)
        {
            if (!straighten || !EditableFrame || !rect.Contains(hoverMouse))
                return;
            if (Pick(rect, hoverMouse, out var center, out _) == null)
                return;
            var point = EditCamera.WorldToViewportPoint(center);
            DrawDot(ScreenPoint(rect, point), 4, Color.white);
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
                status = Loc.T("Pick all three points on the same cloth piece.");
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
            status = spanOffsets == null ? "These points are not on one connected strap. Widen it or start over." : null;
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
            Mark(spanStart, 5);
            if (spanHasMiddle) Mark(spanMiddle, 5);
            if (!spanHasEnd) return;
            Mark(spanEnd, 5);
            DrawAnchorGuide(rect);
            if (spanOffsets == null) return;
            for (int i = 0; i < spanOffsets.Length; i++)
                if (spanOffsets[i].sqrMagnitude > 1e-14f)
                    Mark(spanPiece.World[i] + spanOffsets[i] * spanStrength, 1.5f);

            void Mark(Vector3 world, float radius)
            {
                var screen = EditCamera.WorldToViewportPoint(world);
                if (screen.z > 0 && screen.x >= 0 && screen.x <= 1 && screen.y >= 0 && screen.y <= 1)
                    DrawDot(ScreenPoint(rect, screen), radius, SelectedColor);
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
            brushUndo.Push((piece, weight, previous, null, false));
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

        private bool BeginStroke(Rect rect, Vector2 mouse)
        {
            var piece = Pick(rect, mouse, out var center, out var face, BrushThroughBody);
            if (piece == null)
                return false;

            CaptureStroke(piece);
            if (ActiveBrush == Brush.Multiply) strokeFalloff = new float[strokeStart.Length];
            strokeNormals = piece.WorldNormals;
            strokeMouse = strokeCurrent = lastStampPosition = mouse;
            dragHeight = rect.height;
            strokeDepth = EditCamera.WorldToViewportPoint(center).z;
            PrepareBrushFootprint(piece, center, face, PaintBrush ? brushRadius : size * .5f);
            return true;
        }

        private void PrepareBrushFootprint(Piece piece, Vector3 center, (int A, int B, int C) face, float reach)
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
                    if (brush.Sign != Vector3.one || VolumeGrab || VertexVisible(piece, i, BrushThroughBody))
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
            var piece = Pick(stampViewport, stampPosition, out var center, out var face, BrushThroughBody);
            if (piece != strokePiece) return;
            lastStampPosition = stampPosition;
            PrepareBrushFootprint(piece, center, face, brushRadius);
            StampBrush();
        }

        private List<(float[] Distances, Vector3 Sign, Vector3 Center, (int A, int B, int C) Face)> GetHoverBrushes(Piece piece, Vector3 center, (int A, int B, int C) face)
        {
            if (hoverBrushes == null || hoverBrushPiece != piece || !hoverBrushCenter.Equals(center) ||
                hoverBrushFace != face || hoverBrushRadius != brushRadius || hoverBrushMirror != mirror)
            {
                hoverBrushes = BrushCopies(piece, center, face, brushRadius);
                hoverBrushPiece = piece;
                hoverBrushCenter = center;
                hoverBrushFace = face;
                hoverBrushRadius = brushRadius;
                hoverBrushMirror = mirror;
            }
            return hoverBrushes;
        }

        private Transform SymmetryFrame => GeneratorAssets.AvatarRoot(body) ?? body.transform.root;

        private List<(float[] Distances, Vector3 Sign, Vector3 Center, (int A, int B, int C) Face)> BrushCopies(Piece piece, Vector3 center,
            (int A, int B, int C) face, float limit)
        {
            var copies = new List<(float[], Vector3, Vector3, (int, int, int))> { (Distances(piece, center, face, limit), Vector3.one, center, face) };
            if (!mirror)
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
            // Left and right follow the avatar's centerline.
            var sign = new Vector3(-1, 1, 1);
            float tolerance = piece.Original.bounds.size.magnitude * .025f;
            if (!piece.BrushSurface.FindClosest(avatarToLocal.MultiplyPoint3x4(Vector3.Scale(avatarPoint, sign)), tolerance, out var hit, out var coordinates, out _))
                return copies;
            var mirroredCenter = piece.World[hit.A] * coordinates.x + piece.World[hit.B] * coordinates.y + piece.World[hit.C] * coordinates.z;
            var mirroredFace = (hit.A, hit.B, hit.C);
            copies.Add((Distances(piece, mirroredCenter, mirroredFace, limit), sign, mirroredCenter, mirroredFace));
            return copies;
        }

        private float[] Distances(Piece piece, Vector3 center, (int A, int B, int C) face, float limit) =>
            VolumeGrab ? VolumeDistances(piece, center, limit) : SurfaceDistances(piece, center, face, limit);

        // Straight-line distance from the brush center to every point of the piece.
        private static float[] VolumeDistances(Piece piece, Vector3 center, float limit)
        {
            if (piece.BrushWeld == null)
                BuildBrushGraph(piece);
            var distances = new float[piece.World.Length];
            for (int i = 0; i < distances.Length; i++)
            {
                float distance = Vector3.Distance(center, piece.World[i]);
                distances[i] = distance < limit ? distance : float.PositiveInfinity;
            }
            return distances;
        }

        private static float[] SurfaceDistances(Piece piece, Vector3 center, (int A, int B, int C) seed, float limit) =>
            SurfaceDistances(piece, new[]
            {
                (seed.A, Vector3.Distance(center, piece.World[seed.A])),
                (seed.B, Vector3.Distance(center, piece.World[seed.B])),
                (seed.C, Vector3.Distance(center, piece.World[seed.C]))
            }, limit);

        private static float[] SurfaceDistances(Piece piece, (int Vertex, float Distance)[] seeds, float limit)
        {
            if (piece.BrushWeld == null)
                BuildBrushGraph(piece);
            var weld = piece.BrushWeld;
            var edges = piece.BrushEdges;
            var queued = new SortedSet<(float Distance, int Vertex)>();
            var distances = new float[weld.Length];
            Array.Fill(distances, float.PositiveInfinity);

            foreach (var seed in seeds) Relax(weld[seed.Vertex], seed.Distance);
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

        private void QueueDrag(Rect rect, Vector2 mouse)
        {
            strokeCurrent = mouse;
            dragHeight = rect.height;
            pendingDrag = true;
            strokeMoved = true;
        }

        // How far the mouse has pulled the cloth, in the avatar's own axes so it can be mirrored.
        private Vector3 DragStep()
        {
            var delta = (strokeCurrent - strokeMouse) * UnitsPerPixel(strokeDepth, dragHeight);
            var camera = EditCamera.transform;
            return SymmetryFrame.InverseTransformVector(camera.right * delta.x - camera.up * delta.y);
        }

        private Vector3[] EvaluateDrag()
        {
            using var sample = BrushSample.Auto();
            var step = DragStep();
            var avatarToLocal = ShapeTransfer.WorldToMesh(strokePiece.Renderer) * SymmetryFrame.localToWorldMatrix;
            var motion = (Vector3[])strokeStart.Clone();
            for (int i = 0; i < motion.Length; i++)
            {
                if (!InSelection(strokePiece, i) || !strokeVisible[strokePiece.BrushWeld[i]] || (strokePiece.Protection != null && strokePiece.Protection[i]))
                    continue;
                // Where both sides reach, they blend, so the cloth stays smooth across the centerline.
                var direction = Vector3.zero;
                float total = 0, strongest = 0;
                foreach (var brush in strokeBrushes)
                {
                    float remaining = Mathf.Clamp01(1 - brush.Distances[i] / brushRadius);
                    if (remaining <= 0) continue;
                    float falloff = ActiveBrush == Brush.ElasticDeform
                        ? remaining * remaining * remaining * remaining * (5f - 4f * remaining)
                        : Mathf.SmoothStep(0, 1, remaining);
                    direction += Vector3.Scale(step, brush.Sign) * falloff;
                    total += falloff;
                    strongest = Mathf.Max(strongest, falloff);
                }
                if (total > 0) motion[i] += avatarToLocal.MultiplyVector(direction * (strongest / total));
            }
            return motion;
        }

        // Averages the motion with the points around it, so the cloth keeps its own folds and only loses bumps the
        // blendshape added.
        private static Vector3[] SmoothMotion(Piece piece, Vector3[] motion, float[] amount, int passes)
        {
            var result = (Vector3[])motion.Clone();
            var vertices = new List<int>();
            for (int i = 0; i < amount.Length; i++)
                if (amount[i] > 0) vertices.Add(i);
            var next = new Vector3[vertices.Count];
            for (int pass = 0; pass < passes; pass++)
            {
                for (int i = 0; i < next.Length; i++)
                {
                    int vertex = vertices[i];
                    next[i] = result[vertex];
                    var edges = piece.BrushEdges[piece.BrushWeld[vertex]];
                    if (edges == null) continue;
                    var mean = Vector3.zero;
                    float total = 0;
                    foreach (var edge in edges)
                    {
                        float share = 1f / Mathf.Max(edge.Length, 1e-5f);
                        mean += result[edge.Target] * share;
                        total += share;
                    }
                    next[i] = Vector3.Lerp(next[i], mean / total, amount[vertex]);
                }
                for (int i = 0; i < next.Length; i++) result[vertices[i]] = next[i];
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

            if (ActiveBrush == Brush.Protect)
            {
                var prior = strokePiece.Protection;
                var mask = prior == null ? new bool[motion.Length] : (bool[])prior.Clone();
                bool changed = false;
                bool protect = !invertHeld;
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
            if (ActiveBrush == Brush.Restore)
            {
                var generatedMotion = previewFit.GeneratedMotion(strokePiece.Source, weight);
                for (int i = 0; i < motion.Length; i++)
                    motion[i] = Vector3.Lerp(motion[i], generatedMotion[i], falloff[i] * BrushStrength);
            }
            else if (ActiveBrush == Brush.PushOut)
            {
                var inverse = ShapeTransfer.WorldToMesh(strokePiece.Renderer);
                float push = brushRadius * .08f * BrushStrength * (invertHeld ? -1 : 1);
                for (int i = 0; i < motion.Length; i++)
                    if (falloff[i] > 0 && strokePiece.BrushWeld[i] < strokeNormals.Length)
                        motion[i] += inverse.MultiplyVector(strokeNormals[strokePiece.BrushWeld[i]].normalized * (push * falloff[i]));
            }
            else if (ActiveBrush == Brush.Smooth)
                motion = SmoothMotion(strokePiece, motion, Array.ConvertAll(falloff, value => value * BrushStrength), 4);
            else if (ActiveBrush == Brush.Relax)
                RelaxSurface(strokePiece, falloff, motion);
            else if (ActiveBrush == Brush.Multiply)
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
            status = ActiveBrush == Brush.ClearSkin ? "No clipping under the brush." : null;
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
                var normal = ShapeTransfer.Direction(Vector3.Cross(piece.World[b] - piece.World[a], piece.World[c] - piece.World[a]));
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
            if (movingSelection)
            {
                EndMove(rebake);
                return;
            }
            if (rebake && stampQueued && strokePiece != null) ApplyQueuedStamp();
            var piece = strokePiece;
            var final = rebake && pendingDrag && piece != null ? EvaluateDrag() : piece?.Draft;
            bool maskStroke = ActiveBrush == Brush.Protect;
            bool changed = strokeMoved && piece != null;
            if (changed)
            {
                brushUndo.Push(maskStroke ? (piece, weight, null, priorProtection, false) : (piece, weight, strokeStart, null, false));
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
            if (Busy && GUIUtility.hotControl == strokeControl) GUIUtility.hotControl = 0;
            strokePiece = null;
            stampQueued = pendingDrag = strokeMoved = movingSelection = false;
            nextDragUpdate = 0;
            strokeStart = priorCorrection = priorDraft = null;
            priorProtection = null;
            strokeFalloff = null;
            strokeBrushes = null;
            strokeVisible = null;
            strokeNormals = null;
        }

        private void CancelStroke()
        {
            if (movingSelection)
            {
                CancelMove();
                return;
            }
            var piece = strokePiece;
            if (piece == null) return;
            if (piece.Draft != priorDraft || piece.Protection != priorProtection)
            {
                previewFit.SetCorrection(piece.Source, weight, priorCorrection);
                piece.Protection = priorProtection;
                piece.CageMarked = true;
                previewFit.SetProtection(piece.Source, priorProtection);
                RefreshDraft(piece, true);
                piece.Draft = priorDraft;
                unsavedEdits = priorUnsaved;
            }
            ResetStroke();
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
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
            brushUndo.Push((piece, weight, null, prior, false));
            brushRedo.Clear();
            ApplyProtection(piece, mask);
        }

        private void ApplyProtection(Piece piece, bool[] mask)
        {
            piece.Protection = mask;
            piece.CageMarked = true;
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
                var original = ShapeEdits.BaseMesh(renderer.sharedMesh);
                string message = GeneratorAssets.Replace(renderer, body, GeneratorAssets.AvatarRoot(body), targetShape, previewFit);
                ShapeEdits.Save(previewFit, renderer, original, targetShape);
                return message;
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
            patchFeedback = Loc.F("Preview only · {0} against {1}", piece.Source.name, reference.Source.name);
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
            brushUndo.Push((piece, weight, original, null, false));
            brushRedo.Clear();
            ApplyDraft(piece, motion);
            CheckClipping();
        }

        private void CheckClipping()
        {
            ClearClipping();
            fixRounds = 0;
            int selected = selectedMesh + 1;
            if (selected >= pieces.Count) return;
            status = Loc.F("Checking {0}…", Loc.T(ScopeName));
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
                    FinishScan();
                    Repaint();
                    if (sceneEditing) SceneView.RepaintAll();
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
                winding[i] = Mathf.Sign(piece.Renderer.localToWorldMatrix.determinant);
                BakeRest(piece);
                restPositions[i] = piece.Rest;
                rest[i] = piece.RestSurface = new ShapeTransfer.TriangleSurface(surfaces[i], piece.Rest);
                yield return 0;
            }

            const int markerLimit = 200;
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
                        AddPatch(i, other, point, depth, oldGap < -threshold);
                    }
                }
            }

            var found = new List<ClippingPatch>(patches.Values);
            found.Sort((a, b) =>
            {
                int existing = a.Existing.CompareTo(b.Existing);
                if (existing != 0) return existing;
                int depth = b.Depth.CompareTo(a.Depth);
                return depth != 0 ? depth : b.Samples.CompareTo(a.Samples);
            });
            int fresh = found.FindAll(patch => !patch.Existing).Count;
            status = fresh == 0 ? Loc.T("The blendshape adds no clipping.") : fresh == 1 ? Loc.T("1 spot where the blendshape adds clipping.") : Loc.F("{0} spots where the blendshape adds clipping.", fresh);
            if (found.Count > fresh) status += " " + Loc.F("Gray dots ({0}) were clipping before it.", found.Count - fresh);
            if (found.Count > markerLimit) found.RemoveRange(markerLimit, found.Count - markerLimit);
            ListPatches(found);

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

        private void ListPatches(List<ClippingPatch> patches)
        {
            crossings.AddRange(patches);
            patchLabels = new string[crossings.Count + 1];
            patchLabels[0] = "Choose a spot";
            for (int i = 0; i < crossings.Count; i++)
            {
                var patch = crossings[i];
                patchLabels[i + 1] = $"{i + 1}. {pieces[patch.Target].Source.name} / {pieces[patch.Other].Source.name}{(patch.Existing ? Loc.T(" (before the blendshape)") : "")}";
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
            resizing = false;
            EndStroke(rebake: false);
            CancelPatchPreview(rebake: false);
            ClearClipping();
            previewFit = null;
            ClearSpan();
            preview?.Cleanup();
            preview = null;
            foreach (var piece in pieces)
            {
                UnityEngine.Object.DestroyImmediate(piece.Baked);
                if (piece.Dots) UnityEngine.Object.DestroyImmediate(piece.Dots);
                if (piece.Wires) UnityEngine.Object.DestroyImmediate(piece.Wires);
                if (piece.HeatMesh) UnityEngine.Object.DestroyImmediate(piece.HeatMesh);
            }
            if (cageMaterial) UnityEngine.Object.DestroyImmediate(cageMaterial);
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
