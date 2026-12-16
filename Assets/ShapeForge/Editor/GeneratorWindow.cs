using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    internal sealed class GeneratorWindow : EditorWindow
    {
        private const string Description =
            "Pick the body, the outfit and the body shape to copy. Edit Fit shows the result in the Scene view so you can fix spots before saving; Generate saves it right away. Hover over anything for help.";

        private const string OutfitSessionKey = "Octa.OutfitBlendshapeGenerator.Outfit";
        [SerializeField] private TransferMethod transferMethod = TransferMethod.Fabric;
        // Pieces that use a method other than the default, with their methods.
        [SerializeField] private List<SkinnedMeshRenderer> methodPieces = new();
        [SerializeField] private List<TransferMethod> methodChoices = new();
        // 1: Fabric became the default transfer. Windows saved earlier switch to it once.
        [SerializeField] private int settingsVersion;
        [SerializeField] private bool reviewHiddenShapes;
        [SerializeField] private bool keepHandEdits = true;
        private Mesh inspectedBody;
        private Hash128 inspectedBodyHash;
        private bool sourceShapesDirty = true;
        private string sourceShapeError;
        private List<(string Name, bool Hidden)> bodyShapes = new();
        private GUIContent[] shapeOptions = Array.Empty<GUIContent>();
        private string[] shapeNames = Array.Empty<string>();
        [SerializeField] private string sourceShapeName = "";
        [SerializeField] private GameObject outfitRoot;
        [SerializeField] private int outfitInstanceId;
        [SerializeField] private SkinnedMeshRenderer manualBody;
        private readonly HashSet<SkinnedMeshRenderer> uncheckedPieces = new();
        private readonly Dictionary<SkinnedMeshRenderer, GeneratorAssets.PieceResult> results = new();
        // Methods picked automatically for pieces whose name or shape says what they are, with the reason.
        private readonly Dictionary<SkinnedMeshRenderer, (TransferMethod Method, string Reason)> detected = new();
        private Piece[] pieces = Array.Empty<Piece>();
        private Transform avatarRoot;
        private SkinnedMeshRenderer detectedBody;
        private Vector2 pieceScroll;
        private float listHeight = 120;
        private bool showUnaffected;
        private string hoverHint;
        // What the last batch did ("Generated", "Restored", "Synced"), shown on each piece it changed.
        private string resultLabel;
        private bool refreshSelection = true;
        private bool showAdvanced;
        private bool changingPlayMode;
        private GUIStyle frame;
        private GUIStyle heading;
        private GUIStyle checkmark;
        private GUIStyle cross;
        private GUIStyle caution;
        private GUIStyle footer;
        private GUIStyle hintStyle;
        private string summary;
        private MessageType summaryType;
        private FitPreview editSession;
        private bool showEditSettings;

        private readonly struct Piece
        {
            internal readonly SkinnedMeshRenderer Renderer;
            internal readonly Mesh Mesh;
            internal readonly GeneratedMeshInfo Info;
            internal readonly bool HasShape;
            internal readonly bool HasEdits;
            internal readonly bool CanRestore;
            internal readonly bool OutsideRegion;
            internal readonly bool Compatible;
            internal readonly string GenerationError;

            internal Piece(SkinnedMeshRenderer renderer, SkinnedMeshRenderer body, Transform root, Func<SkinnedMeshRenderer, bool> overlapsRegion, string shape, bool sourceAvailable)
            {
                Renderer = renderer;
                Mesh = renderer.sharedMesh;
                Info = GeneratorAssets.GetInfo(Mesh);
                HasShape = Mesh && Mesh.GetBlendShapeIndex(shape) >= 0;
                HasEdits = !HasShape && ShapeEdits.Has(Mesh, shape);
                GenerationError = HasShape ? null : sourceAvailable ? GeneratorAssets.Validate(renderer, body, root, shape) :
                    "Choose a transferable source shape.";
                CanRestore = Info && Info.original && Info.Entries.Any(entry => entry.name == shape);
                bool checkedRegion = !HasShape && GenerationError == null && overlapsRegion != null;
                Compatible = checkedRegion && overlapsRegion(renderer);
                OutsideRegion = checkedRegion && !Compatible;
            }

            internal bool CanGenerate => !HasShape && !OutsideRegion && GenerationError == null;
        }

        [MenuItem("Tools/ShapeForge/Blendshape Generator")]
        internal static void Open()
        {
            var window = GetWindow<GeneratorWindow>("ShapeForge", true, typeof(SceneView));
            window.RecoverOutfit();
            window.ClearBodyAsOutfit();
            window.InvalidateSelection();
        }

        private void OnEnable()
        {
            // Saved windows move to the current default method once.
            if (settingsVersion < 3)
            {
                transferMethod = TransferMethod.Fabric;
                settingsVersion = 3;
            }
            // Choices of methods the window no longer offers move to Fabric.
            transferMethod = TransferMethods.Offered(transferMethod);
            for (int i = 0; i < methodChoices.Count; i++)
                methodChoices[i] = TransferMethods.Offered(methodChoices[i]);
            minSize = new Vector2(400, 440);
            saveChangesMessage = "Save the ShapeForge corrections before closing?";
            wantsMouseMove = true;
            RecoverOutfit();
            ClearBodyAsOutfit();
            EditorApplication.hierarchyChanged += InvalidateSelection;
            EditorApplication.projectChanged += InvalidateBodyShapes;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void RecoverOutfit()
        {
            if (outfitRoot || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            int savedId = outfitInstanceId != 0 ? outfitInstanceId : SessionState.GetInt(OutfitSessionKey, 0);
            var candidate = EditorUtility.InstanceIDToObject(savedId) as GameObject;
            if (candidate && candidate.scene.IsValid())
            {
                outfitRoot = candidate;
                refreshSelection = true;
            }
        }

        private void ClearBodyAsOutfit()
        {
            if (outfitRoot && (GeneratorAssets.IsBodyRenderer(outfitRoot.GetComponent<SkinnedMeshRenderer>()) || (manualBody && manualBody.gameObject == outfitRoot)))
            {
                outfitRoot = null;
                outfitInstanceId = 0;
                SessionState.EraseInt(OutfitSessionKey);
            }
        }

        private void OnDisable()
        {
            editSession?.Release();
            editSession = null;
            EditorApplication.hierarchyChanged -= InvalidateSelection;
            EditorApplication.projectChanged -= InvalidateBodyShapes;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
        }

        // With no outfit chosen, selecting an avatar picks the body to use.
        private void OnSelectionChange()
        {
            if (!outfitRoot && !manualBody)
                InvalidateSelection();
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            changingPlayMode = change != PlayModeStateChange.EnteredEditMode;
            InvalidateSelection();
        }

        private void OnUndoRedo()
        {
            summary = null;
            results.Clear();
            InvalidateSelection();
        }

        private void InvalidateBodyShapes()
        {
            sourceShapesDirty = true;
            InvalidateSelection();
        }

        private void InvalidateSelection()
        {
            refreshSelection = true;
            Repaint();
        }

        internal void ShowEditSettings()
        {
            showEditSettings = true;
            Focus();
            Repaint();
        }

        internal void ShowGenerator()
        {
            showEditSettings = false;
            InvalidateSelection();
        }

        internal void EditChanged()
        {
            hasUnsavedChanges = editSession?.HasEdits == true;
            Repaint();
        }

        public override void SaveChanges()
        {
            editSession?.SaveChanges();
            EditChanged();
            if (!hasUnsavedChanges) base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            editSession?.DiscardChanges();
            ShowGenerator();
            base.DiscardChanges();
        }

        internal void StartEdit(SkinnedMeshRenderer body, SkinnedMeshRenderer[] outfits, string shape, TransferMethod method,
            SkinnedMeshRenderer[] existing = null, IReadOnlyDictionary<SkinnedMeshRenderer, TransferMethod> pieceMethods = null)
        {
            editSession ??= new FitPreview(this);
            if (!editSession.Active) editSession.Start(body, outfits, shape, method, existing: existing, pieceMethods: pieceMethods, keepEdits: keepHandEdits);
            ShowEditSettings();
        }

        private void OnGUI()
        {
            var input = Event.current;
            // GUI.tooltip is shared by all editor windows. Clear it so the hint box only shows this window's hints.
            GUI.tooltip = null;
            if (input.type == EventType.MouseMove)
                Repaint();
            if (input.type == EventType.KeyDown && input.shift && input.keyCode == KeyCode.Space)
                GUI.FocusControl(null);
            if (showEditSettings && editSession != null && !changingPlayMode && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                editSession.DrawSettings(position.width);
                return;
            }

            frame ??= new GUIStyle { padding = new RectOffset(12, 12, 10, 10) };
            // Text styles are rebuilt every pass with explicit colors: a cached copy can keep a stale black text color
            // after a skin or domain reload.
            var text = EditorGUIUtility.isProSkin ? new Color(.92f, .92f, .92f) : new Color(.1f, .1f, .1f);
            heading = new GUIStyle(EditorStyles.boldLabel) { fontSize = 21, normal = { textColor = text } };
            footer = new GUIStyle(EditorStyles.wordWrappedMiniLabel) { normal = { textColor = text } };
            hintStyle = new GUIStyle(EditorStyles.wordWrappedLabel) { fontSize = 11, normal = { textColor = text } };
            checkmark = new GUIStyle(EditorStyles.boldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = EditorGUIUtility.isProSkin
                    ? new Color(0.46f, 0.82f, 0.59f) : new Color(0.14f, 0.43f, 0.23f) }
            };
            cross = new GUIStyle(checkmark)
            {
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(1f, 0.52f, 0.52f) : new Color(0.65f, 0.12f, 0.12f) }
            };
            caution = new GUIStyle(checkmark)
            {
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.98f, 0.78f, 0.36f) : new Color(0.55f, 0.36f, 0.02f) }
            };

            using (new EditorGUILayout.VerticalScope(frame, GUILayout.ExpandHeight(true)))
            {
                var banner = GUILayoutUtility.GetRect(0, 52, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(banner, new Color(.15f, .15f, .15f));
                    EditorGUI.DrawRect(new Rect(banner.x, banner.y, 2, banner.height), new Color(.39f, .39f, .39f));
                    GUI.Label(new Rect(banner.x + 12, banner.y + 3, banner.width - 24, 28), "ShapeForge", heading);
                    var previous = GUI.contentColor;
                    GUI.contentColor = EditorGUIUtility.isProSkin ? new Color(.78f, .78f, .78f) : Color.white;
                    GUI.Label(new Rect(banner.x + 13, banner.y + 30, banner.width - 26, 16),
                        "Precision Blendshape Generator", EditorStyles.whiteMiniLabel);
                    GUI.contentColor = previous;
                }
                if (editSession?.Active == true && GUI.Button(new Rect(banner.xMax - 118, banner.y + 13, 106, 26), "Resume Edit"))
                {
                    ShowEditSettings();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.Space(6);

                if (changingPlayMode || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorGUILayout.HelpBox("Exit Play Mode to generate or restore outfit meshes.", MessageType.Info);
                    GUILayout.FlexibleSpace();
                }
                else
                    DrawEditor();

                if (input.type == EventType.Repaint)
                {
                    var hovered = mouseOverWindow == this && !string.IsNullOrEmpty(GUI.tooltip) ? GUI.tooltip : null;
                    if (hovered != hoverHint)
                    {
                        hoverHint = hovered;
                        Repaint();
                    }
                }
                EditorGUILayout.Space(4);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    GUILayout.Label(hoverHint ?? Description, hintStyle);
            }
        }

        private void DrawEditor()
        {
            RecoverOutfit();
            if (refreshSelection || pieces.Any(p => !p.Renderer || p.Mesh != p.Renderer.sharedMesh))
                RefreshPieces();

            var body = manualBody ? manualBody : detectedBody;
            EditorGUI.BeginChangeCheck();
            var selectedBody = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(new GUIContent("Body Mesh", "Pick the avatar body that already has the shape you want to copy."), body,
                typeof(SkinnedMeshRenderer), true);
            if (EditorGUI.EndChangeCheck())
            {
                manualBody = selectedBody;
                ClearBodyAsOutfit();
                summary = null;
                results.Clear();
                InvalidateSelection();
                GUIUtility.ExitGUI();
            }

            EditorGUI.BeginChangeCheck();
            var selectedOutfit = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Outfit", "Drag the clothing object or its parent from the Hierarchy."), outfitRoot, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                outfitRoot = selectedOutfit;
                outfitInstanceId = outfitRoot ? outfitRoot.GetInstanceID() : 0;
                SessionState.SetInt(OutfitSessionKey, outfitInstanceId);
                ClearBodyAsOutfit();
                summary = null;
                results.Clear();
                uncheckedPieces.Clear();
                pieceScroll = Vector2.zero;
                InvalidateSelection();
                GUIUtility.ExitGUI();
            }

            bool sceneOutfit = outfitRoot && !EditorUtility.IsPersistent(outfitRoot) && outfitRoot.scene.IsValid();
            bool sceneBody = body && body.sharedMesh && !EditorUtility.IsPersistent(body) && body.gameObject.scene.IsValid();
            bool validBody = sceneBody && (!sceneOutfit || (body.gameObject.scene == outfitRoot.scene &&
                GeneratorAssets.AvatarRoot(body) == avatarRoot));
            DrawSourceShapes(body ? body.sharedMesh : null);
            showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Advanced · " + TransferMethods.Label(transferMethod), true);
            if (showAdvanced)
            {
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("Default Method",
                    "The method every outfit piece uses unless you pick a different one next to that piece. " +
                    TransferMethods.Description(transferMethod)));
                MethodMenu(rect, transferMethod, null, SetDefaultMethod);
                GUILayout.Label(TransferMethods.Description(transferMethod), footer);
            }
            bool sourceShape = validBody && shapeNames.Contains(sourceShapeName);

            EditorGUILayout.Space(8);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                StatusRow("Source mesh", validBody, validBody ? body.name : "Select the avatar body");
                StatusRow("Source shape", sourceShape, sourceShape ? sourceShapeName : "Missing");
                StatusRow("Synchronization", ModularAvatarSync.Available,
                    ModularAvatarSync.Available ? "MA Blendshape Sync" : "Manual slider");
            }

            if (!sceneOutfit)
            {
                EditorGUILayout.HelpBox("Drag an outfit parent or a single piece from the Hierarchy.", MessageType.Info);
                GUILayout.FlexibleSpace();
                return;
            }
            if (avatarRoot == outfitRoot.transform)
            {
                EditorGUILayout.HelpBox("Select the outfit object inside the avatar.", MessageType.Info);
                GUILayout.FlexibleSpace();
                return;
            }
            if (pieces.Length == 0)
            {
                EditorGUILayout.HelpBox("This outfit has no skinned mesh pieces in its hierarchy.", MessageType.Info);
                GUILayout.FlexibleSpace();
                return;
            }
            if (sceneBody && !validBody)
                EditorGUILayout.HelpBox("Select the body mesh from the same avatar as the outfit.", MessageType.Warning);

            EditorGUILayout.Space(8);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Outfit pieces",
                    "Generate the shape only for clothing near the selected body shape. Belts, straps, chokers and rings start on Wrap Stiff and bras and bikinis on Wrap Smooth, recognised by name or shape and shown in italics. Pick another method to change it."),
                    EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!pieces.Any(p => p.CanGenerate)))
                {
                    if (GUILayout.Button(new GUIContent("All", "Check every piece that can receive this shape."), EditorStyles.miniButton, GUILayout.Width(42)))
                        uncheckedPieces.Clear();
                    GUILayout.Space(6);
                    if (GUILayout.Button(new GUIContent("None", "Uncheck all pieces. Check individual pieces to work on only those."), EditorStyles.miniButton, GUILayout.Width(46)))
                    {
                        foreach (var piece in pieces.Where(p => p.CanGenerate))
                            uncheckedPieces.Add(piece.Renderer);
                    }
                }
            }

            EditorGUILayout.Space(4);
            // The list grows with the window up to the height of its rows. Pieces the shape does not reach are folded
            // away at the end.
            var rowStyle = EditorStyles.helpBox;
            float rowHeight = EditorGUIUtility.singleLineHeight + rowStyle.padding.vertical +
                Mathf.Max(rowStyle.margin.top, rowStyle.margin.bottom);
            float minHeight = Mathf.Min(3, pieces.Length) * rowHeight + rowStyle.margin.vertical;
            var unaffected = pieces.Where(p => p.OutsideRegion).ToArray();
            using (var scroll = new EditorGUILayout.ScrollViewScope(pieceScroll, GUILayout.MinHeight(minHeight),
                GUILayout.MaxHeight(Mathf.Max(minHeight, listHeight)), GUILayout.ExpandHeight(true)))
            {
                pieceScroll = scroll.scrollPosition;
                using (new EditorGUILayout.VerticalScope())
                {
                    foreach (var piece in pieces.Where(p => !p.OutsideRegion))
                        DrawPiece(piece, sourceShape);
                    if (unaffected.Length > 0)
                    {
                        EditorGUILayout.Space(2);
                        showUnaffected = EditorGUILayout.Foldout(showUnaffected, new GUIContent(
                            $"Not affected by this shape ({unaffected.Length})",
                            $"These pieces are away from the part of the body {sourceShapeName} moves, so they need no shape."), true);
                        if (showUnaffected)
                            foreach (var piece in unaffected)
                                DrawPiece(piece, sourceShape);
                    }
                }
                if (Event.current.type == EventType.Repaint)
                {
                    float content = GUILayoutUtility.GetLastRect().height + 4;
                    if (Mathf.Abs(content - listHeight) > 1)
                    {
                        listHeight = content;
                        Repaint();
                    }
                }
            }

            EditorGUILayout.Space(4);
            var selected = pieces.Where(p => p.CanGenerate && !uncheckedPieces.Contains(p.Renderer)).ToArray();
            var restorable = pieces.Where(p => p.CanRestore).ToArray();
            bool editing = editSession?.Active == true;
            int withEdits = selected.Count(p => p.HasEdits);
            if (withEdits > 0 && !editing)
                keepHandEdits = EditorGUILayout.ToggleLeft(new GUIContent(
                    withEdits == 1 ? "Keep saved hand edits (1 piece)" : $"Keep saved hand edits ({withEdits} pieces)",
                    "Edit Fit corrections saved earlier for this shape go back on top of the new fit. Uncheck to start from the automatic fit."),
                    keepHandEdits);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(selected.Length == 0 && !editing))
                {
                    float actionWidth = Mathf.Max(90f, (position.width - 36f) * .32f);

                    if (!editing && GUILayout.Button(new GUIContent("Edit Fit",
                        "Show the shape on the checked pieces in the Scene view, where you can fix spots by hand before saving."), GUILayout.Height(34), GUILayout.Width(actionWidth)))
                    {
                        StartEdit(body, selected.Select(p => p.Renderer).ToArray(), sourceShapeName, transferMethod,
                            pieces.Where(p => p.HasShape).Select(p => p.Renderer).ToArray(), PieceMethods());
                        GUIUtility.ExitGUI();
                    }
                    bool generate;
                    using (new EditorGUI.DisabledScope(editing))
                        generate = GUILayout.Button(new GUIContent($"Generate ({selected.Length})", "Save the chosen shape on each checked piece. Existing outfit shapes stay available."),
                            GUILayout.Height(34), GUILayout.Width(actionWidth));
                    if (generate)
                    {
                        LayerFit fit;
                        try
                        {
                            fit = new LayerFit(body, selected.Select(p => p.Renderer).ToArray(), sourceShapeName, transferMethod,
                                pieceMethods: PieceMethods(), progress: (step, fraction) =>
                                    !EditorUtility.DisplayCancelableProgressBar("ShapeForge · Generating", step + "…", fraction * .9f));
                        }
                        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
                        {
                            summary = exception is OperationCanceledException ? "Generate was cancelled. Nothing was changed." : exception.Message;
                            summaryType = exception is OperationCanceledException ? MessageType.Info : MessageType.Error;
                            GUIUtility.ExitGUI();
                            return;
                        }
                        finally
                        {
                            EditorUtility.ClearProgressBar();
                        }
                        var kept = keepHandEdits ? ShapeEdits.Apply(fit, selected.Select(p => p.Renderer), sourceShapeName) : new HashSet<SkinnedMeshRenderer>();
                        Run("Generate ShapeForge Blendshape", "Generated", selected, r => GeneratorAssets.Generate(r, body, avatarRoot, fit: fit, shape: sourceShapeName) +
                            (kept.Contains(r) ? "\nKept the saved hand edits." : ""));
                    }
                }
                using (new EditorGUI.DisabledScope(restorable.Length == 0 || editing))
                {
                    if (GUILayout.Button(new GUIContent($"Restore All ({restorable.Length})",
                        "Remove the chosen generated shape from every applicable piece in this outfit."), GUILayout.Height(34)))
                        Run("Restore ShapeForge Blendshape", "Restored", restorable, RestorePiece);
                }
            }

            using (new EditorGUI.DisabledScope(!ModularAvatarSync.Available || !body || pieces.Length == 0 || editing))
            {
                if (GUILayout.Button(new GUIContent("Sync Existing Shapes",
                    "Add MA Blendshape Sync bindings on every piece for each body shape it already has. Existing bindings are left alone."),
                    GUILayout.Height(24)))
                {
                    var shapes = shapeNames;
                    Run("Sync ShapeForge Blendshapes", "Synced", pieces, r =>
                    {
                        int added = ModularAvatarSync.SyncShared(r, body, avatarRoot, shapes);
                        return added == 0 ? "Nothing new to sync." : $"Added {added} MA sync binding{(added == 1 ? "" : "s")}.";
                    });
                }
            }

            // A domain reload can turn a missing summary into an empty string.
            if (!string.IsNullOrEmpty(summary))
                EditorGUILayout.HelpBox(summary, summaryType);
        }

        private void DrawSourceShapes(Mesh mesh)
        {
            UpdateSourceShapes(mesh);
            if (bodyShapes.Any(shape => shape.Hidden))
            {
                var review = EditorGUILayout.ToggleLeft(new GUIContent("Review hidden shapes",
                    "Show likely body masks. Use this if a real fit slider was hidden by mistake."), reviewHiddenShapes);
                if (review != reviewHiddenShapes)
                {
                    reviewHiddenShapes = review;
                    BuildShapeOptions();
                    InvalidateSelection();
                    GUIUtility.ExitGUI();
                }
            }

            if (shapeNames.Length == 0)
            {
                EditorGUILayout.LabelField("Source Shape", sourceShapeError ?? (mesh ? "No transferable shapes found" : "Choose a body mesh"));
                return;
            }
            int current = Array.IndexOf(shapeNames, sourceShapeName);
            int selected = EditorGUILayout.Popup(new GUIContent("Source Shape",
                "Choose the body slider the outfit should follow."), current, shapeOptions);
            if (selected >= 0 && sourceShapeName != shapeNames[selected])
            {
                sourceShapeName = shapeNames[selected];
                uncheckedPieces.Clear();
                results.Clear();
                summary = null;
                InvalidateSelection();
                GUIUtility.ExitGUI();
            }
        }

        private void UpdateSourceShapes(Mesh mesh)
        {
            bool sameMesh = ReferenceEquals(inspectedBody, mesh);
            if (!sourceShapesDirty && sameMesh)
                return;
            sourceShapesDirty = false;
            string path = mesh ? AssetDatabase.GetAssetPath(mesh) : null;
            var hash = string.IsNullOrEmpty(path) ? default : AssetDatabase.GetAssetDependencyHash(path);
            if (sameMesh && hash.isValid && hash == inspectedBodyHash)
                return;
            inspectedBody = mesh;
            inspectedBodyHash = hash;
            sourceShapeError = null;
            try { bodyShapes = ShapeTransfer.DiscoverShapes(mesh); }
            catch (UnityException)
            {
                bodyShapes.Clear();
                sourceShapeError = "Body mesh data could not be read.";
            }
            BuildShapeOptions();
        }

        private void BuildShapeOptions()
        {
            var visible = bodyShapes.Where(shape => reviewHiddenShapes || !shape.Hidden).ToArray();
            shapeNames = Array.ConvertAll(visible, shape => shape.Name);
            shapeOptions = Array.ConvertAll(visible, shape =>
                new GUIContent(shape.Hidden ? shape.Name + "  (possible body mask)" : shape.Name));
            if (shapeNames.Length > 0 && !shapeNames.Contains(sourceShapeName))
                sourceShapeName = shapeNames[0];
        }

        private void RefreshPieces()
        {
            refreshSelection = false;
            detectedBody = null;
            avatarRoot = GeneratorAssets.AvatarRoot(outfitRoot ? outfitRoot.transform : null);
            if (!outfitRoot || EditorUtility.IsPersistent(outfitRoot) || !outfitRoot.scene.IsValid() ||
                avatarRoot == outfitRoot.transform)
            {
                // Without an outfit, the body comes from the enabled (or selected) avatar.
                if (!manualBody)
                    detectedBody = GeneratorAssets.FindBody(null, avatarRoot ? avatarRoot : GeneratorAssets.ActiveAvatar());
                pieces = Array.Empty<Piece>();
                return;
            }

            var renderers = outfitRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => GeneratorAssets.AvatarRoot(r) == avatarRoot).ToArray();
            if (!manualBody && renderers.Length > 0)
                detectedBody = GeneratorAssets.FindBody(renderers[0], avatarRoot);
            var body = manualBody ? manualBody : detectedBody;
            UpdateSourceShapes(body ? body.sharedMesh : null);
            bool sourceAvailable = shapeNames.Contains(sourceShapeName);
            Func<SkinnedMeshRenderer, bool> overlapsRegion = null;
            if (body && body.sharedMesh && sourceAvailable)
            {
                try
                {
                    overlapsRegion = ShapeTransfer.ShapeOverlap(body, sourceShapeName, transferMethod);
                }
                catch (InvalidOperationException)
                {
                    // Generation reports invalid source meshes when requested.
                }
            }

            pieces = renderers.Where(r => r != body && !GeneratorAssets.IsBodyRenderer(r))
                .Select(r => new Piece(r, body, avatarRoot, overlapsRegion, sourceShapeName, sourceAvailable))
                .OrderBy(piece => piece.OutsideRegion)
                .ToArray();

            // One millimeter on a 1.4 m avatar, as Fabric measures it, in the units of the scaled piece meshes.
            detected.Clear();
            var bodySize = body && body.sharedMesh ? Vector3.Scale(body.sharedMesh.bounds.size, ShapeTransfer.MeshToWorld(body).ToWorld.lossyScale) : Vector3.zero;
            float millimeter = Mathf.Max(bodySize.x, Mathf.Max(bodySize.y, bodySize.z)) / 1400f;
            foreach (var piece in pieces.Where(p => p.CanGenerate))
                if (TransferMethods.Detect(piece.Renderer, millimeter) is { } found)
                    detected[piece.Renderer] = found;
        }

        private void DrawPiece(Piece piece, bool sourceShape)
        {
            bool hasResult = results.TryGetValue(piece.Renderer, out var result);
            bool checkFit = hasResult && NeedsCheck(result);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope(GUILayout.Height(EditorGUIUtility.singleLineHeight)))
                {
                    if (piece.HasShape)
                        GUILayout.Label("✓", checkmark, GUILayout.Width(18));
                    else if (piece.OutsideRegion)
                        GUILayout.Label(new GUIContent("–", "This piece needs no shape."), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(18));
                    else
                    {
                        bool included = piece.CanGenerate && !uncheckedPieces.Contains(piece.Renderer);
                        using (new EditorGUI.DisabledScope(!piece.CanGenerate))
                        {
                            if (EditorGUILayout.Toggle(new GUIContent("", "Include this piece when you click Edit Fit or Generate."), included, GUILayout.Width(18)) != included)
                            {
                                if (included)
                                    uncheckedPieces.Add(piece.Renderer);
                                else
                                    uncheckedPieces.Remove(piece.Renderer);
                            }
                        }
                    }

                    var tooltip = hasResult ? result.Message : piece.GenerationError;
                    GUILayout.Label(new GUIContent(piece.Renderer.name, tooltip), EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    if (piece.CanGenerate)
                        DrawPieceMethod(piece.Renderer);

                    if (hasResult)
                    {
                        var label = result.Failed ? "Failed" : checkFit ? "Check fit" : resultLabel ?? "Done";
                        GUILayout.Label(new GUIContent((result.Failed || checkFit ? "⚠ " : "✓ ") + label, result.Message),
                            result.Failed ? cross : checkFit ? caution : checkmark);
                    }
                    if (piece.CanRestore)
                    {
                        if (GUILayout.Button(new GUIContent("Restore", "Remove only the chosen generated shape from this piece."), GUILayout.Width(72)))
                            Run("Restore Piece", "Restored", new[] { piece }, RestorePiece);
                    }
                    else if (!hasResult)
                    {
                        if (piece.HasShape)
                            GUILayout.Label(new GUIContent("Has shape", $"This piece already has {sourceShapeName}."), EditorStyles.miniLabel);
                        else if (piece.CanGenerate)
                            GUILayout.Label(new GUIContent("Ready",
                                $"This piece sits where {sourceShapeName} moves the body. Check it and click Generate or Edit Fit."),
                                EditorStyles.miniLabel);
                    }
                }

                if (piece.Info && !piece.Info.original)
                    EditorGUILayout.LabelField("Original mesh is missing.", footer);
                else if (hasResult && (result.Failed || checkFit))
                    EditorGUILayout.HelpBox(result.Message, MessageType.Warning);
                else if (sourceShape && piece.GenerationError != null)
                    EditorGUILayout.LabelField(piece.GenerationError, footer);
            }
        }

        // Generated pieces whose fit report points at something to look at.
        private static bool NeedsCheck(GeneratorAssets.PieceResult result) =>
            result.Message != null && (result.Message.Contains("pass limit") || result.Message.Contains("no usable base normals"));

        // The method a piece uses without a choice of its own: the detected one, or the default.
        private TransferMethod AutomaticMethod(SkinnedMeshRenderer renderer) =>
            detected.TryGetValue(renderer, out var found) ? found.Method : transferMethod;

        private TransferMethod MethodFor(SkinnedMeshRenderer renderer)
        {
            int index = methodPieces.IndexOf(renderer);
            return index >= 0 && index < methodChoices.Count ? methodChoices[index] : AutomaticMethod(renderer);
        }

        private Dictionary<SkinnedMeshRenderer, TransferMethod> PieceMethods()
        {
            var chosen = new Dictionary<SkinnedMeshRenderer, TransferMethod>();
            foreach (var piece in pieces)
                chosen[piece.Renderer] = MethodFor(piece.Renderer);
            return chosen;
        }

        // The method popup on a piece row. Choosing the default method returns the piece to following the default.
        private void DrawPieceMethod(SkinnedMeshRenderer renderer)
        {
            var method = MethodFor(renderer);
            bool own = methodPieces.Contains(renderer);
            var why = own ? "" : detected.TryGetValue(renderer, out var found)
                ? $"Picked automatically because {found.Reason}. "
                : "Uses the default method from Advanced. ";
            var rect = GUILayoutUtility.GetRect(104, EditorGUIUtility.singleLineHeight, EditorStyles.popup, GUILayout.Width(104));
            GUI.Label(rect, new GUIContent("", why + TransferMethods.Description(method)));
            using (new EditorGUI.DisabledScope(editSession?.Active == true))
                MethodMenu(rect, method, own ? null : "", next => SetPieceMethod(renderer, next));
        }

        // A dropdown that lists the methods in groups, each with what it is for. The default is marked. A piece that
        // follows the default shows its method in italics.
        private void MethodMenu(Rect rect, TransferMethod current, string inherited, Action<TransferMethod> choose)
        {
            var style = inherited != null ? new GUIStyle(EditorStyles.popup) { fontStyle = FontStyle.Italic } : EditorStyles.popup;
            if (!EditorGUI.DropdownButton(rect, new GUIContent(TransferMethods.Label(current)), FocusType.Keyboard, style))
                return;
            var menu = new GenericMenu();
            foreach (var method in TransferMethods.Listed)
            {
                if (TransferMethods.StartsGroup(method))
                    menu.AddSeparator("");
                var path = TransferMethods.MenuPath(method) + (method == transferMethod ? "  (default)" : "");
                var chosen = method;
                menu.AddItem(new GUIContent(path), method == current, () => choose(chosen));
            }
            menu.DropDown(rect);
        }

        private void SetDefaultMethod(TransferMethod method)
        {
            if (method == transferMethod)
                return;
            transferMethod = method;
            // Pieces that chose what they would now get anyway simply follow it.
            for (int i = methodChoices.Count - 1; i >= 0; i--)
                if (i < methodPieces.Count && methodChoices[i] == AutomaticMethod(methodPieces[i]))
                {
                    methodPieces.RemoveAt(i);
                    methodChoices.RemoveAt(i);
                }
            results.Clear();
            summary = null;
            InvalidateSelection();
        }

        private void SetPieceMethod(SkinnedMeshRenderer renderer, TransferMethod method)
        {
            int index = methodPieces.IndexOf(renderer);
            if (index >= 0)
            {
                methodPieces.RemoveAt(index);
                methodChoices.RemoveAt(index);
            }
            if (method != AutomaticMethod(renderer))
            {
                methodPieces.Add(renderer);
                methodChoices.Add(method);
            }
            results.Remove(renderer);
            summary = null;
            Repaint();
        }

        private void StatusRow(string label, bool present, string value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(present ? "✓" : "–", present ? checkmark : EditorStyles.centeredGreyMiniLabel,
                    GUILayout.Width(18));
                GUILayout.Label(label, GUILayout.Width(110));
                GUILayout.Label(value);
            }
        }

        private string RestorePiece(SkinnedMeshRenderer renderer) =>
            GeneratorAssets.Restore(renderer, GeneratorAssets.GetInfo(renderer.sharedMesh), sourceShapeName);

        private void Run(string undoName, string completed, Piece[] batch, Func<SkinnedMeshRenderer, string> apply)
        {
            int saved = 0;
            GeneratorAssets.PieceResult[] batchResults;
            try
            {
                batchResults = GeneratorAssets.ApplyToPieces(undoName, batch.Select(p => p.Renderer).ToArray(), renderer =>
                {
                    if (batch.Length > 1)
                        EditorUtility.DisplayProgressBar("ShapeForge", $"Saving {renderer.name}…", .9f + .1f * saved++ / batch.Length);
                    return apply(renderer);
                });
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            results.Clear();
            resultLabel = completed;
            int failed = 0;
            foreach (var result in batchResults)
            {
                results[result.Renderer] = result;
                if (result.Failed)
                    failed++;
            }

            int succeeded = batchResults.Length - failed;
            summary = failed == 0
                ? $"{completed} {succeeded} of {batchResults.Length} pieces."
                : $"{completed} {succeeded} of {batchResults.Length} pieces. See the piece list for details.";
            summaryType = failed == 0 ? MessageType.Info : MessageType.Warning;
            InvalidateSelection();
            GUIUtility.ExitGUI();
        }
    }
}
