using GoodCopBadCop.Ambient;
using UnityEngine;

// Like LampDayVillager, this is attached locally when the replicated actor becomes available.
[DefaultExecutionOrder(950)]
public sealed class LampDayWitness : MonoBehaviour, ISuspectTalkOverride
{
    private LampDayEvent _event;
    private SuspectCharacter _actor;
    private Animator _rig;
    private SkinnedMeshRenderer _mask;
    private Mesh _shell;
    private Transform _removed;
    private readonly EscortCuffs _cuffs = new();
    private bool _uncovered;
    private float _rise;
    private Transform _closeUp;
    private Transform _growth;
    private bool _growthPlaced;

    internal bool Examining => _event && _event.Stage == LampDayEvent.Trial.Examine;
    internal bool Leading => _event && _event.EscortingWitness;
    internal bool CanCuff(PickableObject item) => Examining && item && QuarantineWard.Instance &&
        item.ItemData == QuarantineWard.Instance.handcuffs;

    internal void Bind(LampDayEvent owner, SuspectCharacter actor)
    {
        _event = owner;
        _actor = actor;
        _rig = actor.animator;
        _rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        if (owner.Decision == LampDayEvent.Verdict.Death && owner.DecisionAge > 1)
            _rig.SetTrigger("Die");
        var fever = actor.GetComponentInChildren<HighTemperatureAnomaly>(true);
        if (fever) fever.SetReading(49.5f);
        var camera = ScriptedDialogueRunner.Instance?.GetRegisteredCamera("Lamp Day - Face");
        if (camera) _closeUp = camera.transform;
        foreach (var part in actor.GetComponentsInChildren<MeshRenderer>(true))
            if (part.name == "Tumor 1") { _growth = part.transform; break; }
        foreach (var r in actor.GetComponentsInChildren<SkinnedMeshRenderer>())
            if (r.name == "Cube.003" || r.name == "Cube.001") { _mask = r; break; }
    }

    public bool TryHandleTalk(SuspectCharacter character)
    {
        if (Examining || Leading) _event.InteractWitness();
        return true;
    }

    internal void Arrest(PickableObject cuffs) => _event.InteractWitness(cuffs);

    private void Update()
    {
        if (!_event || !_actor) return;
        _actor.SetDialogueInteractionDisabled(!Examining && !Leading);
        if (_uncovered && _actor.IsInfected) _actor.radiationAmount = 110;
    }

    private Transform Bone(HumanBodyBones bone) => _rig.GetBoneTransform(bone);
    private static float Ease(float t) => Mathf.SmoothStep(0, 1, Mathf.Clamp01(t));

