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
            "Follow the steps from the top. Edit Fit shows the result in the Scene view so you can fix spots before saving; Generate saves it right away. Original meshes are never changed. Hover over anything for help.";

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
        // More shapes that Generate makes in the same run. The piece list, Edit Fit and Restore use sourceShapeName.
        [SerializeField] private List<string> extraShapes = new();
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
        private GUIStyle stepNumber;
        private GUIStyle stepTitle;
        private static string version;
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
                    Loc.T("Choose a transferable source shape.");
                CanRestore = Info && Info.original && Info.Entries.Any(entry => entry.name == shape);
                bool checkedRegion = !HasShape && GenerationError == null && overlapsRegion != null;
                Compatible = checkedRegion && overlapsRegion(renderer);
                OutsideRegion = checkedRegion && !Compatible;
            }

            internal bool CanGenerate => !HasShape && !OutsideRegion && GenerationError == null;
            // Edit Fit also opens pieces whose shape the tool generated, starting from the saved shape.
            internal bool CanEdit => CanGenerate || CanRestore;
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
                normal = { textColor = Accent }
            };
            cross = new GUIStyle(checkmark)
            {
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(1f, 0.52f, 0.52f) : new Color(0.65f, 0.12f, 0.12f) }
            };
            caution = new GUIStyle(checkmark)
            {
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.98f, 0.55f, 0.28f) : new Color(0.62f, 0.26f, 0.02f) }
            };
            stepNumber = new GUIStyle(EditorStyles.boldLabel)
            {
                alignment = TextAnchor.MiddleCenter, fontSize = 11,
                normal = { textColor = EditorGUIUtility.isProSkin ? new Color(.12f, .12f, .12f) : Color.white }
            };
            stepTitle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, normal = { textColor = text } };

            using (new EditorGUILayout.VerticalScope(frame, GUILayout.ExpandHeight(true)))
            {
                var banner = GUILayoutUtility.GetRect(0, 52, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(banner, new Color(.15f, .15f, .15f));
                    EditorGUI.DrawRect(new Rect(banner.x, banner.y, 2, banner.height), new Color(.39f, .39f, .39f));
                    var title = new GUIContent("ShapeForge");
                    GUI.Label(new Rect(banner.x + 12, banner.y + 3, banner.width - 24, 28), title, heading);
                    var previous = GUI.contentColor;
                    GUI.contentColor = EditorGUIUtility.isProSkin ? new Color(.78f, .78f, .78f) : Color.white;
                    GUI.Label(new Rect(banner.x + 13, banner.y + 30, banner.width - 26, 16),
                        Loc.T("Precision Blendshape Generator"), EditorStyles.whiteMiniLabel);
                    GUI.contentColor = previous;
                    var versionStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Accent } };
                    float titleWidth = heading.CalcSize(title).x;
                    GUI.Label(new Rect(banner.x + 14 + titleWidth, banner.y + 13, 80, 14), Version, versionStyle);
                }
                var language = (Language)EditorGUI.Popup(new Rect(banner.xMax - 92, banner.y + 17, 80, 18), (int)Loc.Current, Loc.Names);
                if (language != Loc.Current)
                {
                    Loc.Current = language;
                    InvalidateSelection();
                    SceneView.RepaintAll();
                }
                if (editSession?.Active == true && GUI.Button(new Rect(banner.xMax - 206, banner.y + 13, 106, 26), Loc.T("Resume Edit")))
                {
                    ShowEditSettings();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.Space(6);

                if (changingPlayMode || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorGUILayout.HelpBox(Loc.T("Exit Play Mode to generate or restore outfit meshes."), MessageType.Info);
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
                    GUILayout.Label(hoverHint ?? Loc.T(Description), hintStyle);
            }
        }

        private void DrawEditor()
        {
            RecoverOutfit();
            if (refreshSelection || pieces.Any(p => !p.Renderer || p.Mesh != p.Renderer.sharedMesh))
                RefreshPieces();

            var body = manualBody ? manualBody : detectedBody;
            bool sceneOutfit = outfitRoot && !EditorUtility.IsPersistent(outfitRoot) && outfitRoot.scene.IsValid();
            bool sceneBody = body && body.sharedMesh && !EditorUtility.IsPersistent(body) && body.gameObject.scene.IsValid();
            bool validBody = sceneBody && (!sceneOutfit || (body.gameObject.scene == outfitRoot.scene &&
                GeneratorAssets.AvatarRoot(body) == avatarRoot));

            // 1 · The avatar body that has the shapes.
            string bodyStatus = validBody ? (manualBody ? body.name : Loc.F("{0}, found on the avatar", body.name))
                : sceneBody ? Loc.T("Choose the body of the avatar the outfit is on.")
                : Loc.T("Choose the avatar's body mesh, or enable one avatar in the scene.");
            SkinnedMeshRenderer selectedBody;
            EditorGUI.BeginChangeCheck();
            using (StepCard())
            {
                Step(1, Loc.T("Avatar body"), validBody, bodyStatus);
                selectedBody = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(Loc.C("Body Mesh", "Pick the avatar body that already has the shape you want to copy."), body,
                    typeof(SkinnedMeshRenderer), true);
            }
            if (EditorGUI.EndChangeCheck())
            {
                manualBody = selectedBody;
                ClearBodyAsOutfit();
                summary = null;
                results.Clear();
                InvalidateSelection();
                GUIUtility.ExitGUI();
            }

            // 2 · The outfit and its pieces.
            bool outfitReady = sceneOutfit && avatarRoot != outfitRoot.transform && pieces.Length > 0;
            string outfitStatus = !sceneOutfit ? Loc.T("Drag the outfit, or one garment, from the Hierarchy.")
                : avatarRoot == outfitRoot.transform ? Loc.T("Choose the outfit inside the avatar, not the avatar itself.")
                : pieces.Length == 0 ? Loc.T("This object has no skinned mesh pieces.")
                : pieces.Length == 1 ? Loc.T("1 piece") : Loc.F("{0} pieces", pieces.Length);
            GameObject selectedOutfit;
            EditorGUI.BeginChangeCheck();
            using (StepCard())
            {
                Step(2, Loc.T("Outfit"), outfitReady, outfitStatus);
                selectedOutfit = (GameObject)EditorGUILayout.ObjectField(Loc.C("Outfit", "Drag the clothing object or its parent from the Hierarchy."), outfitRoot, typeof(GameObject), true);
            }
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

            // 3 · The body shapes to copy.
            UpdateSourceShapes(body ? body.sharedMesh : null);
            bool sourceShape = validBody && shapeNames.Contains(sourceShapeName);
            var chosenShapes = ChosenShapes();
            string shapeStatus = !body ? Loc.T("Choose the body first.")
                : shapeNames.Length == 0 ? sourceShapeError != null ? Loc.T(sourceShapeError) : Loc.T("The body has no shapes to copy.")
                : chosenShapes.Length == 1 ? sourceShapeName : Loc.F("{0} shapes", chosenShapes.Length);
            using (StepCard())
            {
                Step(3, Loc.T("Shapes"), sourceShape, shapeStatus);
                DrawSourceShapes(body ? body.sharedMesh : null);

                showAdvanced = EditorGUILayout.Foldout(showAdvanced, Loc.T("Advanced") + " · " + TransferMethods.Label(transferMethod), true);
                if (showAdvanced)
                {
                    var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), Loc.C("Default Method",
                        "The method every outfit piece uses unless you pick a different one next to that piece."));
                    MethodMenu(rect, transferMethod, null, SetDefaultMethod);
                    GUILayout.Label(TransferMethods.Description(transferMethod), footer);
                    StatusRow(Loc.T("Slider sync"), ModularAvatarSync.Available,
                        ModularAvatarSync.Available ? Loc.T("MA Blendshape Sync") : Loc.T("Manual slider (Modular Avatar not installed)"));
                }
            }

            if (!outfitReady)
            {
                GUILayout.FlexibleSpace();
                return;
            }

            // 4 · The pieces and the actions.
            var ready = pieces.Count(p => p.CanGenerate && !uncheckedPieces.Contains(p.Renderer));
            var piecesCard = StepCard();
            Step(4, Loc.T("Pieces"), sourceShape && ready > 0,
                !sourceShape ? Loc.T("Choose a shape in step 3.")
                : ready > 0 ? Loc.F("{0} checked and ready", ready)
                : pieces.Any(p => p.HasShape) ? Loc.T("Every piece that needs this shape has it.") : Loc.T("Check the pieces to include."));
            using (new EditorGUILayout.HorizontalScope())
            {
                // With several shapes, the tabs pick the one the list, Edit Fit and Restore show.
                if (chosenShapes.Length > 1)
                {
                    var tabs = shapeNames.Where(chosenShapes.Contains).ToArray();
                    int columns = Mathf.Clamp(Mathf.FloorToInt((position.width - 170) / 110), 1, tabs.Length);
                    int shown = GUILayout.SelectionGrid(Array.IndexOf(tabs, sourceShapeName),
                        Array.ConvertAll(tabs, shape => new GUIContent(shape, Loc.F("Show {0} in the piece list, for Edit Fit and Restore.", shape))),
                        columns, EditorStyles.miniButton);
                    if (shown >= 0 && tabs[shown] != sourceShapeName)
                    {
                        extraShapes = chosenShapes.Where(shape => shape != tabs[shown]).ToList();
                        SelectShape(tabs[shown]);
                    }
                    GUILayout.Space(10);
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!pieces.Any(p => p.CanEdit)))
                {
                    if (GUILayout.Button(Loc.C("All", "Check every piece that can receive or edit this shape."), EditorStyles.miniButton, GUILayout.Width(50)))
                        uncheckedPieces.Clear();
                    GUILayout.Space(6);
                    if (GUILayout.Button(Loc.C("None", "Uncheck all pieces. Check individual pieces to work on only those."), EditorStyles.miniButton, GUILayout.Width(50)))
                    {
                        foreach (var piece in pieces.Where(p => p.CanEdit))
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
                            Loc.F("Not affected by this shape ({0})", unaffected.Length),
                            Loc.F("These pieces are away from the part of the body {0} moves, so they need no shape.", sourceShapeName)), true);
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
            piecesCard.Dispose();

            EditorGUILayout.Space(2);
            var selected = pieces.Where(p => p.CanGenerate && !uncheckedPieces.Contains(p.Renderer)).ToArray();
            var editable = pieces.Where(p => p.CanEdit && !uncheckedPieces.Contains(p.Renderer)).ToArray();
            var restorable = pieces.Where(p => p.CanRestore).ToArray();
            bool editing = editSession?.Active == true;
            int withEdits = selected.Count(p => p.HasEdits);
            if (withEdits > 0 && !editing)
                keepHandEdits = EditorGUILayout.ToggleLeft(new GUIContent(
                    withEdits == 1 ? Loc.T("Keep saved hand edits (1 piece)") : Loc.F("Keep saved hand edits ({0} pieces)", withEdits),
                    Loc.T("Edit Fit corrections saved earlier for this shape go back on top of the new fit. Uncheck to start from the automatic fit.")),
                    keepHandEdits);
            bool several = chosenShapes.Length > 1;
            using (new EditorGUILayout.HorizontalScope())
            {
                float actionWidth = Mathf.Max(90f, (position.width - 36f) * .32f);
                using (new EditorGUI.DisabledScope(editable.Length == 0 && !editing))
                {
                    if (!editing && GUILayout.Button(new GUIContent(Loc.T("Edit Fit"), Loc.F(
                        "Show {0} on the checked pieces in the Scene view, where you can fix spots by hand and save. Pieces that already have the generated shape open with it.", sourceShapeName)),
                        GUILayout.Height(34), GUILayout.Width(actionWidth)))
                    {
                        StartEdit(body, editable.Select(p => p.Renderer).ToArray(), sourceShapeName, transferMethod,
                            pieces.Where(p => p.HasShape).Select(p => p.Renderer).ToArray(), PieceMethods());
                        GUIUtility.ExitGUI();
                    }
                }
                using (new EditorGUI.DisabledScope(editing || (selected.Length == 0 && !several)))
                {
                    var label = several ? Loc.F("Generate {0} shapes", chosenShapes.Length) : Loc.F("Generate ({0})", selected.Length);
                    if (GUILayout.Button(new GUIContent(label, several
                            ? Loc.T("Make every chosen shape on each checked piece that needs it. Existing outfit shapes stay available.")
                            : Loc.T("Save the chosen shape on each checked piece. Existing outfit shapes stay available.")),
                        GUILayout.Height(34), GUILayout.Width(actionWidth)))
                        GenerateShapes(body, chosenShapes);
                }
                using (new EditorGUI.DisabledScope(restorable.Length == 0 || editing))
                {
                    if (GUILayout.Button(new GUIContent(Loc.F("Restore All ({0})", restorable.Length),
                        Loc.F("Remove {0} from every piece it was generated on. Saved hand edits are kept.", sourceShapeName)), GUILayout.Height(34)))
                        Run("Restore ShapeForge Blendshape", Loc.T("Restored"), restorable, RestorePiece);
                }
            }

            using (new EditorGUI.DisabledScope(!ModularAvatarSync.Available || !body || pieces.Length == 0 || editing))
            {
                if (GUILayout.Button(Loc.C("Sync Existing Shapes",
                    "Add MA Blendshape Sync bindings on every piece for each body shape it already has. Existing bindings are left alone."),
                    GUILayout.Height(24)))
                {
                    var shapes = shapeNames;
                    Run("Sync ShapeForge Blendshapes", Loc.T("Synced"), pieces, r =>
                    {
                        int added = ModularAvatarSync.SyncShared(r, body, avatarRoot, shapes);
                        return added == 0 ? Loc.T("Nothing new to sync.") : added == 1 ? Loc.T("Added 1 MA sync binding.") : Loc.F("Added {0} MA sync bindings.", added);
                    });
                }
            }

            // A domain reload can turn a missing summary into an empty string.
            if (!string.IsNullOrEmpty(summary))
                EditorGUILayout.HelpBox(summary, summaryType);
        }

        private string[] ChosenShapes() =>
            new[] { sourceShapeName }.Concat(extraShapes.Where(shape => shape != sourceShapeName && shapeNames.Contains(shape))).ToArray();

        // The first shape is the one the piece list, Edit Fit and Restore use. Added shapes are made by the same Generate.
        private void DrawSourceShapes(Mesh mesh)
        {
            if (bodyShapes.Any(shape => shape.Hidden))
            {
                var review = EditorGUILayout.ToggleLeft(Loc.C("Review hidden shapes",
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
                return;
            var chosen = ChosenShapes();
            if (chosen.Length == 1)
            {
                int current = Array.IndexOf(shapeNames, sourceShapeName);
                int selected = EditorGUILayout.Popup(Loc.C("Source Shape",
                    "Choose the body slider the outfit should follow. The piece list, Edit Fit and Restore use this shape."), current, shapeOptions);
                if (selected >= 0 && sourceShapeName != shapeNames[selected])
                    SelectShape(shapeNames[selected]);
            }
            else
            {
                // Listed in the body's order, the same as the tabs in step 4.
                bool first = true;
                foreach (string shape in shapeNames.Where(chosen.Contains).ToArray())
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.PrefixLabel(first ? Loc.C("Source Shapes", "Generate makes every shape in this list.") : new GUIContent(" "));
                        first = false;
                        GUILayout.Label(new GUIContent(shape, Loc.T("Generate also makes this shape.")), GUILayout.ExpandWidth(true));
                        if (GUILayout.Button(new GUIContent("×", Loc.T("Remove this shape from the list.")), EditorStyles.miniButton, GUILayout.Width(22)))
                        {
                            extraShapes = chosen.Where(other => other != shape).ToList();
                            if (shape == sourceShapeName)
                            {
                                string next = shapeNames.First(other => other != shape && extraShapes.Contains(other));
                                extraShapes.Remove(next);
                                SelectShape(next);
                            }
                            extraShapes.Remove(sourceShapeName);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(" ");
                var addLabel = Loc.C("+ Add shape", "Generate several shapes in one run.");
                var add = GUILayoutUtility.GetRect(addLabel, EditorStyles.miniPullDown, GUILayout.ExpandWidth(false));
                if (EditorGUI.DropdownButton(add, addLabel, FocusType.Keyboard, EditorStyles.miniPullDown))
                {
                    var menu = new GenericMenu();
                    for (int i = 0; i < shapeNames.Length; i++)
                    {
                        string name = shapeNames[i];
                        if (name == sourceShapeName || extraShapes.Contains(name)) continue;
                        menu.AddItem(shapeOptions[i], false, () =>
                        {
                            extraShapes.Add(name);
                            Repaint();
                        });
                    }
                    if (menu.GetItemCount() == 0) menu.AddDisabledItem(Loc.C("Every shape is already in the list"));
                    menu.DropDown(add);
                }
            }
        }

        private void SelectShape(string shape)
        {
            sourceShapeName = shape;
            uncheckedPieces.Clear();
            results.Clear();
            summary = null;
            InvalidateSelection();
            GUIUtility.ExitGUI();
        }

        // Step headers: a number, a title and a line that says what is set or what is missing.
        private void Step(int number, string title, bool done, string status)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var badge = GUILayoutUtility.GetRect(20, 20, GUILayout.Width(20), GUILayout.Height(20));
                if (Event.current.type == EventType.Repaint)
                {
                    var fill = done ? Accent
                        : (EditorGUIUtility.isProSkin ? new Color(.55f, .55f, .55f) : new Color(.45f, .45f, .45f));
                    EditorGUI.DrawRect(badge, fill);
                }
                GUI.Label(badge, number.ToString(), stepNumber);
                GUILayout.Space(4);
                GUILayout.Label(title, stepTitle, GUILayout.ExpandWidth(false));
                GUILayout.Space(6);
                var line = new GUIStyle(done ? checkmark : cross) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Normal };
                GUILayout.Label(new GUIContent((done ? "✓ " : "• ") + status, status), line, GUILayout.ExpandWidth(true));
            }
        }

        // The amber of the ShapeForge artwork (#F4C267), darker on the light skin so it stays readable.
        private static Color Accent => EditorGUIUtility.isProSkin ? new Color(0.957f, 0.761f, 0.404f) : new Color(0.55f, 0.36f, 0.02f);

        // Each step sits in its own box.
        private static GUIStyle stepCard;
        private static EditorGUILayout.VerticalScope StepCard()
        {
            stepCard ??= new GUIStyle(EditorStyles.helpBox) { padding = new RectOffset(8, 8, 6, 8), margin = new RectOffset(0, 0, 0, 6) };
            return new EditorGUILayout.VerticalScope(stepCard);
        }

        private static string Version
        {
            get
            {
                if (version == null)
                {
                    var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ShapeForge.Drape.DrapeSettings).Assembly);
                    version = package != null ? "v" + package.version : "";
                }
                return version;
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
            extraShapes.RemoveAll(shape => shape == sourceShapeName || !shapeNames.Contains(shape));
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
                    if (piece.HasShape && !piece.CanRestore)
                        GUILayout.Label(new GUIContent("✓", Loc.T("This piece has the shape from its creator.")), checkmark, GUILayout.Width(18));
                    else if (piece.OutsideRegion)
                        GUILayout.Label(new GUIContent("–", Loc.T("This piece needs no shape.")), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(18));
                    else
                    {
                        bool included = piece.CanEdit && !uncheckedPieces.Contains(piece.Renderer);
                        using (new EditorGUI.DisabledScope(!piece.CanEdit))
                        {
                            if (EditorGUILayout.Toggle(new GUIContent("", piece.CanRestore
                                ? Loc.T("Include this piece in Edit Fit, which opens it with its generated shape. Generate skips it.")
                                : Loc.T("Include this piece when you click Edit Fit or Generate.")), included, GUILayout.Width(18)) != included)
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
                        var label = result.Failed ? Loc.T("Failed") : checkFit ? Loc.T("Check fit") : resultLabel ?? Loc.T("Done");
                        GUILayout.Label(new GUIContent((result.Failed || checkFit ? "⚠ " : "✓ ") + label, result.Message),
                            result.Failed ? cross : checkFit ? caution : checkmark);
                    }
                    if (piece.CanRestore)
                    {
                        if (GUILayout.Button(new GUIContent(Loc.T("Restore"), Loc.T("Remove only the chosen generated shape from this piece.")), GUILayout.Width(72)))
                            Run("Restore Piece", Loc.T("Restored"), new[] { piece }, RestorePiece);
                    }
                    else if (!hasResult)
                    {
                        if (piece.HasShape)
                            GUILayout.Label(new GUIContent(Loc.T("Has shape"), Loc.F("This piece already has {0}.", sourceShapeName)), EditorStyles.miniLabel);
                        else if (piece.CanGenerate)
                            GUILayout.Label(new GUIContent(Loc.T("Ready"),
                                Loc.F("This piece sits where {0} moves the body. Check it and click Generate or Edit Fit.", sourceShapeName)),
                                EditorStyles.miniLabel);
                    }
                }

                if (piece.Info && !piece.Info.original)
                    EditorGUILayout.LabelField(Loc.T("Original mesh is missing."), footer);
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
                ? Loc.F("Picked automatically because {0}. ", Loc.T(found.Reason))
                : Loc.T("Uses the default method from Advanced. ");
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
                var path = TransferMethods.MenuPath(method) + (method == transferMethod ? Loc.T("  (default)") : "");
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

        // Makes each shape in turn on the checked pieces that need it. Cancel stops before the next change; shapes
        // already made stay, each with its own undo step.
        private void GenerateShapes(SkinnedMeshRenderer body, string[] shapes)
        {
            var messages = new Dictionary<SkinnedMeshRenderer, List<string>>();
            var failed = new HashSet<SkinnedMeshRenderer>();
            int made = 0;
            string stop = null;
            var methods = PieceMethods();
            try
            {
                for (int s = 0; s < shapes.Length && stop == null; s++)
                {
                    string shape = shapes[s];
                    Func<SkinnedMeshRenderer, bool> overlaps = null;
                    try { overlaps = ShapeTransfer.ShapeOverlap(body, shape, transferMethod); }
                    catch (InvalidOperationException) { }
                    var targets = pieces.Select(p => p.Renderer).Where(r => r && !uncheckedPieces.Contains(r) &&
                        new Piece(r, body, avatarRoot, overlaps, shape, true).CanGenerate).ToArray();
                    if (targets.Length == 0) continue;

                    int index = s;
                    string Prefix(string text) => shapes.Length > 1 ? $"{shape} · {text}" : text;
                    LayerFit fit;
                    try
                    {
                        fit = new LayerFit(body, targets, shape, transferMethod, pieceMethods: methods, progress: (step, fraction) =>
                            !EditorUtility.DisplayCancelableProgressBar(Loc.T("ShapeForge · Generating"), Prefix(step) + "…",
                                (index + fraction * .9f) / shapes.Length));
                    }
                    catch (OperationCanceledException)
                    {
                        stop = made == 0 ? Loc.T("Generate was cancelled. Nothing was changed.")
                            : Loc.F("Generate was cancelled after {0} of {1} shapes. The finished shapes stay; undo removes them.", made, shapes.Length);
                        break;
                    }
                    catch (InvalidOperationException exception)
                    {
                        foreach (var target in targets) Note(target, shape, exception.Message, true);
                        continue;
                    }

                    var kept = keepHandEdits ? ShapeEdits.Apply(fit, targets, shape) : new HashSet<SkinnedMeshRenderer>();
                    int saved = 0;
                    var batch = GeneratorAssets.ApplyToPieces("Generate ShapeForge Blendshape", targets, renderer =>
                    {
                        EditorUtility.DisplayProgressBar("ShapeForge", Prefix(Loc.F("Saving {0}…", renderer.name)),
                            (index + .9f + .1f * saved++ / targets.Length) / shapes.Length);
                        return GeneratorAssets.Generate(renderer, body, avatarRoot, fit: fit, shape: shape) +
                            (kept.Contains(renderer) ? "\n" + Loc.T("Kept the saved hand edits.") : "");
                    });
                    foreach (var result in batch) Note(result.Renderer, shape, result.Message, result.Failed);
                    made++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            void Note(SkinnedMeshRenderer renderer, string shape, string message, bool failure)
            {
                if (!messages.TryGetValue(renderer, out var list)) messages[renderer] = list = new List<string>();
                list.Add(shapes.Length > 1 ? $"{shape}: {message}" : message);
                if (failure) failed.Add(renderer);
            }

            results.Clear();
            resultLabel = Loc.T("Generated");
            foreach (var entry in messages)
                results[entry.Key] = new GeneratorAssets.PieceResult(entry.Key, string.Join("\n", entry.Value), failed.Contains(entry.Key));
            if (stop != null)
            {
                summary = stop;
                summaryType = MessageType.Info;
            }
            else if (messages.Count == 0)
            {
                summary = Loc.T("No checked piece needs these shapes.");
                summaryType = MessageType.Info;
            }
            else
            {
                summary = (shapes.Length > 1 ? Loc.F("Generated {0} shapes on {1} pieces.", made, messages.Count - failed.Count)
                    : Loc.F("{0} {1} of {2} pieces.", Loc.T("Generated"), messages.Count - failed.Count, messages.Count)) +
                    (failed.Count == 0 ? "" : " " + Loc.T("See the piece list for details."));
                summaryType = failed.Count == 0 ? MessageType.Info : MessageType.Warning;
            }
            InvalidateSelection();
            GUIUtility.ExitGUI();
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
                        EditorUtility.DisplayProgressBar("ShapeForge", Loc.F("Saving {0}…", renderer.name), .9f + .1f * saved++ / batch.Length);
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
            summary = Loc.F("{0} {1} of {2} pieces.", completed, succeeded, batchResults.Length) +
                (failed == 0 ? "" : " " + Loc.T("See the piece list for details."));
            summaryType = failed == 0 ? MessageType.Info : MessageType.Warning;
            InvalidateSelection();
            GUIUtility.ExitGUI();
        }
    }
}
