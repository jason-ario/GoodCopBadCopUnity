using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using GoodCopBadCop.Broadcast;

public partial class ShiftManager
{
    // Share the existing scene NetworkObject so the excursion works without the booth purchase.
    private readonly NetworkVariable<RadioState> _radio = new();
    [SerializeField] private RadioStudio _studio;
    private GateController _stationGate;
    private MutantEnemy _announcer;
    private NetworkObject _stationKey;
    private float _keyReleaseDeadline;
    private bool _stationDelivery;
    private Action _finishVisit;
    private Coroutine _radioCall;
    private ScriptedDialogue _radioDialogue;

    public RadioState Broadcast => _radio.Value;
    internal float StudioVoiceLevel => _studio ? _studio.VoiceLevel : 0;

    private void StartRadioSync()
    {
        if (!_studio)
        {
            Debug.LogError("Missing scene radio studio reference.", this);
            return;
        }
        _stationGate = _studio.Gate;
        _radio.OnValueChanged += ShowRadioState;
        if (IsServer)
        {
            OnDayStart += RestoreRadio;
            RestoreRadio();
            _stationGate.Padlock.ServerKeyCheck = CanUnlockStation;
            if (Broadcast.GateUnlocked)
                StartCoroutine(RestoreOpenStationGate());
        }
        _studio.Show(Broadcast);
    }

    // In-scene objects can spawn in either order. Older completed visits may
    // predate the saved lock ID, so reconcile the lock before opening the gate.
    private IEnumerator RestoreOpenStationGate()
    {
        var padlock = _stationGate.Padlock;
        while (IsSpawned && _stationGate && (!_stationGate.IsSpawned || (padlock.IsLocked && !padlock.IsSpawned)))
            yield return null;

        if (!IsSpawned || !IsServer || !_stationGate) yield break;
        if (padlock.IsLocked) padlock.ForceUnlock();
        _stationGate.OpenGate();
    }

    private void RestoreRadio()
    {
        if (_tower.Value.Active) FinishTowerVisit();
        if (Broadcast.Visiting) return;
        _radio.Value = RadioState.Load(SaveDataManager.Instance?.ActiveSlot);
        EnsureRadioOperator();
    }

    // The studio can be explored before the repair call and on later days.
    private void EnsureRadioOperator()
    {
        if (Broadcast.Dead)
        {
            RemoveRadioOperator();
            return;
        }
        if ((_announcer && _announcer.IsSpawned) || !_studio.OperatorPrefab) return;

        var seat = _studio.Seat;
        _announcer = Instantiate(_studio.OperatorPrefab, seat.position, seat.rotation);
        _announcer.DisableAutoInit();
        _announcer.NetworkObject.Spawn();
        _announcer.SeatRadioOperatorServer();
        _announcer.OnDamaged += OperatorHit;
        _announcer.OnRemovedFromPlay += OperatorRemoved;
    }

    private void RemoveRadioOperator()
    {
        if (!_announcer) return;
        _announcer.OnDamaged -= OperatorHit;
        _announcer.OnRemovedFromPlay -= OperatorRemoved;
        if (_announcer.IsSpawned && IsServer && !NetworkManager.ShutdownInProgress)
            _announcer.NetworkObject.Despawn();
        _announcer = null;
    }

    private readonly NetworkVariable<TowerVisit> _tower = new();

    private void ShowRadioState(RadioState before, RadioState after)
    {
        _studio.Show(after);
        if (!IsServer || !_studio.Watcher) return;
        if (before.Phase == RadioPhase.Tower && after.Tuned)
            _tower.Value = new TowerVisit { Active = true, Start = NetworkManager.ServerTime.Time };
        else if (after.Phase != RadioPhase.Visited && after.Phase != RadioPhase.ReturnToStudio && _tower.Value.Active)
            FinishTowerVisit();
    }

    private PlayerInstance TowerTarget(TowerVisit visit)
    {
        return visit.Noticed > 0 && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(visit.Target, out var obj)
            ? obj.GetComponent<PlayerInstance>() : null;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void NoticeTowerRpc(double start, RpcParams rpc = default)
    {
        var visit = _tower.Value;
        double now = NetworkManager.ServerTime.Time;
        if (!visit.Active || visit.Start != start || visit.Noticed != 0 || now - start < 1.2 ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var sender) ||
            !sender.PlayerObject || !_studio.Watcher.OnDeck(sender.PlayerObject.GetComponent<PlayerInstance>())) return;

        // The most exposed officer is the one closest to the creature, regardless of who saw it.
        float nearest = float.PositiveInfinity;
        foreach (var player in FindObjectsByType<PlayerInstance>())
        {
            if (!_studio.Watcher.OnDeck(player)) continue;
            float distance = (player.transform.position - _studio.Watcher.Face.position).sqrMagnitude;
            if (distance >= nearest) continue;
            nearest = distance;
            visit.Aim = player.transform.position + Vector3.up * TowerVisit.ChestHeight;
            visit.Target = player.NetworkObjectId;
            visit.Noticed = now;
        }
        _tower.Value = visit;
    }

