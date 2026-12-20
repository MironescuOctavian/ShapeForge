using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ShapeForge;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Edit Fit must leave the scene as it found it, and hand edits must survive Restore and Generate.
public static class HandEditsCheck
{
    public static void Run()
    {
        string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "ShapeForgeCheck-" + Guid.NewGuid().ToString("N")));
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var root = new GameObject("Avatar").transform;
        var body = Create("Body", root, folder);
        var cloth = Create("Cloth", root, folder);
        var companion = Create("Companion", root, folder);
        body.sharedMesh.AddBlendShapeFrame("Fit", 100, Enumerable.Repeat(Vector3.back * .01f, 3).ToArray(), null, null);
        companion.sharedMesh.AddBlendShapeFrame("Fit", 100, new Vector3[3], null, null);
        companion.SetBlendShapeWeight(0, 30);
        string scenePath = folder + "/Check.unity";

        // Preview weights are put back for every save and after a session that did not end.
        EditorSceneManager.SaveScene(scene, scenePath);
        PreviewWeights.Track(new[] { (companion, 0) }, 80);
        Check(companion.GetBlendShapeWeight(0) == 80, "the companion follows the preview weight");
        EditorSceneManager.SaveScene(scene, scenePath);
        Check(File.ReadAllText(scenePath).Contains("m_BlendShapeWeights:\n  - 30"), "the scene is saved with the original weight");
        Check(companion.GetBlendShapeWeight(0) == 80, "the preview weight returns after the save");
        var tracked = typeof(PreviewWeights).GetField("tracked", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        tracked.GetType().GetMethod("Clear").Invoke(tracked, null);
        PreviewWeights.RestoreLeftovers();
        Check(companion.GetBlendShapeWeight(0) == 30, "weights left by a session that did not end are restored");
        Check(!File.Exists("Library/ShapeForgePreviewWeights.txt"), "the record is cleared once restored");

        // Hand edits are saved as offsets, kept by Restore and put back by Generate.
        var original = cloth.sharedMesh;
        var fit = new LayerFit(body, new[] { cloth }, "Fit", TransferMethod.Barycentric);
        var automatic = fit.GeneratedMotion(cloth, 100);
        var edited = (Vector3[])automatic.Clone();
        edited[1] += Vector3.up * .005f;
        fit.SetCorrection(cloth, 100, edited);
        GeneratorAssets.Generate(cloth, body, null, fit: fit, shape: "Fit");
        ShapeEdits.Save(fit, cloth, original, "Fit");
        Check(cloth.sharedMesh != original, "the edited shape is saved on a generated mesh");
        string restored = GeneratorAssets.Restore(cloth, GeneratorAssets.GetInfo(cloth.sharedMesh), "Fit");
        Check(cloth.sharedMesh == original && restored.Contains("hand edits are kept"), "restore keeps the hand edits");
        Check(ShapeEdits.Has(cloth.sharedMesh, "Fit"), "the original mesh reports saved hand edits");

        var again = new LayerFit(body, new[] { cloth }, "Fit", TransferMethod.Barycentric);
        Check(ShapeEdits.Apply(again, new[] { cloth }, "Fit").Contains(cloth), "generate finds the hand edits");
        var motion = again.FinalMotion(cloth, 100);
        var fresh = again.GeneratedMotion(cloth, 100);
        Check(Vector3.Distance(motion[1] - fresh[1], Vector3.up * .005f) < 1e-6f && motion[0] == fresh[0] && motion[2] == fresh[2],
            "the hand edit returns on top of the new fit and other points follow it");
        GeneratorAssets.Generate(cloth, body, null, fit: again, shape: "Fit");
        var deltas = ShapeTransfer.ReadSourceDeltas(cloth.sharedMesh, "Fit");
        Check(Vector3.Distance(deltas[1], motion[1]) < 1e-5f, "the regenerated shape carries the hand edit");

        // Edit Fit opens a generated piece from its saved shape and saves the new version in its place.
        var copy = GeneratorAssets.WithoutShape(cloth.sharedMesh, "Fit");
        var reopen = new LayerFit(body, new[] { cloth }, "Fit", TransferMethod.Barycentric,
            withoutShape: new Dictionary<SkinnedMeshRenderer, Mesh> { [cloth] = copy });
        var savedShape = ShapeTransfer.ReadSourceDeltas(cloth.sharedMesh, "Fit");
        var changed = (Vector3[])savedShape.Clone();
        changed[2] += Vector3.right * .004f;
        reopen.SetCorrection(cloth, 100, changed);
        Check(reopen.Build(cloth, out _).blendShapeCount == 1, "the preview of a generated piece has the shape once");
        GeneratorAssets.Replace(cloth, body, null, "Fit", reopen);
        var replaced = ShapeTransfer.ReadSourceDeltas(cloth.sharedMesh, "Fit");
        Check(cloth.sharedMesh.blendShapeCount == 1 && Vector3.Distance(replaced[2], changed[2]) < 1e-5f &&
            Vector3.Distance(replaced[1], savedShape[1]) < 1e-5f, "saving replaces the generated shape with the edited one");
        UnityEngine.Object.DestroyImmediate(copy);

        // Saving without edits clears the record.
        GeneratorAssets.Restore(cloth, GeneratorAssets.GetInfo(cloth.sharedMesh), "Fit");
        var plain = new LayerFit(body, new[] { cloth }, "Fit", TransferMethod.Barycentric);
        ShapeEdits.Save(plain, cloth, original, "Fit");
        Check(!ShapeEdits.Has(cloth.sharedMesh, "Fit"), "saving the automatic fit clears the hand edits");

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        AssetDatabase.DeleteAsset(folder);
        Debug.Log("SHAPEFORGE HAND EDITS CHECKS PASSED");
    }

    private static SkinnedMeshRenderer Create(string name, Transform parent, string folder)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var renderer = go.AddComponent<SkinnedMeshRenderer>();
        var mesh = new Mesh
        {
            vertices = new[] { Vector3.zero, Vector3.right * .1f, Vector3.up * .1f },
            triangles = new[] { 0, 1, 2 },
            bindposes = new[] { Matrix4x4.identity },
            boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, 3).ToArray()
        };
        mesh.RecalculateNormals();
        AssetDatabase.CreateAsset(mesh, $"{folder}/{name}.asset");
        renderer.bones = new[] { go.transform };
        renderer.sharedMesh = mesh;
        return renderer;
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception("Hand edits check failed: " + message);
    }
}
