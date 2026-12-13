using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShapeForge
{
    // Colors the cloth where the blendshape fits badly. Everything is measured against the cloth as its creator made it,
    // so what already clipped, hung loose or sat tight before the blendshape is not marked.
    internal sealed partial class FitPreview
    {
        // How bad each problem is, from 0 to 1.
        private struct Heat
        {
            internal float Clipping, Stretch, Floating;
        }

        private static readonly Color ClippingHeat = new(1f, .10f, .14f);
        private static readonly Color StretchHeat = new(1f, .62f, .05f);
        private static readonly Color FloatingHeat = new(.16f, .50f, 1f);

        private static readonly GUIContent HeatmapLabel = new("Heatmap",
            "Color the cloth where the blendshape fits badly: red where skin pokes through, orange where it is stretched or squashed, blue where it floats off the body.");

        private bool heatmap;
        private GUIStyle legendText;

        private void SetHeatmap(bool show)
        {
            heatmap = show;
            Repaint();
            if (sceneEditing) SceneView.RepaintAll();
        }

        private void DrawHeatmap(Camera camera)
        {
            if (!heatmap || !PrepareCageMaterial(camera)) return;
            foreach (var piece in ScopedCloth())
            {
                RefreshHeat(piece);
                if (!piece.HeatMesh) continue;
                cageMaterial.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                cageMaterial.SetFloat("_Opacity", 1);
                if (cageMaterial.SetPass(2)) Graphics.DrawMeshNow(piece.HeatMesh, Matrix4x4.identity);
            }
        }

        private void RefreshHeat(Piece piece)
        {
            if (!piece.HeatDirty || piece.Faces.Length == 0 || PickSurface(pieces[0]) == null) return;
            piece.Heat = MeasureHeat(piece, out var skin);
            piece.HeatDirty = false;
            if (!piece.HeatMesh)
            {
                piece.HeatMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
                piece.HeatMesh.MarkDynamic();
                piece.HeatMesh.SetVertices(piece.World);
                var triangles = new int[piece.Faces.Length * 3];
                for (int i = 0; i < piece.Faces.Length; i++)
                    (triangles[i * 3], triangles[i * 3 + 1], triangles[i * 3 + 2]) = piece.Faces[i];
                piece.HeatMesh.SetIndices(triangles, MeshTopology.Triangles, 0, false);
            }
            var points = new Vector3[piece.World.Length];
            var colors = new Color[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                // Cloth under the skin is drawn on top of it, or the skin would cover its color.
                points[i] = piece.World[i] + skin[i];
                colors[i] = HeatColor(piece.Heat[i]);
            }
            piece.HeatMesh.SetVertices(points);
            piece.HeatMesh.SetColors(colors);
        }

        // The worst problem gives the color.
        private static Color HeatColor(Heat heat)
        {
            float worst = Mathf.Max(heat.Clipping, heat.Stretch, heat.Floating);
            var color = heat.Clipping >= worst ? ClippingHeat : heat.Stretch >= worst ? StretchHeat : FloatingHeat;
            color.a = Mathf.Sqrt(worst) * .9f;
            return color;
        }

        // Also returns the step that brings each clipping point back over the skin.
        private Heat[] MeasureHeat(Piece piece, out Vector3[] skin)
        {
            var bodyPiece = pieces[0];
            if (piece.BrushWeld == null) BuildBrushGraph(piece);
            if (piece.Rest == null) BakeRest(piece);
            if (bodyPiece.Rest == null) BakeRest(bodyPiece);
            var surface = PickSurface(bodyPiece);
            var restSurface = bodyPiece.RestSurface ??= new ShapeTransfer.TriangleSurface(surface, bodyPiece.Rest);
            float winding = Mathf.Sign(bodyPiece.Renderer.localToWorldMatrix.determinant);
            float reach = size * .15f;
            float threshold = Mathf.Max(.0001f, size * .0015f);

            var world = piece.World;
            var rest = piece.Rest;
            var weld = piece.BrushWeld;
            var heat = new Heat[world.Length];
            var steps = new Vector3[world.Length];
            // Where the skin under each point was and where it went.
            var skinRest = new Vector3[world.Length];
            var skinNow = new Vector3[world.Length];
            Parallel.For(0, world.Length, i =>
            {
                if (weld[i] != i || piece.BrushEdges[i] == null) return;
                heat[i].Clipping = Clipping(world[i], rest[i], out steps[i], out heat[i].Floating);
                skinRest[i] = skinNow[i] = rest[i];
                if (!restSurface.FindClosest(rest[i], reach, out var under, out var corner, out _)) return;
                skinRest[i] = On(bodyPiece.Rest, under, corner);
                skinNow[i] = On(bodyPiece.World, under, corner);
            });
            Parallel.For(0, world.Length, i =>
            {
                if (weld[i] != i || piece.BrushEdges[i] == null) return;
                float strain = 0, total = 0;
                foreach (var edge in piece.BrushEdges[i])
                {
                    float before = Vector3.Distance(rest[i], rest[edge.Target]);
                    if (before < 1e-5f) continue;
                    float own = Change(before, Vector3.Distance(world[i], world[edge.Target]));
                    // Cloth that shrinks or grows along with the skin under it fits.
                    float under = Vector3.Distance(skinRest[i], skinRest[edge.Target]);
                    if (under > before * .3f)
                        own = Mathf.Min(Mathf.Abs(own), Mathf.Abs(own - Change(under, Vector3.Distance(skinNow[i], skinNow[edge.Target]))));
                    strain += Mathf.Abs(own) * before;
                    total += before;
                }
                if (total > 0) heat[i].Stretch = Mathf.Clamp01((strain / total - StretchStart) / (StretchFull - StretchStart));
            });

            // Skin can poke through the middle of a triangle whose corners are all outside.
            var centers = new (float Clipping, Vector3 Step)[piece.Faces.Length];
            Parallel.For(0, centers.Length, f =>
            {
                var face = piece.Faces[f];
                centers[f].Clipping = Clipping((world[face.A] + world[face.B] + world[face.C]) / 3,
                    (rest[face.A] + rest[face.B] + rest[face.C]) / 3, out centers[f].Step, out _);
            });
            for (int f = 0; f < centers.Length; f++)
            {
                if (centers[f].Clipping <= 0) continue;
                var face = piece.Faces[f];
                foreach (int corner in new[] { weld[face.A], weld[face.B], weld[face.C] })
                {
                    heat[corner].Clipping = Mathf.Max(heat[corner].Clipping, centers[f].Clipping);
                    if (steps[corner].sqrMagnitude < centers[f].Step.sqrMagnitude) steps[corner] = centers[f].Step;
                }
            }
            for (int i = 0; i < weld.Length; i++)
            {
                heat[i] = heat[weld[i]];
                steps[i] = steps[weld[i]];
            }
            skin = steps;
            return heat;

            static float Change(float before, float after) => Mathf.Log(Mathf.Max(after, before * .05f) / before);
            static Vector3 On(Vector3[] points, ShapeTransfer.TriangleSurface.Triangle face, Vector3 weights) =>
                points[face.A] * weights.x + points[face.B] * weights.y + points[face.C] * weights.z;

            float Clipping(Vector3 point, Vector3 original, out Vector3 step, out float floating)
            {
                step = default;
                floating = 0;
                if (!restSurface.FindClosest(original, reach, out var prior, out _, out var oldOffset)) return 0;
                var oldNormal = restSurface.Normal(prior) * winding;
                float oldGap = Vector3.Dot(oldNormal, oldOffset);
                bool close = surface.FindClosest(point, reach, out var face, out var weights, out var offset);
                var normal = close ? surface.Normal(face) * winding : default;
                float gap = close ? Vector3.Dot(normal, offset) : reach;
                if (gap > 0)
                {
                    // Loose cloth may hang a little looser. Cloth also does not float because other skin left it, as the
                    // bust does above a belt on the ribs, so the skin that is nearest now counts as well.
                    float before = oldOffset.magnitude, after = close ? offset.magnitude : reach;
                    if (close) before = Mathf.Max(before, Mathf.Abs(Vector3.Dot(restSurface.Normal(face), original - On(bodyPiece.Rest, face, weights))));
                    if (oldGap >= -threshold)
                        floating = Mathf.Clamp01((after - before * 1.5f - FloatingStart) / (FloatingFull - FloatingStart));
                    return 0;
                }
                if (-gap < threshold || -gap < offset.magnitude * .9f || oldGap < -threshold || Vector3.Dot(oldNormal, normal) < .55f) return 0;
                step = normal * (threshold - gap);
                return Mathf.Lerp(.65f, 1, (-gap - threshold) / ClippingFull);
            }
        }

        // Depth and distance in meters on the avatar, stretch as the logarithm of the length ratio.
        private const float ClippingFull = .002f;
        private const float FloatingStart = .002f, FloatingFull = .010f;
        private const float StretchStart = .25f, StretchFull = .70f;

        // The piece as it is without the blendshape.
        private void BakeRest(Piece piece)
        {
            var renderer = piece.Renderer;
            int shape = renderer.sharedMesh.GetBlendShapeIndex(targetShape);
            bool reverse = piece.Source == body && previewFit.Reverse;
            var temporary = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                renderer.SetBlendShapeWeight(shape, reverse ? 100 : 0);
                renderer.BakeMesh(temporary, true);
                piece.Rest = Array.ConvertAll(temporary.vertices, renderer.localToWorldMatrix.MultiplyPoint3x4);
                piece.RestSurface = null;
            }
            finally
            {
                renderer.SetBlendShapeWeight(shape, reverse ? 100 - weight : weight);
                UnityEngine.Object.DestroyImmediate(temporary);
            }
        }

        // Says what the colors mean. A problem that the cloth does not have is grayed out.
        private void DrawHeatLegend(Rect viewport)
        {
            if (!heatmap || Event.current.type != EventType.Repaint) return;
            var worst = new Heat();
            foreach (var piece in ScopedCloth())
            {
                if (piece.Heat == null) continue;
                foreach (var heat in piece.Heat)
                {
                    worst.Clipping = Mathf.Max(worst.Clipping, heat.Clipping);
                    worst.Stretch = Mathf.Max(worst.Stretch, heat.Stretch);
                    worst.Floating = Mathf.Max(worst.Floating, heat.Floating);
                }
            }
            legendText ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, fontSize = 12 };
            var items = new[] { ("Clipping", ClippingHeat, worst.Clipping), ("Stretched", StretchHeat, worst.Stretch), ("Floating", FloatingHeat, worst.Floating) };
            const float width = 88;
            var bar = new Rect(viewport.center.x - width * 1.5f - 8, viewport.yMax - 68, width * 3 + 16, 26);
            FillRounded(bar, Chrome, 6);
            for (int i = 0; i < items.Length; i++)
            {
                var (label, color, value) = items[i];
                bool found = value > .05f;
                var item = new Rect(bar.x + 8 + i * width, bar.y, width, bar.height);
                FillRounded(new Rect(item.x + 4, item.center.y - 5, 10, 10), found ? color : new Color(.38f, .38f, .38f), 5);
                legendText.normal.textColor = found ? Color.white : new Color(.55f, .55f, .55f);
                GUI.Label(new Rect(item.x + 20, item.y, width - 20, item.height), label, legendText);
            }
        }
    }
}