    private void LateUpdate()
    {
        if (!IsSpawned || !_studio || !_studio.Watcher) return;
        var visit = _tower.Value;
        var watcher = _studio.Watcher;
        if (!visit.Active)
        {
            if (watcher.gameObject.activeSelf) watcher.ResetEncounter();
            return;
        }
        double now = NetworkManager.ServerTime.Time;
        if (visit.Finished(now))
        {
            if (IsServer) FinishTowerVisit();
            watcher.ResetEncounter();
            return;
        }
        var target = TowerTarget(visit);
        if (IsServer && visit.Noticed > 0 && !visit.Resolved && visit.SinceBite(now) >= 0)
        {
            visit.Resolved = true;
            if (watcher.OnDeck(target) && visit.InReach(target.transform.position) &&
                target.TryGetComponent<CorpseResurrectionController>(out var corpse))
            {
                var health = target.PlayerHealth;
                health.TakeDamage(health.MaxHealth, GoodCopBadCop.Effects.EffectKeys.MutantMeleeDamage, visit.Aim);
                visit.Caught = health.IsDead;
                if (visit.Caught) corpse.BeginAbductionServer();
            }
            _tower.Value = visit;
        }
        if (watcher.Present(visit, now, target)) NoticeTowerRpc(visit.Start);
    }

    private void FinishTowerVisit()
    {
        var visit = _tower.Value;
        _tower.Value = default;
        var target = TowerTarget(visit);
        if (visit.Caught && target && target.PlayerHealth.IsDead)
            target.GetComponent<CorpseResurrectionController>().FinishAbductionServer();
    }

    private void StopRadioSync()
    {
        if (_studio && _studio.Watcher) _studio.Watcher.ResetEncounter();
        OnDayStart -= RestoreRadio;
        RemoveRadioOperator();
        _radio.OnValueChanged -= ShowRadioState;
        if (_stationGate && _stationGate.Padlock)
            _stationGate.Padlock.ServerKeyCheck = null;
        if (_studio) _studio.Show(default);
        if (_radioDialogue != null) Destroy(_radioDialogue);
        _finishVisit = null;
    }

    public void BeginRadioVisit(Action completed)
    {
        if (!IsServer || Broadcast.Visiting) return;
        if (_studio == null || Broadcast.Investigated)
        {
            completed();
            return;
        }
        _finishVisit = completed;
        var state = Broadcast;
        state.Phase = RadioPhase.Signal;
        state.Tuned = false;
        state.Routes = 0;
        state.TargetGain = UnityEngine.Random.Range(52, 82);
        state.TargetTrim = UnityEngine.Random.Range(16, 37) * (UnityEngine.Random.value < .5f ? 1 : -1);
        _radio.Value = state;
        EnsureRadioOperator();
        _radioCall = StartCoroutine(CallStation());
    }

    private IEnumerator CallStation()
    {
        yield return new WaitForSeconds(9f);
        if (Telephone.Instance == null)
        {
            StartStationAccess();
            yield break;
        }
        SetRadioPhase(RadioPhase.Ringing);
        Telephone.Instance.TriggerScriptedCall(() =>
        {
            if (Broadcast.Phase != RadioPhase.Ringing) return;
            _radioCall = StartCoroutine(BriefOfficers());
        });
    }

    private IEnumerator BriefOfficers()
    {
        SetRadioPhase(RadioPhase.Briefing);
        Telephone.Instance.SetHangUpLocked(true);
        yield return new WaitForSeconds(1.6f);
        if (ScriptedDialogueRunner.Instance == null)
        {
            FinishBriefing();
            yield break;
        }
        _radioDialogue = ScriptableObject.CreateInstance<ScriptedDialogue>();
        _radioDialogue.name = "Day 6 - District Radio";
        _radioDialogue.nodes = Array.ConvertAll(new[]
        {
            Loc.N("We've lost contact with the district radio operator."),
            Loc.N("Same bulletin on 93.7 for nearly an hour. He won't pick up the phone."),
            Loc.N("The perimeter is locked. We left a key in your postbox."),
            Loc.N("You're the closest unit. Head out to the tower and check on him.")
        }, line => new ScriptedDialogueNode
        {
            type = ScriptedDialogueNodeType.Monologue, npcLine = line,
            choices = Array.Empty<ScriptedDialogueChoice>()
        });
        ScriptedDialogueRunner.Instance.PlayMegaphoneDialogue(_radioDialogue,
            onComplete: FinishBriefing, unlocked: true, speakerNameOverride: "HQ",
            speakerColorOverride: Color.white, useTelephoneAudioSource: true);
    }

