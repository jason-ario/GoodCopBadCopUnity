using UnityEngine;

public class EggClusterAnomaly : TorsoScanAnomaly
{
    protected override float Height => 0.37f;

    protected override void Build()
    {
        var amber = new Color(1f, 0.8f, 0.12f);
        var egg = new Vector3(0.068f, 0.094f, 0.068f);
        AddPart(new Vector3(-0.18f, 0.05f, 0.05f), egg, 18f, amber);
        AddPart(new Vector3(-0.10f, 0.06f, 0.06f), egg, -8f, amber);
        AddPart(new Vector3(-0.02f, 0.04f, 0.05f), egg, -25f, amber);
        AddPart(new Vector3(-0.14f, -0.045f, 0.06f), egg, 12f, amber);
        AddPart(new Vector3(-0.06f, -0.055f, 0.05f), egg, -12f, amber);
    }
}
