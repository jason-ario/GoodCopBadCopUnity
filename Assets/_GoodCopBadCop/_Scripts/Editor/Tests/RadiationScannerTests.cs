using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class RadiationScannerTests
{
    [Test]
    public void HandheldNeedleDistinguishesBackgroundNormalAndElevatedReadings()
    {
        const string path = "Assets/_GoodCopBadCop/_Prefabs/Equipment/Pickups/Radiation Scanner.prefab";
        var scanner = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<RadiationScanner>();
        Assert.NotNull(scanner.GetComponent<InternalBattery>());
        var reference = new SerializedObject(scanner).FindProperty("geigerNeedle");
        var needle = Object.Instantiate((GeigerNeedle)reference.objectReferenceValue);
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(GeigerNeedle).GetMethod("Start", flags).Invoke(needle, null);
            var step = typeof(GeigerNeedle).GetMethod("Advance", flags);
            needle.twitchAmount = 0;
            float Read(float value)
            {
                needle.SetRadiationValue(value);
                for (int i = 0; i < 60; i++) step.Invoke(needle, new object[] { 1f / 60f });
                // Euler angles above 90 degrees can decompose onto the other axes.
                return Quaternion.Angle(Quaternion.Euler(0, needle.lockedY, needle.lockedZ), needle.transform.localRotation);
            }

            float background = Read(5);
            Assert.That(Read(10), Is.InRange(background + 4f, needle.normalMaxX));
            Assert.That(Read(85), Is.InRange(needle.suspiciousMinX, needle.suspiciousMaxX));
            Assert.That(Read(125), Is.InRange(needle.infectedMinX, needle.infectedMaxX));
            Assert.That(Read(5), Is.EqualTo(background).Within(.1f));
        }
        finally { Object.DestroyImmediate(needle.gameObject); }
    }
}
