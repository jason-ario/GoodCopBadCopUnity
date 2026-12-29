using System;
using System.Collections;
using GoodCopBadCop.Bakery;
using Unity.Netcode;
using UnityEngine;
using Option = SuspectWorldDialogue.DialogueOption;

public sealed partial class BakeryCounter
{
    [Header("Woodland bakery investigation")]
    [SerializeField] private BakeryClue[] clues;
    [SerializeField] private GameObject seizureBoards;
    [SerializeField] private WorldShopItemInteractable sideBread;
    [SerializeField, Min(0)] private int arrestReward = 100;

    public const string TaskId = "Day7_Bakery";
    public string DailyTaskId => TaskId;
    private Option[] _currentOptions = Array.Empty<Option>();
    public event Action OnDailyTaskCompleted;
    private readonly NetworkVariable<BakeryCase> _case = new();
    public BakeryCase Case => _case.Value;

    private ISystemicThreat _objective;
    private Transform _target;
    private Coroutine _call;
    private ScriptedDialogue _callScript;
    private bool _answered;
    private bool _ringing;

    private void StartInvestigationSync()
    {
        CampaignManager.OnDayChanged += RestoreBakery;
        RestoreBakery(CampaignManager.Instance?.CurrentDay ?? 0);
        _case.OnValueChanged += PresentCase;
        PresentCase(default, Case);
    }

    private void RestoreBakery(int day)
    {
        if (!IsServer) return;
        RefreshKeeper();
        CancelCall();
        var saved = SaveDataManager.Instance?.ActiveSlot?.Bakery ?? default;
        // Incomplete cases resume from the pending daily-task journal at dusk.
        _case.Value = saved.Resolved ? saved : default;
        _stock.Value = default;
    }

    private void StopInvestigationSync()
    {
        CampaignManager.OnDayChanged -= RestoreBakery;
        _case.OnValueChanged -= PresentCase;
        ClearObjective();
        CancelCall();
    }

    public void TriggerDailyTask()
    {
        if (!IsServer || CampaignManager.Instance?.ActiveDay is not Day_07) return;
        RefreshKeeper();
        if (Case.Resolved || ShopClosed)
        {
            OnDailyTaskCompleted?.Invoke();
            return;
        }
        ShiftManager.Instance.RegisterPendingDailyTask(this);
        if (Case.Stage != BakeryStage.BreadOnly) return;

        var state = SaveDataManager.Instance?.ActiveSlot?.Bakery ?? default;
        if (state.Stage == BakeryStage.BreadOnly) state.Stage = BakeryStage.Assignment;
        _case.Value = state;
        if (state.Stage is BakeryStage.Assignment or BakeryStage.Report) QueueCall();
    }

    private void QuestionBaker(int index)
    {
        var state = Case;
        if (index != 0 || !state.Question()) return;
        SetProgress(state);
        if (state.Stage == BakeryStage.Report) QueueCall();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void InspectRpc(BakeryEvidence evidence, RpcParams rpc = default)
    {
        var state = Case;
        if (!state.Inspect(evidence) ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client)) return;
        var player = client.PlayerObject;
        var clue = Array.Find(clues, c => c && c.Evidence == evidence);
        if (!clue || !player || (player.transform.position - clue.transform.position).sqrMagnitude > 16f ||
            (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead)) return;

        SetProgress(state);
        RevealClueRpc(evidence);
    }

    [Rpc(SendTo.Everyone)]
    private void RevealClueRpc(BakeryEvidence clue)
    {
        UIController.Instance?.ShowTextNotification(clue switch
        {
            BakeryEvidence.Ledger => Loc.N("Pistol serials beside bread orders."),
            BakeryEvidence.Weapons => Loc.N("An army pistol under the false lid."),
            _ => Loc.N("Unstamped vodka and cigarettes.")
        });
    }

    private void QueueCall()
    {
        _call = StartCoroutine(RingWhenReady());
    }

    private IEnumerator RingWhenReady()
    {
        yield return new WaitForSeconds(2f);
        while (_speaker.HasWorldParticipants || !Telephone.Instance || !Telephone.Instance.IsSpawned ||
               Telephone.Instance.HasPendingScriptedCall ||
               !ScriptedDialogueRunner.Instance || ShiftManager.Instance.IsRestoringWorkdayState)
            yield return null;

        _ringing = true;
        Telephone.Instance.TriggerScriptedCall(() =>
        {
            _ringing = false;
            _answered = true;
            Telephone.Instance.SetHangUpLocked(true);
            _call = StartCoroutine(Briefing(Case.Stage == BakeryStage.Report));
        });
    }

