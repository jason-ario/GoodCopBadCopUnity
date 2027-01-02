using Unity.Netcode;
using UnityEngine;
using Duty = GuardPurchasePoint.Duty;

public partial class SoldierMutantResponder
{
    // The player's humanoid clips use the NPC upper-body mask, preserving guard locomotion.
    // Replicate the pose so an arriving client also knows whether to display the rifle.
    private enum WorkPose : byte { Rifle, Bag, Throw, Mop, Raise, Scrub, Release, Hammer, Strike }
    private readonly NetworkVariable<WorkPose> _workPose = new();
    private Vector3 _mopScale;
    private Transform _workHand, _rightHand, _rifleModel, _bagSocket;
    private Animator _workAnimator;
    private float _throwEnd;
    private Transform _hammer;
    private float _swingStart;

    private void BindWorkPose()
    {
        _workAnimator = GetComponent<SuspectCharacter>().animator;
        if (_workAnimator == null || !_workAnimator.isHuman) return;
        _workHand = _workAnimator.GetBoneTransform(HumanBodyBones.LeftHand);
        _rightHand = _workAnimator.GetBoneTransform(HumanBodyBones.RightHand);
        if (_rightHand != null) _rifleModel = _rightHand.Find("VAL");
        if (_workHand && _rightHand)
        {
            _leftGlove = new Glove(_workHand, false);
            _rightGlove = new Glove(_rightHand, true);
            if (_rifleModel && _rightHand.Find("Grip Thumb"))
            {
                // Fit the centre of the VAL pistol grip into the closed glove.
                Vector3 handle = _rifleModel.TransformPoint(1.74f, .59f, 0);
                _rifleModel.position += _rightHand.position + _rightHand.rotation * PalmOffset - handle;
            }
        }
        _spine = _workAnimator.GetBoneTransform(HumanBodyBones.Spine);
        _chest = _workAnimator.GetBoneTransform(HumanBodyBones.Chest);
        _neck = _workAnimator.GetBoneTransform(HumanBodyBones.Neck);
        _head = _workAnimator.GetBoneTransform(HumanBodyBones.Head);
        _leftArm = _workAnimator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        _leftElbow = _workAnimator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        _rightArm = _workAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        _rightElbow = _workAnimator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        _workPose.OnValueChanged += ApplyWorkPose;
        if (_workPose.Value != WorkPose.Rifle) ApplyWorkPose(WorkPose.Rifle, _workPose.Value);
    }

    private void ApplyWorkPose(WorkPose previous, WorkPose pose)
    {
        if (_rifleModel != null) _rifleModel.gameObject.SetActive(pose == WorkPose.Rifle);
        bool hammer = pose is WorkPose.Hammer or WorkPose.Strike;
        if (hammer && !_hammer) BindHammer();
        if (_hammer) _hammer.gameObject.SetActive(hammer);
        if (pose == WorkPose.Strike) _swingStart = Time.time;
        if (pose == WorkPose.Release || (pose == WorkPose.Raise && previous == WorkPose.Mop)) return;
        if (_workAnimator == null || !_workAnimator.isActiveAndEnabled) return;
        const string layer = "Upper Body Gestures";
        int index = _workAnimator.GetLayerIndex(layer);
        if (index < 0) return;
        string clip = pose switch
        {
            WorkPose.Bag => "Guard Holding Trash Bag",
            WorkPose.Throw => "Guard Throw Trash Bag",
            WorkPose.Mop or WorkPose.Raise => "Guard Holding Mop",
            WorkPose.Scrub => "Guard Using Mop",
            WorkPose.Hammer => "Guard Holding Hammer",
            WorkPose.Strike => "Guard Swing Hammer",
            _ => "Empty"
        };
        _workAnimator.CrossFadeInFixedTime(layer + "." + clip, 0.14f, index);
    }

