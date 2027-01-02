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
    private Vector3 _maskContact;
    private Quaternion _maskRotation;
    private readonly EscortCuffs _cuffs = new();
    private bool _uncovered;
    private float _rise;
    private Transform _portrait, _closeUp;
    private Vector3 _focus;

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
        int twitch = _rig.GetLayerIndex("Twitching Layer");
        if (twitch >= 0) _rig.SetLayerWeight(twitch, owner.Decision == LampDayEvent.Verdict.Death ? 0f : .16f);
        if (owner.Decision == LampDayEvent.Verdict.Death && owner.DecisionAge > 1)
            actor.RestoreFallenVillager();
        var fever = actor.GetComponentInChildren<HighTemperatureAnomaly>(true);
        if (fever) fever.SetReading(49.5f);
        var runner = ScriptedDialogueRunner.Instance;
        if (runner)
        {
            _portrait = runner.GetRegisteredCamera("Lamp Day - Witness")?.transform;
            _closeUp = runner.GetRegisteredCamera("Lamp Day - Face")?.transform;
        }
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

    // Keep the masked face in the upper third, then follow the actual kneel.
    // Both shots stay on the same side of the aisle as the mask comes off.
    private void FrameWitness(Vector3 target, float reveal = -1)
    {
        _focus = _focus == Vector3.zero ? target : Vector3.Lerp(_focus, target, 1 - Mathf.Exp(-12f * Time.deltaTime));
        var head = _focus;
        if (_portrait)
        {
            float push = Ease((reveal - .38f) / 2.46f);
            var lens = reveal < 0
                ? transform.position + new Vector3(-.84f, 0, -2.28f)
                : head + Vector3.back * Mathf.Lerp(2.48f, 2.04f, push);
            lens.y = head.y - .24f;
            var aim = head - Vector3.up * Mathf.Lerp(.31f, .12f, push);
            _portrait.SetPositionAndRotation(lens, Quaternion.LookRotation(aim - lens));
        }
        if (_closeUp)
        {
            var lens = transform.position + new Vector3(-.28f, 0, -1.96f);
            lens.y = head.y - .16f;
            _closeUp.SetPositionAndRotation(lens, Quaternion.LookRotation(head - Vector3.up * .04f - lens));
        }
    }

    private void LateUpdate()
    {
        if (!_actor || !_event || !_event.IsSpawned || !_rig || !_rig.isHuman || !_rig.isActiveAndEnabled) return;
        var stage = _event.Stage;
        if (stage is LampDayEvent.Trial.Waiting or LampDayEvent.Trial.Address)
            FrameWitness(Bone(HumanBodyBones.Head).position);
        if (stage == LampDayEvent.Trial.None && _event.Decision == LampDayEvent.Verdict.None ||
            stage is LampDayEvent.Trial.Approach or LampDayEvent.Trial.Waiting or LampDayEvent.Trial.Address) return;

        float time = _event.RevealAge;
        bool dead = _event.Decision == LampDayEvent.Verdict.Death;
        bool stand = stage is LampDayEvent.Trial.Leaving or LampDayEvent.Trial.None;
        _rise = Mathf.MoveTowards(_rise, stand ? 1 : 0, Time.deltaTime * 1.35f);
        float weight = (1 - Ease(_rise)) * (dead ? 1 - Ease(_event.DecisionAge / .36f) : 1);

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
            if (!stand && !dead) FrameWitness(head.position, time);
            MoveMaskArm(head, hips, time, weight);
            var left = Bone(HumanBodyBones.LeftHand);
            SuspectController.Reach(left, Vector3.Lerp(left.position, hips.position + f * .48f - r * .2f, bend), -r - Vector3.up, bend);
        }
        else if (time >= 1.64f && !_uncovered) RemoveMask();
        if (_removed && (dead || stand || _event.Decision == LampDayEvent.Verdict.Custody)) DropMask();
        if (dead && _event.LiftAge >= 0) DragPose(_event.LiftAge);
        if (_event.Decision == LampDayEvent.Verdict.Custody && QuarantineWard.Instance)
            _cuffs.Apply(_rig, transform, 1);
    }

    // The cultist prefabs have no physics bones. Simulate only the dead ringer,
    // in world space so NetworkTransform cannot move the limbs a second time.
    // Each peer derives the two grips from the replicated bearers.
    private GameObject _dragRig;
    private readonly System.Collections.Generic.List<(Transform bone, Rigidbody body)> _limbs = new();
    private ConfigurableJoint _rightGrip, _leftGrip;
    private Vector3 _rightTarget, _leftTarget;
    private float _dragSeconds;

    private void FixedUpdate()
    {
        if (!_dragRig) return;
        // Take the slack out of both arms together. Jumping a locked anchor
        // straight to a rendered hand can spin the torso on the first physics step.
        _dragSeconds += Time.fixedDeltaTime;
        float moving = Ease((_dragSeconds - 1.1f) / 1.6f);
        float step = Mathf.Lerp(1.55f, 5f, moving) * Time.fixedDeltaTime;
        _rightGrip.connectedAnchor = Vector3.MoveTowards(_rightGrip.connectedAnchor, _rightTarget, step);
        _leftGrip.connectedAnchor = Vector3.MoveTowards(_leftGrip.connectedAnchor, _leftTarget, step);
        if (_dragSeconds > 2.7f + Time.fixedDeltaTime) return;
        foreach (var limb in _limbs)
        {
            limb.body.angularDamping = Mathf.Lerp(10f, 2.5f, moving);
            limb.body.maxAngularVelocity = Mathf.Lerp(1.8f, 7f, moving);
        }
    }

    private void StartDragPhysics(SuspectCharacter left, SuspectCharacter right)
    {
        _dragRig = new GameObject("Bell ringer ragdoll");
        Rigidbody Segment(HumanBodyBones id, HumanBodyBones tip, Rigidbody parent, float radius, float mass, float angle)
        {
            var bone = Bone(id);
            var end = tip == HumanBodyBones.LastBone ? bone.position : Bone(tip).position;
            var go = new GameObject(id.ToString());
            go.transform.SetParent(_dragRig.transform, false);
            go.transform.SetPositionAndRotation(bone.position, bone.rotation);
            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.mass = mass;
            body.solverIterations = 18;
            body.angularDamping = 2.5f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            var axis = go.transform.InverseTransformPoint(end);
            var shape = go.AddComponent<CapsuleCollider>();
            shape.center = axis * .5f;
            shape.radius = radius;
            shape.height = axis.magnitude + radius;
            var abs = new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z));
            shape.direction = abs.x > Mathf.Max(abs.y, abs.z) ? 0 : abs.z > abs.y ? 2 : 1;
            if (parent)
            {
                var joint = go.AddComponent<CharacterJoint>();
                joint.connectedBody = parent;
                joint.axis = axis.sqrMagnitude > .001f ? axis.normalized : Vector3.up;
                joint.swingAxis = Vector3.Cross(joint.axis, Mathf.Abs(joint.axis.x) < .9f ? Vector3.right : Vector3.up).normalized;
                joint.lowTwistLimit = new SoftJointLimit { limit = -22 };
                joint.highTwistLimit = new SoftJointLimit { limit = 22 };
                joint.swing1Limit = joint.swing2Limit = new SoftJointLimit { limit = angle };
                joint.enableProjection = true;
                joint.projectionDistance = .035f;
                joint.enablePreprocessing = false;
            }
            _limbs.Add((bone, body));
            return body;
        }

        var pelvis = Segment(HumanBodyBones.Hips, HumanBodyBones.Chest, null, .2f, 7, 0);
        var chest = Segment(HumanBodyBones.Chest, HumanBodyBones.Neck, pelvis, .21f, 6, 28);
        Segment(HumanBodyBones.Head, HumanBodyBones.LastBone, chest, .18f, 3, 30);
        ConfigurableJoint Side(bool r)
        {
            var knee = r ? HumanBodyBones.RightLowerLeg : HumanBodyBones.LeftLowerLeg;
            var foot = r ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot;
            var elbow = r ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm;
            var hand = r ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            var thigh = Segment(r ? HumanBodyBones.RightUpperLeg : HumanBodyBones.LeftUpperLeg, knee, pelvis, .13f, 4, 58);
            var calf = Segment(knee, foot, thigh, .105f, 3, 62);
            Segment(foot, HumanBodyBones.LastBone, calf, .12f, 1, 24);
            var upper = Segment(r ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm, elbow, chest, .089f, 3, 85);
            var lower = Segment(elbow, hand, upper, .074f, 2, 68);
            var cuff = lower.gameObject.AddComponent<ConfigurableJoint>();
            cuff.autoConfigureConnectedAnchor = false;
            cuff.anchor = lower.transform.InverseTransformPoint(Bone(hand).position);
            cuff.connectedAnchor = Bone(hand).position;
            cuff.xMotion = cuff.yMotion = cuff.zMotion = ConfigurableJointMotion.Locked;
            cuff.projectionMode = JointProjectionMode.PositionAndRotation;
            cuff.projectionDistance = .015f;
            return cuff;
        }
        _rightGrip = Side(true);
        _leftGrip = Side(false);
        _rightTarget = _rightGrip.connectedAnchor;
        _leftTarget = _leftGrip.connectedAnchor;
        var physics = _dragRig.AddComponent<RagdollController>();
        // This rig is moving for the entire exit. Skip the automatic settle timer.
        physics.enabled = false;
        physics.ActivateRagdoll();
        physics.IgnoreCollisionsWith(left.gameObject);
        physics.IgnoreCollisionsWith(right.gameObject);
        physics.IgnoreCollisionsWith(gameObject);
        var shapes = physics.RagdollColliders;
        for (int i = 0; i < shapes.Count; i++)
            for (int j = 0; j < i; j++)
                Physics.IgnoreCollision(shapes[i], shapes[j]);
    }

    private void DragPose(float age)
    {
        if (!_event.DragPair(out var left, out var right)) return;
        float reach = Ease(age / .68f);
        float lift = Ease(_dragSeconds / 1.2f);
        Vector3 side = (right.transform.position - left.transform.position).normalized;
        Vector3 forward = Vector3.Cross(side, Vector3.up).normalized;
        if (_dragRig)
            foreach (var limb in _limbs)
                limb.bone.SetPositionAndRotation(limb.body.transform.position, limb.body.transform.rotation);
        Grip(left, true);
        Grip(right, false);
        if (!_dragRig && age >= .6f) StartDragPhysics(left, right);

        void Grip(SuspectCharacter carrier, bool onLeft)
        {
            var rig = carrier.animator;
            var inward = side * (onLeft ? 1 : -1);
            var handBone = onLeft ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            var wrist = Bone(handBone);
            var hand = rig.GetBoneTransform(handBone);
            var pelvis = rig.GetBoneTransform(HumanBodyBones.Hips);
            var footL = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
            var footR = rig.GetBoneTransform(HumanBodyBones.RightFoot);
            Vector3 plantedL = footL.position, plantedR = footR.position;
            float bend = reach * (1 - lift);
            pelvis.position -= Vector3.up * (.63f * bend + .1f * lift);
            SuspectController.Reach(footL, plantedL, forward, reach);
            SuspectController.Reach(footR, plantedR, forward, reach);
            var spine = rig.GetBoneTransform(HumanBodyBones.Spine);
            spine.Rotate(side, -48 * bend + 12 * lift, Space.World);
            spine.Rotate(forward, (onLeft ? -1 : 1) * (18 * bend + 5 * lift), Space.World);
            var shoulder = rig.GetBoneTransform(onLeft ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm);
            // Leave the elbow some travel for turns and changes in grade.
            var grip = shoulder.position - Vector3.up * (.58f - .11f * lift)
                - forward * (.09f + .12f * lift) + inward * .04f;
            if (_dragRig)
            {
                if (onLeft) _rightTarget = grip;
                else _leftTarget = grip;
            }
            else SuspectController.Reach(wrist, Vector3.Lerp(wrist.position, grip, reach), -inward - Vector3.up, reach);
            SuspectController.Reach(hand, Vector3.Lerp(hand.position, wrist.position, reach), -forward - inward, reach);
            // Match the interpolated forearm to the visible grip between physics steps.
            if (_dragRig && (wrist.position - hand.position).sqrMagnitude > .0001f)
                SuspectController.Reach(wrist, hand.position, -inward - Vector3.up);
        }
    }

    private void MoveMaskArm(Transform head, Transform hips, float time, float weight)
    {
        var shoulder = Bone(HumanBodyBones.RightUpperArm);
        var elbow = Bone(HumanBodyBones.RightLowerArm);
        var hand = Bone(HumanBodyBones.RightHand);
        var finger = Bone(HumanBodyBones.RightMiddleProximal);
        var up = Vector3.up;
        var f = transform.forward;
        var r = transform.right;
        float reach = Ease((time - .72f) / .79f);
        float pull = Ease((time - 1.64f) / .56f);
        float lower = Ease((time - 2.02f) / 1.04f);
        float settle = Ease((time - 2.89f) / .52f);
        float breath = Mathf.Sin(time * 2.15f);
        float arc = Mathf.Sin(Mathf.PI * lower);

        // Sweep in from outside the cheek, hold the rim, then peel forward before lowering.
        var grip = head.position + head.forward * .29f + head.right * .115f - head.up * .035f;
        var peeled = grip + f * .32f + r * .105f - up * .08f;
        var rest = hips.position + r * (.37f + .014f * breath) + f * (.39f + .024f * Mathf.Sin(time * 1.7f))
                   + up * (-.19f + .055f * settle + .016f * breath);
        var target = Vector3.Lerp(Vector3.Lerp(grip, peeled, pull), rest, lower)
                     + (r * .14f + f * .11f) * arc
                     + (r * .15f + f * .25f) * Mathf.Sin(Mathf.PI * reach);
        float span = Vector3.Distance(shoulder.position, elbow.position) + Vector3.Distance(elbow.position, hand.position);
        target = shoulder.position + Vector3.ClampMagnitude(target - shoulder.position, span * .944f);
        var pole = shoulder.position + r * (.54f + .24f * arc - .26f * lower) - up * .82f - f * (.14f + .32f * lower);
        float blend = reach * weight;
        PlayerAnimationController.SolveTwoBoneIK(shoulder, elbow, hand, target, pole, blend);
        if (finger)
        {
            var fingers = Vector3.Slerp(up - r * .48f - f * .12f, f - r * .45f - up * .44f,
                Ease((time - 1.86f) / 1.25f));
            var turn = Quaternion.FromToRotation(finger.position - hand.position, fingers);
            hand.rotation = Quaternion.Slerp(Quaternion.identity, turn, blend * .86f) * hand.rotation;
        }
        if (time >= 1.64f && !_uncovered) RemoveMask();
        if (!_removed) return;
        _removed.SetPositionAndRotation(hand.TransformPoint(_maskContact), hand.rotation * _maskRotation);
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

    // Replace only the witness's tumor visuals. Keep the replicated anomaly for scans.
    internal static void RevealFace(SuspectCharacter actor)
    {
        var head = actor.animator.GetBoneTransform(HumanBodyBones.Head);
        var root = new GameObject("Bell ringer facial growths").transform;
        root.SetParent(head, false);
        root.localScale = Vector3.one / head.lossyScale.x;

        MeshRenderer tumor = null;
        foreach (var part in actor.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!part.name.StartsWith("Tumor ")) continue;
            // The booth attachments use standing offsets that can float beside the kneeling rig.
            part.enabled = false;
            if (part.name == "Tumor 1") tumor = part;
        }

        void Lump(float x, float y, float z, float size, float roll)
        {
            if (!tumor) return;
            var copy = Instantiate(tumor, root, false);
            copy.enabled = true;
            var t = copy.transform;
            t.localScale = Vector3.one * size;
            t.localRotation = Quaternion.Euler(0, 0, roll);
            t.localPosition = new Vector3(x, y, z) - t.localRotation * (copy.localBounds.center * size);
            copy.gameObject.SetActive(true);
        }

        Lump(-.058f, .231f, .193f, .071f, -24);
        Lump(.075f, .212f, .184f, .055f, -10);
        Lump(.008f, .183f, .255f, .08f, 72);
        Lump(-.078f, .15f, .172f, .066f, 16);
        Lump(.059f, .128f, .18f, .07f, -60);
        Lump(.011f, .045f, .204f, .076f, 40);
        Lump(.093f, .015f, .154f, .06f, 62);
        Lump(-.084f, -.018f, .15f, .063f, 113);
        Lump(.01f, -.086f, .157f, .056f, -25);

        // Clone the whole rig so each strand retains its own animated bone chain.
        Transform tentacle = null;
        foreach (var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (skin.transform.parent && skin.transform.parent.name.StartsWith("Tentacle"))
            {
                tentacle = skin.transform.parent;
                break;
            }
        if (!tentacle) return;
        void Tendril(float x, float y, float dx, float dy, float size)
        {
            var t = Instantiate(tentacle, root, false);
            t.localScale = Vector3.one * size;
            t.localPosition = new Vector3(x, y, .19f);
            t.localRotation = Quaternion.FromToRotation(Vector3.up, new Vector3(dx, dy, .65f));
            t.gameObject.SetActive(true);
        }

        Tendril(-.11f, .13f, -.78f, .59f, .105f);
        Tendril(.1f, .11f, .9f, .24f, .093f);
        Tendril(-.07f, .018f, -.85f, -.48f, .128f);
        Tendril(.06f, .05f, .8f, -.65f, .103f);
        Tendril(-.04f, -.041f, -.23f, -1, .12f);
        Tendril(.042f, -.04f, .39f, -1, .14f);
    }

    private void RemoveMask()
    {
        _uncovered = true;
        RevealFace(_actor);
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
        // Preserve the contact point and orientation as the wrist turns over.
        var hand = Bone(HumanBodyBones.RightHand);
        _maskContact = hand.InverseTransformPoint(_mask.transform.position + _mask.transform.TransformDirection(centre));
        _maskRotation = Quaternion.Inverse(hand.rotation) * transform.rotation;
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
        if (_dragRig) Destroy(_dragRig);
        if (_shell) Destroy(_shell);
    }
}
