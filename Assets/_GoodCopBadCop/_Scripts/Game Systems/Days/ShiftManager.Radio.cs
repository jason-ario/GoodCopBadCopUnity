using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using GoodCopBadCop.Broadcast;

public partial class ShiftManager
{
    // Share the existing scene NetworkObject so the excursion works without the booth purchase.
    private readonly NetworkVariable<RadioState> _radio = new();
    private RadioStudio _studio;
    private MutantEnemy _announcer;
    private Action _finishVisit;
    private Coroutine _radioCall;
    private ScriptedDialogue _radioDialogue;

    public RadioState Broadcast => _radio.Value;

    private void StartRadioSync()
    {
        var prefab = Resources.Load<RadioStudio>("DistrictRadio");
        if (prefab == null)
        {
            Debug.LogError("Missing DistrictRadio studio prefab.", this);
            return;
        }
        _studio = Instantiate(prefab, prefab.transform.position, prefab.transform.rotation);
        _radio.OnValueChanged += ShowRadioState;
        if (IsServer)
        {
            OnDayStart += RestoreRadio;
            RestoreRadio();
        }
        _studio.Show(Broadcast);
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
        if (_studio != null) Destroy(_studio.gameObject);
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
            SetRadioPhase(RadioPhase.Search);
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
        SetRadioPhase(RadioPhase.Search);
    }

    private void SetRadioPhase(RadioPhase phase)
    {
        var state = Broadcast;
        state.Phase = phase;
        if (phase == RadioPhase.Visited) state.Investigated = true;
        _radio.Value = state;
    }

    internal void CheckStudioVisit()
    {
        if (!IsServer || Broadcast.Phase != RadioPhase.Search) return;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            var player = client.PlayerObject;
            if (player == null || (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead)) continue;
            if (!_studio.InsideBooth(player.transform.position)) continue;
            SetRadioPhase(RadioPhase.Visited);
            SaveRadio();
            _finishVisit?.Invoke();
            _finishVisit = null;
            break;
        }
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

    [ServerRpc(RequireOwnership = false)]
    public void SwitchTransmitterServerRpc(bool disabled, ServerRpcParams rpc = default)
    {
        if (!Broadcast.Visiting || _studio == null ||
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
        if (Broadcast.Phase == RadioPhase.Briefing) FinishBriefing();
        if (_announcer != null)
        {
            _announcer.OnDamaged -= OperatorHit;
            _announcer.OnRemovedFromPlay -= OperatorRemoved;
            if (_announcer.IsSpawned) _announcer.NetworkObject.Despawn();
        }
        if (_radioDialogue != null) Destroy(_radioDialogue);
        _finishVisit = null;
        SetRadioPhase(RadioPhase.Idle);
    }
}