    private void EquipWorkTool()
    {
        _workFocus.Value = WorkPosition(_work);
        if (_duty == Duty.Fence)
        {
            _workPose.Value = WorkPose.Hammer;
            return;
        }
        if (_duty == Duty.Trash)
        {
            _workPose.Value = WorkPose.Bag;
            if (_bag == null)
            {
                _bag = SpawnTool<TrashBag>(transform.position + Vector3.up);
                if (_bag != null) AttachBag();
            }
            return;
        }

        _workPose.Value = WorkPose.Mop;
        if (_mop != null) return;
        _mop = SpawnTool<Mop>(transform.position + Vector3.up);
        if (_mop != null) _mopScale = _mop.transform.localScale;
    }

    // Each observer uses the existing hammer mesh. No pickup, durability or
    // melee hitbox is spawned for a guard's cosmetic tool.
    private void BindHammer()
    {
        if (!_rightHand || ItemDatabase.Instance == null) return;
        foreach (var item in ItemDatabase.Instance.allItems)
        {
            if (!item || !item.PickUpPrefab || !item.PickUpPrefab.TryGetComponent<HammerPickable>(out var source)) continue;
            var tool = new GameObject("Guard hammer", typeof(MeshFilter), typeof(MeshRenderer));
            tool.GetComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
            tool.GetComponent<MeshRenderer>().sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
            _hammer = tool.transform;
            _hammer.localScale = source.transform.localScale;
            _hammer.SetParent(_rightHand, true);
            _hammer.localRotation = Quaternion.LookRotation(Vector3.up, Vector3.left);
            _hammer.position = _rightHand.position + _rightHand.rotation * PalmOffset + _hammer.up * .28f;
            return;
        }
    }

    private void AttachBag()
    {
        if (_bagSocket == null)
        {
            _bagSocket = new GameObject("Guard bag grip").transform;
            _bagSocket.SetParent(transform, false);
        }
        PositionBagGrip();
        _bag.SetSocketFollowWithLocalOffset(_bagSocket, Vector3.down * 0.53f, Quaternion.Euler(-90f, 0, 0));
    }

    private void PositionBagGrip()
    {
        // Keep the bag hanging upright even as the hand rotates. Sling it clear of the
        // rifle while fighting, retaining the collected items for the next trip.
        _bagSocket.position = _workPose.Value == WorkPose.Rifle || _rightHand == null
            ? transform.TransformPoint(-0.49f, 1.38f, -0.18f)
            : _rightHand.position + _rightHand.rotation * PalmOffset + Vector3.up * 0.10f;
    }

    // Peers drive the same third-person bones locally. Send one point per job, not
    // a stream of rotations. Walking, foot placement and the root stay with the guard.
    private readonly NetworkVariable<Vector3> _workFocus = new();
    private Transform _spine, _chest, _neck, _head;
    private Transform _leftArm, _leftElbow, _rightArm, _rightElbow;
    private float _lookPitch, _lookYaw, _reach;

    // Each observer tracks its local copy of the mutant, including late joiners.
    private const ulong NoTarget = ulong.MaxValue;
    private readonly NetworkVariable<ulong> _aimTarget = new(NoTarget);
    private float _aimWeight;
    private Quaternion _gripCorrection = Quaternion.identity;

