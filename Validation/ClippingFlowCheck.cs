using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using ShapeForge;

public static class ClippingFlowCheck
{
    public static void Run()
    {
        var body = Create("Body", new[] { Vector3.zero, Vector3.right, Vector3.up });
        var cloth = Create("Test cloth", new[] { new Vector3(.20f,.20f,.004f),
            new Vector3(.216f,.20f,.004f), new Vector3(.20f,.216f,.004f) });
        body.sharedMesh.AddBlendShapeFrame("Fit", 100, Enumerable.Repeat(Vector3.forward * .01f, 3).ToArray(), null, null);
        var window = new FitPreview();
        window.Start(body, new[] { cloth }, "Fit");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(FitPreview);
        object Field(string name) => type.GetField(name, flags).GetValue(window);
        void Call(string name, params object[] args) => type.GetMethod(name, flags).Invoke(window, args);
        var pieces = (IList)Field("pieces");
        if (pieces.Count != 2) throw new Exception("Preview did not build");
        var piece = pieces[1];
        var view = (SkinnedMeshRenderer)piece.GetType().GetField("Renderer", flags).GetValue(piece);
        var layer = (LayerFit)Field("previewFit");
        var prior = new Vector3[3];
        Call("ApplyDraft", piece, prior);
        Call("CheckClipping");
        for (int i = 0; i < 1000 && Field("clippingWork") != null; i++) Call("AdvanceClipping");
        if (((IList)Field("crossings")).Count == 0)
            throw new Exception("Known intersection was not found. " + Field("status"));

        type.GetField("activePatch", flags).SetValue(window, 0);
        var baseline = view.sharedMesh;
        Call("BeginPatchPreview");
        var firstPreview = view.sharedMesh;
        if (baseline == firstPreview || !layer.Correction(cloth, 100).SequenceEqual(prior) ||
            !(ShapeTransfer.ReadSourceDeltas(firstPreview, "Fit").Max(x => x.z) > 0))
            throw new Exception("Preview must move the intersecting fabric without committing");
        Call("CancelPatchPreview", true);
        if (view.sharedMesh != baseline || !layer.Correction(cloth, 100).SequenceEqual(prior))
            throw new Exception("Cancel must restore the exact preview mesh and prior draft");

        Call("BeginPatchPreview");
        Call("ApplyPatchPreview");
        if (layer.Correction(cloth, 100).Max(x => x.z) <= 0)
            throw new Exception("Apply did not commit correction");
        Call("MoveHistory", Field("brushUndo"), Field("brushRedo"));
        if (!layer.Correction(cloth, 100).SequenceEqual(prior))
            throw new Exception("Undo did not restore prior draft");
        window.Release();
        CheckFixAll(body, cloth);
        CheckHeatmap(body, cloth);
        Debug.Log("CLIPPING PREVIEW CANCEL APPLY UNDO PASSED");
    }

    // Fix All lifts every garment out of the body, and one undo takes all of it back.
    private static void CheckFixAll(SkinnedMeshRenderer body, SkinnedMeshRenderer first)
    {
        var second = Create("Second cloth", first.sharedMesh.vertices.Select(x => x + Vector3.right * .3f).ToArray());
        var window = new FitPreview();
        window.Start(body, new[] { first, second }, "Fit");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(FitPreview);
        object Field(string name) => type.GetField(name, flags).GetValue(window);
        void Call(string name, params object[] args) => type.GetMethod(name, flags).Invoke(window, args);
        var pieces = (IList)Field("pieces");
        var layer = (LayerFit)Field("previewFit");
        var prior = new Vector3[3];
        for (int i = 1; i < 3; i++) Call("ApplyDraft", pieces[i], prior);
        Call("FixAllClipping");
        for (int i = 0; i < 1000 && Field("clippingWork") != null; i++) Call("AdvanceClipping");
        float lowest = Mathf.Min(layer.Correction(first, 100).Min(x => x.z), layer.Correction(second, 100).Min(x => x.z));
        if (Field("clippingWork") != null || lowest < .006f || ((IList)Field("crossings")).Count > 0)
            throw new Exception($"Fix All must lift both garments past the body: {lowest * 1000:F1} mm. {Field("status")}");
        Call("MoveHistory", Field("brushUndo"), Field("brushRedo"));
        if (((ICollection)Field("brushUndo")).Count > 0 || !layer.Correction(first, 100).SequenceEqual(prior) ||
            !layer.Correction(second, 100).SequenceEqual(prior))
            throw new Exception("One undo must reverse all of Fix All");
        Call("MoveHistory", Field("brushRedo"), Field("brushUndo"));
        if (((ICollection)Field("brushRedo")).Count > 0 || layer.Correction(first, 100).Max(x => x.z) <= 0 ||
            layer.Correction(second, 100).Max(x => x.z) <= 0)
            throw new Exception("One redo must repeat all of Fix All");
        window.Release();
    }

    // The heatmap marks cloth that clips, stretches or floats, and only that.
    private static void CheckHeatmap(SkinnedMeshRenderer body, SkinnedMeshRenderer cloth)
    {
        var window = new FitPreview();
        window.Start(body, new[] { cloth }, "Fit");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var piece = ((IList)typeof(FitPreview).GetField("pieces", flags).GetValue(window))[1];
        float[] Worst(params Vector3[] motion)
        {
            typeof(FitPreview).GetMethod("ApplyDraft", flags).Invoke(window, new object[] { piece, motion });
            typeof(FitPreview).GetMethod("RefreshHeat", flags).Invoke(window, new[] { piece });
            var heat = ((Array)piece.GetType().GetField("Heat", flags).GetValue(piece)).Cast<object>().ToArray();
            return new[] { "Clipping", "Stretch", "Floating" }
                .Select(name => heat.Max(x => (float)x.GetType().GetField(name, flags).GetValue(x))).ToArray();
        }
        void Expect(string name, float[] heat, int problem)
        {
            for (int i = 0; i < 3; i++)
                if (i == problem ? heat[i] < .5f : heat[i] > .01f)
                    throw new Exception($"Heatmap on {name} cloth: clipping {heat[0]:F2}, stretch {heat[1]:F2}, floating {heat[2]:F2}");
        }
        // The body moves 10 mm forward and the cloth rests 4 mm in front of it.
        var follow = Vector3.forward * .01f;
        Expect("following", Worst(follow, follow, follow), -1);
        Expect("clipping", Worst(Vector3.zero, Vector3.zero, Vector3.zero), 0);
        Expect("stretched", Worst(follow, follow + Vector3.right * .03f, follow + Vector3.up * .03f), 1);
        Expect("floating", Worst(follow * 4, follow * 4, follow * 4), 2);
        window.Release();
    }

    private static SkinnedMeshRenderer Create(string name, Vector3[] positions)
    {
        var renderer = new GameObject(name).AddComponent<SkinnedMeshRenderer>();
        var mesh = new Mesh { vertices = positions, triangles = new[] { 0, 1, 2 },
            bindposes = new[] { Matrix4x4.identity } };
        mesh.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, 3).ToArray();
        mesh.RecalculateNormals();
        renderer.bones = new[] { renderer.transform };
        renderer.sharedMesh = mesh;
        return renderer;
    }
}
