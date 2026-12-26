using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class SubdermalWormTests
{
    [TestCase(0f, 0f)]
    [TestCase(-0.4f, -0.37f)]
    [TestCase(0.6f, 0.2f)]
    public void ScanProjectsThroughMovingScreen(float dx, float dy)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_GoodCopBadCop/_Prefabs/X Ray Machine.prefab");
        var machine = Object.Instantiate(prefab);
        try
        {
            var feed = machine.GetComponentInChildren<XRayCamera>(true);
            var eye = machine.transform.Find("X Ray Camera");
            var panel = feed.transform.parent.Find("Screen");
            machine.SetActive(true);
            feed.gameObject.SetActive(true);
            feed.transform.parent.localPosition += new Vector3(dx, dy, 0);
            feed.AlignToScreen(eye);
            var camera = feed.GetComponent<Camera>();
            foreach (float x in new[] { -0.5f, 0.5f })
            foreach (float y in new[] { -0.5f, 0.5f })
            {
                var corner = panel.TransformPoint(new Vector3(x, y, -0.5f));
                var point = eye.position + (corner - eye.position) * 1.5f;
                var uv = camera.WorldToViewportPoint(point);
                Assert.That(uv.x, Is.EqualTo(x + 0.5f).Within(0.001f));
                Assert.That(uv.y, Is.EqualTo(y + 0.5f).Within(0.001f));
            }
        }
        finally { Object.DestroyImmediate(machine); }
    }

    [Test]
    public void SeededScanStartsExtendedAndReusesOnlyActiveWorms()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/_GoodCopBadCop/_Prefabs/Characters/NPCs/Suspect_Chichiko.prefab");
        var resident = Object.Instantiate(prefab);
        try
        {
            var anomaly = resident.GetComponentInChildren<SubdermalWormAnomaly>(true);
            XRayInternalPart[] Scan() => resident.GetComponentsInChildren<XRayInternalPart>()
                .Where(p => p.Kind == XRayInternalPart.PartKind.Parasite).ToArray();

            anomaly.ActivateWithSeed(710);
            var pair = Scan();
            Assert.That(pair.Length, Is.EqualTo(2));
            var names = pair.Select(p => p.name).ToArray();
            foreach (var part in pair)
            {
                var mesh = part.GetComponent<MeshFilter>().sharedMesh;
                Assert.Greater(mesh.bounds.size.magnitude, 0.06f);
                Assert.Greater(part.Color.r, part.Color.g);
                Assert.Greater(part.Color.g, part.Color.b);
            }
            anomaly.ActivateWithSeed(1);
            Assert.That(Scan().Length, Is.EqualTo(1));
            anomaly.ActivateWithSeed(710);
            CollectionAssert.AreEqual(names, Scan().Select(p => p.name).ToArray());
            anomaly.InitializeDisabled();
            Assert.That(Scan(), Is.Empty);
        }
        finally
        {
            Object.DestroyImmediate(resident);
        }
    }
}