    private void LateUpdate()
    {
        if (!IsSpawned || _workAnimator == null || !_workAnimator.isActiveAndEnabled ||
            _workHand == null || _rightHand == null || _isRagdollCorpse.Value) return;

        var pose = _workPose.Value;
        bool working = pose != WorkPose.Rifle;
        // Let the Day 1 Timeline lift the arm away from the foregrip before
        // the rifle drops. Other soldiers keep their normal two-handed hold.
        bool releasing = !working && AlexeiController.Instance &&
                         AlexeiController.Instance.IsGrabbingSoldier(gameObject);
        _leftGlove.Pose(releasing ? WorkPose.Release : pose, false);
        _rightGlove.Pose(pose, !working && _workAnimator.GetBool("FiringRifle"));
        _supportWeight = Mathf.MoveTowards(_supportWeight, working || releasing ? 0f : 1f,
            Time.deltaTime * (releasing ? 10f : 6f));
        NetworkObject enemy = null;
        bool aiming = !working && _aimTarget.Value != NoTarget &&
                      NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(_aimTarget.Value, out enemy);
        if (working || releasing) _carryWeight = 0f;
        else WalkWithRifle(!aiming && !_workAnimator.GetBool("FiringRifle") && _workAnimator.GetBool("Walking"));
        if (!working && !aiming && _aimWeight == 0f && Mathf.Abs(_lookPitch) + Mathf.Abs(_lookYaw) < 0.05f && _reach <= 0f)
        {
            SupportRifle();
            if (IsServer && _bag != null) PositionBagGrip();
            return;
        }

        bool reaching = pose == WorkPose.Raise || pose == WorkPose.Scrub;
        _reach = Mathf.MoveTowards(_reach, reaching ? 1f : 0f, Time.deltaTime * (reaching ? 2.4f : 7f));
        float weight = Mathf.SmoothStep(0, 1, _reach);
        float clock = (float)(NetworkManager.ServerTime.Time % 420.0);
        Vector3 target = aiming ? AimPoint(enemy.transform) : _workFocus.Value;
        if (reaching)
        {
            // Travel across the mark as well as up and down, with a turn at each end.
            float phase = clock * (2f * Mathf.PI / 1.4f);
            target += (transform.right * (0.46f * Mathf.Sin(phase)) +
                       Vector3.up * (0.31f * Mathf.Sin(phase * 2f))) * weight;
        }

        // As on the player proxy, distribute the look from the spine through the
        // neck and head, then solve the arms again from the rotated shoulders.
        Vector3 toTarget = transform.InverseTransformDirection(target - _head.position);
        float distance = new Vector2(toTarget.x, toTarget.z).magnitude;
        float pitch = -Mathf.Atan2(toTarget.y, Mathf.Max(0.4f, distance)) * Mathf.Rad2Deg;
        float yaw = Mathf.Atan2(toTarget.x, toTarget.z) * Mathf.Rad2Deg;
        float scan = 7f * Mathf.Sin(clock * 1.7f) + 4f * Mathf.Sin(clock * 2.9f);
        float focus = aiming ? 1f : Mathf.Max(weight, 1f - Mathf.InverseLerp(1f, 6f, distance));
        float desiredYaw = Mathf.Lerp(scan, Mathf.Clamp(yaw, -48f, 48f), focus);
        float desiredPitch = Mathf.Lerp(3f, Mathf.Clamp(pitch, -54f, 44f), focus);
        float blend = 1f - Mathf.Exp(-(working ? 10f : 18f) * Time.deltaTime);
        _lookPitch = Mathf.Lerp(_lookPitch, working || aiming ? desiredPitch : 0f, blend);
        _lookYaw = Mathf.Lerp(_lookYaw, working || aiming ? desiredYaw : 0f, blend);
        TurnBone(_spine, 0.20f);
        TurnBone(_chest, 0.20f);
        TurnBone(_neck, 0.25f);
        TurnBone(_head, 0.35f);

        if (IsServer && _bag != null) PositionBagGrip();
        if (aiming || _aimWeight > 0f)
            AimRifle(aiming, target, yaw);
        if (!working) SupportRifle();
        if (pose == WorkPose.Strike && _hammer)
        {
            float impact = Mathf.InverseLerp(.1f, .3f, Time.time - _swingStart);
            Quaternion face = Quaternion.LookRotation(transform.forward, transform.up) * Quaternion.Euler(24, 0, 0);
            var rotation = face * Quaternion.Inverse(_hammer.localRotation);
            Hold(_rightArm, _rightElbow, _rightHand, target - face * new Vector3(0, .52f, .16f),
                rotation, Mathf.SmoothStep(0, 1, impact));
        }
        if (pose != WorkPose.Mop && !reaching) return;
        Vector3 front = _workHand.position + _workHand.rotation * PalmOffset;
        Vector3 rear = _rightHand.position + _rightHand.rotation * PalmOffset;
        Vector3 grip = (front + rear) * .5f;
        Vector3 head = rear + (front - rear).normalized * 1.52f;
        // Keep the clip's push/pull while lining up both palms along the shaft.
        grip += weight * (transform.forward * .17f +
                transform.right * (-.13f + .08f * Mathf.Sin(clock * 4.49f)));
        head = Vector3.Lerp(head, target, weight);
        Vector3 shaft = (head - grip).normalized;
        Quaternion upper = Quaternion.FromToRotation(_workHand.right, shaft) * _workHand.rotation;
        Quaternion lower = Quaternion.FromToRotation(_rightHand.right, -shaft) * _rightHand.rotation;
        Hold(_leftArm, _leftElbow, _workHand, grip + shaft * .24f, upper, 1f - _supportWeight);
        Hold(_rightArm, _rightElbow, _rightHand, grip - shaft * .24f, lower, 1f - _supportWeight);
        if (!IsServer || _mop == null) return;
        var scale = _mopScale;
        scale.y *= Mathf.Max(1f, (Vector3.Distance(grip, head) + 0.42f) / 1.75f);
        _mop.transform.localScale = scale;
        _mop.transform.SetPositionAndRotation(head, Quaternion.FromToRotation(Vector3.down, grip - head));
    }

