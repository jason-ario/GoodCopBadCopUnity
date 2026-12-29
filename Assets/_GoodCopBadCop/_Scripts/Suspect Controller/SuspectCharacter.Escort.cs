using System.Collections.Generic;
using GoodCopBadCop.Ambient;
using GoodCopBadCop.Booth;
using GoodCopBadCop.SuspectBehaviorAnimation;
using GoodCopBadCop.Visuals;
using Unity.Netcode;
using UnityEngine;

// The patient retains its NetworkObject and NetworkTransform. The two officers
// are visual actors, sampled on each peer from the same server clock and route.
public partial class SuspectCharacter
{
    struct EscortTicket : INetworkSerializeByMemcpy
    {
        public double start;
        public Vector3 origin;
        public int slot, day;
        public bool betrayed;
    }

    readonly NetworkVariable<EscortTicket> _escort = new();
    WardEscort _detail;
    double? _escortPausedAt;
    public bool InEscort => _escort.Value.slot > 0;
    public bool ClearOfBooth => !InEscort || (_detail != null && _detail.Clear);

    public void BeginEscort(int bed, int day, bool betrayed)
    {
        if (!IsServer || InEscort) return;
        StopNavigation();
        if (NavAgent) NavAgent.enabled = false;
        SetWalkingToBoothServer(false);
        SetMovementSpeed(2.25f);
        _escort.Value = new EscortTicket
        {
            start = NetworkManager.ServerTime.Time, origin = transform.position,
            day = day, slot = bed + 1, betrayed = betrayed
        };
    }

    void EscortChanged(EscortTicket previous, EscortTicket next)
    {
        // Moving the clock forward after a solo pause must not respawn the officers.
        if (previous.slot != 0 && previous.slot == next.slot && _detail != null) return;
        StopEscortVisuals();
        if (next.slot == 0) return;
        if (lookAnimator) lookAnimator.SetLookTarget(null);
        GetComponentInChildren<SuspectBehaviorAnimationAdapter>()?.ReleaseAll();
        if (QuarantineWard.Instance) _detail = new WardEscort(this, next, QuarantineWard.Instance);
    }

    void StopEscortVisuals()
    {
        _escortPausedAt = null;
        _detail?.Dispose();
        _detail = null;
    }

    void TickEscort()
    {
        if (!IsSpawned || !QuarantineWard.Instance) return;
        double now = NetworkManager.ServerTime.Time;
        // The solo pause menu freezes scaled time, but NGO's clock keeps advancing.
        // Co-op menus leave time running. Replicate the adjusted epoch for late joiners.
        if (Time.timeScale == 0f)
        {
            if (IsServer) _escortPausedAt ??= now;
            return;
        }
        if (_escortPausedAt.HasValue && IsServer)
        {
            var ticket = _escort.Value;
            ticket.start += now - _escortPausedAt.Value;
            _escortPausedAt = null;
            _escort.Value = ticket;
        }
        _detail ??= new WardEscort(this, _escort.Value, QuarantineWard.Instance);
        if (_detail.Sample((float)(now - _escort.Value.start)) && IsServer)
            _escort.Value = default;
    }

    sealed class WardEscort
    {
        const float Speed = 2.25f, StepOff = 5.1f;
        readonly SuspectCharacter patient;
        readonly EscortTicket ticket;
        readonly QuarantineWard ward;
        readonly Transform bed;
        readonly Animator lead, rear;
        FootstepsAudio footsteps;
        float leadStride = .36f, rearStride = .08f;
        bool positioned;
        readonly EscortCuffs cuffs = new();
        readonly EBoothTemperament mood;
        readonly List<Vector3> route = new();
        readonly List<float> stops = new();
        readonly float gate, door, aisle, length;
        readonly Vector3 seatFront;
        bool exitHeld, entryHeld, perimeterHeld, doorHeld, walking, stopped, seated;
        bool latched, released, faded, shocked, walkBlended, sitBlended;
        static readonly int WalkState = Animator.StringToHash("Base Layer.Walking");
        static readonly int SitState = Animator.StringToHash("Base Layer.Sitting Idle");
        public bool Clear { get; private set; }

        public WardEscort(SuspectCharacter patient, EscortTicket ticket, QuarantineWard ward)
        {
            this.patient = patient;
            this.ticket = ticket;
            this.ward = ward;
            bed = ward.beds[ticket.slot - 1];
            mood = ticket.betrayed ? EBoothTemperament.Defiant :
                patient.Data?.boothVoice?.temperament ?? EBoothTemperament.Steady;
            lead = Instantiate(ward.officer);
            rear = Instantiate(ward.officer);
            lead.name = "Intake officer";
            rear.name = "Escorting officer";
            Add(ticket.origin);
            foreach (Transform point in ward.escortRoute)
            {
                Add(point.position);
                if ((point.position - ward.perimeter.transform.position).sqrMagnitude < 1) gate = stops[^1];
                if ((point.position - ward.entrance.transform.position).sqrMagnitude < 1) door = stops[^1];
            }
            seatFront = bed.position + bed.forward * 1.06f;
            seatFront.y = ward.intake.position.y;
            var turn = ward.intake.position;
            turn += Vector3.Project(seatFront - turn, ward.transform.forward);
            Add(turn);
            aisle = stops[^1];
            Add(seatFront);
            length = stops[^1];
        }

