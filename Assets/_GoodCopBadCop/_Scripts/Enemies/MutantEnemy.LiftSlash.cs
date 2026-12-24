using GoodCopBadCop.Enemies;
using Unity.Netcode;
using UnityEngine;

public partial class MutantEnemy
{
    private PlayerHealth _liftVictim;
    private bool _slashLanded;
    private Transform _liftChest, _liftNeck, _leftArm, _leftElbow, _leftPalm, _rightArm, _rightElbow, _rightPalm;

    private Transform _hips, _lower, _middle, _leftThigh, _leftShin, _leftFoot, _rightThigh, _rightShin, _rightFoot;
    private Transform[] _claws;

    // The same replicated catch drives the owner's capsule, proxy reactions and attacker IK.
    // No parenting or persistent input lock to undo on a stun, disconnect or death.
    internal static bool TryGetLift(NetworkBehaviour player, out float age, out Vector3 feet)
    {
        age = 0;
        feet = default;
        if (!player.IsSpawned) return false;
        foreach (var enemy in s_activeInstances)
        {
            if (!enemy.IsSpawned || enemy.NetworkManager != player.NetworkManager || !enemy.IsHostileBody) continue;
            var cue = enemy._attackCue.Value;
            if (cue.Style != FullMutantStyle.LiftSlash || cue.CaughtPlayerPlusOne != player.NetworkObjectId + 1) continue;
            age = (float)(enemy.NetworkManager.ServerTime.Time - cue.Start);
            if (!FullMutantAttack.LiftActive(age)) continue;
            feet = enemy.LiftPoint(-.36f, FullMutantAttack.LiftHeight(age), 1.27f);
            return true;
        }
        return false;
    }

    private Vector3 LiftPoint(float side, float height, float forward) =>
        transform.position + transform.right * side + Vector3.up * height + transform.forward * forward;

    private void TickLiftSlash(float age)
    {
        if (age >= _signature.Duration) { EndSignatureAttack(); return; }
        // Commit to one lane. Stop short of the victim, even if they run toward us.
        if (!_contactResolved && !_chargeStopped && _rushProgress < _rushLength)
        {
            float runTime = FullMutantAttack.LiftRunTime(_rushLength);
            float progress = Mathf.Clamp01(1 - (_signature.ContactTime - age) / runTime);
            // Preserve speed through the middle strides, brake into the planted foot.
            float travel = _rushLength * Mathf.Lerp(progress, Mathf.SmoothStep(0, 1, progress), .28f);
            float step = travel - _rushProgress;
            if (_currentTarget)
            {
                var delta = Vector3.ProjectOnPlane(_currentTarget.position - transform.position, Vector3.up);
                float ahead = Vector3.Dot(delta, _rushHeading);
                if (ahead > 0 && (delta - ahead * _rushHeading).sqrMagnitude < 1)
                    step = Mathf.Min(step, Mathf.Max(0, ahead - 1.25f));
            }
            var end = transform.position + _rushHeading * (step + _agent.radius);
            if (_agent.Raycast(end, out _) || IsLineBlockedByGeometry(transform.position + Vector3.up, end + Vector3.up))
            {
                EndSignatureAttack();
                return;
            }
            if (step > 0) _agent.Move(_rushHeading * step);
            _rushProgress = travel;
        }
        if (!_contactResolved && age >= _signature.ContactTime)
        {
            _contactResolved = true;
            var target = _currentTarget;
            if (!target || !_signature.CanLift(target.position - transform.position, transform.forward)
                || !HasClearMeleePath(target) || !target.TryGetComponent(out PlayerHealth health)
                || !CanHold(health) || TryGetBite(health, out _, out _) || TryGetLift(health, out _, out _))
                return;
            _liftVictim = health;
            var cue = _attackCue.Value;
            cue.CaughtPlayerPlusOne = health.NetworkObjectId + 1;
            _attackCue.Value = cue;
        }
        if (_attackCue.Value.CaughtPlayerPlusOne == 0 || age >= FullMutantAttack.LiftRelease) return;
        if (!CanHold(_liftVictim) || !HasClearMeleePath(_liftVictim.transform) ||
            (_liftVictim.transform.position - transform.position).sqrMagnitude > 9f)
        {
            EndSignatureAttack();
            return;
        }
        if (_slashLanded || age < FullMutantAttack.LiftStrike) return;
        _slashLanded = true;
        var hit = _liftVictim.transform.position + Vector3.up * 1.62f;
        _liftVictim.TakeDamage(data.damagePerHit, GoodCopBadCop.Effects.EffectKeys.MutantMeleeDamage, hit);
        if (!_liftVictim || _liftVictim.IsDead) EndSignatureAttack();
    }

