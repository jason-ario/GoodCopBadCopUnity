using Unity.Netcode;
using UnityEngine;

public class InspectionBench : NetworkBehaviour
{
    public static InspectionBench Instance { get; private set; }
    public const int FirstDay = 7;
    public static bool InForce(int day) => day >= FirstDay;
    public static bool NeedsLesson(int day, bool trained) => day == FirstDay && !trained;
    private static int Today => CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 0;
    public Transform approach, dropPoint;
    public GameObject display, construction;
    public ResidentBelonging[] items;
    public Transform[] places;
    public Transform list;
    public MailSortBin confiscate, returns;
    public TMPro.TMP_Text count;
    public string[] categories;
    [Min(0)] public int mistakeFine = 5;

    private readonly NetworkVariable<Belongings> _tray = new();
    private readonly NetworkList<int> _evidence = new();
    private bool _trained;
    private int _sequence;
    private ScriptedObjectiveThreat _task;
    private Belongings _resume;
    public Belongings Tray => _tray.Value;
    public bool Pending => Tray.Pending;
    public int EvidenceCount => _evidence.Count;
    public string EvidenceAt(int index) => categories[_evidence[index]];
    private bool Ready => Pending && Tray.AtWindow;

    private int Slot(ResidentBelonging item)
    {
        for (int i = 0; i < 3; i++)
            if (Tray.Available(i) && items[Tray.Item(i)] == item) return i;
        return -1;
    }

