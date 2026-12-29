using UnityEngine;

// Per-player visual state. The weapon's successful reload RPC owns the clock and count.
internal sealed class ReloadPose
{
    private Transform magazine, emptyMagazine, shell;
    private Transform tankRoot;
    private bool tankMoved;
    private readonly Transform[] tank = new Transform[4];
    private readonly Vector3[] rest = new Vector3[4];
    private static readonly string[] TankParts = {
        "polySurface163_standardSurface3_0", "polySurface164_standardSurface3_0",
        "polySurface188_standardSurface3_0", "polySurface189_standardSurface3_0"
    };

    public void Clear()
    {
        if (magazine) magazine.gameObject.SetActive(false);
        if (emptyMagazine) emptyMagazine.gameObject.SetActive(false);
        if (shell) shell.gameObject.SetActive(false);
        if (!tankMoved) return;
        tankMoved = false;
        if (tankRoot)
            for (int i = 0; i < tank.Length; ++i)
                if (tank[i]) tank[i].localPosition = rest[i];
    }

    private void MoveTank(Transform root, Vector3 offset)
    {
        tankMoved = true;
        if (tankRoot != root)
        {
            tankRoot = root;
            System.Array.Clear(tank, 0, tank.Length);
            foreach (var part in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                int i = System.Array.IndexOf(TankParts, part.name);
                if (i < 0) continue;
                tank[i] = part.transform;
                rest[i] = part.transform.localPosition;
            }
        }
        // The imported model faces -Z. Slide the tank out along its own axis.
        Vector3 travel = root.rotation * new Vector3(-offset.x, offset.y, -offset.z);
        for (int i = 0; i < tank.Length; ++i)
            if (tank[i]) tank[i].localPosition = rest[i] + tank[i].parent.InverseTransformVector(travel);
    }

    private static void Show(ref Transform prop, string path, Transform wrist, Vector3 position, Quaternion rotation)
    {
        if (!prop)
        {
            var prefab = Resources.Load<GameObject>(path);
            if (!prefab) return;
            prop = Object.Instantiate(prefab, wrist, false).transform;
            prop.gameObject.layer = wrist.gameObject.layer;
            prop.localScale = Vector3.one / Mathf.Abs(wrist.lossyScale.x);
        }
        prop.SetPositionAndRotation(position, rotation);
        prop.gameObject.SetActive(true);
    }

