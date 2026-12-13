using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShapeForge
{
    // What edit mode draws over the cloth: the vertex cage, the brush ring and the move arrows.
    internal sealed partial class FitPreview
    {
        private static readonly Color VertexColor = new(.05f, .05f, .05f);
        private static readonly Color SelectedColor = new(1f, .52f, .05f);
        private static readonly Color LockedColor = new(.16f, .80f, .72f);
        private static readonly Color[] AxisColors = { new(1f, .20f, .32f), new(.55f, .86f, 0f), new(.16f, .56f, 1f) };
        private const float GizmoLength = 78, GizmoHub = 10;

        private Material cageMaterial;
        private float vertexSize = 6;
        private bool xray;

        private void DrawCages(Camera camera)
        {
            bool full = boxMode || straighten;
            if (!full && !sculpt || !PrepareCageMaterial(camera)) return;
            cageMaterial.SetFloat("_DotRadius", vertexSize * .5f * EditorGUIUtility.pixelsPerPoint);
            cageMaterial.SetFloat("_MarkedOnly", full ? 0 : 1);
            foreach (var piece in ScopedCloth())
            {
                // Brushes only need to show which points they are limited to or leave alone.
                if (!full && piece.Selection == null && piece.Protection == null) continue;
                RefreshCage(piece);
                if (xray) Draw(piece, CompareFunction.Greater, .3f);
                Draw(piece, CompareFunction.LessEqual, 1);
            }

            void Draw(Piece piece, CompareFunction depth, float opacity)
            {
                cageMaterial.SetFloat("_ZTest", (float)depth);
                cageMaterial.SetFloat("_Opacity", opacity);
                if (full && cageMaterial.SetPass(0)) Graphics.DrawMeshNow(piece.Wires, Matrix4x4.identity);
                if (cageMaterial.SetPass(1)) Graphics.DrawMeshNow(piece.Dots, Matrix4x4.identity);
            }
        }

        private bool PrepareCageMaterial(Camera camera)
        {
            if (!cageMaterial)
            {
                var shader = Shader.Find("Hidden/ShapeForge/VertexCage");
                if (!shader) return false;
                cageMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            cageMaterial.SetVector("_Screen", new Vector4(camera.pixelWidth, camera.pixelHeight));
            cageMaterial.SetFloat("_PixelScale", (camera.orthographic ? camera.orthographicSize : Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad / 2)) * 2 / camera.pixelHeight);
            cageMaterial.SetFloat("_Orthographic", camera.orthographic ? 1 : 0);
            return true;
        }

        private void RefreshCage(Piece piece)
        {
            if (piece.BrushWeld == null) BuildBrushGraph(piece);
            if (piece.OutlineEdges == null) BuildOutlineEdges(piece);
            bool create = !piece.Dots;
            if (create)
            {
                var vertices = new List<int>();
                var index = new int[piece.World.Length];
                for (int i = 0; i < piece.World.Length; i++)
                    if (piece.BrushWeld[i] == i && piece.BrushEdges[i] != null)
                    {
                        index[i] = vertices.Count;
                        vertices.Add(i);
                    }
                piece.CageVertices = vertices.ToArray();
                piece.Dots = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
                piece.Wires = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
                piece.Dots.MarkDynamic();
                piece.Wires.MarkDynamic();
                piece.CageWires = new int[piece.OutlineEdges.Length * 2];
                for (int i = 0; i < piece.OutlineEdges.Length; i++)
                {
                    piece.CageWires[i * 2] = index[piece.OutlineEdges[i].A];
                    piece.CageWires[i * 2 + 1] = index[piece.OutlineEdges[i].B];
                }
                piece.CageMoved = piece.CageMarked = true;
            }

            int count = piece.CageVertices.Length;
            if (piece.CageMoved)
            {
                var points = new Vector3[count];
                var corners = new Vector3[count * 4];
                for (int i = 0; i < count; i++)
                    corners[i * 4] = corners[i * 4 + 1] = corners[i * 4 + 2] = corners[i * 4 + 3] = points[i] = piece.World[piece.CageVertices[i]];
                piece.Dots.SetVertices(corners);
                piece.Wires.SetVertices(points);
                piece.CageMoved = false;
            }
            if (piece.CageMarked)
            {
                var spread = MoveWeights(piece);
                var colors = new Color[count];
                var data = new Vector4[count];
                var dotColors = new Color[count * 4];
                var dotData = new Vector4[count * 4];
                for (int i = 0; i < count; i++)
                {
                    int vertex = piece.CageVertices[i];
                    bool locked = piece.Protection != null && piece.Protection[vertex];
                    bool selected = piece.Selection != null && piece.Selection[vertex];
                    float length = 0;
                    foreach (var edge in piece.BrushEdges[vertex]) length += edge.Length;
                    length /= piece.BrushEdges[vertex].Count;
                    // The spread around the selection fades out the way the move does.
                    var color = locked ? LockedColor : selected ? SelectedColor :
                        Color.Lerp(VertexColor, SelectedColor, spread == null ? 0 : spread[vertex] * .75f);
                    colors[i] = locked ? VertexColor : color;
                    data[i] = new Vector4(0, 0, length, selected ? 1 : 0);
                    for (int corner = 0; corner < 4; corner++)
                    {
                        dotColors[i * 4 + corner] = color;
                        dotData[i * 4 + corner] = new Vector4((corner & 1) * 2 - 1, (corner & 2) - 1, length, selected || locked ? 1 : 0);
                    }
                }
                piece.Dots.SetColors(dotColors);
                piece.Dots.SetUVs(0, dotData);
                piece.Wires.SetColors(colors);
                piece.Wires.SetUVs(0, data);
                piece.CageMarked = false;
            }
            if (!create) return;

            var quads = new int[count * 6];
            for (int i = 0; i < count; i++)
            {
                quads[i * 6] = i * 4;
                quads[i * 6 + 1] = quads[i * 6 + 4] = i * 4 + 1;
                quads[i * 6 + 2] = quads[i * 6 + 3] = i * 4 + 2;
                quads[i * 6 + 5] = i * 4 + 3;
            }
            piece.Dots.SetIndices(quads, MeshTopology.Triangles, 0, false);
            piece.Wires.SetIndices(piece.CageWires, MeshTopology.Lines, 0, false);
        }

        private float UnitsPerPixel(float depth, float height) => EditCamera.orthographic
            ? EditCamera.orthographicSize * 2 / height
            : 2f * depth * Mathf.Tan(EditCamera.fieldOfView * Mathf.Deg2Rad / 2) / height;

        private static Color BrushColor(Brush brush, bool invert) => brush switch
        {
            Brush.PushOut or Brush.Multiply => invert ? new Color(.42f, .58f, 1f) : new Color(1f, .40f, .40f),
            Brush.Smooth or Brush.Relax => new Color(.55f, .88f, 1f),
            Brush.ClearSkin => new Color(.45f, .92f, .45f),
            Brush.Restore => new Color(.80f, .62f, 1f),
            Brush.Protect => invert ? new Color(.85f, .85f, .85f) : LockedColor,
            _ => new Color(1f, .78f, .30f)
        };

        // The brush ring lies on the cloth. The inner ring shows the strength and a fainter ring the mirrored side.
        private void DrawBrush(Rect rect)
        {
            if (!sculpt || !EditableFrame || PreviewingPatch) return;
            var mouse = resizing ? resizeMouse : hoverMouse;
            if (strokePiece == null && !rect.Contains(mouse)) return;
            var color = BrushColor(ActiveBrush, invertHeld);
            var center = strokeCenter;
            var face = strokeFace;
            var piece = strokePiece ?? Pick(rect, mouse, out center, out face, BrushThroughBody);
            GUI.BeginClip(rect);
            var local = new Rect(0, 0, rect.width, rect.height);
            if (piece == null)
            {
                // Off the cloth the ring stays flat and gray, so its size is always known.
                float flat = brushRadius / UnitsPerPixel(EditCamera.WorldToViewportPoint(focus).z, rect.height);
                DrawCircle(mouse - rect.position, flat, new Color(.8f, .8f, .8f, .55f));
            }
            else
            {
                var brushes = strokeBrushes ?? GetHoverBrushes(piece, center, face);
                var drag = strokePiece != null && !PaintBrush ? DragStep() : Vector3.zero;
                for (int i = brushes.Count - 1; i >= 0; i--)
                {
                    var brush = brushes[i];
                    var offset = SymmetryFrame.TransformVector(Vector3.Scale(drag, brush.Sign));
                    var normal = BrushNormal(piece, brush.Distances, brush.Face);
                    var tint = color;
                    if (i > 0) tint.a = .45f;
                    DrawRing(local, brush.Center + offset, normal, brushRadius, tint, 3);
                    if (UsesStrength) DrawRing(local, brush.Center + offset, normal, brushRadius * BrushStrength, new Color(tint.r, tint.g, tint.b, tint.a * .55f), 2);
                    var point = EditCamera.WorldToViewportPoint(brush.Center + offset);
                    if (point.z > 0) DrawDot(ScreenPoint(local, point), 3, tint);
                }
                if (ActiveBrush == Brush.ClearSkin) DrawClippingArrow(local, piece, center, face);
            }
            if (resizing)
                GUI.Label(new Rect(mouse.x - rect.x - 40, mouse.y - rect.y - 26, 80, 18), $"{brushRadius * 1000:0} mm", EditorStyles.whiteBoldLabel);
            GUI.EndClip();
        }

        // The average normal under the brush keeps the ring steady from triangle to triangle.
        private static Vector3 BrushNormal(Piece piece, float[] distances, (int A, int B, int C) face)
        {
            var normal = ShapeTransfer.Direction(Vector3.Cross(piece.World[face.B] - piece.World[face.A], piece.World[face.C] - piece.World[face.A])) *
                Mathf.Sign(piece.Renderer.localToWorldMatrix.determinant);
            if (piece.WorldNormals.Length != distances.Length) return normal;
            float reach = 0;
            for (int i = 0; i < distances.Length; i++)
                if (!float.IsPositiveInfinity(distances[i])) reach = Mathf.Max(reach, distances[i]);
            var sum = normal * .01f;
            for (int i = 0; i < distances.Length; i++)
                if (!float.IsPositiveInfinity(distances[i]) && Vector3.Dot(piece.WorldNormals[i], normal) > 0)
                    sum += piece.WorldNormals[i].normalized * (reach - distances[i]);
            return sum.normalized;
        }

        private void DrawRing(Rect rect, Vector3 center, Vector3 normal, float radius, Color color, float width)
        {
            var side = Vector3.Cross(normal, Mathf.Abs(normal.y) < .9f ? Vector3.up : Vector3.right).normalized;
            var up = Vector3.Cross(normal, side);
            var points = new Vector3[65];
            for (int i = 0; i < points.Length; i++)
            {
                float angle = i * 2 * Mathf.PI / (points.Length - 1);
                var point = EditCamera.WorldToViewportPoint(center + (side * Mathf.Cos(angle) + up * Mathf.Sin(angle)) * radius);
                if (point.z <= 0) return;
                points[i] = ScreenPoint(rect, point);
            }
            DrawLine(points, color, width);
        }

        private static void DrawCircle(Vector2 center, float radius, Color color)
        {
            var points = new Vector3[65];
            for (int i = 0; i < points.Length; i++)
            {
                float angle = i * 2 * Mathf.PI / (points.Length - 1);
                points[i] = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            }
            DrawLine(points, color, 2.5f);
        }

        // A dark edge keeps lines readable on bright and dark cloth.
        private static void DrawLine(Vector3[] points, Color color, float width)
        {
            var old = Handles.color;
            Handles.color = new Color(0, 0, 0, color.a * .45f);
            Handles.DrawAAPolyLine(width + 2.5f, points);
            Handles.color = color;
            Handles.DrawAAPolyLine(width, points);
            Handles.color = old;
        }

        private static void DrawDot(Vector2 center, float radius, Color color)
        {
            var old = Handles.color;
            Handles.color = new Color(0, 0, 0, color.a * .6f);
            Handles.DrawSolidDisc(center, Vector3.forward, radius + 1);
            Handles.color = color;
            Handles.DrawSolidDisc(center, Vector3.forward, radius);
            Handles.color = old;
        }

        private void DrawSelectionTools(Rect rect, bool overControls)
        {
            if (boxDragging)
            {
                var box = BoxRect;
                box = Rect.MinMaxRect(Mathf.Max(box.xMin, rect.xMin), Mathf.Max(box.yMin, rect.yMin),
                    Mathf.Min(box.xMax, rect.xMax), Mathf.Min(box.yMax, rect.yMax));
                if (box.width > 0 && box.height > 0)
                {
                    EditorGUI.DrawRect(box, new Color(1, 1, 1, .08f));
                    DrawOutline(box, new Color(1, 1, 1, .8f));
                }
            }
            if (paintSelect && (!overControls || paintSelecting) && rect.Contains(hoverMouse))
            {
                GUI.BeginClip(rect);
                DrawCircle(hoverMouse - rect.position, selectRadius, new Color(1, 1, 1, .85f));
                GUI.EndClip();
            }
            if (!TryGizmo(rect, out var origin, out var tips)) return;
            int hover = movingSelection ? moveAxis : overControls || boxDragging || paintSelecting ? -2 : GizmoAxis(rect, hoverMouse);
            for (int axis = 0; axis < 3; axis++)
            {
                var direction = tips[axis] - origin;
                float length = direction.magnitude;
                if (length < 16) continue;
                direction /= length;
                var color = Color.Lerp(AxisColors[axis], Color.white, hover == axis ? .55f : 0);
                var side = new Vector2(-direction.y, direction.x);
                DrawLine(new Vector3[] { origin + direction * GizmoHub, tips[axis] - direction * 10 }, color, hover == axis ? 4 : 3);
                var old = Handles.color;
                Handles.color = color;
                Handles.DrawAAConvexPolygon(tips[axis], tips[axis] - direction * 14 + side * 6, tips[axis] - direction * 14 - side * 6);
                Handles.color = old;
            }
            DrawCircle(origin, GizmoHub - 1, hover == -1 ? Color.white : new Color(1, 1, 1, .75f));
        }

        // Screen positions of the move arrows: the middle of the selection and the tip of each axis.
        private bool TryGizmo(Rect rect, out Vector2 origin, out Vector2[] tips)
        {
            origin = default;
            tips = null;
            if (!EditableFrame || !boxMode) return false;
            if (!movingSelection && !TrySelectionCenter(out moveCenter)) return false;
            var center = moveCenter + (movingSelection ? moveDelta : Vector3.zero);
            var projected = EditCamera.WorldToViewportPoint(center);
            if (projected.z <= 0) return false;
            origin = ScreenPoint(rect, projected);
            float length = GizmoLength * UnitsPerPixel(projected.z, rect.height);
            tips = new Vector2[3];
            for (int axis = 0; axis < 3; axis++)
                tips[axis] = ScreenPoint(rect, EditCamera.WorldToViewportPoint(center + MoveDirection(axis) * length));
            return true;
        }

        private Vector3 MoveDirection(int axis) =>
            SymmetryFrame.rotation * (axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward);

        // The arrow under the mouse, -1 for the middle circle and -2 for none.
        private int GizmoAxis(Rect rect, Vector2 mouse)
        {
            if (!TryGizmo(rect, out var origin, out var tips)) return -2;
            if ((mouse - origin).magnitude <= GizmoHub + 2) return -1;
            int nearest = -2;
            float best = 8;
            for (int axis = 0; axis < 3; axis++)
            {
                if ((tips[axis] - origin).magnitude < 16) continue;
                float distance = HandleUtility.DistancePointLine(mouse, origin, tips[axis]);
                if (distance >= best) continue;
                best = distance;
                nearest = axis;
            }
            return nearest;
        }

        private static void FillRounded(Rect rect, Color color, float radius = 4) =>
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
    }
}