    private void FinishBriefing()
    {
        if (Broadcast.Phase != RadioPhase.Briefing) return;
        Telephone.Instance?.NotifyScriptedCallCompleted();
        Telephone.Instance?.HangUpCurrentCaller();
        StartStationAccess();
    }

    private void StartStationAccess()
    {
        if (Broadcast.GateUnlocked)
        {
            SetRadioPhase(RadioPhase.Search);
            return;
        }
        SetRadioPhase(RadioPhase.CollectKey);
        OfferStationKey();
    }

    private void OfferStationKey()
    {
        var box = _studio.Mailbox;
        if (box == null || !box.IsSpawned || box.HasScriptedItem) return;
        _stationDelivery = true;
        box.PlaceScriptedItemServer(_studio.GateKey, Loc.N("Take station key"),
            key => key.GetComponent<KeyController>().ConfigureServer(RadioStudio.GateLockId, mustBeUsed: true),
            item =>
            {
                _stationDelivery = false;
                _stationKey = item;
                _keyReleaseDeadline = Time.time + 5f;
                SetRadioPhase(RadioPhase.UnlockGate);
            });
    }

    private void RemoveStationKey()
    {
        if (_stationKey != null && _stationKey.IsSpawned) NetworkHelper.Despawn(_stationKey);
        _stationKey = null;
    }

    private bool CanUnlockStation(PickableObject item, ulong sender)
    {
        if (Broadcast.Phase != RadioPhase.UnlockGate || Broadcast.GateUnlocked || _studio == null ||
            item.NetworkObject != _stationKey || item is not KeyController key || key.HolderClientId != sender ||
            !NetworkManager.ConnectedClients.TryGetValue(sender, out var client)) return false;
        var player = client.PlayerObject;
        return player != null && (player.transform.position - _studio.PadlockMount.position).sqrMagnitude <= 25f &&
            (!player.TryGetComponent<PlayerHealth>(out var health) || !health.IsDead);
    }

    private void SetRadioPhase(RadioPhase phase)
    {
        var state = Broadcast;
        state.Phase = phase;
        _radio.Value = state;
    }

