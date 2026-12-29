using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class SplitJawTests
{
    private const string Root = "Assets/_GoodCopBadCop/";

    [TestCase("Tengiz Kakulia")]
    [TestCase("Sandro")]
    [TestCase("Lasha")]
    [TestCase("Nini")]
    [TestCase("Chichiko")]
    public void AuthoredJawSplitsTheSkinAndRestoresTheRig(string resident)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "_Prefabs/Characters/NPCs/Suspect_" + resident + ".prefab");
        var subject = Object.Instantiate(prefab);
        var sample = new Mesh();
        try
        {
            var controller = subject.GetComponentInChildren<AnomalyController>();
            var jaw = controller.GetAllAnomaliesDebug().OfType<SplitJawAnomaly>().Single();
            var face = (SkinnedMeshRenderer)new SerializedObject(jaw).FindProperty("_face").objectReferenceValue;
            var original = face.sharedMesh;
            var material = face.sharedMaterial;
            var bounds = face.localBounds;
            Assert.IsTrue(face.enabled && face.gameObject.activeInHierarchy);
            jaw.ActivateWithSeed(721);
            var split = face.sharedMesh;
            Assert.AreNotSame(original, split);
            Assert.AreEqual(2, split.subMeshCount);
            Assert.AreEqual(original.GetIndexCount(0), split.GetIndexCount(0));
            Assert.AreEqual(original.bindposeCount, split.bindposeCount);
            Assert.AreEqual("Open", split.GetBlendShapeName(0));
            Assert.AreEqual("Asymmetry", split.GetBlendShapeName(1));
            Assert.AreSame(material, face.sharedMaterial);
            Assert.IsFalse(ShaderUtil.ShaderHasError(face.sharedMaterials[1].shader));
            face.SetBlendShapeWeight(0, 0);
            face.SetBlendShapeWeight(1, 0);
            face.BakeMesh(sample, true);
            var closed = sample.vertices;
            face.SetBlendShapeWeight(0, 100);
            face.BakeMesh(sample, true);
            var open = sample.vertices;
            var skin = sample.GetTriangles(0).Distinct().ToArray();
            Assert.That(skin.Length, Is.GreaterThan(original.vertexCount));
            Assert.That(skin.Count(i => face.transform.TransformVector(open[i] - closed[i]).magnitude > .025f), Is.GreaterThan(6));
            Assert.That(open.All(p => float.IsFinite(p.sqrMagnitude)));
            jaw.ActivateWithSeed(721);
            Assert.AreEqual(2, face.sharedMaterials.Length);
            jaw.InitializeDisabled();
            Assert.AreSame(original, face.sharedMesh);
            Assert.AreEqual(1, face.sharedMaterials.Length);
            Assert.AreSame(material, face.sharedMaterial);
            Assert.AreEqual(bounds, face.localBounds);
        }
        finally
        {
            Object.DestroyImmediate(sample);
            Object.DestroyImmediate(subject);
        }
    }

    [TestCase("Tengiz Kakulia")]
    [TestCase("Sandro")]
    [TestCase("Nini")]
    [TestCase("Chichiko")]
    [TestCase("Lasha")]
    public void FaceMaterialAndOtherEffectsSurviveBothOrders(string resident)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "_Prefabs/Characters/NPCs/Suspect_" + resident + ".prefab");
        var subject = Object.Instantiate(prefab);
        Material copy = null;
        try
        {
            var jaw = subject.GetComponentInChildren<SplitJawAnomaly>();
            var eyes = subject.GetComponentInChildren<BlackEyesAnomaly>();
            var face = (SkinnedMeshRenderer)new SerializedObject(eyes).FindProperty("headRenderer").objectReferenceValue;
            Assert.AreSame(face, new SerializedObject(jaw).FindProperty("_face").objectReferenceValue);
            copy = new Material(face.sharedMaterial);
            face.sharedMaterial = copy;
            Assert.IsNotNull(copy.GetTexture("_EyeMaskMap"));
            copy.EnableKeyword("TCP2_BLACK_EYES");
            var props = new MaterialPropertyBlock();
            props.SetFloat("_BlackEyesStrength", 1f);
            props.SetFloat("_LesionStrength", .82f);
            props.SetInteger("_UVLightCount", 1);
            face.SetPropertyBlock(props);
            jaw.ActivateWithSeed(13);
            Assert.AreSame(copy, face.sharedMaterial);
            face.GetPropertyBlock(props);
            Assert.AreEqual(1f, props.GetFloat("_BlackEyesStrength"));
            Assert.IsTrue(copy.IsKeywordEnabled("TCP2_BLACK_EYES"));
            // A shader change made after the split should survive restoring the original skin.
            props.SetFloat("_BlackEyesStrength", .6f);
            face.SetPropertyBlock(props);
            jaw.DeactivateAnomaly();
            face.GetPropertyBlock(props);
            Assert.AreSame(copy, face.sharedMaterial);
            Assert.AreEqual(.6f, props.GetFloat("_BlackEyesStrength"));
            Assert.AreEqual(.82f, props.GetFloat("_LesionStrength"));
            Assert.AreEqual(1, props.GetInteger("_UVLightCount"));
        }
        finally
        {
            Object.DestroyImmediate(subject);
            if (copy) Object.DestroyImmediate(copy);
        }
    }

    [Test]
    public void PhysicalUnlockHasGuideAndExamEntry()
    {
        const string key = nameof(SplitJawAnomaly);
        var rules = AssetDatabase.LoadAssetAtPath<AnomalyUnlockProgressionSO>(Root + "_Data/AnomalyUnlockProgression.asset");
        var physical = rules.AllCategories.Single(x => x.CategoryName == "Physical");
        Assert.That(physical.AnomalyTypeNames.Count(name => name == key), Is.EqualTo(1));
        var guide = AssetDatabase.LoadAssetAtPath<GuidebookDatabase>(Root + "_Data/GuidebookDatabase.asset");
        var entry = guide.Entries.Single(row => row.AnomalyTypeName == key);
        Assert.AreEqual(AnomalyCategory.Mutations, GuidebookDatabase.GetCategory(entry));
        Assert.AreEqual(AnomalyDisplayNames.Get(key), entry.DisplayName);
        Assert.IsNotNull(entry.Illustration);
        Assert.IsNotEmpty(entry.HowToDetect);
    }

    [Test]
    public void SnapshotRestoresJawAndCheekTogetherThenClearsBoth()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "_Prefabs/Characters/NPCs/Suspect_Sandro.prefab");
        var host = Object.Instantiate(prefab);
        var remote = Object.Instantiate(prefab);
        try
        {
            var source = host.GetComponentInChildren<AnomalyController>();
            var client = remote.GetComponentInChildren<AnomalyController>();
            var types = new[] {nameof(SplitJawAnomaly), nameof(SubdermalWormAnomaly)};
            foreach (var type in types)
                source.DebugToggleAnomaly(source.GetAllAnomaliesDebug().Single(a => a && a.GetType().Name == type));
            source.BuildSnapshot(out var active, out var disabled, out var tentacles, out var counts,
                out var indices, out var tumors, out var tc, out var ti, out var ids, out var seeds);
            Assert.AreEqual(2, seeds.Length);
            client.ApplySnapshot(active, disabled, tentacles, counts, indices, tumors, tc, ti, ids, seeds);
            CollectionAssert.AreEquivalent(types, client.activeAnomalies.Select(x => x.GetType().Name));
            Assert.AreEqual(2, ids.Length);
            CollectionAssert.AreEquivalent(active, ids);
            var face = remote.GetComponentsInChildren<SkinnedMeshRenderer>().Single(s =>
                s.sharedMesh && s.sharedMesh.name == "Sandro Split Jaw");
            var head = face.GetComponentInParent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var tube = remote.GetComponentsInChildren<XRayInternalPart>().First(s => s.Kind == XRayInternalPart.PartKind.Parasite);
            Assert.IsTrue(tube.name.EndsWith(head.name));
            var mesh = tube.GetComponent<MeshFilter>().sharedMesh;
            Assert.Less(Vector3.Distance(head.position, tube.transform.TransformPoint(mesh.bounds.center)), .3f);
            foreach (var a in client.activeAnomalies) a.InitializeDisabled();
            Assert.AreEqual(1, face.sharedMaterials.Length);
            Assert.IsFalse(tube.gameObject.activeSelf);
        }
        finally
        {
            Object.DestroyImmediate(remote);
            Object.DestroyImmediate(host);
        }
    }
}