        void Add(Vector3 point)
        {
            stops.Add(route.Count == 0 ? 0 : stops[^1] + Vector3.Distance(route[^1], point));
            route.Add(point);
        }

        Vector3 Point(float distance)
        {
            for (int i = 1; i < stops.Count; i++)
                if (distance <= stops[i])
                    return Vector3.Lerp(route[i-1], route[i], Mathf.InverseLerp(stops[i-1], stops[i], distance));
            return route[^1];
        }

        static float Ease(float t, float start, float end) =>
            Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, t));

        static float Beat(float t, float start, float peak, float end) =>
            Ease(t, start, peak) * (1 - Ease(t, peak, end));

        static void Hold(GateController g, ref bool held, bool required, Vector3 from)
        {
            if (held == required || !g || !g.IsSpawned) return;
            if (required) g.BeginPassage(from);
            else g.EndPassage();
            held = required;
        }

        void Access(float time, float d, float returning)
        {
            Hold(ward.boothEntry, ref entryHeld, time < 2, ward.boothEntry.transform.position + Vector3.right);
            Hold(ward.boothExit, ref exitHeld, d < 8, ticket.origin);
            Hold(ward.perimeter, ref perimeterHeld, d > gate - 6 && d < gate + 5, Point(gate - 3));
            bool needDoor = d > door - 6 && d < door + 5 ||
                returning > 0 && returning < door + 6 && returning > door - 5;
            if (doorHeld != needDoor)
            {
                ward.HoldEntrance(needDoor);
                doorHeld = needDoor;
            }
        }

        public bool Sample(float t)
        {
            float distance = Mathf.Clamp((t - StepOff) * Speed, 0, length);
            float arrival = t - StepOff - length / Speed;
            float back = arrival > 2.8f ? length - (arrival - 2.8f) * Speed : 0;
            if (patient.IsServer)
            {
                Access(t, distance, back);
                Clear = distance > 8;
                if (!shocked && t > 1.65f)
                {
                    shocked = true;
                    if (mood == EBoothTemperament.Nervous || mood == EBoothTemperament.Defiant)
                        patient.FireAnimatorTrigger("Shocked");
                }
                if (!walking && t >= StepOff)
                {
                    walking = true;
                    patient.SetLocomotionState(true);
                }
                if (!stopped && arrival >= 0)
                {
                    stopped = true;
                    patient.SetLocomotionState(false);
                }
                if (arrival < 1.45f)
                {
                    var facing = Point(distance + .48f) - Point(distance - .48f);
                    var direction = Quaternion.Slerp(Quaternion.LookRotation(Vector3.back),
                        Quaternion.LookRotation(facing), Ease(t, 4.42f, StepOff + .12f));
                    patient.transform.SetPositionAndRotation(Point(distance),
                        Quaternion.Slerp(direction, bed.rotation, Ease(arrival, 0, .86f)));
                }
                else if (!seated)
                {
                    seated = true;
                    patient.SetAnimatorBool("Sitting", true);
                }
                if (arrival >= 1.45f && patient._wardAdmissionDay.Value < 0)
                {
                    patient.transform.SetPositionAndRotation(Vector3.Lerp(seatFront, bed.position,
                        Ease(arrival, 1.45f, 2.14f)), bed.rotation);
                    if (arrival >= 2.14f) patient.AdmitToWard(ticket.day);
                }
            }

            // Shocked normally exits only into the old restraint state. Likewise,
            // idle waits for its loop to end before sitting. Blend on the actual
            // step and mattress contact instead, including on joining clients.
            var rig = patient.animator;
            if (!walkBlended && t >= StepOff && arrival < 0)
            {
                walkBlended = true;
                rig.ResetTrigger("Shocked");
                rig.SetBool("Walking", true);
                if (rig.HasState(0, WalkState)) rig.CrossFadeInFixedTime(WalkState, .21f, 0);
            }
            if (!sitBlended && arrival >= 1.45f)
            {
                sitBlended = true;
                rig.SetBool("Walking", false);
                rig.SetBool("Sitting", true);
                if (rig.HasState(0, SitState))
                    rig.CrossFadeInFixedTime(SitState, arrival >= 2.14f ? .05f : .69f, 0);
            }
            Officer(lead, true, t, distance, back);
            Officer(rear, false, t, distance, back);
            positioned = true;
            if (arrival < 1.63f) Restrain(t, arrival);
            else if (!released)
            {
                released = true;
                cuffs.Clear();
                Latch();
            }

            if (back > 0 && back < door - 3 && !faded)
            {
                faded = true;
                Fade(lead);
                Fade(rear);
            }
            return arrival > 2.8f && back < door - 7;
        }

        static void Fade(Animator officer)
        {
            var fade = officer.gameObject.AddComponent<CharacterDitherFade>();
            fade.IncludeOpaqueAccessories();
            fade.FadeTo(0, 1.4f);
        }

        void Officer(Animator a, bool first, float t, float d, float back)
        {
            float side = first ? -1 : 1;
            Vector3 start = (first ? ward.boothExit : ward.boothEntry).transform.position;
            start += new Vector3(side * 1.65f, 0, -.99f);
            Vector3 contact = ticket.origin + new Vector3(side * .8f, 0, .12f);
            Vector3 pos, facing;
            bool step;
            if (t < StepOff)
            {
                float approach = Mathf.Clamp01(t / (first ? 2.36f : 2.18f));
                pos = Vector3.Lerp(start, contact, approach);
                var ready = first ? Point(1.54f) : ticket.origin + new Vector3(1.38f, 0, .6f);
                pos = Vector3.Lerp(pos, ready, Ease(t, 4.31f, StepOff));
                facing = Vector3.Slerp(Vector3.left * side,
                    (ticket.origin - contact).normalized + Vector3.back * .64f, Ease(t, 1.79f, 2.42f));
                facing = Vector3.Slerp(facing, Vector3.left, Ease(t, 4.18f, StepOff));
                step = approach < 1 || t > 4.31f;
            }
            else
            {
                // The lead officer steps clear in the central aisle. The rear
                // officer stays close enough to unlock the cuffs at the bed.
                float progress = first ? Mathf.Min(aisle, d + 1.54f) : d - 1.38f;
                if (back > 0) progress = first ? Mathf.Min(aisle, back - 4.35f) : back - 1.38f;
                pos = Point(progress);
                if (!first && progress < 0) pos += new Vector3(-progress, 0, -.43f * progress);
                facing = Point(progress + .52f) - Point(progress - .52f);
                step = back > 0 || d < length;
                if (first)
                {
                    float aside = Ease(progress, aisle - 1.6f, aisle);
                    pos += ward.transform.forward * (1.45f * aside);
                    if (progress >= aisle)
                    {
                        step = false;
                        facing = seatFront - pos;
                    }
                }
                if (back > 0 && step)
                {
                    facing = -facing;
                    // Leave the centre of the doorway free for incoming groups.
                    pos += ward.transform.right * (.96f * Ease(aisle - progress, 0, 2.8f));
                }
                if (!first && d == length && back == 0)
                {
                    float atBed = t - StepOff - length / Speed;
                    float close = Ease(atBed, 0, .7f) * (1 - Ease(atBed, 1.55f, 2.72f));
                    pos = Vector3.Lerp(pos, Point(length - .79f) + bed.forward * .25f, close);
                    facing = seatFront - pos;
                    step = atBed < .63f || atBed > 1.68f;
                }
            }
            facing.y = 0;
            if (positioned && step && !faded)
            {
                float travel = Vector3.Distance(pos, a.transform.position);
                ref float stride = ref (first ? ref leadStride : ref rearStride);
                // Count actual travel so the officers stay quiet while restraining or waiting.
                if (travel < 1.5f) stride += travel;
                if (stride >= .82f)
                {
                    stride -= .82f;
                    if (!footsteps && PlayerInstance.Instance)
                        footsteps = PlayerInstance.Instance.GetComponentInChildren<FootstepsAudio>();
                    if (footsteps && SFXController.Instance)
                    {
                        bool indoors = ward.GetComponent<GoodCopBadCop.EnvironmentSystem.BunkerFogZone>()?.Contains(pos + Vector3.up) == true;
                        var clips = indoors ? footsteps.insideFootstepClips : footsteps.outsideFootstepClips;
                        if (clips != null && clips.Length > 0)
                            SFXController.Instance.PlayAtPosition(clips[Random.Range(0, clips.Length)], pos,
                                .65f, Random.Range(.88f, 1.02f), 14f);
                    }
                }
            }
            a.transform.position = pos;
            if (facing.sqrMagnitude > .0001f)
                a.transform.rotation = Quaternion.RotateTowards(a.transform.rotation,
                    Quaternion.LookRotation(facing), 405 * Time.deltaTime);
            if (a.GetBool("Walking") != step) a.SetBool("Walking", step);
        }

        void Latch()
        {
            if (ward.latch && SFXController.Instance)
                SFXController.Instance.PlayAtPosition(ward.latch, patient.transform.position, .8f, 1f, 9f);
        }

        void Restrain(float t, float arrival)
        {
            var body = patient.animator;
            if (!body || !body.isHuman || !body.isActiveAndEnabled) return;
            var root = patient.transform;
            float catchBeat = Beat(t, 2.12f, 2.66f, 3.32f);
            float pull = Beat(t, 2.84f, 3.24f, 3.93f);
            float settle = Ease(t, 3.2f, 4.5f) * (1 - Ease(arrival, .65f, 1.42f));
            float glance = Beat(t, 4.16f, 5.1f, 6.48f) + Beat(t, 9, 9.6f, 11);
            float pitch, twist, nod;
            switch (mood)
            {
                case EBoothTemperament.Defiant:
                    pitch = -13 * catchBeat + 16 * pull - 4 * settle;
                    twist = 24 * catchBeat - 31 * pull;
                    nod = -14 * pull - 6 * settle;
                    break;
                case EBoothTemperament.Nervous:
                    pitch = 15 * catchBeat + 8 * settle;
                    twist = 13 * Mathf.Sin(t * 7) * (catchBeat + pull);
                    nod = 12 * settle + 8 * pull;
                    break;
                case EBoothTemperament.Reserved:
                    pitch = 7 * pull + 9 * settle;
                    twist = -4 * catchBeat;
                    nod = 17 * settle;
                    glance = 0;
                    break;
                case EBoothTemperament.Impatient:
                    pitch = 12 * pull;
                    twist = -20 * catchBeat + 15 * pull;
                    nod = -10 * catchBeat;
                    glance *= -1.3f;
                    break;
                case EBoothTemperament.Playful:
                    pitch = -6 * catchBeat + 5 * settle;
                    twist = 15 * pull;
                    nod = -9 * pull;
                    glance *= 1.45f;
                    break;
                default:
                    pitch = 5 * pull + 3 * settle;
                    twist = 5 * catchBeat;
                    nod = 8 * pull;
                    break;
            }
            float sink = .004f * Mathf.Abs(pitch) + .022f * catchBeat;
            SuspectController.ShiftWeight(body, root.right * (.003f * twist) - Vector3.up * sink, pitch, twist);
            var head = body.GetBoneTransform(HumanBodyBones.Head);
            if (head) head.rotation = Quaternion.AngleAxis(32 * glance - twist * .6f, Vector3.up)
                * Quaternion.AngleAxis(nod, root.right) * head.rotation;

            float grip = Ease(t, 2.32f, 3.14f) * (1 - Ease(arrival, 1.05f, 1.47f));
            // Raise the wrists above the document tray for the latch, then
            // lower them together before pivoting into the lane.
            float present = Ease(t, 2.25f, 2.95f) * (1 - Ease(t, 3.95f, 4.92f));
            cuffs.Apply(body, root, grip, present);
            if (!latched && t >= 3.11f)
            {
                latched = true;
                if (t < 3.55f) Latch();
            }
            float reach = Ease(t, 2.22f, 2.96f) * (1 - Ease(t, 3.84f, 4.36f));
            float unlock = Ease(arrival, .37f, .9f) * (1 - Ease(arrival, 1.11f, 1.58f));
            if (unlock > 0) Assist(rear, body, Vector3.Dot(bed.position - ward.intake.position, ward.transform.right) < 0, unlock);
            if (reach > 0)
            {
                Assist(lead, body, true, reach);
                Assist(rear, body, false, reach);
            }
        }

        static void Assist(Animator guard, Animator body, bool left, float amount)
        {
            float sign = left ? 1 : -1;
            SuspectController.ShiftWeight(guard, guard.transform.forward * (.12f * amount)
                - Vector3.up * (.08f * amount), 14 * amount, sign * 9 * amount);
            var wrist = body.GetBoneTransform(left ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
            var elbow = body.GetBoneTransform(left ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
            var hand = guard.GetBoneTransform(left ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
            var other = guard.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            if (hand && wrist) SuspectController.Reach(hand, Vector3.Lerp(hand.position, wrist.position, amount), Vector3.down, .8f);
            if (other && elbow) SuspectController.Reach(other, Vector3.Lerp(other.position, elbow.position, amount), Vector3.down, .8f);
        }

        public void Dispose()
        {
            if (patient && patient.IsServer && ward && patient.NetworkManager && !patient.NetworkManager.ShutdownInProgress)
            {
                Hold(ward.boothEntry, ref entryHeld, false, default);
                Hold(ward.boothExit, ref exitHeld, false, default);
                Hold(ward.perimeter, ref perimeterHeld, false, default);
                if (doorHeld) ward.HoldEntrance(false);
            }
            cuffs.Clear();
            if (lead) Destroy(lead.gameObject);
            if (rear) Destroy(rear.gameObject);
        }
    }
}
