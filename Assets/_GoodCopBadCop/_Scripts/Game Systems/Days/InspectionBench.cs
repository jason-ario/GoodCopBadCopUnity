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
        for (int i = 0; i < Tray.Count; i++)
            if (Tray.Available(i) && items[Tray.Item(i)] == item) return i;
        return -1;
    }

    public bool CanSort(ResidentBelonging item) => Ready && item && Slot(item) >= 0;
    public Vector3 Home(ResidentBelonging item) => Home(item, Slot(item));

    private Vector3 Home(ResidentBelonging item, int slot)
    {
        var box = item.GetComponent<BoxCollider>();
        // Keep the three authored lesson bays. Spread larger sets across the full liner.
        Vector3 axis = (places[2].position - places[0].position) * .5f;
        float pitch = Tray.Count switch { 5 => .42f, 4 => .51f, _ => axis.magnitude };
        Vector3 point = places[1].position + axis.normalized * (slot - (Tray.Count - 1) * .5f) * pitch;
        return point + Vector3.up * ((box.size.y * .5f - box.center.y) * box.transform.lossyScale.y);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        Instance = this;
        _notice = construction ? construction.GetComponentInChildren<TMPro.TextMeshPro>(true) : null;
        if (_notice)
        {
            Loc.LanguageChanged += SetNotice;
            SetNotice();
        }
        CampaignManager.OnDayChanged += DayChanged;
        ShiftManager.OnSuspectProcessed += ClearTray;
        _tray.OnValueChanged += Refresh;
        _evidence.OnListChanged += UpdateCount;
        Refresh(default, Tray);
    }

    public override void OnNetworkDespawn()
    {
        Loc.LanguageChanged -= SetNotice;
        CampaignManager.OnDayChanged -= DayChanged;
        ShiftManager.OnSuspectProcessed -= ClearTray;
        _tray.OnValueChanged -= Refresh;
        _evidence.OnListChanged -= UpdateCount;
        ClearTask();
        if (Instance == this) Instance = null;
        base.OnNetworkDespawn();
    }

    private TMPro.TextMeshPro _notice;

    private void SetNotice()
    {
        if (!_notice) return;
        var font = LocalizationSettings.Instance?.Find("en")?.FontForRole("World");
        if (font)
        {
            _notice.font = LocalizationSettings.Localize(font, "World");
            _notice.fontSharedMaterial = _notice.font.material;
        }
        _notice.text = Loc.T("CONSTRUCTION\nIN PROGRESS");
        _notice.fontSizeMax = 2.24f;
        _notice.lineSpacing = -5f;
        _notice.color = new Color32(255, 215, 143, 255);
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

    public bool Prohibited(int index) => InspectionOrder.Prohibited(Today, index);

    public string ListedCategory(int row) => InspectionOrder.Label(InspectionOrder.ListedCategory(Today, row));

    internal void Steal(ResidentBelonging property, int sequence, ulong sender)
    {
        if (!property.HeldForDecision(this, sequence, sender)) return;

        int slot = Slot(property);
        var tray = Tray;
        if (!tray.TrySteal(sequence, slot)) return;

        // Commit only once a persistent pickup exists. Leave it on the bench if the
        // officer has dropped the original or disconnected before the handoff.
        var pickup = PickableObjectRegistry.SpawnRuntimeItemServer(property.ItemData,
            Home(property), property.TrayRotation);
        if (!pickup) return;
        var effect = (PersonalEffect)tray.Item(slot);
        int amount = effect switch
        {
            PersonalEffect.PistolAmmo => Random.Range(1, 6),
            PersonalEffect.RadiationPills => 1,
            PersonalEffect.Cigarettes => Random.Range(1, 4),
            _ => 0
        };
        if (amount > 0) pickup.GetComponent<PickableObject>().InitializeResourceServer(amount);

        _tray.Value = tray;
        // Send on the spawned pickup itself. NGO defers this RPC until the thief
        // has the new object, even if spawn delivery trails the tray update.
        pickup.GetComponent<PickableObject>().ReceiveStolenItemRpc(property.NetworkObject,
            RpcTarget.Single(sender, RpcTargetUse.Temp));
        var resident = SuspectController.Instance?.CurrentSuspect;
        if (resident) resident.GetComponent<SuspectReactionController>()?.ReactToTheft(effect);
    }

    internal static void ShowTheftLine(SuspectCharacter resident, PersonalEffect effect)
    {
        var dialogue = DialogueManager.Instance;
        if (!resident || !resident.Speaking || !dialogue || dialogue.HasActiveSubtitles ||
            dialogue.IsSpeaking || ScriptedDialogueRunner.IsScriptedModeActive) return;

        string line = effect switch
        {
            PersonalEffect.RadiationPills => Loc.N("Please, officer. I still have to walk through the fallout."),
            PersonalEffect.Khinkali => Loc.N("That was my lunch. What am I supposed to eat?"),
            PersonalEffect.Cigarettes => Loc.N("At least leave me one."),
            PersonalEffect.PistolAmmo => Loc.N("Those rounds were for the road home."),
            PersonalEffect.Camera => Loc.N("Keep the camera. Just give me the film."),
            PersonalEffect.Vodka => Loc.N("I know where the evidence box is. That's your pocket."),
            PersonalEffect.Flashlight => Loc.N("How am I supposed to get home in the dark?"),
            PersonalEffect.Battery => Loc.N("That's the last battery for my radio."),
            PersonalEffect.Wallet => Loc.N("My rent is in there, officer."),
            PersonalEffect.Wristwatch => Loc.N("My father gave me that watch."),
            PersonalEffect.FamilyPhoto => Loc.N("Please. It's the only picture I have of them."),
            PersonalEffect.HouseKeys => Loc.N("How am I supposed to get into my own house?"),
            PersonalEffect.PocketKnife => Loc.N("I thought that was going in the box."),
            _ => Loc.N("Hey! I saw you take that.")
        };
        dialogue.SpawnSubtitles(Loc.TranslateSource(line), resident.Speaking.SpeakerName, Color.white);
    }

    // The props arrive before the resident. Keep the close-up locked until they
    // clear its camera and reach the window.
    public void DropOff(SuspectCharacter resident)
    {
        if (!IsServer || !InForce(Today) || Tray.Sequence != 0) return;
        if (_resume.Sequence != 0)
        {
            _resume.AtWindow = false;
            _tray.Value = _resume;
            _resume = default;
            return;
        }
        int score = resident && resident.IsInfected
            ? SuspectRunRecords.Instance?.GetRecord(resident.Data)?.infectionScore ?? 0
            : 0;
        bool guided = NeedsLesson(Today, _trained);
        ++_sequence;
        _tray.Value = guided && resident && CampaignManager.Instance?.ActiveDay is Day_07 lesson &&
                      resident.Data == lesson.Instructor
            ? Belongings.VladLesson(_sequence)
            : Belongings.Draw(_sequence, guided, categories.Length, Prohibited, score);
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
            property.ResetPosition(Home(property));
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
            ? Loc.N("Listed category. Put it in the evidence bin on the right.")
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
            bool newVisit = old.Sequence != tray.Sequence;
            // Clear every previous slot before reusing any pickup in a different bay.
            for (int i = 0; i < old.Count; i++)
            {
                if ((old.Available(i) || old.IsReturned(i)) &&
                    (newVisit || (!tray.Available(i) && !tray.IsReturned(i))))
                    items[old.Item(i)].ReturnToStorage();
            }
            for (int i = 0; i < tray.Count; i++)
            {
                if (tray.IsReturned(i) && (newVisit || !old.IsReturned(i)))
                {
                    var returned = items[tray.Item(i)];
                    returned.ResetPosition(Home(returned, i));
                    returned.LockInteractableNetworked();
                }
                if (!tray.Available(i)) continue;
                var piece = items[tray.Item(i)];
                if (old.Sequence != tray.Sequence)
                {
                    piece.LockInteractableNetworked();
                    // The hand socket is the pivot. Clear the table even for tall bottles.
                    piece.transform.rotation = piece.TrayRotation;
                    piece.ForceDropWithPhysicsServer(Home(piece) + Vector3.up * .06f, Vector3.zero);
                }
                if (tray.AtWindow && !old.AtWindow) piece.UnlockInteractableNetworked();
            }
        }
        count.text = EvidenceCount.ToString("00");
        if (Ready && _task == null)
        {
            _task = new ScriptedObjectiveThreat(Loc.N("Inspect belongings"),
                Loc.N("Go to the outdoor bench. Put goods from the listed categories in the evidence bin. Return the rest to the tray."));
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
