using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    // The tools of edit mode: one list that the Scene View strip and the settings panel both show.
    internal sealed partial class FitPreview
    {
        private sealed class ToolInfo
        {
            internal readonly string Name, Icon, Hint, Keys;
            internal readonly Tool Tool;
            internal readonly Brush Brush;

            internal ToolInfo(string name, string icon, Tool tool, Brush brush, string hint, string keys)
            {
                Name = name;
                Icon = icon;
                Tool = tool;
                Brush = brush;
                Hint = hint;
                Keys = keys;
            }
        }

        private const string BrushKeys = "Ctrl+Z undo · F size · Shift smooth";
        private static readonly ToolInfo[] MainTools =
        {
            new("Select", "Grid.PickingTool", Tool.Inspect, Brush.Grab, "Pick the garment to work on.",
                "Click a garment to work on just that one · Click the body for all of them"),
            new("Vertices", "EditCollider", Tool.Vertices, Brush.Grab, "Select points of the cloth and move them (B).",
                "Click or drag a box to select · Shift adds, Ctrl removes · Double-click an edge for the whole hem"),
            new("Grab", "ViewToolMove", Tool.Sculpt, Brush.Grab, "Pull the cloth like clay.",
                "Drag to pull the cloth · " + BrushKeys),
            new("Push", "TerrainInspector.TerrainToolRaise", Tool.Sculpt, Brush.PushOut, "Paint the cloth outward, or inward with Ctrl.",
                "Paint to push out · Ctrl pushes in · " + BrushKeys),
            new("Smooth", "TerrainInspector.TerrainToolSmoothHeight", Tool.Sculpt, Brush.Smooth, "Even out bumps and wavy edges.",
                "Paint over bumps and wavy edges · Ctrl+Z undo · F size"),
            new("Fix Clipping", "ClothInspector.PaintTool", Tool.Clipping, Brush.ClearSkin, "Lift cloth out of the body, all at once or with a brush.",
                "Paint where skin pokes through · Ctrl+Z undo · F size"),
            new("Erase Edits", "Grid.EraserTool", Tool.Restore, Brush.Restore, "Paint your edits away, back to the generated shape.",
                "Paint to erase your edits · Ctrl+Z undo · F size"),
        };

        private static readonly ToolInfo[] MoreTools =
        {
            new("Straighten", "RectTool", Tool.Straighten, Brush.Grab, "Straighten a strap or band between two points.", null),
            new("Relax", "TerrainInspector.TerrainToolSculpt", Tool.Relax, Brush.Relax, "Even out the spacing of stretched cloth.",
                "Paint over stretched cloth · Ctrl+Z undo · F size"),
            new("Scale Motion", "ScaleTool", Tool.Sculpt, Brush.Multiply, "Make the blendshape move the cloth more or less.",
                "Paint to scale how far the cloth moves · " + BrushKeys),
            new("Lock", "LockIcon-On", Tool.Sculpt, Brush.Protect, "Keep painted cloth where it was before the blendshape.",
                "Paint to lock cloth in place · Ctrl unlocks · Ctrl+Z undo · F size"),
        };

        private ToolInfo CurrentTool => Array.Find(MainTools, IsCurrent) ?? Array.Find(MoreTools, IsCurrent) ?? MainTools[2];

        private bool IsCurrent(ToolInfo info) =>
            info.Tool == tool && (tool != Tool.Sculpt || info.Brush == (sculptBrush == Brush.ElasticDeform ? Brush.Grab : sculptBrush));

        private void PickTool(ToolInfo info)
        {
            SelectTool(info.Tool);
            if (info.Tool == Tool.Sculpt) sculptBrush = info.Brush == Brush.Grab && elasticGrab ? Brush.ElasticDeform : info.Brush;
            status = null;
        }

        private void SelectTool(Tool next)
        {
            EndStroke();
            CancelBox();
            ClearSpan();
            resizing = false;
            tool = next;
            Repaint();
            if (sceneEditing) editView.Repaint();
        }

        private bool DrawToolButton(Rect button, ToolInfo info, bool compact)
        {
            var image = EditorGUIUtility.IconContent(info.Icon).image;
            return IconButton(button, Loc.C(compact ? "" : info.Name, image, info.Hint), IsCurrent(info));
        }

        private void DrawMoreButton(Rect button, bool compact)
        {
            var current = Array.Find(MoreTools, IsCurrent);
            var content = Loc.C(compact ? "" : current?.Name ?? "More", EditorGUIUtility.IconContent(current?.Icon ?? "_Menu").image,
                current?.Hint ?? "Straighten, Relax, Scale Motion and Lock.");
            if (!IconButton(button, content, current != null)) return;
            var menu = new GenericMenu();
            foreach (var info in MoreTools)
                menu.AddItem(new GUIContent(Loc.T(info.Name) + "  ·  " + Loc.T(info.Hint).TrimEnd('.', '。')), IsCurrent(info), () => PickTool(info));
            menu.DropDown(button);
        }

        private bool IconButton(Rect button, GUIContent content, bool active)
        {
            iconButton ??= new GUIStyle(EditorStyles.label)
            {
                alignment = TextAnchor.MiddleLeft, imagePosition = ImagePosition.ImageLeft, padding = new RectOffset(7, 4, 4, 4), fixedHeight = 0
            };
            iconButton.normal.textColor = active ? Color.white : new Color(.86f, .86f, .86f);
            iconButton.hover.textColor = iconButton.active.textColor = Color.white;
            if (Event.current.type == EventType.Repaint)
            {
                bool hover = GUI.enabled && button.Contains(Event.current.mousePosition);
                var fill = active ? ActiveFill : ButtonFill;
                FillRounded(button, hover ? Color.Lerp(fill, Color.white, .1f) : fill);
            }
            return GUI.Button(button, content, iconButton);
        }

        private GUIStyle iconButton;
        private GUIStyle statusText;
        private static readonly Color ActiveFill = new(.28f, .45f, .70f);
        private static readonly Color ButtonFill = new(.21f, .21f, .21f);
        private const float StripRow = 28;

        private static Rect StripRect(Rect viewport, Rect header)
        {
            bool compact = viewport.width < 520;
            return new Rect(header.x, header.yMax + 6, compact ? 38 : 122, (MainTools.Length + 1) * StripRow + 6);
        }

        private void DrawToolStrip(Rect strip)
        {
            if (Event.current.type == EventType.Repaint) FillRounded(strip, Chrome, 6);
            bool compact = strip.width < 60;
            using (new EditorGUI.DisabledScope(PreviewingPatch))
                for (int i = 0; i <= MainTools.Length; i++)
                {
                    var button = new Rect(strip.x + 4, strip.y + 4 + i * StripRow, strip.width - 8, StripRow - 2);
                    if (i == MainTools.Length) DrawMoreButton(button, compact);
                    else if (DrawToolButton(button, MainTools[i], compact)) PickTool(MainTools[i]);
                }
        }

        // One line at the bottom of the Scene View says what the mouse and keys do right now.
        private void DrawStatusBar(Rect viewport)
        {
            if (Event.current.type != EventType.Repaint) return;
            statusText ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontSize = 12 };
            statusText.normal.textColor = new Color(.92f, .92f, .92f);
            var content = Loc.C(SceneToolHint());
            float width = Mathf.Min(statusText.CalcSize(content).x + 28, viewport.width - 20);
            var bar = new Rect(viewport.center.x - width / 2, viewport.yMax - 38, width, 26);
            FillRounded(bar, Chrome, 6);
            GUI.Label(bar, content, statusText);
        }

        private string SceneToolHint()
        {
            if (PreviewingPatch) return Loc.T("Keep or cancel the fix in the ShapeForge window");
            if (resizing) return Loc.T("Move the mouse to set the brush size · Click to keep · Esc cancels");
            if (!EditableFrame && tool != Tool.Inspect) return Loc.F("Set Fit to {0} to edit", string.Join(Loc.T(" or "), Array.ConvertAll(frameWeights, value => $"{value:g}")));
            if (straighten) return spanPiece == null ? "Click one end of the strap" : !spanHasMiddle ? "Click its middle" :
                !spanHasEnd ? "Click its other end" : "Press Enter to straighten it · Esc starts over";
            if (boxMode && paintSelect) return Loc.T("Paint over dots to select them · Ctrl removes · Drag an arrow to move them · F size");
            if (boxMode && ScopeSelectionCount > 0) return Loc.T("Drag an arrow or an orange dot to move · Shift adds, Ctrl removes · Esc clears");
            return CurrentTool.Keys;
        }

        private void DrawToolPanel(float width)
        {
            const float gap = 4;
            int columns = Mathf.Clamp(Mathf.FloorToInt(width / 112), 1, MainTools.Length + 1);
            int rows = (MainTools.Length + columns) / columns;
            var area = GUILayoutUtility.GetRect(1, rows * 30, GUILayout.ExpandWidth(true));
            float cell = (area.width - gap * (columns - 1)) / columns;
            using (new EditorGUI.DisabledScope(PreviewingPatch))
                for (int i = 0; i <= MainTools.Length; i++)
                {
                    var button = new Rect(area.x + i % columns * (cell + gap), area.y + i / columns * 30, cell, 26);
                    if (i == MainTools.Length) DrawMoreButton(button, false);
                    else if (DrawToolButton(button, MainTools[i], false))
                    {
                        PickTool(MainTools[i]);
                        GUIUtility.ExitGUI();
                    }
                }
        }

        // How to use the current tool with the mouse and keys, under its settings. The last line explains whatever
        // the mouse is over in the window.
        private static readonly (string Input, string Action)[] BrushControls =
        {
            ("F, then move the mouse", "Set the brush size; click to keep it"),
            ("Shift + scroll", "Change the brush size"),
            ("Shift + drag", "Smooth while you hold Shift"),
        };

        private static readonly (string Input, string Action)[] ViewControls =
        {
            ("Ctrl + Z / Ctrl + Y", "Undo / redo a cloth edit"),
            ("Alt + drag, scroll", "Orbit and zoom the Scene View"),
            ("Esc", "Cancel a stroke or clear the selection"),
        };

        private (string Input, string Action)[] ToolControls() => CurrentTool.Name switch
        {
            "Select" => new[] { ("Click a garment", "Work on that garment only"), ("Click the body", "Work on all cloth") },
            "Vertices" => new[]
            {
                ("Click or drag a box", "Select points"), ("Shift + click", "Add to the selection"), ("Ctrl + click", "Remove from the selection"),
                ("Double-click an edge", "Select the whole hem"), ("Drag an arrow or orange dot", "Move the selection"), ("B", "Switch to Vertices"),
            },
            "Grab" => new[] { ("Drag", "Pull the cloth like clay"), ("Whole ball", "Also grab the back side and separate parts") },
            "Push" => new[] { ("Drag", "Push the cloth outward"), ("Ctrl + drag", "Push the cloth inward") },
            "Smooth" => new[] { ("Drag", "Even out bumps and wavy edges") },
            "Fix Clipping" => new[] { ("Fix All", "Lift all clipping out of the body at once"), ("Drag", "Lift the cloth where red dots are left") },
            "Erase Edits" => new[] { ("Drag", "Paint your edits away, back to the generated shape") },
            "Straighten" => new[] { ("Click three times", "One end of the strap, its middle, then the other end"), ("Enter", "Straighten it"), ("Esc", "Start over") },
            "Relax" => new[] { ("Drag", "Even out the spacing of stretched cloth") },
            "Scale Motion" => new[] { ("Drag", "Make the shape move the cloth more or less") },
            "Lock" => new[] { ("Drag", "Keep the cloth where it was before the shape"), ("Ctrl + drag", "Unlock it") },
            _ => Array.Empty<(string, string)>(),
        };

        private string hoverHelp;
        private GUIStyle controlKey, controlAction;

        private void DrawControlsHelp()
        {
            controlKey ??= new GUIStyle(EditorStyles.miniBoldLabel) { wordWrap = true };
            controlAction ??= new GUIStyle(EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label(Loc.T("Controls"), EditorStyles.boldLabel);
                var rows = new List<(string Input, string Action)>(ToolControls());
                if (sculpt) rows.AddRange(BrushControls);
                rows.AddRange(ViewControls);
                foreach (var (input, action) in rows)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(Loc.T(input), controlKey, GUILayout.Width(150));
                        GUILayout.Label(Loc.T(action), controlAction);
                    }
            }
            // Tooltips of the controls above, shown here as the mouse moves over them.
            if (Event.current.type == EventType.Repaint)
            {
                string hovered = string.IsNullOrEmpty(GUI.tooltip) ? null : GUI.tooltip;
                if (hovered != hoverHelp)
                {
                    hoverHelp = hovered;
                    Repaint();
                }
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                GUILayout.Label(hoverHelp ?? Loc.T("Hover over any button or setting to see what it does."), EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawToolControls()
        {
            if (PreviewingPatch)
            {
                DrawPatchControls();
                return;
            }
            EditorGUILayout.LabelField(Loc.T(CurrentTool.Hint), EditorStyles.wordWrappedLabel);
            if (tool == Tool.Inspect) return;
            GUILayout.Space(2);
            int selected = ScopeSelectionCount;
            if (boxMode) DrawVertexControls(selected);
            if (straighten) DrawSpanSettings();
            if (sculpt) DrawBrushSettings();
            if (sculpt && selected > 0)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(Loc.F("Only the {0} selected points change.", selected), EditorStyles.miniLabel);
                    if (OverlayButton(Loc.C("Use on everything", "Clear the selection so the brush reaches all cloth."))) ClearScopedSelection();
                    GUILayout.FlexibleSpace();
                }
            if (tool == Tool.Clipping) DrawClippingActions();
            GUILayout.Space(4);
            DrawViewSettings();
        }

        private void DrawBrushSettings()
        {
            brushRadius = EditorGUILayout.Slider(Loc.C("Size (mm)", "Size of the brush. In the Scene View press F, or scroll with Shift."),
                brushRadius * 1000, size * 15, size * 500) / 1000;
            if (UsesStrength)
                BrushStrength = EditorGUILayout.Slider(Loc.C("Strength", "How much each stroke changes. The inner ring shows it."), BrushStrength, .05f, 1);
            if (tool == Tool.Sculpt && sculptBrush == Brush.Multiply)
                transferMultiplier = EditorGUILayout.Slider(Loc.C("Motion", "Above 1 the cloth moves more with the blendshape, below 1 less."), transferMultiplier, .5f, 1.5f);
            mirror = EditorGUILayout.Toggle(Loc.C("Mirror", "Do the same on the other side of the body."), mirror);
            if (tool == Tool.Sculpt && sculptBrush is Brush.Grab or Brush.ElasticDeform)
            {
                bool wholeBall = EditorGUILayout.Toggle(Loc.C("Whole ball",
                    "Grab every point inside the brush, like EreMorph: the back side, folds and separate parts too. Off grabs only the connected cloth you can see."), GrabWholeBall);
                if (wholeBall != GrabWholeBall)
                {
                    GrabWholeBall = wholeBall;
                    hoverBrushes = null;
                }
                elasticGrab = EditorGUILayout.Toggle(Loc.C("Elastic", "Pull a sharper point with a long, soft falloff around it."), elasticGrab);
                sculptBrush = elasticGrab ? Brush.ElasticDeform : Brush.Grab;
            }
        }

        private void DrawVertexControls(int selected)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(Loc.T("Select with"));
                if (OverlayButton(Loc.C("Box", "Drag a box around the dots."), !paintSelect)) SetPaintSelect(false);
                if (OverlayButton(Loc.C("Paint", "Paint over the dots with a circle."), paintSelect)) SetPaintSelect(true);
                GUILayout.FlexibleSpace();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(selected > 0 ? Loc.F("{0} selected", selected) : Loc.T("Nothing selected"));
                using (new EditorGUI.DisabledScope(selected == 0))
                {
                    if (OverlayButton(Loc.C("Hem", "Select the whole edge next to the selection."))) ExpandSelection(SelectHem);
                    if (OverlayButton(Loc.C("Linked", "Select everything connected to the selection."))) ExpandSelection(SelectLinked);
                    if (OverlayButton(Loc.C("+", "Grow the selection."), false, GUILayout.Width(28))) ExpandSelection(GrowSelection);
                    if (OverlayButton(Loc.C("−", "Shrink the selection."), false, GUILayout.Width(28))) ExpandSelection(ShrinkSelection);
                    if (OverlayButton(Loc.C("Clear", "Select nothing (Esc)."))) ClearScopedSelection();
                }
                GUILayout.FlexibleSpace();
            }
            float spread = EditorGUILayout.Slider(Loc.C("Soft spread (mm)", "How far the cloth around the selection follows when you move it."), moveSpread * 1000, 0, size * 300) / 1000;
            if (spread != moveSpread)
            {
                moveSpread = spread;
                foreach (var piece in pieces) piece.SelectionChanged();
            }
            using (new EditorGUI.DisabledScope(!EditableFrame || selected == 0 || Busy))
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(Loc.T("Do"));
                if (OverlayButton(Loc.C("Smooth", "Even out the selected cloth. Click again for more."))) SmoothSelection();
                if (OverlayButton(Loc.C("Lock", "Keep the selected cloth where it was before the blendshape."))) ProtectSelection(true);
                if (OverlayButton(Loc.C("Unlock", "Let the blendshape move the selected cloth again."))) ProtectSelection(false);
                GUILayout.FlexibleSpace();
            }
        }

        private void DrawViewSettings()
        {
            bool see = EditorGUILayout.Toggle(Loc.C("X-ray", "See and edit cloth hidden behind the body or other cloth."), xray);
            if (see != xray)
            {
                EndStroke();
                ClearSpan();
                xray = see;
                InvalidateVertexVisibility();
            }
            bool show = EditorGUILayout.Toggle(HeatmapLabel, heatmap);
            if (show != heatmap) SetHeatmap(show);
            if (boxMode || straighten) vertexSize = EditorGUILayout.Slider(Loc.C("Dot size", "Size of the vertex dots."), vertexSize, 3, 12);
        }

        private void DrawClippingActions()
        {
            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (clippingWork != null)
                {
                    if (OverlayButton(Loc.C("Stop", "Stop looking for clipping."))) StopClipping();
                }
                else
                {
                    using (new EditorGUI.DisabledScope(!EditableFrame))
                        if (ToolbarButton(Loc.C("Fix All", "Find every spot where the blendshape pushes skin or cloth through, and lift it out. Ctrl+Z undoes it."),
                            true, ButtonStyle.Primary, GUILayout.Width(90))) FixAllClipping();
                    if (OverlayButton(Loc.C("Only Show", "Mark the spots without changing the cloth."))) CheckClipping();
                }
                GUILayout.FlexibleSpace();
            }
            if (crossings.Count > 0)
            {
                showSpots = EditorGUILayout.Foldout(showSpots, Loc.F("Spots ({0})", crossings.Count), true);
                if (showSpots) DrawPatchControls();
            }
            showClippingOptions = EditorGUILayout.Foldout(showClippingOptions, Loc.T("Options"), true);
            if (!showClippingOptions) return;
            brushGapMm = EditorGUILayout.Slider(Loc.C("Gap (mm)", "Space to leave between the cloth and the surface under it."), brushGapMm, 0, 10);
            var names = new List<GUIContent> { new("Body") };
            var indices = new List<int> { 0 };
            for (int i = 1; i < pieces.Count; i++)
            {
                if (pieces[i] == ScopedPiece) continue;
                names.Add(editableNames[i - 1]);
                indices.Add(i);
            }
            int choice = EditorGUILayout.Popup(Loc.C("Brush away from", "The surface the brush lifts cloth off."),
                Mathf.Max(0, indices.IndexOf(brushReference)), names.ToArray());
            brushReference = indices[choice];
        }

        private bool showSpots, showClippingOptions;

        private void StopClipping()
        {
            fixRounds = 0;
            ClearClipping();
            status = null;
        }

        // Finds new clipping, lifts all of it and looks again, since moving one layer can meet the next.
        private void FixAllClipping()
        {
            fixedSpots = 0;
            fixLinked = false;
            CheckClipping();
            fixRounds = 3;
        }

        private int fixRounds, fixedSpots;
        private bool fixLinked;

        private void FinishScan()
        {
            if (fixRounds == 0) return;
            var spots = crossings.FindAll(NeedsFix);
            if (fixedSpots == 0) fixedSpots = spots.Count;
            // Layers that touch would push each other back and forth, so only the one with more contact moves.
            var contact = new Dictionary<(int, int), int>();
            foreach (var spot in spots)
            {
                contact.TryGetValue((spot.Target, spot.Other), out int samples);
                contact[(spot.Target, spot.Other)] = samples + spot.Samples;
            }
            var lift = spots.FindAll(spot => !contact.TryGetValue((spot.Other, spot.Target), out int back) ||
                (contact[(spot.Target, spot.Other)], spot.Target).CompareTo((back, spot.Other)) > 0);
            bool changed = false;
            if (--fixRounds > 0 && spots.Count > 0)
                foreach (var piece in pieces)
                    changed |= LiftPiece(piece, lift.FindAll(spot => pieces[spot.Target] == piece));
            if (changed)
            {
                int rounds = fixRounds;
                CheckClipping();
                fixRounds = rounds;
                return;
            }
            fixRounds = 0;
            status = fixedSpots == 0 ? "No clipping found." :
                spots.Count == 0 ? (fixedSpots == 1 ? Loc.T("Fixed 1 spot.") : Loc.F("Fixed {0} spots.", fixedSpots)) : Loc.F("{0} of {1} spots are left. Paint over the dots to lift the cloth there.", spots.Count, fixedSpots);
            if (spots.Count < crossings.Count)
            {
                crossings.Clear();
                patchLabels = Array.Empty<string>();
                activePatch = -1;
                if (spots.Count > 0) ListPatches(spots);
            }
        }

        // Cloth resting on cloth touches in a few places a fraction of a millimeter deep. That does not show.
        private bool NeedsFix(ClippingPatch patch) =>
            !patch.Existing && (patch.Samples > 2 || patch.Depth > size * .002f);

        private bool LiftPiece(Piece piece, List<ClippingPatch> spots)
        {
            if (spots.Count == 0) return false;
            if (piece.BrushWeld == null) BuildBrushGraph(piece);
            var original = CurrentMotion(piece);
            var motion = (Vector3[])original.Clone();
            float radius = size * .08f;
            var references = new HashSet<int>();
            foreach (var spot in spots) references.Add(spot.Other);
            foreach (int other in references)
            {
                var reference = pieces[other];
                var surface = PickSurface(reference);
                if (surface == null) continue;
                var falloff = new float[motion.Length];
                for (int i = 0; i < falloff.Length; i++)
                {
                    if (!InSelection(piece, i) || (piece.Protection != null && piece.Protection[i])) continue;
                    foreach (var spot in spots)
                        if (spot.Other == other)
                            falloff[i] = Mathf.Max(falloff[i], Mathf.SmoothStep(0, 1, 1.5f * (1 - Vector3.Distance(piece.World[i], spot.Point) / radius)));
                }
                ApplyClearance(piece, surface, Mathf.Sign(reference.Renderer.localToWorldMatrix.determinant), radius, falloff, motion, brushGapMm * .001f, 1);
            }
            if (!Differs(motion, original)) return false;
            brushUndo.Push((piece, weight, original, null, fixLinked));
            brushRedo.Clear();
            fixLinked = true;
            ApplyDraft(piece, motion);
            return true;
        }

        private static bool Differs(Vector3[] a, Vector3[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (!a[i].Equals(b[i])) return true;
            return false;
        }
    }
}