    private IEnumerator Briefing(bool report)
    {
        yield return new WaitForSeconds(1.6f);
        var script = ScriptableObject.CreateInstance<ScriptedDialogue>();
        _callScript = script;
        script.name = report ? "Woodland bakery report" : "Woodland bakery assignment";
        script.nodes = report ? new[]
        {
            new ScriptedDialogueNode
            {
                type = ScriptedDialogueNodeType.Choice,
                npcLine = Loc.N("Patrol is standing by. Do we arrest the baker and shut down the shop?"),
                choices = new[]
                {
                    new ScriptedDialogueChoice
                    {
                        playerChoiceText = Loc.N("The baker sells weapons. Send in the patrol."),
                        npcResponse = Loc.N("Patrol confirms the arrest. The bakery is sealed. Your reward is approved.")
                    },
                    new ScriptedDialogueChoice
                    {
                        playerChoiceText = Loc.N("The bakery is clean."),
                        npcResponse = Loc.N("Understood. I'll call off the patrol. Your name goes on the report, officer.")
                    }
                }
            }
        } : Array.ConvertAll(new[]
        {
            Loc.N("A patrol bought a loaf of bread in the woods. There was a loaded pistol inside."),
            Loc.N("Follow the bread signs across the timber bridge. Question the baker and search the yard."),
            Loc.N("We need two pieces of evidence. Get the baker's side of the story, then come back to the booth phone.")
        }, line => new ScriptedDialogueNode { npcLine = line });

        int vote = -1;
        ScriptedDialogueRunner.Instance.PlayMegaphoneDialogue(script, () =>
        {
            if (!this || !IsSpawned || _callScript != script) return;
            EndCall();
            var state = Case;
            if (!report)
            {
                state.Stage = BakeryStage.Interview;
                SetProgress(state);
            }
            else if (state.Resolve(vote))
            {
                if (state.Closed) GlobalHostVariables.Instance.AddMoney(arrestReward);
                _case.Value = state;
                OutcomeRpc(state.Closed);
                OnDailyTaskCompleted?.Invoke();
                SaveProgress(state);
            }
            else QueueCall(); // An interrupted vote never defaults to an arrest.
        }, unlocked: !report, speakerNameOverride: "HQ", speakerColorOverride: Color.white,
            useTelephoneAudioSource: true, onChoice: report ? index => vote = index : (Action<int>)null);
    }

    private void EndCall()
    {
        if (_answered && Telephone.Instance && Telephone.Instance.IsSpawned && NetworkManager && !NetworkManager.ShutdownInProgress)
        {
            Telephone.Instance.NotifyScriptedCallCompleted();
            Telephone.Instance.HangUpCurrentCaller();
        }
        _answered = false;
        if (_callScript) Destroy(_callScript);
        _callScript = null;
        _call = null;
    }

    private void CancelCall()
    {
        if (_call != null) StopCoroutine(_call);
        if (_ringing && Telephone.Instance && Telephone.Instance.IsSpawned) Telephone.Instance.CancelScriptedCall();
        _ringing = false;
        EndCall();
    }

    [Rpc(SendTo.Everyone)]
    private void OutcomeRpc(bool arrested)
    {
        if (arrested)
            UIController.Instance?.ShowCashPopUpNotification(arrestReward, Loc.N("Baker arrested. Bakery closed."));
        else
            UIController.Instance?.ShowQueuedNotification(Loc.N("Black market unlocked. Ask the baker what's in the oven tonight."));
    }

    private void SetProgress(BakeryCase state)
    {
        _case.Value = state;
        SaveProgress(state);
    }

    // Commit the decision together with the shared cash and the released clock-out gate.
    private static void SaveProgress(BakeryCase state)
    {
        var save = SaveDataManager.Instance;
        var shift = ShiftManager.Instance;
        if (save?.ActiveSlot == null || !shift || shift.IsRestoringWorkdayState ||
            shift.CurrentPhase != ShiftManager.DayPhase.PostShift || save.CurrentDay != shift.CurrentDay) return;
        save.ActiveSlot.Bakery = state;
        save.CommitDuskCheckpoint(shift.CaptureWorkdaySaveState());
    }

