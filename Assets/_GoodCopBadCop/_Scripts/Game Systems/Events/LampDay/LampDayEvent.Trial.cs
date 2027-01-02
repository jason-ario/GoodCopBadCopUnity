using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using GoodCopBadCop.Ambient;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

public partial class LampDayEvent
{
    internal enum Trial : byte { None, Approach, Waiting, Address, Reveal, Examine, Decide, Answer, Leaving }
    internal enum Verdict : byte { None, Mercy, Custody, Death }
    private readonly NetworkVariable<Trial> _trial = new();
    private readonly NetworkVariable<Verdict> _verdict = new();
    private readonly NetworkVariable<double> _addressTime = new();
    private AudioClip _trialMusic;
    private readonly NetworkVariable<double> _revealTime = new();
    private readonly NetworkVariable<double> _decisionTime = new();
    private readonly NetworkVariable<bool> _admitted = new();
    private NetworkList<ulong> _pilgrims;
    private readonly List<SuspectCharacter> _returning = new();
    private readonly FieldEscort _escort = new();
    private ScriptedObjectiveThreat _approachTask, _inspectTask, _escortTask;
    private bool _addressDone, _responseStarted;
    private float _started;
    private int _generation;
    private string _ringerPrefab;
    private SuspectCharacter Witness => _returning[0];
    private SuspectCharacter Irakli => _returning[1];
    internal Trial Stage => _trial.Value;
    internal Verdict Decision => _verdict.Value;
    internal float RevealAge => (float)(NetworkManager.ServerTime.Time - _revealTime.Value);
    internal float DecisionAge => (float)(NetworkManager.ServerTime.Time - _decisionTime.Value);
    internal bool CanSingAtFire => Phase == LampDayPhase.Arrived && NetworkManager.ServerTime.Time >= _songStart.Value;
    internal bool Shaken => Decision == Verdict.Death && DecisionAge < 55f;
    internal bool EscortingWitness => Decision == Verdict.Custody && !_admitted.Value && Stage == Trial.None;
    private static Vector3 Station(int i) => i switch
    {
        0 => new Vector3(253.1f, .5f, 278.2f),
        1 => new Vector3(255.35f, .5f, 279.4f),
        _ => new Vector3(254 + (i % 2 == 0 ? -1 : 1) * (3.3f + (i - 2) / 2 * 1.55f), .5f,
            280.6f + (i - 2) / 2 * 1.3f)
    };

    private Vector3 Woodline(int i)
    {
        float sign = i % 2 == 0 ? -1 : 1;
        return GroundToNavMesh(BonfireCentre + new Vector3(sign * (21 + i * .7f), 0, -5 + i * 2));
    }

    // Walk in during the last few seconds of the march. Keep the procession,
    // its song and the escort objective running until the residents arrive.
    private bool SendVigilServer()
    {
        if (_returning.Count > 0) return true;
        var gate = CultGateEvent.Instance;
        var cast = gate ? gate.VigilRoster() : null;
        if (cast == null || cast.Count < 2 || !ScriptedDialogueRunner.Instance) return false;
        for (int i = 0; i < cast.Count; i++)
        {
            if (i == 0) _ringerPrefab = cast[i].name;
            var start = Woodline(i);
            var end = GroundToNavMesh(Station(i));
            var c = gate.SpawnMemberServer(cast[i], start, Quaternion.LookRotation(Flat(end - start)), "Vigil " + i);
            if (!c) { ResetTrialServer(); return false; }
            c.SetImmuneToDamage(true);
            c.SetDialogueInteractionDisabled(true);
            _returning.Add(c);
            _pilgrims.Add(c.NetworkObjectId);
            c.SetLocomotionState(true);
            c.NavigateTo(end, () => SettleCultist(c), 2.45f);
        }
        return true;
    }

