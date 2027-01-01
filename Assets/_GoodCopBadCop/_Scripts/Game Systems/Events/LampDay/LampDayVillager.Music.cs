using UnityEngine;

public partial class LampDayVillager
{
    internal bool IsSinger { get; private set; }

    private Transform _lute;
    private float _voice;
    private float _armScale;
    private float _playing;

    internal void JoinChoir(bool lead)
    {
        var rig = _character.animator;
        if (!rig || !rig.isHuman) return;
        IsSinger = true;
        var arm = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var elbow = rig.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        var hand = rig.GetBoneTransform(HumanBodyBones.LeftHand);
        _armScale = (Vector3.Distance(arm.position, elbow.position) +
                     Vector3.Distance(elbow.position, hand.position)) / .9f;
        if (!lead) return;
        var instrument = Resources.Load<GameObject>("Lamp Day Lute");
        if (!instrument) return;
        _lute = Instantiate(instrument, transform).transform;
        _lute.localScale = Vector3.one * (_armScale / Mathf.Abs(transform.lossyScale.x));
    }

    // The recording is a single mix. Both performers follow the same playback clock,
    // including after a loop, a dialogue duck or adopting an already-running procession.
    private void PerformSong()
    {
        if (!_owner || !_character || _character.HasDeathPose) return;
        var rig = _character.animator;
        if (!rig || !rig.isActiveAndEnabled || rig.speed == 0) return;
        var source = _owner.Choir;
        bool audible = source && source.isPlaying && source.volume > .05f &&
                       !_owner.Attacker && !(DialogueManager.Instance && DialogueManager.Instance.IsSpeaking);
        _voice = Mathf.MoveTowards(_voice, audible ? 1 : 0, Time.deltaTime * 3);
        float time = source ? source.time : 0;
        float beat = time * (Mathf.PI / .325f);
        float phrase = time * 1.68f + (_lute ? 0 : 1.2f);
        float sway = Mathf.Sin(phrase) * _voice;
        var chest = rig.GetBoneTransform(HumanBodyBones.Chest);
        var head = rig.GetBoneTransform(HumanBodyBones.Head);
        var right = transform.right;
        var forward = transform.forward;
        if (chest) chest.Rotate(forward, 3.2f * sway, Space.World);
        if (head)
        {
            head.Rotate(right, (-7 + 3 * Mathf.Sin(phrase - .5f) + Mathf.Sin(beat)) * _voice, Space.World);
            head.Rotate(Vector3.up, 5 * sway, Space.World);
        }
        if (!_lute)
        {
            // A small open-handed conducting gesture on the harmony part.
            var shoulder = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
            Vector3 goal = shoulder.position + _armScale * (forward * .57f +
                right * .13f + Vector3.up * (-.27f + .09f * Mathf.Sin(beat - .36f)));
            Reach(rig, false, goal, _voice * (1 - _fear));
            return;
        }

        var left = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var other = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        var centre = (left.position + other.position) * .5f;
        _playing = Mathf.MoveTowards(_playing, 1 - _fear, Time.deltaTime * 5);
        Quaternion facing = Quaternion.LookRotation(forward);
        _lute.SetPositionAndRotation(centre + _armScale * (right * .14f + forward * .39f -
            Vector3.up * (.43f + .19f * (1 - _playing))), facing *
            Quaternion.Euler(-8, 12, -19 + 2 * sway + 8 * (1 - _playing)));

        float stroke = Mathf.Sin(beat + .24f * Mathf.Sin(beat));
        float neck = -.68f + .048f * Mathf.Sin(phrase * .7f);
        Reach(rig, true, _lute.TransformPoint(neck, -.095f, -.024f), _playing);
        // Wrap the sleeve around the wide end of the bowl before crossing the strings.
        Reach(rig, false, _lute.TransformPoint(.17f + .015f * Mathf.Cos(beat),
            .055f + .096f * stroke * _voice, .16f), _playing,
            _lute.TransformPoint(.78f, .14f, .25f));
        AimFingers(rig, HumanBodyBones.RightHand, HumanBodyBones.RightMiddleDistal,
            new Vector3(-.24f, -.055f, -.11f));
        AimFingers(rig, HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleDistal,
            new Vector3(0, .15f, .19f));
    }

    private void AimFingers(Animator rig, HumanBodyBones hand, HumanBodyBones finger, Vector3 direction)
    {
        var wrist = rig.GetBoneTransform(hand);
        var tip = rig.GetBoneTransform(finger);
        if (!tip) return;
        var turn = Quaternion.FromToRotation(tip.position - wrist.position, _lute.TransformDirection(direction));
        wrist.rotation = Quaternion.Slerp(Quaternion.identity, turn, _playing) * wrist.rotation;
    }

    private void Reach(Animator rig, bool left, Vector3 target, float weight, Vector3? elbowHint = null)
    {
        var arm = rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
        var elbow = rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
        var wrist = rig.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
        Vector3 pole = arm.position + _armScale * (Vector3.down * .75f +
            transform.right * (left ? -.36f : .58f) - transform.forward * .2f);
        PlayerAnimationController.SolveTwoBoneIK(arm, elbow, wrist, target, elbowHint ?? pole, weight);
    }
}