    private void PresentCase(BakeryCase previous, BakeryCase state)
    {
        ClearObjective();
        if (clues != null)
            foreach (var clue in clues)
                if (clue) clue.Show(state);
        if (state.Stage != previous.Stage || previous.Stage == BakeryStage.BreadOnly)
        {
            ShowKeeper();
            _currentOptions = Conversation(state.Stage, _keeper.Value == BakeryKeeper.Tengiz);
            _dialogue.Configure(_speaker, null, new[] { new SuspectWorldDialogue.DaySet
                { options = _currentOptions } }, startSittingNow: false);
            if (ShopClosed && _dialogue.InConversation) _dialogue.EndConversation();
            if (seizureBoards) seizureBoards.SetActive(state.Closed);

            GetComponent<Collider>().enabled = !ShopClosed;
            tray.gameObject.SetActive(!ShopClosed);
            if (sideBread) SetItem(sideBread, !ShopClosed, true);
            SetStock(_showingOther, _phase >= 1f);
        }

        if (ShopClosed) return;
        switch (state.Stage)
        {
            case BakeryStage.Assignment:
                _objective = new AnswerPhoneThreat();
                _target = Telephone.Instance?.transform;
                break;
            case BakeryStage.Interview:
                _objective = new ScriptedObjectiveThreat(Loc.N("Question the woodland baker"),
                    Loc.N("Cross the timber bridge and follow the bread signs to the bakery window."));
                _target = transform;
                break;
            case BakeryStage.Search:
                _objective = new ScriptedObjectiveThreat(state.Evidence == 0
                        ? Loc.N("Search the bakery yard (0/2)") : Loc.N("Search the bakery yard (1/2)"),
                    Loc.N("Inspect the ledger by the wheelbarrow, the crate behind the bakery or the cache near the ladder."));
                break;
            case BakeryStage.Confront:
                _objective = new ScriptedObjectiveThreat(Loc.N("Confront the baker"),
                    Loc.N("Ask the baker about the night deliveries."));
                _target = transform;
                break;
            case BakeryStage.Report:
                _objective = new AnswerPhoneThreat(Loc.N("Report to HQ"),
                    Loc.N("Answer the booth phone. Reporting the baker closes the shop for good. Keep quiet to trade tonight."));
                _target = Telephone.Instance?.transform;
                break;
        }
        if (_objective != null) TaskRegistry.Instance.AddThreat(_objective);
        if (_target) TutorialMarkerManager.Instance?.Mark(_target, _target == transform ? 3.5f : .5f, false);
    }

    private void ClearObjective()
    {
        if (_target) TutorialMarkerManager.Instance?.Unmark(_target);
        if (TaskRegistry.IsRegistered(_objective)) TaskRegistry.Instance.RemoveThreat(_objective);
        _target = null;
        _objective = null;
    }

    private static Option[] Conversation(BakeryStage stage, bool tengiz)
    {
        var loaf = new Option { playerLine = Loc.N("Just the bread, please."),
            npcResponse = tengiz ? Loc.N("Mzia always put an extra loaf aside for the late shift. Here. I still do.") : Loc.N("Still warm. Leave the heel for me, will you?") };
        Option question = stage switch
        {
            BakeryStage.Interview => new Option { playerLine = Loc.N("What's going out with the bread at night?"),
                npcResponse = tengiz ? Loc.N("I took over when Mzia died. Look in the yard. Leave my granddaughter out of this.") : Loc.N("The most dangerous thing I sell is yesterday's bread. Search the yard if you like.") },
            BakeryStage.Confront => new Option { playerLine = Loc.N("We've seen enough. Who buys your weapons?"),
                npcResponse = tengiz ? Loc.N("Your own patrol. I kept the ledger. You want a name on that report, use mine.") : Loc.N("The same men who sent you. Keep my name out of your report and ask what's in the oven tonight.") },
            BakeryStage.Protected => new Option { playerLine = Loc.N("What's in the oven tonight?"),
                npcResponse = tengiz ? Loc.N("Under the flour sack. If anyone asks, you bought bread.") : Loc.N("Keep your voice down, dear. If anyone asks, you bought a loaf.") },
            _ => null
        };
        return question == null ? new[] { loaf } : new[] { question, loaf };
    }
}