    internal void CheckStudioVisit()
    {
        if (!IsServer) return;
        if (Broadcast.Fighting) { TickOperator(); return; }
        if (Broadcast.Phase == RadioPhase.ReturnToStudio)
        {
            if (_tower.Value.Active) return;
            foreach (var officer in NetworkManager.ConnectedClientsList)
            {
                var body = officer.PlayerObject;
                if (!body || !body.TryGetComponent<PlayerHealth>(out var hp) || hp.IsDead) continue;
                var pos = body.transform.position;
                if (!_studio.InsideBooth(pos) || (pos - _studio.Seat.position).sqrMagnitude > 25f) continue;
                var returning = Broadcast;
                returning.StartStruggle(NetworkManager.ServerTime.Time);
                _radio.Value = returning;
                break;
            }
            return;
        }
        if (Broadcast.Phase == RadioPhase.CollectKey)
        {
            OfferStationKey();
            return;
        }
        if (Broadcast.Phase == RadioPhase.UnlockGate)
        {
            // LockController validates and consumes the key and persists the unlocked ID.
            if (!_stationGate.IsLocked)
            {
                _stationKey = null;
                var state = Broadcast;
                state.GateUnlocked = true;
                state.Phase = RadioPhase.Search;
                _radio.Value = state;
                if (_stationGate.IsClosedToMutant) _stationGate.ForceOpen();
                return;
            }
            // Give the pickup RPC time to arrive. Recover from dropped keys and disconnects.
            if (_stationKey != null && _stationKey.IsSpawned &&
                _stationKey.TryGetComponent<KeyController>(out var key) && key.IsHeld &&
                NetworkManager.ConnectedClients.ContainsKey(key.HolderClientId))
                _keyReleaseDeadline = Time.time + 5f;
            else if (Time.time >= _keyReleaseDeadline)
            {
                RemoveStationKey();
                StartStationAccess();
            }
            return;
        }
        if (Broadcast.Phase != RadioPhase.Search || !Broadcast.GateUnlocked) return;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            var player = client.PlayerObject;
            if (player == null || (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead)) continue;
            if (!_studio.InsideBooth(player.transform.position)) continue;
            SetRadioPhase(RadioPhase.Breaker);
            break;
        }
    }

    [Rpc(SendTo.Server)]
    public void PatchRadioServerRpc(int lead, int socket, byte expectedRoutes, RpcParams rpc = default)
    {
        var state = Broadcast;
        if (!_studio || !state.GateUnlocked || state.Routes != expectedRoutes ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client)) return;
        var player = client.PlayerObject;
        if (!player || (player.transform.position - _studio.Bay.transform.position).sqrMagnitude > 16 ||
            (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead)) return;
        if (state.TryPatch(lead, socket)) _radio.Value = state;
    }

    // Players work independently. Only the first verified lock finishes the shared objective.
    private readonly System.Collections.Generic.Dictionary<ulong, double> _lockStarted = new();

    [Rpc(SendTo.Server)]
    public void TuneRadioServerRpc(int frequency, int gain, int trim, bool begin, RpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        var state = Broadcast;
        if (!state.NeedsTuning || !state.GateUnlocked || _studio == null ||
            !NetworkManager.ConnectedClients.TryGetValue(id, out var client)) return;
        var player = client.PlayerObject;
        var tuning = new RadioTuning { Frequency = frequency, Gain = gain, Trim = trim };
        var unit = state.Phase == RadioPhase.Tower ? _studio.TowerSwitch : _studio.Switch;
        if (player == null || (player.transform.position - unit.position).sqrMagnitude > 16f ||
            (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead) || !tuning.Aligned(state))
        {
            _lockStarted.Remove(id);
            return;
        }

        double now = NetworkManager.ServerTime.Time;
        if (begin)
        {
            _lockStarted[id] = now;
            return;
        }
        if (!_lockStarted.TryGetValue(id, out double started) || now - started < RadioTuning.LockTime) return;

        _lockStarted.Clear();
        if (state.Phase == RadioPhase.Tuning)
        {
            state.Phase = RadioPhase.Tower;
            state.TargetGain = UnityEngine.Random.Range(38, 63);
            state.TargetTrim = -state.TargetTrim;
            _radio.Value = state;
            return;
        }

        state.LockRelay();
        _radio.Value = state;
        if (state.Investigated) CompleteRadioVisit();
    }

    private void CompleteRadioVisit()
    {
        SaveRadio();
        var finished = _finishVisit;
        _finishVisit = null;
        finished?.Invoke();
    }

    private void SaveRadio() => Broadcast.Save(SaveDataManager.Instance?.ActiveSlot);

    private void OperatorHit(MutantEnemy enemy)
    {
        var state = Broadcast;
        state.Attacked = true;
        _radio.Value = state;
        SaveRadio();
    }

    private void OperatorRemoved()
    {
        if (_announcer == null || !_announcer.DiedPermanently) return;
        var state = Broadcast;
        state.LoseOperator();
        _radio.Value = state;
        if (state.Investigated) CompleteRadioVisit();
        else SaveRadio();
    }

    [Rpc(SendTo.Server)]
    public void SwitchTransmitterServerRpc(bool disabled, RpcParams rpc = default)
    {
        if (Broadcast.Phase != RadioPhase.Visited || _studio == null ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client)) return;
        var player = client.PlayerObject;
        if (player == null || (player.transform.position - _studio.Switch.position).sqrMagnitude > 16f ||
            (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead)) return;
        var state = Broadcast;
        state.Disabled = disabled;
        _radio.Value = state;
        SaveRadio();
    }

    public void EndRadioVisit()
    {
        if (!IsServer || !Broadcast.Visiting) return;
        if (_radioCall != null) StopCoroutine(_radioCall);
        if (Broadcast.Phase == RadioPhase.Ringing) Telephone.Instance?.CancelScriptedCall();
        if (Broadcast.Phase == RadioPhase.Briefing)
        {
            Telephone.Instance?.NotifyScriptedCallCompleted();
            Telephone.Instance?.HangUpCurrentCaller();
        }
        if (_stationDelivery) _studio.Mailbox?.ClearScriptedItemServer();
        _stationDelivery = false;
        RemoveStationKey();
        // A spared broadcaster stays at his post between shifts.
        if (Broadcast.Fighting || Broadcast.Attacked || Broadcast.Dead) RemoveRadioOperator();
        if (_radioDialogue != null) Destroy(_radioDialogue);
        _finishVisit = null;
        _lockStarted.Clear();
        SetRadioPhase(RadioPhase.Idle);
    }
}
