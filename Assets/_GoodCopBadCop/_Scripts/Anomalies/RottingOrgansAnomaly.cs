using UnityEngine;

/// <summary>Localized, scan-only tissue loss. The server seed fixes both organs and lesion sites.</summary>
public sealed class RottingOrgansAnomaly : InternalAnomaly, ISeededAnomaly
{
    public enum Site { None, LeftLung, RightLung, Heart, Liver, Bowel }

    private readonly Vector4[] _lesions = new Vector4[(int)Site.Bowel + 1];
    public Vector4 Lesion(Site site) => _lesions[(int)site];

    public int PickSeed() => Random.Range(1, int.MaxValue);
    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());

    public void ActivateWithSeed(int seed)
    {
        InitializeDisabled();
        base.ActivateAnomaly();
        var random = new System.Random(seed == 0 ? PickSeed() : seed);
        var sites = new[] { Site.LeftLung, Site.RightLung, Site.Heart, Site.Liver, Site.Bowel };
        int count = random.Next(2, 4);
        float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
        for (int i = 0; i < count; i++)
        {
            int pick = random.Next(i, sites.Length);
            Site site = sites[pick];
            sites[pick] = sites[i];

            // The organ meshes use local X/Z for width and height. Keep lesions near the
            // visible tissue in the frontal scan, including the lower part of the heart.
            float x = Range(-.019f, .019f);
            float z = Range(-.025f, .025f);
            float radius = Range(.051f, .068f);
            switch (site)
            {
                case Site.LeftLung:
                case Site.RightLung:
                    z = Range(-.047f, .045f);
                    break;
                case Site.Heart:
                    z = Range(-.035f, -.008f);
                    radius *= .76f;
                    break;
                case Site.Bowel:
                    radius *= 1.2f;
                    break;
            }
            _lesions[(int)site] = new Vector4(x, Range(1, 64), z, radius);
        }
    }

    public override void DeactivateAnomaly() => InitializeDisabled();
    public override void InitializeDisabled() => System.Array.Clear(_lesions, 0, _lesions.Length);
    private void OnDisable() => InitializeDisabled();
}
