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
    private readonly NetworkVariable<NetworkObjectReference> _stationGateRef = new();
    private readonly NetworkVariable<NetworkObjectReference> _stationPadlockRef = new();
    private GateController _stationGate;
    private LockController _stationPadlock;
    private MutantEnemy _announcer;
    private NetworkObject _stationKey;
    private float _keyReleaseDeadline;
    private bool _stationDelivery;
    private Action _finishVisit;
    private Coroutine _radioCall;
    private ScriptedDialogue _radioDialogue;

    public RadioState Broadcast => _radio.Value;

    private void StartRadioSync()
    {
        if (!_studio)
        {
            Debug.LogError("Missing scene radio studio reference.", this);
            return;
        }
        _radio.OnValueChanged += ShowRadioState;
        if (IsServer)
        {
            OnDayStart += RestoreRadio;
            RestoreRadio();
            SpawnStationEntrance();
        }
        else
        {
            _studio.StartCoroutine(BindStationEntrance());
        }
        _studio.Show(Broadcast);
    }

    // The building is local scenery. Only the server spawns the shared network prefabs.
    private void SpawnStationEntrance()
    {
        var mount = _studio.GateMount;
        _stationGate = Instantiate(_studio.GatePrefab, mount.position, mount.rotation);
        if (!Broadcast.GateUnlocked)
        {
            var latch = _studio.PadlockMount;
            _stationPadlock = Instantiate(_studio.PadlockPrefab, latch.position, latch.rotation);
            _stationGate.BindPadlock(_stationPadlock, RadioStudio.GateLockId);
            _stationPadlock.ServerKeyCheck = CanUnlockStation;
        }

        _stationGate.NetworkObject.Spawn(destroyWithScene: true);
        _stationGateRef.Value = _stationGate.NetworkObject;
        if (_stationPadlock != null)
        {
            _stationPadlock.NetworkObject.Spawn(destroyWithScene: true);
            _stationPadlockRef.Value = _stationPadlock.NetworkObject;
        }
        else _stationGate.OpenGate();
    }

    private IEnumerator BindStationEntrance()
    {
        // Late join can deliver the ShiftManager snapshot before either referenced object.
        while (!Broadcast.GateUnlocked)
        {
            if (_stationGateRef.Value.TryGet(out var gate) && gate.TryGetComponent(out GateController controller)
                && _stationPadlockRef.Value.TryGet(out var padlock) && padlock.TryGetComponent(out LockController pad))
            {
                controller.BindPadlock(pad, RadioStudio.GateLockId);
                yield break;
            }
            yield return null;
        }
    }

    private void RestoreRadio()
    {
        if (!Broadcast.Visiting)
            _radio.Value = RadioState.Load(SaveDataManager.Instance?.ActiveSlot);
    }

    private void ShowRadioState(RadioState before, RadioState after) => _studio.Show(after);

    private void StopRadioSync()
    {
        OnDayStart -= RestoreRadio;
        _radio.OnValueChanged -= ShowRadioState;
        if (IsServer && !NetworkManager.ShutdownInProgress)
        {
            if (_stationPadlock != null && _stationPadlock.IsSpawned) _stationPadlock.NetworkObject.Despawn();
            if (_stationGate != null && _stationGate.IsSpawned) _stationGate.NetworkObject.Despawn();
        }
        if (_stationPadlock != null && !_stationPadlock.IsSpawned) Destroy(_stationPadlock.gameObject);
        _stationGate = null;
        _stationPadlock = null;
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
        if (!state.Dead && _studio.OperatorPrefab != null)
        {
            var seat = _studio.Seat;
            _announcer = Instantiate(_studio.OperatorPrefab, seat.position, seat.rotation);
            _announcer.DisableAutoInit();
            _announcer.NetworkObject.Spawn();
            _announcer.SeatRadioOperatorServer();
            _announcer.OnDamaged += OperatorHit;
            _announcer.OnRemovedFromPlay += OperatorRemoved;
        }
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
            SetRadioPhase(RadioPhase.Patching);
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

        state.Phase = RadioPhase.Visited;
        state.Investigated = true;
        state.Tuned = true;
        _radio.Value = state;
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
        state.Dead = true;
        _radio.Value = state;
        SaveRadio();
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
        if (_announcer != null)
        {
            _announcer.OnDamaged -= OperatorHit;
            _announcer.OnRemovedFromPlay -= OperatorRemoved;
            if (_announcer.IsSpawned) _announcer.NetworkObject.Despawn();
        }
        if (_radioDialogue != null) Destroy(_radioDialogue);
        _finishVisit = null;
        _lockStarted.Clear();
        SetRadioPhase(RadioPhase.Idle);
    }
}
