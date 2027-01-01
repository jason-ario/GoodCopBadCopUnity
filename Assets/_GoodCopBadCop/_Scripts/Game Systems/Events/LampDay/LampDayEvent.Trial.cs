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
    private SuspectCharacter Witness => _returning[0];
    private SuspectCharacter Irakli => _returning[1];
    internal Trial Stage => _trial.Value;
    internal Verdict Decision => _verdict.Value;
    internal float RevealAge => (float)(NetworkManager.ServerTime.Time - _revealTime.Value);
    internal float DecisionAge => (float)(NetworkManager.ServerTime.Time - _decisionTime.Value);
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

    private void BeginTrialServer()
    {
        if (!IsServer || Phase != LampDayPhase.Marching) return;
        var gate = CultGateEvent.Instance;
        var cast = gate ? gate.VigilRoster() : null;
        if (cast == null || cast.Count < 2 || !ScriptedDialogueRunner.Instance)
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
        for (int i = 0; i < cast.Count; i++)
        {
            var start = Woodline(i);
            var end = GroundToNavMesh(Station(i));
            var c = gate.SpawnMemberServer(cast[i], start, Quaternion.LookRotation(Flat(end - start)), "Vigil " + i);
            if (!c) { ResetTrialServer(); ArriveServer(); return; }
            c.SetImmuneToDamage(true);
            c.SetDialogueInteractionDisabled(true);
            _returning.Add(c);
            _pilgrims.Add(c.NetworkObjectId);
            c.SetLocomotionState(true);
            c.NavigateTo(end, () => SettleCultist(c), 2.45f);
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
            if (!v || !v.Character || v.ReachedFinalSpot || !TickWalkToSpotServer(v, Time.deltaTime)) continue;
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
            // Crowd avoidance can strand a resident between the dialogue cameras
            // and the speakers. Clear only that aisle as the opening shot takes over.
            foreach (var resident in _villagers)
            {
                if (!resident || !resident.Character) continue;
                var pos = resident.transform.position;
                if (pos.z < 274.85f || pos.x < 251.25f || pos.x > 256.4f) continue;
                var agent = GetActiveAgent(resident);
                if (agent == null) resident.transform.position = resident.FinalSpot;
                else if (!agent.Warp(resident.FinalSpot)) continue;
                SettleServer(resident);
                TurnTowardsServer(resident, Station(0) - resident.transform.position, .55f);
            }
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
            Speak(Irakli, Response(), Trial.Answer, () => StartCoroutine(WithdrawServer()));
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
            if (ward && ward.AtIntake(officer.position) && ward.AtIntake(Witness.transform.position))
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
        Speak(Witness, Appeal(), Trial.Decide, () =>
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
        if (decision != Verdict.Death) return;
        Witness.KillAsGuard();
        foreach (var v in _villagers)
            if (v && v.Character) v.Character.PlayFlinch();
    }

    private IEnumerator WithdrawServer()
    {
        _trial.Value = Trial.Leaving;
        yield return new WaitForSeconds(.85f);
        for (int i = 0; i < _returning.Count; i++)
        {
            var c = _returning[i];
            if (!c || i == 0 && Decision != Verdict.Mercy) continue;
            c.SetLocomotionState(true);
            c.NavigateTo(Woodline(i), () =>
            {
                if (c && c.IsSpawned) c.NetworkObject.Despawn();
            }, 2.7f);
        }
        yield return new WaitForSeconds(3.2f);
        _trial.Value = Trial.None;
        ArriveServer();
        yield return new WaitForSeconds(13);
        for (int i = 1; i < _returning.Count; i++) RemovePilgrim(_returning[i]);
        if (Decision == Verdict.Mercy) RemovePilgrim(Witness);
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
            if (!member && (Stage != Trial.None && Stage != Trial.Leaving ||
                _bound == 0 && (EscortingWitness || Decision == Verdict.Death))) break;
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
        SetObjectiveLocal(ref _approachTask, Stage is Trial.Approach or Trial.Waiting,
            Loc.N("Approach Irakli"), Loc.N("Meet the cultists at the fire."));
        SetObjectiveLocal(ref _inspectTask, Stage == Trial.Examine,
            Loc.N("Decide the bell ringer's fate"), Loc.N("Use your scanners. Talk to pass or kill, or equip handcuffs to arrest."));
        SetObjectiveLocal(ref _escortTask, EscortingWitness,
            Loc.N("Escort the bell ringer"), Loc.N("Lead the prisoner to quarantine and admit them at intake."));
        RefreshMarkersLocal();
    }

    private void ClearTrialUi()
    {
        SetObjectiveLocal(ref _approachTask, false, null, null);
        SetObjectiveLocal(ref _inspectTask, false, null, null);
        SetObjectiveLocal(ref _escortTask, false, null, null);
        _bound = 0;
        _displayStage = Trial.None;
        _displayEscort = false;
    }
}