    private void AimRifle(bool aiming, Vector3 target, float yaw)
    {
        if (_rifleModel == null || _shootVFX == null) return;
        // Let the feet turn first when a mutant attacks from behind.
        bool aligned = aiming && Mathf.Abs(yaw) < 55f;
        _aimWeight = Mathf.MoveTowards(_aimWeight, aligned ? 1f : 0f, Time.deltaTime * (aligned ? 5f : 8f));
        if (_aimWeight == 0f) return;

        Vector3 pivot = _rightHand.position;
        if (aligned)
        {
            // VAL's barrel runs down local -X. Account for the sights being above
            // the wrist: rotating the hand moves the muzzle as well as the bore.
            Vector3 bore = -_rifleModel.right;
            Vector3 offset = Vector3.ProjectOnPlane(_shootVFX.transform.position - pivot, bore);
            Vector3 toTarget = target - pivot;
            float along = Mathf.Sqrt(Mathf.Max(0f, toTarget.sqrMagnitude - offset.sqrMagnitude));
            _gripCorrection = Quaternion.FromToRotation(offset + bore * along, toTarget);
        }

        Quaternion turn = Quaternion.Slerp(Quaternion.identity, _gripCorrection, Mathf.SmoothStep(0f, 1f, _aimWeight));
        _rightHand.rotation = turn * _rightHand.rotation;
    }

    // The guard variant has its own gloved fingers. The original humanoid only
    // exposes one index chain per hand, so leave other soldier rigs on their clips.
    private sealed class Glove
    {
        private readonly Transform _thumb;
        private readonly Transform[] _joints = new Transform[12];
        private readonly float _side;
        private float _curl, _trigger;

        public Glove(Transform wrist, bool right)
        {
            _side = right ? -1f : 1f;
            _thumb = wrist.Find("Grip Thumb");
            if (!_thumb) return;
            int i = 0;
            foreach (string name in new[] { "Grip Index", "Grip Middle", "Grip Ring", "Grip Little" })
            {
                Transform finger = wrist.Find(name);
                _joints[i++] = finger;
                _joints[i++] = finger.GetChild(0);
                _joints[i++] = finger.GetChild(0).GetChild(0);
            }
        }

