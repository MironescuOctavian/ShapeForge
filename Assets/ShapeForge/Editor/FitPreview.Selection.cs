using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ShapeForge
{
    // Selecting cloth vertices and moving them.
    internal sealed partial class FitPreview
    {
        private bool paintSelect, paintSelecting;
        private float selectRadius = 28;
        private float moveSpread = .02f;
        private bool movingSelection;
        private int moveAxis = -1;
        private Vector3 moveCenter, moveDelta;
        private Piece clickedPiece;
        private int clickedVertex;
        private readonly List<(Piece Piece, Vector3[] Start, Vector3[] PriorCorrection, Vector3[] PriorDraft)> moves = new();

        private bool Busy => strokePiece != null || movingSelection;

        private void SetPaintSelect(bool paint)
        {
            CancelBox();
            paintSelect = paint;
            if (editView) editView.Repaint();
        }

        private bool FindVertex(Rect viewport, Vector2 mouse, out Piece found, out int vertex)
        {
            found = null;
            vertex = -1;
            float best = Mathf.Pow(Mathf.Max(9, vertexSize + 3), 2);
            foreach (var piece in ScopedCloth())
            {
                if (piece.BrushWeld == null) BuildBrushGraph(piece);
                for (int i = 0; i < piece.World.Length; i++)
                {
                    if (piece.BrushWeld[i] != i) continue;
                    var point = EditCamera.WorldToViewportPoint(piece.World[i]);
                    if (point.z <= 0) continue;
                    float distance = (ScreenPoint(viewport, point) - mouse).sqrMagnitude;
                    if (distance >= best || !VertexVisible(piece, i)) continue;
                    best = distance;
                    vertex = i;
                    found = piece;
                }
            }
            return found != null;
        }

        private void SelectBox(Rect viewport, bool add, bool subtract)
        {
            if (!add && !subtract) ClearScopedSelection();
            if ((boxEnd - boxStart).sqrMagnitude < 16)
            {
                if (FindVertex(viewport, boxEnd, out var piece, out int vertex)) SelectVertex(piece, vertex, !subtract);
                return;
            }
            var box = BoxRect;
            SelectWhere(viewport, point => box.Contains(point), !subtract);
        }

        private void PaintSelection(Rect viewport, Vector2 mouse, bool subtract) =>
            SelectWhere(viewport, point => (point - mouse).sqrMagnitude <= selectRadius * selectRadius, !subtract);

        private void SelectWhere(Rect viewport, Predicate<Vector2> inside, bool selected)
        {
            foreach (var piece in ScopedCloth())
            {
                if (piece.BrushWeld == null) BuildBrushGraph(piece);
                var selection = piece.Selection ?? new bool[piece.World.Length];
                bool changed = false;
                for (int i = 0; i < piece.World.Length; i++)
                {
                    int vertex = piece.BrushWeld[i];
                    if (selection[vertex] == selected) continue;
                    var point = EditCamera.WorldToViewportPoint(piece.World[i]);
                    if (point.z <= 0) continue;
                    var screen = ScreenPoint(viewport, point);
                    if (!viewport.Contains(screen) || !inside(screen) || !VertexVisible(piece, i)) continue;
                    selection[vertex] = selected;
                    changed = true;
                }
                if (changed) UpdateSelection(piece, selection);
            }
        }

        private static void SelectVertex(Piece piece, int vertex, bool selected)
        {
            var selection = piece.Selection ?? new bool[piece.World.Length];
            selection[vertex] = selected;
            UpdateSelection(piece, selection);
        }

        private static void UpdateSelection(Piece piece, bool[] selection)
        {
            var vertices = new List<int>();
            for (int i = 0; i < selection.Length; i++)
                if (selection[i]) vertices.Add(i);
            piece.SelectedVertices = vertices.ToArray();
            piece.SelectionCount = vertices.Count;
            piece.Selection = vertices.Count == 0 ? null : selection;
            piece.SelectionChanged();
        }

        private void ClearScopedSelection()
        {
            foreach (var piece in ScopedCloth())
                if (piece.Selection != null) UpdateSelection(piece, new bool[piece.World.Length]);
        }

        private static bool InSelection(Piece piece, int vertex) =>
            piece.Selection == null || piece.Selection[piece.BrushWeld[vertex]];

        private void ExpandSelection(Func<Piece, bool[]> expand)
        {
            foreach (var piece in ScopedCloth())
                if (piece.Selection != null) UpdateSelection(piece, expand(piece) ?? piece.Selection);
            if (editView) editView.Repaint();
        }

        private static bool[] GrowSelection(Piece piece) => Step(piece, piece.Selection, true);
        private static bool[] ShrinkSelection(Piece piece) => Step(piece, piece.Selection, false);

        private static bool[] Step(Piece piece, bool[] selection, bool grow)
        {
            var result = (bool[])selection.Clone();
            for (int i = 0; i < result.Length; i++)
                if (selection[i] && piece.BrushEdges[i] != null)
                    foreach (var edge in piece.BrushEdges[i])
                        if (grow) result[edge.Target] = true;
                        else if (!selection[edge.Target]) result[i] = false;
            return result;
        }

        private static bool[] SelectLinked(Piece piece)
        {
            var neighbors = new Dictionary<int, List<int>>();
            for (int i = 0; i < piece.BrushEdges.Length; i++)
                if (piece.BrushEdges[i] != null) neighbors[i] = piece.BrushEdges[i].ConvertAll(edge => edge.Target);
            return Flood(piece, neighbors, piece.SelectedVertices);
        }

        // The open edge of the cloth that runs through the selection or close past it. A folded hem hides its open edge
        // inside, so the points between it and the selection come along. Null when no edge is near.
        private static bool[] SelectHem(Piece piece)
        {
            if (piece.OutlineEdges == null) BuildOutlineEdges(piece);
            var neighbors = new Dictionary<int, List<int>>();
            foreach (var edge in piece.OutlineEdges)
            {
                if (edge.Second >= 0) continue;
                Link(edge.A, edge.B);
                Link(edge.B, edge.A);
            }
            if (neighbors.Count == 0) return null;
            var from = piece.Selection;
            for (int width = 0; width < 4; width++)
            {
                var seeds = new List<int>();
                for (int i = 0; i < from.Length; i++)
                    if (from[i] && neighbors.ContainsKey(i)) seeds.Add(i);
                if (seeds.Count > 0)
                {
                    var hem = Flood(piece, neighbors, seeds);
                    for (int i = 0; i < width; i++) hem = Step(piece, hem, true);
                    return hem;
                }
                from = Step(piece, from, true);
            }
            return null;

            void Link(int a, int b)
            {
                if (!neighbors.TryGetValue(a, out var list)) neighbors.Add(a, list = new List<int>());
                list.Add(b);
            }
        }

        private static bool[] Flood(Piece piece, Dictionary<int, List<int>> neighbors, IEnumerable<int> seeds)
        {
            var result = new bool[piece.World.Length];
            var pending = new Stack<int>();
            foreach (int seed in seeds) Add(seed);
            while (pending.Count > 0)
                if (neighbors.TryGetValue(pending.Pop(), out var next))
                    foreach (int vertex in next) Add(vertex);
            return result;

            void Add(int vertex)
            {
                if (result[vertex]) return;
                result[vertex] = true;
                pending.Push(vertex);
            }
        }

        private void SelectAround(Piece piece, int vertex)
        {
            ClearScopedSelection();
            SelectVertex(piece, vertex, true);
            UpdateSelection(piece, SelectHem(piece) ?? SelectLinked(piece));
        }

        // How far each vertex follows a move: fully when selected, fading out over the soft spread. Null without a spread.
        private float[] MoveWeights(Piece piece)
        {
            if (piece.Selection == null || moveSpread <= 0 || !boxMode) return null;
            if (piece.MoveWeights != null) return piece.MoveWeights;
            var distances = SurfaceDistances(piece, Array.ConvertAll(piece.SelectedVertices, vertex => (vertex, 0f)), moveSpread);
            return piece.MoveWeights = Array.ConvertAll(distances, distance => Mathf.SmoothStep(0, 1, Mathf.Clamp01(1 - distance / moveSpread)));
        }

        private bool TrySelectionCenter(out Vector3 center)
        {
            center = Vector3.zero;
            int count = 0;
            foreach (var piece in ScopedCloth())
                foreach (int i in piece.SelectedVertices)
                {
                    if (piece.Protection != null && piece.Protection[i]) continue;
                    center += piece.World[i];
                    count++;
                }
            if (count == 0) return false;
            center /= count;
            return true;
        }

        // Starts a move from an arrow, the middle circle or a selected dot. Other dots stay put, since on dense cloth
        // every box would start on one.
        private bool BeginMoveSelection(Rect rect, Event input, int control)
        {
            if (input.shift || input.control || input.command) return false;
            int axis = GizmoAxis(rect, input.mousePosition);
            clickedPiece = null;
            if (axis == -2)
            {
                if (paintSelect || !FindVertex(rect, input.mousePosition, out var piece, out int vertex)) return false;
                if (input.clickCount == 2)
                {
                    SelectAround(piece, vertex);
                    input.Use();
                    return true;
                }
                if (piece.Selection == null || !piece.Selection[vertex]) return false;
                clickedPiece = piece;
                clickedVertex = vertex;
            }
            if (!EditableFrame || !TrySelectionCenter(out var center))
            {
                input.Use();
                return true;
            }
            moves.Clear();
            foreach (var piece in ScopedCloth())
                if (piece.SelectionCount > 0)
                    moves.Add((piece, CurrentMotion(piece), previewFit.Correction(piece.Source, weight), piece.Draft));
            priorUnsaved = unsavedEdits;
            moveAxis = Mathf.Max(axis, -1);
            moveCenter = center;
            moveDelta = Vector3.zero;
            movingSelection = true;
            strokeMouse = strokeCurrent = input.mousePosition;
            strokeDepth = EditCamera.WorldToViewportPoint(clickedPiece == null ? center : clickedPiece.World[clickedVertex]).z;
            strokeControl = control;
            GUIUtility.hotControl = control;
            input.Use();
            return true;
        }

        private void UpdateMove()
        {
            var mouse = strokeCurrent - strokeMouse;
            var camera = EditCamera.transform;
            float units = UnitsPerPixel(strokeDepth, dragHeight);
            if (moveAxis < 0) moveDelta = (camera.right * mouse.x - camera.up * mouse.y) * units;
            else
            {
                // Along an arrow the cloth follows the part of the mouse motion that runs along it on screen.
                var rect = new Rect(0, 0, dragHeight * EditCamera.aspect, dragHeight);
                var direction = MoveDirection(moveAxis);
                float length = GizmoLength * units;
                var along = ScreenPoint(rect, EditCamera.WorldToViewportPoint(moveCenter + direction * length)) -
                    ScreenPoint(rect, EditCamera.WorldToViewportPoint(moveCenter));
                if (along.sqrMagnitude < 1) return;
                moveDelta = direction * (length * Vector2.Dot(mouse, along) / along.sqrMagnitude);
            }
            foreach (var move in moves)
            {
                strokePiece = move.Piece;
                ApplyDraft(move.Piece, MoveSelectedVertices(move.Piece, move.Start, moveDelta));
            }
        }

        private void EndMove(bool rebake)
        {
            if (pendingDrag && rebake) UpdateMove();
            bool moved = strokeMoved;
            ResetStroke();
            if (moved && rebake && preview != null)
            {
                bool linked = false;
                foreach (var move in moves)
                {
                    brushUndo.Push((move.Piece, weight, move.Start, null, linked));
                    linked = true;
                    RefreshDraft(move.Piece, true);
                }
                brushRedo.Clear();
            }
            else if (clickedPiece != null && clickedPiece.SelectionCount > 1)
            {
                // A plain click on one dot of a larger selection keeps only that dot.
                ClearScopedSelection();
                SelectVertex(clickedPiece, clickedVertex, true);
            }
            moves.Clear();
            clickedPiece = null;
        }

        private void CancelMove()
        {
            bool moved = strokeMoved;
            ResetStroke();
            if (moved)
                foreach (var move in moves)
                {
                    previewFit.SetCorrection(move.Piece.Source, weight, move.PriorCorrection);
                    RefreshDraft(move.Piece, true);
                    move.Piece.Draft = move.PriorDraft;
                }
            unsavedEdits = priorUnsaved;
            moves.Clear();
            clickedPiece = null;
        }

        private static Vector3[] MoveSelectedVertices(Piece piece, Vector3[] start, Vector3 worldDelta)
        {
            var motion = (Vector3[])start.Clone();
            var localDelta = ShapeTransfer.WorldToMesh(piece.Renderer).MultiplyVector(worldDelta);
            for (int i = 0; i < motion.Length; i++)
            {
                if (piece.Protection != null && piece.Protection[i]) continue;
                float share = piece.MoveWeights != null ? piece.MoveWeights[i] : InSelection(piece, i) ? 1 : 0;
                if (share > 0) motion[i] += localDelta * share;
            }
            return motion;
        }

        private void SmoothSelection()
        {
            bool linked = false;
            foreach (var piece in ScopedCloth())
            {
                if (piece.Selection == null) continue;
                var original = CurrentMotion(piece);
                var falloff = new float[original.Length];
                var spread = MoveWeights(piece);
                for (int i = 0; i < falloff.Length; i++)
                    if (piece.Protection == null || !piece.Protection[i])
                        falloff[i] = spread != null ? spread[i] : InSelection(piece, i) ? 1 : 0;
                var motion = SmoothMotion(piece, original, falloff, 12);
                if (!Differs(motion, original)) continue;
                brushUndo.Push((piece, weight, original, null, linked));
                linked = true;
                ApplyDraft(piece, motion);
            }
            if (linked) brushRedo.Clear();
        }

        private void ProtectSelection(bool locked)
        {
            foreach (var piece in ScopedCloth())
                if (piece.Selection != null) SetSelectionProtection(piece, locked);
        }
    }
}