    public void Apply(Animator rig, Transform view, PickableObject gun, float t, bool showProps)
    {
        if (!rig || !rig.isActiveAndEnabled || !rig.isHuman || !view) return;
        Transform Bone(HumanBodyBones id) => rig.GetBoneTransform(id);
        var right = Bone(HumanBodyBones.RightHand);
        var left = Bone(HumanBodyBones.LeftHand);
        var shoulder = Bone(HumanBodyBones.RightUpperArm);
        var support = Bone(HumanBodyBones.LeftUpperArm);
        if (!right || !left || !shoulder || !support) return;

        bool pistol = gun is Pistol;
        bool pump = gun is Shotgun;
        int rounds = pump ? ((Shotgun)gun).ReloadShells : 1;
        float seconds = t * (Shotgun.RaiseTime + rounds * Shotgun.ShellTime + Shotgun.RecoverTime);
        float cycle = (seconds - Shotgun.RaiseTime) / Shotgun.ShellTime;
        float phase = cycle - Mathf.Floor(cycle);
        bool feeding = pump && cycle >= 0 && cycle < rounds;
        float Ease(float a, float b, float x) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a, b, x));
        float At(float a, float b) => Ease(a, b, t);
        float lift = pump ? Ease(0, Shotgun.RaiseTime, seconds) * (1 - Ease(rounds, rounds + .82f, cycle))
                          : At(0, .2f) * (1 - At(.79f, 1));
        float reach = pump ? Ease(-.55f, .1f, cycle) * (1 - Ease(rounds - .03f, rounds + .45f, cycle))
                           : At(.035f, .22f) * (1 - At(.77f, .95f));
        float seat = feeding ? Ease(.55f,.72f,phase) * (1 - Ease(.72f,.93f,phase))
                             : pump ? 0 : At(.63f,.72f) * (1 - At(.72f,.8f));
        float rack = pistol && ((Pistol)gun).ReloadFromEmpty ? At(.79f,.85f) * (1 - At(.85f,.89f)) : 0;
        Vector3 up = view.up, side = view.right, forward = view.forward;
        Vector3 shift = pistol ? new Vector3(-.035f,.225f,-.115f)
            : pump ? new Vector3(.14f,.075f,.175f) : new Vector3(-.05f,.21f,.08f);
        Vector3 raised = right.position + view.rotation * (lift * shift)
            + up * (.018f * seat - .028f * Mathf.Sin(lift * Mathf.PI)) - forward * (.032f * rack);
        Quaternion cant = Quaternion.AngleAxis((pistol ? -32f : pump ? -51f : -14f) * lift, up)
                        * Quaternion.AngleAxis((pistol ? -25f : pump ? -82f : 5f) * lift, forward)
                        * Quaternion.AngleAxis(-8f * lift + 5f * rack, side);
        Quaternion grip = cant * right.rotation;
        PlayerAnimationController.SolveTwoBoneIK(shoulder, Bone(HumanBodyBones.RightLowerArm), right,
            raised, shoulder.position + side * (pump ? .65f : .32f) - up * .49f + forward * (pump ? .19f : 0f), lift);
        right.rotation = grip;

        Quaternion frame = cant * view.rotation;
        Vector3 Point(Vector3 offset) => right.position + frame * offset;
        float close = At(.14f,.23f) * (1 - At(.7f,.8f));
        if (pump)
            close = feeding ? 1 - .32f * (Ease(.53f,.78f,phase) - Ease(.9f,1,phase)) : .68f;
        Vector3 grasp;
        Quaternion palm;
        if (pump)
        {
            // Present the crimp first, press the brass end past the loading gate, then withdraw.
            float present = Ease(.02f,.43f,phase);
            float press = Ease(.43f,.76f,phase);
            float outOfView = feeding ? 1 - present + Ease(.77f,1,phase) : 1;
            Vector3 port = new Vector3(-.08f,-.045f,.305f);
            Vector3 start = Point(port + new Vector3(0,-.125f,-.165f));
            Vector3 end = Point(port + new Vector3(0,.045f,.04f));
            Vector3 basePos = Vector3.Lerp(Vector3.Lerp(start,end,press),
                right.position - up * .54f - side * .39f, outOfView);
            Quaternion axis = frame * Quaternion.Euler(72 + press * 18,0,0);
            if (showProps && feeding && phase < .77f)
                Show(ref shell, "Reload/Shell", right, basePos, axis);
            grasp = basePos + axis * Vector3.up * (.024f * (1 - press)) - up * (.031f * press);
            palm = view.rotation * Quaternion.Euler(-55, -48, -72);
        }
        else
        {
            // Change from the spent part to its replacement below the frame.
            float extract = At(.23f,.36f) * (1 - At(.58f,.72f));
            float away = At(.355f,.47f) * (1 - At(.49f,.6f));
            if (pistol)
            {
                Quaternion axis = frame * Quaternion.Euler(12,0,0);
                Vector3 top = Point(new Vector3(-.035f,.078f,.151f))
                    - axis * Vector3.up * (.22f * extract) - (side * Mathf.Lerp(.18f,.26f,At(.42f,.54f)) + up * .36f) * away;
                if (showProps && t > .22f && t < .73f)
                {
                    if (t < .48f && ((Pistol)gun).ReloadFromEmpty)
                        Show(ref emptyMagazine, "Reload/EmptyMagazine", right, top, axis);
                    else
                        Show(ref magazine, "Reload/Magazine", right, top, axis);
                }
                float slide = ((Pistol)gun).ReloadFromEmpty ? At(.715f,.8f) : 0;
                close += slide * (1 - At(.84f,.93f));
                grasp = Vector3.Lerp(top - axis * Vector3.up * .16f,
                    Point(new Vector3(-.065f,.136f,.195f - rack * .085f)), slide);
                palm = view.rotation * Quaternion.Euler(51 - 35 * slide,0,-55 - 18 * slide);
            }
            else
            {
                Vector3 travel = new Vector3(-.38f, .02f, .015f) * extract
                    + Quaternion.Inverse(frame) * (-up * .81f - side * .03f + forward * .06f) * away;
                if (showProps && extract > 0) MoveTank(gun.transform, travel);
                grasp = Point(new Vector3(-.23f,.033f,.17f) + travel);
                palm = view.rotation * Quaternion.Euler(-55,-50,-68 + 34 * extract);
            }
        }
        var elbow = Bone(HumanBodyBones.LeftLowerArm);
        Vector3 hint = support.position - side * .32f - up * .56f;
        Vector3 cradle = new Vector3(0,.151f,pump ? .036f : pistol ? .044f : .068f);
        Quaternion original = left.rotation;
        Quaternion shoulderStart = support.localRotation, elbowStart = elbow.localRotation;
        // Keep the knuckles on the part while steering the palm along the forearm.
        for (int pass = 0; pass < 2; ++pass)
        {
            PlayerAnimationController.SolveTwoBoneIK(support, elbow, left,
                grasp - palm * cradle, hint, 1f);
            Vector3 forearm = left.position - elbow.position;
            Quaternion straighten = Quaternion.FromToRotation(palm * Vector3.up, forearm);
            palm = Quaternion.Slerp(Quaternion.identity, straighten, .42f) * palm;
        }
        support.localRotation = shoulderStart;
        elbow.localRotation = elbowStart;
        PlayerAnimationController.SolveTwoBoneIK(support, elbow, left,
            grasp - palm * cradle, hint, reach);
        left.rotation = Quaternion.Slerp(original, palm, reach);
        // Roll the cuff with the hand without moving the weapon or the fingertips.
        static void AlignCuff(Transform hand, Transform forearm, float weight)
        {
            Quaternion hold = hand.rotation;
            Quaternion sleeve = Quaternion.FromToRotation(hand.up, forearm.up) * hold;
            forearm.rotation = Quaternion.Slerp(forearm.rotation, sleeve, weight);
            hand.rotation = hold;
        }
        AlignCuff(left, elbow, reach);
        AlignCuff(right, Bone(HumanBodyBones.RightLowerArm), lift);
        // Wrap at the knuckles first and leave the thumb on the opposite side.
        void Curl(HumanBodyBones id, Vector3 angles)
        {
            var joint = Bone(id);
            if (joint) joint.localRotation = Quaternion.Slerp(joint.localRotation, Quaternion.Euler(angles), reach);
        }
        for (int digit = 0; digit < 4; ++digit)
        {
            int first = (int)HumanBodyBones.LeftIndexProximal + digit * 3;
            float bend = Mathf.Clamp01(close + .05f * (digit - 1));
            float knuckle = Mathf.Lerp(14f, pump ? 47f : pistol ? 39f : 19f, bend) + digit * 3;
            Curl((HumanBodyBones)first, new Vector3(knuckle,0,(digit - 1.5f) * 2));
            Curl((HumanBodyBones)(first+1), new Vector3(Mathf.Lerp(23f,pump ? 64f : pistol ? 60f : 40f,bend),0,0));
            Curl((HumanBodyBones)(first+2), new Vector3(Mathf.Lerp(14f,32f,bend),0,0));
        }
        Curl(HumanBodyBones.LeftThumbProximal, new Vector3(36 + 13 * close,-34,-52));
        Curl(HumanBodyBones.LeftThumbIntermediate, new Vector3(0,0,22 + 20 * close));
        Curl(HumanBodyBones.LeftThumbDistal, new Vector3(0,0,13 + 16 * close));
    }
}