    public bool CanSort(ResidentBelonging item) => Ready && item && Slot(item) >= 0;
    public Vector3 Home(ResidentBelonging item) => places[Slot(item)].position;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        Instance = this;
        CampaignManager.OnDayChanged += DayChanged;
        ShiftManager.OnSuspectProcessed += ClearTray;
        _tray.OnValueChanged += Refresh;
        _evidence.OnListChanged += UpdateCount;
        Refresh(default, Tray);
    }

    public override void OnNetworkDespawn()
    {
        CampaignManager.OnDayChanged -= DayChanged;
        ShiftManager.OnSuspectProcessed -= ClearTray;
        _tray.OnValueChanged -= Refresh;
        _evidence.OnListChanged -= UpdateCount;
        ClearTask();
        if (Instance == this) Instance = null;
        base.OnNetworkDespawn();
    }

    private void DayChanged(int day)
    {
        if (IsServer)
        {
            _trained = false;
            _evidence.Clear();
            ClearTray();
        }
        Refresh(default, Tray);
    }

    private void ClearTray()
    {
        if (!IsServer) return;
        _resume = default;
        _tray.Value = default;
    }

    public bool Prohibited(int index)
    {
        var today = SortMailTask.Instance.ProhibitedGoodsToday;
        for (int i = 0; i < today.Count; ++i)
            if (today[i].ToString() == categories[index]) return true;
        return false;
    }

    // The props arrive before the resident. Keep the close-up locked until they
    // clear its camera and reach the window.
    public void DropOff()
    {
        if (!IsServer || !InForce(Today) || Tray.Sequence != 0) return;
        if (_resume.Sequence != 0)
        {
            _resume.AtWindow = false;
            _tray.Value = _resume;
            _resume = default;
            return;
        }
        _tray.Value = Belongings.Draw(++_sequence, NeedsLesson(Today, _trained), categories.Length, Prohibited);
    }

    public void ArrivedAtWindow()
    {
        var tray = Tray;
        if (!IsServer || !tray.Pending || tray.AtWindow) return;
        tray.AtWindow = true;
        _tray.Value = tray;
    }

    // Only a server-observed physical deposit or a completed bin toss can score.
    public void Deposit(ResidentBelonging property, MailSortBin destination)
    {
        if (!IsServer || !CanSort(property) || property.IsHeld || !property.WasPickedUp ||
            (destination != confiscate && destination != returns)) return;
        int slot = Slot(property);
        bool seize = destination == confiscate;
        var tray = Tray;
        int item = tray.Item(slot);
        bool banned = Prohibited(item);
        if (!tray.Decide(tray.Sequence, slot, seize, banned))
        {
            property.ResetPosition(places[slot].position);
            ExplainRpc(banned);
            return;
        }
        if (seize) _evidence.Add(item);
        if (banned != seize)
        {
            GlobalHostVariables.Instance.AddMoney(-mistakeFine);
            ReportErrorRpc(seize);
        }
        if (!tray.Pending) _trained = true;
        _tray.Value = tray;
    }

    [Rpc(SendTo.Everyone)]
    private void ExplainRpc(bool banned)
    {
        UIController.Instance?.ShowTextNotification(banned
            ? Loc.N("Listed item. Put it in the evidence box on the right.")
            : Loc.N("Permitted item. Put it back on the tray."));
    }

    [Rpc(SendTo.Everyone)]
    private void ReportErrorRpc(bool seized)
    {
        UIController.Instance?.ShowCashPopUpNotification(-mistakeFine, seized
            ? Loc.N("Permitted item confiscated") : Loc.N("Contraband returned"));
    }

    private void UpdateCount(NetworkListEvent<int> change) => count.text = EvidenceCount.ToString("00");

    private void Refresh(Belongings old, Belongings tray)
    {
        bool visible = InForce(Today);
        display.SetActive(visible);
        if (construction) construction.SetActive(!visible);
        confiscate.SetInspectionVisible(visible);
        returns.SetInspectionVisible(visible);
        if (IsServer)
        {
            for (int i = 0; i < 3; i++)
            {
                if (old.Available(i) && (!tray.Available(i) || old.Sequence != tray.Sequence))
                {
                    var removed = items[old.Item(i)];
                    removed.ReturnToStorage();
                }
                if (!tray.Available(i)) continue;
                var piece = items[tray.Item(i)];
                if (old.Sequence != tray.Sequence)
                {
                    piece.LockInteractableNetworked();
                    piece.ForceDropWithPhysicsServer(places[i].position + Vector3.up * (.17f + .04f * i), Vector3.zero);
                }
                if (tray.AtWindow && !old.AtWindow) piece.UnlockInteractableNetworked();
            }
        }
        count.text = EvidenceCount.ToString("00");
        if (Ready && _task == null)
        {
            _task = new ScriptedObjectiveThreat(Loc.N("Inspect belongings"),
                Loc.N("Go to the outdoor bench. Put listed goods in the evidence box. Return the rest to the tray."));
            TaskRegistry.Instance?.AddThreat(_task);
        }
        if (Ready && tray.Guided && !old.AtWindow)
            TutorialMarkerManager.Instance?.Mark(list, .6f, false);
        if (!tray.Pending)
        {
            ClearTask();
            if (old.Pending && tray.Guided && tray.Sequence != 0)
                UIController.Instance?.ShowTextNotification(Loc.N("Belongings checked. Examine the resident and deliver your verdict."));
        }
    }

    private void ClearTask()
    {
        if (_task == null) return;
        TaskRegistry.Instance?.RemoveThreat(_task);
        _task = null;
        TutorialMarkerManager.Instance?.Unmark(list);
    }

    public InspectionSaveState Capture()
    {
        var items = new int[EvidenceCount];
        for (int i = 0; i < items.Length; ++i) items[i] = _evidence[i];
        return new InspectionSaveState { Evidence = items, Trained = _trained, Tray = Tray.Sequence == 0 ? _resume : Tray };
    }

    public void Restore(InspectionSaveState state)
    {
        if (!IsServer || state == null) return;
        ClearTray();
        _trained = state.Trained;
        _evidence.Clear();
        if (state.Evidence != null)
            foreach (int item in state.Evidence)
                if (item >= 0 && item < categories.Length) _evidence.Add(item);
        // A restored shift re-queues the unfinished resident. Replay only unresolved slots.
        _resume = state.Tray;
        _sequence = Mathf.Max(_sequence, _resume.Sequence);
    }
}