    private void BeginTrialServer()
    {
        if (!IsServer || Phase != LampDayPhase.Marching) return;
        if (!SendVigilServer())
        {
            Debug.LogWarning("[LampDayEvent] Missing gate cast or dialogue runner. Continuing to the fire.");
            ArriveServer();
            return;
        }
        _phase.Value = LampDayPhase.Judgment;
        _trial.Value = Trial.Approach;
        _started = Time.time;
        // Line the residents up on the side where they will settle afterwards.
        var order = new List<int>();
        for (int i = 0; i < _villagers.Count; i++) order.Add(i);
        order.Sort((a, b) => GetStandingPosition(a, order.Count, BonfireCentre).x.CompareTo(
            GetStandingPosition(b, order.Count, BonfireCentre).x));
        int half = (order.Count + 1) / 2;
        for (int i = 0; i < _villagers.Count; i++)
        {
            var v = _villagers[i];
            if (!v || !v.Character) continue;
            // Leave a central aisle to the kneeling witness.
            int rank = order.IndexOf(i);
            int slot = rank < half ? half - rank - 1 : rank - half;
            float x = (rank < half ? -1 : 1) * (2.7f + slot % 4 * 1.42f);
            var p = new Vector3(253.8f + x, .5f, 274.4f - slot / 4 * 1.65f);
            SendToSpotServer(v, GroundToNavMesh(p), _walkAnimReferenceSpeed * v.SpeedFactor);
        }
    }

    private static void SettleCultist(SuspectCharacter c)
    {
        if (!c || !c.IsSpawned) return;
        c.StopNavigation();
        c.SetLocomotionState(false);
        c.transform.DORotateQuaternion(Quaternion.LookRotation(Flat(new Vector3(253.6f,0,273) - c.transform.position)), .55f);
    }

    private void TickTrialServer()
    {
        foreach (var v in _villagers)
        {
            if (!v || !v.Character) continue;
            // The back rows can still be walking in when the first shot starts.
            // Redirect anyone pushed into the camera aisle, including settled agents.
            var pos = v.transform.position;
            if (Stage != Trial.Approach && pos.z >= 274.85f && pos.x >= 251.25f && pos.x <= 256.4f)
            {
                var agent = GetActiveAgent(v);
                if (agent == null) v.transform.position = v.FinalSpot;
                else if (!agent.Warp(v.FinalSpot)) continue;
            }
            else if (v.ReachedFinalSpot || !TickWalkToSpotServer(v, Time.deltaTime)) continue;
            SettleServer(v);
            TurnTowardsServer(v, Station(0) - v.transform.position, .55f);
        }
        if (Stage == Trial.Approach)
        {
            bool expired = Time.time - _started > 19;
            if (!expired)
                for (int i = 0; i < _returning.Count; i++)
                    if (FlatDistance(_returning[i].transform.position, Station(i)) > .65f) return;
            for (int i = 0; i < _returning.Count; i++)
            {
                var member = _returning[i];
                member.transform.DOKill();
                SettleCultist(member);
                if (member.NavAgent) member.NavAgent.enabled = false;
                if (expired && FlatDistance(member.transform.position, Station(i)) > .8f)
                    member.transform.position = GroundToNavMesh(Station(i));
            }
            _trial.Value = Trial.Waiting;
        }
        var runner = ScriptedDialogueRunner.Instance;
        if (!runner) return;
        if (Stage == Trial.Waiting)
        {
            var officer = NearestLivingPlayer(Irakli.transform.position);
            if (!officer || Vector3.Distance(officer.position, Irakli.transform.position) > 5 ||
                !runner.CanStartSpeakerSequenceNow(Irakli)) return;
            _addressTime.Value = NetworkManager.ServerTime.Time;
            _trial.Value = Trial.Address;
            Speak(Irakli, Opening(), Trial.Address, () =>
            {
                _revealTime.Value = NetworkManager.ServerTime.Time;
                _trial.Value = Trial.Reveal;
                Speak(Irakli, Unmasking(), Trial.Reveal, () => _addressDone = true);
            });
        }
        if (Stage == Trial.Reveal)
        {
            if (RevealAge >= 1.68f && !_symptoms)
            {
                _symptoms = true;
                Witness.InitializeWithForcedAnomalyTypes(new[] { nameof(HighTemperatureAnomaly),
                    nameof(HighRadiationAnomaly), nameof(HeartRateAnomaly), nameof(BlackEyesAnomaly),
                    nameof(BlueVeinsAnomaly), nameof(LesionAnomaly), nameof(RandomTumorAnomaly),
                    nameof(RandomTentacleAnomaly), nameof(TwitchingAnomaly) });
            }
            if (_addressDone && RevealAge > 2.85f) _trial.Value = Trial.Examine;
        }
        if (Stage == Trial.Answer && !_responseStarted && DecisionAge > 1.2f && runner.CanStartSpeakerSequenceNow(Irakli))
        {
            _responseStarted = true;
            void Respond() => Speak(Irakli, Response(), Trial.Answer, () => StartCoroutine(WithdrawServer()));
            if (Decision == Verdict.Custody) Speak(Witness, AcceptCustody(), Trial.Answer, Respond);
            else Respond();
        }
    }

