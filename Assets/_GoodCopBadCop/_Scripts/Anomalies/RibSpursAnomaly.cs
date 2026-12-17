using UnityEngine;

public class RibSpursAnomaly : TorsoScanAnomaly
{
    protected override float Height => 0.68f;

    protected override void Build()
    {
        var rose = new Color(1f, 0.16f, 0.48f);
        for (int i = -1; i <= 1; i++)
        {
            var origin = new Vector3(0.21f, 0.1f * i, 0.08f);
            float angle = 24f + i * 8f;
            var inward = Quaternion.Euler(0f, 0f, angle) * Vector3.left;
            AddPart(origin, new Vector3(0.08f, 0.058f, 0.05f), angle, rose);
            AddPart(origin + inward * 0.085f, new Vector3(0.19f, 0.027f, 0.027f), angle, rose);
        }
    }
}
