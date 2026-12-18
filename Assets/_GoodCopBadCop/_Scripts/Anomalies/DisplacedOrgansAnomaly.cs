using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

/// <summary>The layout number is the network seed. Zero is reserved for a healthy scan.</summary>
public sealed class DisplacedOrgansAnomaly : InternalAnomaly, ISeededAnomaly
{
    public enum Layout { Healthy, LowHeart, LowLungs, Inverted, Swapped, Crowded, Scattered, Rotated, Sunken }

    public Layout Arrangement { get; private set; }

    public int PickSeed() => Random.Range(1, (int)Layout.Sunken + 1);
    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());

    public void ActivateWithSeed(int seed)
    {
        base.ActivateAnomaly();
        Arrangement = seed >= 1 && seed <= (int)Layout.Sunken ? (Layout)seed : Layout.LowHeart;
    }

    public override void InitializeDisabled() => Arrangement = Layout.Healthy;
    public override void DeactivateAnomaly() => InitializeDisabled();
    private void OnDisable() => InitializeDisabled();

    // Work in the anatomy asset's rest space, before the per-resident fit. Heights are
    // metres above the hips. Lowered organs follow their new joint during gestures.
    public static void Reposition(Layout layout, ref XRayAnatomy.Part part, Vector3 hips)
    {
        string name = part.Mesh.name;
        if (name is "brain" or "glands" or "bladder") return;

        if (name == "ureter" && layout != Layout.Crowded) return;
        bool lung = name is "l_lung" or "r_lung";
        bool heart = name == "heart";
        bool bowel = name is "small_intestine001" or "colon_0-480";
        bool liver = name is "liver" or "gallbladder";
        // The stomach and trachea meshes include tubes extending into the neck.
        bool tube = name is "stomach" or "trachea";
        Vector3 center = part.Model.MultiplyPoint3x4(part.Mesh.bounds.center);
        var pivot = hips + new Vector3(0, .25f, .045f);
        Matrix4x4 change;

        Matrix4x4 Place(Vector3 from, Vector3 to, float angle, Vector3 scale) =>
            Matrix4x4.TRS(to, Quaternion.AngleAxis(angle, Vector3.forward), scale)
            * Matrix4x4.Translate(-from);

        switch (layout)
        {
            case Layout.LowHeart:
                if (!heart) return;
                change = Place(center, hips + new Vector3(.015f, .10f, .115f), -30, Vector3.one * .88f);
                part.Joint = Bone.Spine;
                break;
            case Layout.LowLungs:
                if (!lung) return;
                change = Place(center, hips + new Vector3(Mathf.Sign(center.x) * .07f, .12f, .07f),
                    180, new Vector3(.72f, .76f, .72f));
                part.Joint = Bone.Spine;
                break;
            case Layout.Inverted:
                change = Place(pivot, pivot - Vector3.up * .058f, 180, new Vector3(.78f, .84f, .84f));
                part.Joint = Bone.Spine;
                break;
            case Layout.Swapped:
                if (heart)
                    change = Place(center, hips + new Vector3(.04f, .23f, .10f), 65, Vector3.one * .76f);
                else if (liver)
                    change = Place(hips + new Vector3(.027f, .24f, .058f),
                        hips + new Vector3(0, .38f, .10f), 90, Vector3.one * .77f);
                else return;
                part.Joint = Bone.Chest;
                break;
            case Layout.Crowded:
                change = Place(pivot, pivot + Vector3.right * .062f, 0, new Vector3(.48f, .92f, .9f));
                break;
            case Layout.Scattered:
                if (tube) return;
                if (lung)
                {
                    float side = Mathf.Sign(center.x);
                    change = Place(center, hips + new Vector3(side * .068f, side > 0 ? .10f : .33f, .064f),
                        side * 150, Vector3.one * .68f);
                }
                else if (heart)
                    change = Place(center, hips + new Vector3(-.045f, .085f, .10f), 90, Vector3.one * .74f);
                else if (bowel)
                    change = Place(hips + Vector3.up * .09f, hips + new Vector3(.035f, .39f, .03f),
                        -18, Vector3.one * .56f);
                else return;
                part.Joint = Bone.Spine;
                break;
            case Layout.Rotated:
                if (!lung && !heart) return;
                change = Place(hips + Vector3.up * .37f, hips + Vector3.up * .37f, 90,
                    new Vector3(.85f, .75f, .88f));
                part.Joint = Bone.Chest;
                break;
            case Layout.Sunken:
                if (name != "r_lung") return;
                change = Place(center, hips + new Vector3(.062f, .112f, .115f), 0, Vector3.one * .78f);
                part.Joint = Bone.Spine;
                break;
            default:
                return;
        }
        part.Model = change * part.Model;
    }
}