    private static bool CanHold(PlayerHealth health)
    {
        return health && health.IsSpawned && !health.IsDead &&
            health.TryGetComponent(out PlayerInstance player) && !player.IsProtectedFromHarm &&
            health.TryGetComponent(out PlayerMovementController movement) && !movement.IsSitting && !movement.IsClimbing;
    }

    // Pose the existing Mixamo rig after its locomotion animator, in world metres.
    private void LateUpdate()
    {
        if (!IsSpawned || _isDead || !animator || !animator.isActiveAndEnabled) return;
        var cue = _attackCue.Value;
        if (cue.Style != FullMutantStyle.LiftSlash || cue.Start < 0) return;
        float t = (float)(NetworkManager.ServerTime.Time - cue.Start);
        if (!_liftChest)
        {
            _claws = new Transform[24];
            foreach (var bone in animator.GetComponentsInChildren<Transform>(true))
                switch (bone.name)
                {
                    case "mixamorig:Hips": _hips = bone; break;
                    case "mixamorig:Spine": _lower = bone; break;
                    case "mixamorig:Spine1": _middle = bone; break;
                    case "mixamorig:LeftUpLeg": _leftThigh = bone; break;
                    case "mixamorig:LeftLeg": _leftShin = bone; break;
                    case "mixamorig:LeftFoot": _leftFoot = bone; break;
                    case "mixamorig:RightUpLeg": _rightThigh = bone; break;
                    case "mixamorig:RightLeg": _rightShin = bone; break;
                    case "mixamorig:RightFoot": _rightFoot = bone; break;
                    case "mixamorig:Spine2": _liftChest = bone; break;
                    case "mixamorig:Neck": _liftNeck = bone; break;
                    case "mixamorig:LeftArm": _leftArm = bone; break;
                    case "mixamorig:LeftForeArm": _leftElbow = bone; break;
                    case "mixamorig:LeftHand": _leftPalm = bone; break;
                    case "mixamorig:RightArm": _rightArm = bone; break;
                    case "mixamorig:RightForeArm": _rightElbow = bone; break;
                    case "mixamorig:RightHand": _rightPalm = bone; break;
                }
            int i = 0;
            foreach (string side in new[] { "Left", "Right" })
                foreach (string digit in new[] { "Index", "Middle", "Ring", "Pinky" })
                {
                    var joint = (side == "Left" ? _leftPalm : _rightPalm)?.Find("mixamorig:" + side + "Hand" + digit + "1");
                    for (int j = 0; j < 3; j++)
                    {
                        _claws[i++] = joint;
                        joint = joint && joint.childCount > 0 ? joint.GetChild(0) : null;
                    }
                }
        }
        if (!_liftChest || !_leftPalm || !_rightPalm) return;
        float Ease(float a, float b) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a,b,t));
        bool caught = cue.CaughtPlayerPlusOne != 0;
        // Overlap the final stride with the two-handed plant.
        float plantStart = FullMutantAttack.LiftCatch - .26f;
        float thrust = Ease(plantStart + .07f, FullMutantAttack.LiftCatch);
        float pull = caught ? Ease(.98f,1.47f) : 0;
        float rake = caught ? Ease(1.545f,1.855f) : 0;
        float weight = Ease(plantStart,plantStart + .12f) * (1 - (caught ? Ease(1.89f,2.33f) : Ease(.98f,1.31f)));
        float lift = caught ? FullMutantAttack.LiftHeight(t) : 0;
        var right = transform.right;
        var forward = transform.forward;
        var up = Vector3.up;
        // The committed run travels at 8 m/s. Each leg covers a four metre cycle,
        // with a short support phase and a high heel recovery before the next contact.
        float sprint = Ease(.025f,.16f) * (1 - Ease(plantStart,plantStart + .12f));
        if (sprint > 0 && _hips && _leftFoot && _rightFoot)
        {
            float phase = Mathf.Repeat((t - FullMutantAttack.LiftCatch) * 2f, 1);
            float stride = Mathf.Cos((phase + .11f) * Mathf.PI * 2);
            float load = Mathf.Sin((phase + .1f) * Mathf.PI * 4);
            _hips.position -= up * ((.19f + load * .115f) * sprint);
            _hips.rotation = Quaternion.AngleAxis(12 * stride * sprint, up) * _hips.rotation;
            Foot(_leftThigh, _leftShin, _leftFoot, -1, phase);
            Foot(_rightThigh, _rightShin, _rightFoot, 1, Mathf.Repeat(phase + .5f, 1));
            var pitch = Quaternion.AngleAxis((10 - load * 1.5f) * sprint, right);
            if (_lower) _lower.rotation = pitch * _lower.rotation;
            if (_middle) _middle.rotation = pitch * _middle.rotation;
            _liftChest.rotation = Quaternion.AngleAxis(-29 * stride * sprint, up) * pitch * _liftChest.rotation;
            if (_liftNeck) _liftNeck.rotation = Quaternion.AngleAxis(-26 * sprint, right)
                * Quaternion.AngleAxis(14 * stride * sprint, up) * _liftNeck.rotation;
            DriveArm(_leftArm, _leftElbow, _leftPalm, -1, -stride);
            DriveArm(_rightArm, _rightElbow, _rightPalm, 1, stride);
        }

        void Foot(Transform thigh, Transform shin, Transform foot, float side, float phase)
        {
            float swing = Mathf.Clamp01((phase - .32f) / .68f);
            float flight = Mathf.Sin(swing * Mathf.PI);
            float z = .64f - 4 * phase + 4 * Mathf.SmoothStep(0, 1, swing);
            float y = .15f + flight * (.68f + .22f * Mathf.Sin(2 * Mathf.PI * swing));
            var goal = LiftPoint(side * .24f, y, z);
            var planted = Quaternion.LookRotation(forward, up) * Quaternion.Euler(64 * flight, 0, 0);
            var initial = foot.rotation;
            PlayerAnimationController.SolveTwoBoneIK(thigh, shin, foot, goal,
                thigh.position + forward + right * (.24f * side), sprint);
            // The toe joint defines forward on this rig, independent of bone roll.
            if (foot.childCount > 0)
            {
                var toes = foot.GetChild(0).position - foot.position;
                var flat = Quaternion.FromToRotation(toes, planted * new Vector3(0, -.32f, 1)) * foot.rotation;
                foot.rotation = Quaternion.Slerp(initial, flat, sprint);
            }
        }

        void DriveArm(Transform arm, Transform elbow, Transform hand, float side, float swing)
        {
            Vector3 pump = forward * (1.27f * swing) + right * (.32f * side)
                - up * (.98f - .94f * Mathf.Max(0, swing));
            var pole = arm.position + right * side * .5f - forward - up * .6f;
            PlayerAnimationController.SolveTwoBoneIK(arm, elbow, hand, arm.position + pump, pole, sprint);
            var tips = hand.position - elbow.position;
            PoseHand(hand, tips, -side * right, side < 0 ? 0 : 12, .46f, sprint);
        }
        if (weight <= 0) return;
        float brace = 1 - pull + .74f * rake;
        float lean = 22 + 16 * thrust - 56 * pull + 46 * rake;
        float twist = -9 + 9 * thrust + 52 * pull - 105 * rake;

        // Compress into the plant, then unwind from the pelvis through the ribs.
        if (_hips && _leftFoot && _rightFoot)
        {
            var left = _leftFoot.position;
            var rear = _rightFoot.position;
            // Lead with the left knee, trail the push-off foot and settle into a split stance.
            float drive = Ease(plantStart,FullMutantAttack.LiftCatch);
            float flight = Mathf.Sin(drive * Mathf.PI);
            float plant = drive * (1 - Ease(1.8f,2.28f));
            left += weight * (forward * (.39f*plant + .32f*flight) + up*(.43f*flight));
            rear += weight * (-forward * (.44f*plant + .22f*flight) + up*(.26f*flight));
            _hips.position += up * (.21f*flight);
            _hips.position += weight * (.09f * right * (pull - 1.6f*rake) - up * (.24f*brace));
            Bend(_hips, .12f);
            PlayerAnimationController.SolveTwoBoneIK(_leftThigh,_leftShin,_leftFoot,left,left + forward - right*.3f,1);
            PlayerAnimationController.SolveTwoBoneIK(_rightThigh,_rightShin,_rightFoot,rear,rear + forward + right*.3f,1);
        }
        Bend(_lower,.26f);
        Bend(_middle,.32f);
        Bend(_liftChest,.30f);
        void Bend(Transform joint, float part)
        {
            if (joint) joint.rotation = Quaternion.AngleAxis(weight * part * twist,up)
                * Quaternion.AngleAxis(weight * part * lean,right)
                * Quaternion.AngleAxis(weight * part * (17*rake - 10*pull),forward) * joint.rotation;
        }
        if (_liftNeck) _liftNeck.rotation = Quaternion.AngleAxis(-twist*.58f*weight,up)
            * Quaternion.AngleAxis(-lean*.62f*weight,right) * _liftNeck.rotation;

        Vector3 grip = LiftPoint(-.28f, 1.94f + lift, 1.07f);
        if (caught && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(cue.CaughtPlayerPlusOne - 1, out var victim))
            grip = victim.transform.position + up * 1.96f - forward * .21f;
        var palm = Vector3.Lerp(LiftPoint(-1.15f,1.54f,-.48f),grip,thrust);
        var blade = Vector3.Lerp(LiftPoint(1.18f,1.48f,-.55f),LiftPoint(.24f,1.65f,1.03f),thrust);
        // Lead the windup with the elbow. Carry the wrist behind the shoulder,
        // pause high, then cut across chest height and finish beyond the opposite hip.
        float arc = Mathf.Sin(rake * Mathf.PI);
        float coil = caught ? Ease(1.25f,1.56f) : 0;
        blade = Vector3.Lerp(blade, LiftPoint(1.86f, 3.05f, -.48f), pull);
        blade = Vector3.Lerp(blade, LiftPoint(1.48f, 3.74f, -1.34f), coil);
        blade = Vector3.Lerp(blade, LiftPoint(-1.75f, 1.3f, .12f), rake)
              + forward * (1.52f * arc) + up * (.34f * arc) + right * (.33f * arc);
        PlayerAnimationController.SolveTwoBoneIK(_leftArm,_leftElbow,_leftPalm,palm,
            _leftArm.position - right - up*.5f,weight);
        PlayerAnimationController.SolveTwoBoneIK(_rightArm,_rightElbow,_rightPalm,blade,
            _rightArm.position + right * 1.4f + up*(pull - .65f - 1.4f*rake) - forward*.54f,weight);

        // Mixamo local Y follows the finger and X spans the knuckles. Set the
        // phalanges from the open bind pose instead of curling an animated fist.
        PoseHand(_leftPalm, forward + up*.22f, right, 0, caught ? Ease(.94f,1.08f) : 0, weight);
        var tips = Vector3.Slerp(forward, up - forward*.34f + right*.32f, pull);
        tips = Vector3.Slerp(tips, forward - right*.52f - up*.84f, Mathf.Clamp01(rake * 1.65f));
        // Local +Z is the direction of finger flexion. Face the victim on
        // the backswing and lead with the palm as the hand rakes inward.
        var palmNormal = Vector3.Slerp(-right, forward - right*.3f, pull * (1 - rake));
        PoseHand(_rightPalm, tips, palmNormal, 12, pull, weight);

        void PoseHand(Transform hand, Vector3 direction, Vector3 normal, int start, float curl, float blend)
        {
            var face = Vector3.ProjectOnPlane(normal, direction);
            if (face.sqrMagnitude > .001f)
                hand.rotation = Quaternion.Slerp(hand.rotation, Quaternion.LookRotation(face, direction), blend);
            for (int i = 0; i < 12; i++)
            {
                var joint = _claws[start+i];
                if (!joint) continue;
                bool gripping = start == 0;
                float fan = (i/3 - 1.5f) * (gripping ? -9 : 29);
                float bend = i%3 == 0 ? -8 : i%3 == 1 ? 24 : 49;
                if (gripping) bend = i%3 == 0 ? 23 : 50;
                var pose = Quaternion.Euler(bend * curl, 0, i%3 == 0 ? fan : 0);
                joint.localRotation = Quaternion.Slerp(joint.localRotation, pose, blend);
            }
        }
    }
}