        public void Pose(WorkPose pose, bool firing)
        {
            if (!_thumb) return;
            bool rifle = pose == WorkPose.Rifle;
            bool right = _side < 0;
            float goal = pose switch
            {
                WorkPose.Bag or WorkPose.Throw or WorkPose.Hammer or WorkPose.Strike => right ? 1f : .34f,
                WorkPose.Release => .08f,
                WorkPose.Rifle => right ? .93f : .82f,
                _ => 1f
            };
            _curl = Mathf.MoveTowards(_curl, goal, Time.deltaTime * 8f);
            _trigger = Mathf.MoveTowards(_trigger, rifle && right ? (firing ? .63f : 1f) : 0f, Time.deltaTime * 12f);
            for (int digit = 0; digit < 4; digit++)
            {
                float bend = _curl * (.94f + digit * .04f);
                float extend = digit == 0 ? _trigger : 0f;
                _joints[digit * 3].localRotation = Quaternion.AngleAxis(61f * bend - 35f * extend, Vector3.right);
                _joints[digit * 3 + 1].localRotation = Quaternion.AngleAxis(75f * bend - 12f * extend, Vector3.right);
                _joints[digit * 3 + 2].localRotation = Quaternion.AngleAxis(61f * bend, Vector3.right);
            }
            _thumb.localRotation = Quaternion.Euler(0, -_side * 54f * _curl, _side * 21f * _curl);
            _thumb.GetChild(0).localRotation = Quaternion.AngleAxis(-_side * 39f * _curl, Vector3.up);
        }
    }

    private Glove _leftGlove, _rightGlove;
    private float _supportWeight;
    private static readonly Vector3 PalmOffset = new(0, .176f, .063f);

    private void Hold(Transform arm, Transform elbow, Transform wrist, Vector3 point, Quaternion rotation, float weight)
    {
        Quaternion pose = Quaternion.Slerp(wrist.rotation, rotation, weight);
        Grip(arm, elbow, wrist, point - rotation * PalmOffset, weight);
        wrist.rotation = pose;
    }

    private float _carryWeight;

    // Walking low ready. The walk clip still drives stride, spine and shoulder travel.
    // Solve the trigger hand first so the support hand follows the actual moving foregrip.
    private void WalkWithRifle(bool walking)
    {
        if (!_rifleModel || !_chest || !_rightArm || !_rightElbow) return;
        _carryWeight = Mathf.MoveTowards(_carryWeight, walking ? 1f : 0f, Time.deltaTime * 6f);
        if (_carryWeight <= 0f) return;
        float phase = _workAnimator.GetCurrentAnimatorStateInfo(0).normalizedTime * 2f * Mathf.PI;
        float stride = Mathf.Sin(phase);
        float settle = Mathf.Sin(phase * 2f - .45f);
        Quaternion facing = transform.rotation;
        Quaternion barrel = facing * Quaternion.Euler(17f + 2f * settle, -19f + 3f * stride, -5f);
        Quaternion wrist = barrel * Quaternion.Euler(0, 90, 0) * Quaternion.Inverse(_rifleModel.localRotation);
        Vector3 grip = _chest.position + facing * new Vector3(.145f + stride * .015f, -.095f + settle * .012f, .255f);
        float weight = Mathf.SmoothStep(0, 1, _carryWeight);
        Quaternion rotation = Quaternion.Slerp(_rightHand.rotation, wrist, weight);
        Vector3 pole = _rightArm.position + facing * new Vector3(.28f, -.45f, -.12f);
        PlayerAnimationController.SolveTwoBoneIK(_rightArm, _rightElbow, _rightHand,
            grip - wrist * PalmOffset, pole, weight);
        _rightHand.rotation = rotation;
    }

    private void SupportRifle()
    {
        if (!_rifleModel || _supportWeight <= 0f) return;
        // VAL local -X follows the barrel. Cradle the handguard from below.
        Vector3 point = _rifleModel.TransformPoint(-.68f, 1.28f, 0);
        Quaternion palm = Quaternion.LookRotation(_rifleModel.up, _rifleModel.forward);
        Hold(_leftArm, _leftElbow, _workHand, point, palm, _supportWeight);
    }

    private void TurnBone(Transform bone, float weight)
    {
        if (bone != null)
            bone.rotation = Quaternion.AngleAxis(_lookYaw * weight, transform.up) *
                            Quaternion.AngleAxis(_lookPitch * weight, transform.right) * bone.rotation;
    }

    private static void Grip(Transform arm, Transform elbow, Transform hand, Vector3 point, float weight)
    {
        if (arm == null || elbow == null) return;
        PlayerAnimationController.SolveTwoBoneIK(arm, elbow, hand, point, elbow.position, weight);
    }
}