    private void LateUpdate()
    {
        if (!_actor || !_event || !_event.IsSpawned || !_rig || !_rig.isHuman || !_rig.isActiveAndEnabled) return;
        var stage = _event.Stage;
        if (stage == LampDayEvent.Trial.None && _event.Decision == LampDayEvent.Verdict.None ||
            stage is LampDayEvent.Trial.Approach or LampDayEvent.Trial.Waiting or LampDayEvent.Trial.Address) return;

        float time = _event.RevealAge;
        bool dead = _event.Decision == LampDayEvent.Verdict.Death;
        bool stand = stage is LampDayEvent.Trial.Leaving or LampDayEvent.Trial.None;
        _rise = Mathf.MoveTowards(_rise, stand ? 1 : 0, Time.deltaTime * 1.35f);
        float weight = (1 - Ease(_rise)) * (dead ? 1 - Ease(_event.DecisionAge / .36f) : 1);
        if (time >= 1.64f && !_uncovered) RemoveMask();
        if (weight > .001f && time > 0)
        {
            var hips = Bone(HumanBodyBones.Hips);
            var head = Bone(HumanBodyBones.Head);
            float height = Mathf.Clamp(hips.position.y - transform.position.y, .85f, 1.55f);
            float bend = Ease((time - .12f) / 1.05f) * weight;
            float lean = Mathf.Sin(Mathf.PI * Ease(time / 1.35f)) * weight;
            var f = transform.forward;
            var r = transform.right;
            hips.position -= height * (Vector3.up * .535f + f * .025f) * bend;
            hips.Rotate(r, lean * 17, Space.World);
            Leg(true, bend, height);
            Leg(false, bend, height);
            head.Rotate(r, (10 + 3 * Mathf.Sin(time * 2.1f)) * bend + lean * 15 - Ease((time - 2) / .75f) * 16 * weight, Space.World);
            if (_closeUp && !stand)
            {
                var focus = head.position + Vector3.up * .06f;
                _closeUp.rotation = Quaternion.LookRotation(focus - _closeUp.position);
            }
            if (_growth && !_growthPlaced && time > 1.72f)
            {
                // This hood has no eye or vein mask. Use its authored cranial growth
                // on every peer even when the anomaly's random subset favours the torso.
                _growth.SetParent(head, true);
                _growth.gameObject.SetActive(true);
                var tumour = _growth.GetComponent<MeshRenderer>();
                _growth.position += head.position + head.forward * .145f - head.right * .088f + head.up * .093f - tumour.bounds.center;
                _growthPlaced = true;
            }
            var hand = Bone(HumanBodyBones.RightHand);
            float reach = Ease((time - .85f) / .72f) * weight;
            float pull = Ease((time - 1.64f) / .49f);
            float lower = Ease((time - 2.04f) / .86f);
            var face = head.position + f * (.22f + .25f * pull) + r * (.105f + .15f * pull) + Vector3.up * .08f;
            var rest = hips.position + r * .38f + f * .26f - Vector3.up * .18f;
            SuspectController.Reach(hand, Vector3.Lerp(hand.position, Vector3.Lerp(face, rest, lower), reach), r * .7f - Vector3.up, reach);
            var left = Bone(HumanBodyBones.LeftHand);
            SuspectController.Reach(left, Vector3.Lerp(left.position, hips.position + f * .48f - r * .2f, bend), -r - Vector3.up, bend);
            if (_removed)
            {
                _removed.position = hand.position + f * .065f - r * .055f;
                _removed.rotation = transform.rotation * Quaternion.Euler(45 * lower, 32 * lower, -25 * lower);
                if (dead || stand || _event.Decision == LampDayEvent.Verdict.Custody) DropMask();
            }
        }
        if (_event.Decision == LampDayEvent.Verdict.Custody && QuarantineWard.Instance)
            _cuffs.Apply(_rig, transform, 1);
    }

    private void Leg(bool left, float weight, float height)
    {
        var upper = Bone(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        var knee = Bone(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        var foot = Bone(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
        var target = transform.TransformPoint(new Vector3(left ? -.135f : .135f, .087f, left ? -.47f : -.51f) * (height / transform.lossyScale.y));
        var rotation = foot.rotation;
        PlayerAnimationController.SolveTwoBoneIK(upper, knee, foot, target,
            upper.position + transform.forward + (left ? -.15f : .15f) * transform.right, weight);
        foot.rotation = Quaternion.AngleAxis(42 * weight, transform.right) * rotation;
    }

    private void RemoveMask()
    {
        _uncovered = true;
        if (!_mask) return;
        _mask.enabled = false;
        if (_event.RevealAge > 3.2f) return;
        _shell = new Mesh();
        _mask.BakeMesh(_shell);
        _removed = new GameObject("Bell ringer's mask").transform;
        // BakeMesh retains the rig origin. Pivot around the actual mask so it
        // turns in the palm rather than orbiting the character's feet.
        var vertices = _shell.vertices;
        _shell.RecalculateBounds();
        var centre = _shell.bounds.center;
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = Quaternion.Inverse(transform.rotation) * _mask.transform.TransformDirection(vertices[i] - centre);
        _shell.vertices = vertices;
        _shell.RecalculateBounds();
        // The male and female rigs have different import scales. Fit the prop
        // to its skinned height before creating its physics shape.
        _removed.localScale = Vector3.one * (.31f / Mathf.Max(.001f, _shell.bounds.size.y));
        _shell.RecalculateNormals();
        _shell.RecalculateTangents();
        _removed.gameObject.AddComponent<MeshFilter>().sharedMesh = _shell;
        _removed.gameObject.AddComponent<MeshRenderer>().sharedMaterials = _mask.sharedMaterials;
    }

    private void DropMask()
    {
        var shell = _removed;
        _removed = null;
        var body = shell.gameObject.AddComponent<Rigidbody>();
        var box = shell.gameObject.AddComponent<BoxCollider>();
        box.center = _shell.bounds.center;
        box.size = _shell.bounds.size;
        shell.gameObject.layer = LayerMask.NameToLayer("Ignore Raycast");
        body.mass = .2f;
        Destroy(shell.gameObject, 4);
    }

    private void OnDestroy()
    {
        if (_removed) Destroy(_removed.gameObject);
        if (_shell) Destroy(_shell);
    }
}
