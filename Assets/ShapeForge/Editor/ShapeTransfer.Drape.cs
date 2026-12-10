using System;
using System.Collections.Generic;
using ShapeForge.Drape;
using UnityEngine;

namespace ShapeForge
{
    internal static partial class ShapeTransfer
    {
        // Drape and Wrap live in the com.mironescuoctavian.shapeforge package. They return motion in body space.
        private static Vector3[] FitDrape(FitSource body, Mesh outfit, Vector3[] vertices, Matrix4x4 outfitToBody,
            out string warning, bool allowStationary, int[] weld)
        {
            var input = new DrapeInput
            {
                BodyRest = body.Positions,
                BodyDelta = body.Deltas,
                BodyTriangles = TriangleList(body.Mesh),
                GarmentRest = Array.ConvertAll(vertices, outfitToBody.MultiplyPoint3x4),
                GarmentTriangles = TriangleList(outfit),
                Weld = weld ?? SeamPartners(outfit, vertices),
            };
            Vector3[] motion;
            int matched;
            if (TransferMethods.IsWrap(body.Method))
            {
                var settings = body.Method == TransferMethod.WrapStiff ? WrapSettings.Stiff :
                    body.Method == TransferMethod.WrapSmooth ? WrapSettings.Smooth : WrapSettings.Default;
                motion = WrapSolver.Solve(input, settings, out var wrap);
                matched = wrap.Moved;
                warning = wrap.Summary;
            }
            else
            {
                motion = DrapeSolver.Solve(input, null, out var drape);
                matched = drape.Matched;
                warning = drape.Summary;
            }
            if (matched == 0 && !allowStationary)
                throw new InvalidOperationException("No outfit vertices matched the deforming body surface. Check the outfit fit, rest pose, and scale.");
            var bodyToOutfit = outfitToBody.inverse;
            for (int i = 0; i < motion.Length; i++)
                motion[i] = bodyToOutfit.MultiplyVector(motion[i]);
            return motion;
        }

        private static int[] TriangleList(Mesh mesh)
        {
            var all = new List<int>();
            for (int part = 0; part < mesh.subMeshCount; part++)
                if (mesh.GetTopology(part) == MeshTopology.Triangles)
                    all.AddRange(mesh.GetTriangles(part));
            return all.ToArray();
        }
    }
}