    private bool _symptoms;

    private void Speak(SuspectCharacter speaker, ScriptedDialogue lines, Trial stage, Action next,
        Action<int> choice = null, Action cancel = null, ulong officer = ulong.MaxValue)
    {
        int generation = _generation;
        bool Current() => IsSpawned && generation == _generation && Stage == stage;
        ScriptedDialogueRunner.Instance.PlayDialogue(speaker, lines,
            onComplete: () => { if (Current()) next(); },
            initialParticipantClientId: officer, participantRadius: 11, useWorldDialogueCamera: true,
            allowParticipantExit: cancel != null,
            onAbandoned: () => { if (Current()) cancel?.Invoke(); },
            onChoiceAnswered: index => { if (Current()) choice?.Invoke(index); });
    }

    internal void InteractWitness(PickableObject cuffs = null)
    {
        if (cuffs) CuffWitnessRpc(cuffs.NetworkObject);
        else AddressWitnessRpc();
    }

    private bool NearWitness(ulong id, out Transform officer)
    {
        officer = GetPlayerTransform(id);
        return officer && _returning.Count > 0 && Witness && !Witness.IsDead &&
               officer.TryGetComponent<PlayerHealth>(out var health) && !health.IsDead &&
               Vector3.Distance(officer.position, Witness.transform.position) < 3.65f;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void AddressWitnessRpc(RpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        if (!NearWitness(id, out var officer)) return;
        if (EscortingWitness)
        {
            var ward = QuarantineWard.Instance;
            if (ward && ward.AtIntake(officer.position) && ward.AtIntake(Witness.transform.position) &&
                ward.AdmitBellRinger(_ringerPrefab))
            {
                _escort.StopEscort();
                _admitted.Value = true;
                Witness.NetworkObject.Despawn();
            }
            else _escort.Lead(Witness, id);
            return;
        }
        var runner = ScriptedDialogueRunner.Instance;
        if (Stage != Trial.Examine || !runner || !runner.CanStartSpeakerSequenceNow(Witness)) return;
        _trial.Value = Trial.Decide;
        int result = -1;
        void Cancel() => _trial.Value = Trial.Examine;
        Speak(Witness, ProfessionOfFaith(), Trial.Decide, () =>
        {
            if (result < 0) Cancel();
            else ResolveTrial(result == 0 ? Verdict.Mercy : Verdict.Death);
        }, i => result = i, Cancel, id);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void CuffWitnessRpc(NetworkObjectReference reference, RpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        if (Stage != Trial.Examine || !NearWitness(id, out var officer) || !reference.TryGet(out var obj) ||
            !obj.TryGetComponent<PickableObject>(out var cuffs) || !QuarantineWard.Instance ||
            cuffs.ItemData != QuarantineWard.Instance.handcuffs || !cuffs.IsHeld || cuffs.HolderClientId != id ||
            !officer.TryGetComponent<PlayerPickupController>(out var pickup) ||
            !pickup.HeldObjectRef.TryGet(out var equipped) || equipped != obj) return;
        _escort.Lead(Witness, id);
        ResolveTrial(Verdict.Custody);
        SecureWitnessRpc(reference, id, Witness.transform.position);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void SecureWitnessRpc(NetworkObjectReference reference, ulong officer, Vector3 point)
    {
        if (QuarantineWard.Instance && QuarantineWard.Instance.latch)
            SFXController.Instance?.PlayAtPosition(QuarantineWard.Instance.latch, point, .8f, 1f, 9f);
        if (NetworkManager.LocalClientId != officer || !reference.TryGet(out var obj)) return;
        var pickup = PlayerInstance.Instance.GetComponent<PlayerPickupController>();
        if (pickup.HeldObject && pickup.HeldObject.NetworkObject == obj) pickup.DestroyEquippedItem();
    }

    internal bool TryStrikeWitness(SuspectCharacter target)
    {
        if (!IsServer || Stage != Trial.Examine || _returning.Count == 0 || target != Witness) return false;
        ResolveTrial(Verdict.Death);
        return true;
    }

    private void ResolveTrial(Verdict decision)
    {
        if (Decision != Verdict.None || (Stage != Trial.Examine && Stage != Trial.Decide)) return;
        _decisionTime.Value = NetworkManager.ServerTime.Time;
        _trial.Value = Trial.Answer;
        _verdict.Value = decision;
        CultGateEvent.Instance?.RecordTrial(decision);
        if (decision != Verdict.Death) return;
        Witness.KillAsGuard();
        foreach (var v in _villagers)
            if (v && v.Character) v.Character.PlayFlinch();
    }

    // Two unlit members take a wrist each. Move the three network roots as one
    // formation so agent avoidance cannot separate the hands from the body.
    private readonly NetworkVariable<double> _liftTime = new(-1);
    internal float LiftAge => _liftTime.Value < 0 ? -1 : (float)(NetworkManager.ServerTime.Time - _liftTime.Value);

    internal bool DragPair(out SuspectCharacter left, out SuspectCharacter right)
    {
        left = LocalPilgrim(3);
        right = LocalPilgrim(5);
        return left && right;
    }

    private IEnumerator CollectBody()
    {
        var left = _returning[3];
        var right = _returning[5];
        var body = Witness;
        var root = body.transform;
        var rig = body.animator;
        var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        var head = rig.GetBoneTransform(HumanBodyBones.Head);
        var forward = Flat(head.position - hips.position).normalized;
        if (forward.sqrMagnitude < .5f) forward = -root.forward;
        var facing = Quaternion.LookRotation(forward);
        var side = facing * Vector3.right;
        var centre = GroundToNavMesh(head.position + forward * .28f);
        var origin = Quaternion.Inverse(facing) * (root.position - centre);
        var rotation = Quaternion.Inverse(facing) * root.rotation;
        int waiting = 2;
        void Approach(SuspectCharacter member, float sign)
        {
            member.SetLocomotionState(true);
            member.NavigateTo(GroundToNavMesh(centre + side * (.57f * sign)), () =>
            {
                if (!member) return;
                member.SetLocomotionState(false);
                waiting--;
            }, 2.65f);
        }
        Approach(left, -1);
        Approach(right, 1);
        float deadline = Time.time + 8f;
        while (waiting > 0 && Time.time < deadline && body && left && right) yield return null;
        if (!body || !left || !right || waiting > 0) yield break;
        Vector3 a = left.transform.position, b = right.transform.position;
        Quaternion qa = left.transform.rotation, qb = right.transform.rotation;
        for (float t = 0; t < 1; t += Time.deltaTime * 1.8f)
        {
            float u = Mathf.SmoothStep(0, 1, t);
            left.transform.SetPositionAndRotation(Vector3.Lerp(a, centre - side * .57f, u), Quaternion.Slerp(qa, facing, u));
            right.transform.SetPositionAndRotation(Vector3.Lerp(b, centre + side * .57f, u), Quaternion.Slerp(qb, facing, u));
            yield return null;
        }
        _liftTime.Value = NetworkManager.ServerTime.Time;
        // Finish lifting before the bearers pivot toward the woodline.
        yield return new WaitForSeconds(2.12f);
        var path = new NavMeshPath();
        var exit = Woodline(forward.x < 0 ? 6 : 5);
        if (!NavMesh.CalculatePath(centre, exit, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            yield break;
        left.SetLocomotionState(true);
        right.SetLocomotionState(true);
        float departureTime = Time.time;
        foreach (var corner in path.corners)
        {
            while (FlatDistance(centre, corner) > .08f)
            {
                if (!body || !left || !right) yield break;
                var desired = Quaternion.LookRotation(Flat(corner - centre));
                float turnRate = Mathf.SmoothStep(32f, 95f, (Time.time - departureTime) / 1.6f);
                facing = Quaternion.RotateTowards(facing, desired, turnRate * Time.deltaTime);
                float pace = Mathf.Lerp(.25f, 1.65f, Mathf.Clamp01(1 - Quaternion.Angle(facing, desired) / 75f));
                centre = Vector3.MoveTowards(centre, corner, pace * Time.deltaTime);
                side = facing * Vector3.right;
                left.transform.SetPositionAndRotation(GroundToNavMesh(centre - side * .57f), facing);
                right.transform.SetPositionAndRotation(GroundToNavMesh(centre + side * .57f), facing);
                root.SetPositionAndRotation(GroundToNavMesh(centre + facing * origin), facing * rotation);
                yield return null;
            }
        }
    }

    private IEnumerator WithdrawServer()
    {
        _trial.Value = Trial.Leaving;
        yield return new WaitForSeconds(.85f);
        bool collect = Decision == Verdict.Death && _returning.Count > 5 && Witness && _returning[3] && _returning[5];
        for (int i = 0; i < _returning.Count; i++)
        {
            var c = _returning[i];
            if (!c || i == 0 && Decision != Verdict.Mercy || collect && (i == 3 || i == 5)) continue;
            c.SetLocomotionState(true);
            c.NavigateTo(Woodline(i), () =>
            {
                if (c && c.IsSpawned) c.NetworkObject.Despawn();
            }, 2.7f);
        }
        if (collect)
        {
            yield return CollectBody();
            RemovePilgrim(_returning[3]);
            RemovePilgrim(_returning[5]);
        }
        else yield return new WaitForSeconds(3.2f);
        if (Decision == Verdict.Death) RemovePilgrim(Witness);
        _trial.Value = Trial.None;
        _songStart.Value = double.MaxValue;
        ArriveServer();
        int first = Decision == Verdict.Mercy ? 0 : 1;
        float deadline = Time.time + 13f;
        for (int i = first; i < _returning.Count; i++)
        {
            var departing = _returning[i];
            while (departing && departing.IsSpawned && Time.time < deadline) yield return null;
            RemovePilgrim(departing);
        }
        _songStart.Value = NetworkManager.ServerTime.Time + 30d;
    }

    private static void RemovePilgrim(SuspectCharacter c)
    {
        if (!c || !c.IsSpawned) return;
        c.transform.DOKill();
        c.NetworkObject.Despawn();
    }

    private void ResetTrialServer()
    {
        ++_generation;
        _liftTime.Value = -1;
        _escort.StopEscort();
        foreach (var c in _returning) RemovePilgrim(c);
        _returning.Clear();
        _pilgrims.Clear();
        _trial.Value = Trial.None;
        _verdict.Value = Verdict.None;
        _admitted.Value = _addressDone = _responseStarted = _symptoms = false;
    }

    private SuspectCharacter LocalPilgrim(int index)
    {
        if (_pilgrims.Count <= index || !NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(_pilgrims[index], out var obj))
            return null;
        return obj.GetComponent<SuspectCharacter>();
    }

    private Transform TrialMarker()
    {
        if (Stage is Trial.Approach or Trial.Waiting) return LocalPilgrim(1)?.transform;
        return Stage == Trial.Examine ? LocalPilgrim(0)?.transform : null;
    }

    private Trial _displayStage;
    private bool _displayEscort;
    private int _bound;
    private ulong _firstBoundId;

    private void UpdateTrialLocal()
    {
        if (_bound > _pilgrims.Count || _bound > 0 && _pilgrims.Count > 0 && _firstBoundId != _pilgrims[0]) _bound = 0;
        if (_pilgrims.Count > 0) _firstBoundId = _pilgrims[0];
        while (_bound < _pilgrims.Count)
        {
            var member = LocalPilgrim(_bound);
            if (!member && LiftAge < 0 && (Stage != Trial.None && Stage != Trial.Leaving ||
                _bound == 0 && (EscortingWitness || Decision == Verdict.Death && Stage != Trial.None))) break;
            if (member)
            {
                member.SetDialogueInteractionDisabled(true);
                if (_bound == 0 && !member.GetComponent<LampDayWitness>())
                    member.gameObject.AddComponent<LampDayWitness>().Bind(this, member);
                if (_bound >= 2 && _bound % 2 == 0 && !member.GetComponent<CultGateCultist>())
                {
                    var torch = member.gameObject.AddComponent<CultGateCultist>();
                    torch.Init(CultGateEvent.Instance, member);
                    torch.CarryTorch(this);
                }
            }
            _bound++;
        }
        if (_displayStage == Stage && _displayEscort == EscortingWitness &&
            (Phase != LampDayPhase.Judgment || _markedTarget == TrialMarker())) return;
        _displayStage = Stage;
        _displayEscort = EscortingWitness;
        UpdateTrialMusic();
        if (Stage is Trial.Address or Trial.Reveal or Trial.Answer)
        {
            var speaker = LocalPilgrim(1);
            var shot = ScriptedDialogueRunner.Instance?.GetRegisteredCamera(LeaderShot);
            if (shot && speaker && speaker.animator && speaker.animator.isHuman)
            {
                var head = speaker.animator.GetBoneTransform(HumanBodyBones.Head).position;
                var lens = speaker.transform.position + new Vector3(-.36f, 0, -2.67f);
                lens.y = head.y - .22f;
                shot.transform.SetPositionAndRotation(lens, Quaternion.LookRotation(head - Vector3.up * .24f - lens));
            }
        }
        SetObjectiveLocal(ref _approachTask, Stage is Trial.Approach or Trial.Waiting,
            Loc.N("Approach Irakli"), Loc.N("Meet the cultists at the fire."));
        SetObjectiveLocal(ref _inspectTask, Stage == Trial.Examine,
            Loc.N("Decide the bell ringer's fate"), Loc.N("Use your scanners. Talk to pass or kill, or equip handcuffs to arrest."));
        SetObjectiveLocal(ref _escortTask, EscortingWitness,
            Loc.N("Escort the bell ringer"), Loc.N("Lead the prisoner to quarantine and admit them at intake."));
        RefreshMarkersLocal();
    }

    private void UpdateTrialMusic()
    {
        if (Stage is not (Trial.Address or Trial.Reveal or Trial.Examine or Trial.Decide or Trial.Answer))
        {
            ReleaseTrialMusic();
            return;
        }
        var music = MusicManager.Instance;
        if (_trialMusic || !music || !AmbientMusicManager.Instance) return;
        // Main's first ambient track is Ambient v1. Start in the rising strings.
        var clip = AmbientMusicManager.Instance.GetTrack(0);
        float offset = 15f + Mathf.Max(0, (float)(NetworkManager.ServerTime.Time - _addressTime.Value));
        if (!clip || offset >= clip.length) return;
        _trialMusic = clip;
        music.Play(clip, loop: false, fadeInDuration: 3f, priority: MusicPriority.Encounter, startTime: offset);
    }

    private void ReleaseTrialMusic()
    {
        var music = MusicManager.Instance;
        if (_trialMusic && music && music.CurrentPriority == MusicPriority.Encounter && music.RequestedClip == _trialMusic)
            music.FadeOut(2.5f);
        _trialMusic = null;
    }

    private void ClearTrialUi()
    {
        ReleaseTrialMusic();
        SetObjectiveLocal(ref _approachTask, false, null, null);
        SetObjectiveLocal(ref _inspectTask, false, null, null);
        SetObjectiveLocal(ref _escortTask, false, null, null);
        _bound = 0;
        _displayStage = Trial.None;
        _displayEscort = false;
    }
}
