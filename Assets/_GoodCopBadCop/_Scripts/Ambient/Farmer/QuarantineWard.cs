using System.Collections;
using Unity.Netcode;
using UnityEngine;

// The five public beds mirror the board. The bell ringer and farmer use the
// field bed on separate days, outside the booth roster.
public sealed class QuarantineWard : MonoBehaviour
{
    public static QuarantineWard Instance { get; private set; }
    public Transform intake, fieldBed;
    public Transform[] beds;
    public PickableItemData handcuffs;
    public AudioClip latch;
    public Animator officer;
    public GateController boothExit, boothEntry, perimeter;
    public DoorController entrance;
    public Transform[] escortRoute;
    int _doorUsers;

    // The same slot stays occupied during the walk and after admission. Refresh
    // can run while another escort is still crossing the yard.
    public int Reserve(SuspectCharacter patient)
    {
        if (!officer || !boothExit || !boothEntry || !perimeter || !entrance || escortRoute == null ||
            escortRoute.Length < 3) return -1;
        int index = System.Array.FindIndex(_patients, p => !p || !p.IsSpawned);
        if (index < 0 || index >= beds.Length || !beds[index]) return -1;
        _patients[index] = patient;
        return index;
    }

    public void HoldEntrance(bool hold)
    {
        if (!entrance || !entrance.IsSpawned) return;
        if (hold)
        {
            if (++_doorUsers != 1) return;
            entrance.SetInteractionBlocked(true);
            if (entrance.IsDoorClosed) entrance.ForceOpen(true);
        }
        else if (_doorUsers > 0 && --_doorUsers == 0)
        {
            entrance.Reset();
            entrance.SetInteractionBlocked(false);
        }
    }
    readonly SuspectCharacter[] _patients = new SuspectCharacter[SuspectRunRecords.QuarantineSlotLimit];

    public bool AtIntake(Vector3 point)
    {
        Vector3 delta = intake.InverseTransformPoint(point);
        return Mathf.Abs(delta.x) < 1.85f && Mathf.Abs(delta.y) < 1.35f && Mathf.Abs(delta.z) < 2.6f;
    }

    void OnEnable()
    {
        Instance = this;
        CampaignManager.OnDayChanged += DayChanged;
    }

    void OnDisable()
    {
        if (Instance == this) Instance = null;
        CampaignManager.OnDayChanged -= DayChanged;
        _doorUsers = 0;
        StopAllCoroutines();
    }

    IEnumerator Start()
    {
        while (!SuspectRunRecords.Instance || !CampaignManager.Instance ||
               !CampaignManager.Instance.IsSpawned || CampaignManager.Instance.CurrentDay < 1)
            yield return null;
        Refresh();
    }

    void DayChanged(int day) => Refresh();

    const int LampDay = 5;
    SuspectCharacter _bellRinger;
    int _ringerDay;
    string _sessionPatient;

    internal bool AdmitBellRinger(string prefabName)
    {
        if (!NetworkManager.Singleton.IsServer || CampaignManager.Instance.CurrentDay != LampDay) return false;
        RefreshBellRinger(LampDay, prefabName);
        if (!_bellRinger || !_bellRinger.IsSpawned) return false;
        var slot = SaveDataManager.Instance?.ActiveSlot;
        if (slot != null) slot.LampDayWardPatient = prefabName;
        else _sessionPatient = prefabName;
        return true;
    }

    void RefreshBellRinger(int day, string prefabName)
    {
        bool staying = day >= LampDay && day < LampDay + SuspectRunRecords.QuarantineDurationDays &&
                       !string.IsNullOrEmpty(prefabName);
        if (_bellRinger && _bellRinger.IsSpawned)
        {
            if (staying && day == _ringerDay) return;
            _bellRinger.NetworkObject.Despawn();
        }
        if (!staying || !fieldBed || !CultGateEvent.Instance) return;
        var gate = CultGateEvent.Instance;
        var prefab = gate.FindCultist(prefabName);
        if (!prefab) return;
        // A fresh, clean actor at dawn also removes the procedural growths on all peers.
        _bellRinger = gate.SpawnMemberServer(prefab, fieldBed.position, fieldBed.rotation, "Ward");
        if (!_bellRinger) return;
        _ringerDay = day;
        if (day == LampDay)
            _bellRinger.InitializeWithForcedAnomalyTypes(new[] { nameof(HighTemperatureAnomaly),
                nameof(HighRadiationAnomaly), nameof(HeartRateAnomaly) });
        _bellRinger.AdmitToWard(day);
    }

    public void Refresh()
    {
        var net = NetworkManager.Singleton;
        var records = SuspectRunRecords.Instance;
        if (!net || !net.IsServer || net.ShutdownInProgress || !records || !CampaignManager.Instance) return;
        RefreshBellRinger(CampaignManager.Instance.CurrentDay, SaveDataManager.Instance?.ActiveSlot?.LampDayWardPatient ?? _sessionPatient);
        var active = records.GetActiveQuarantineRecords(CampaignManager.Instance.CurrentDay);
        for (int i = 0; i < _patients.Length; i++)
        {
            var patient = _patients[i];
            if (!patient || !patient.IsSpawned) continue;
            int index = active.FindIndex(r => r.SuspectData == patient.Data);
            if (index >= 0) active.RemoveAt(index);
            else
            {
                _patients[i] = null;
                patient.NetworkObject.Despawn();
            }
        }
        foreach (var record in active)
        {
            if (!record.SuspectData || !record.SuspectData.CharacterPrefab) continue;
            int index = System.Array.FindIndex(_patients, p => !p || !p.IsSpawned);
            if (index < 0) break;
            var seat = beds[index];
            var patient = Instantiate(record.SuspectData.CharacterPrefab, seat.position, seat.rotation);
            _patients[index] = patient;
            SuspectController.Instance?.InjectLegacyDependencies(patient.gameObject);
            if (patient.TryGetComponent<MutantEnemy>(out var enemy)) enemy.DisableAutoInit();
            patient.NetworkObject.Spawn();
            patient.AdmitToWard(record.quarantinedOnDay);
        }
    }

    public static void Seat(SuspectCharacter patient, int day, bool farmer)
    {
        patient.StopNavigation();
        if (patient.TryGetComponent<UnityEngine.AI.NavMeshAgent>(out var agent)) agent.enabled = false;
        patient.SetDialogueInteractionDisabled(false);
        if (patient.IsServer)
        {
            patient.SetInteractionLockedServer(false);
            patient.SetImmuneToDamage(true);
            patient.SetCanInteractNetworked(true);
            patient.SetLocomotionState(false);
            patient.SetAnimatorBool("Sitting", true);
        }
        patient.animator.SetBool("Sitting", true);
        var dialogue = patient.GetComponent<SuspectWorldDialogue>();
        if (!dialogue) dialogue = patient.gameObject.AddComponent<SuspectWorldDialogue>();
        bool ringer = patient.Data && (patient.Data.name is "Male Cultist" or "Female Cultist");
        if (ringer)
        {
            foreach (var skin in patient.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin.name is "Cube.003" or "Cube.001") skin.enabled = false;
            if (day == LampDay)
            {
                LampDayWitness.RevealFace(patient);
                patient.GetComponentInChildren<HighTemperatureAnomaly>(true)?.SetReading(49.5f);
                patient.radiationAmount = 110;
            }
            else
            {
                // The masked models have featureless skin under the shell.
                var head = patient.animator.GetBoneTransform(HumanBodyBones.Head);
                var faces = Resources.Load<GameObject>("Bell Ringer Faces");
                var face = faces ? faces.transform.Find(patient.Data.name) : null;
                if (face)
                {
                    var fitted = Instantiate(face, head, false);
                    fitted.localScale /= head.lossyScale.x;
                    fitted.localPosition /= head.lossyScale.x;
                    foreach (var skin in patient.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (skin.name.StartsWith("Retopo_MetaHumanHead")) skin.enabled = false;
                }
            }
        }
        int variant = 0;
        if (patient.Data)
            foreach (char c in patient.Data.name) variant = (variant + c) % 3;
        var greeting = farmer ? Loc.N("Did you shut the gate behind you? The cows know how to lift the latch.") :
            variant == 0 ? Loc.N("Mind the wet floor. The radiator leaks.") :
            variant == 1 ? Loc.N("They took my watch at the desk. Is it morning already?") :
            Loc.N("Pull up a chair. I could use some company.");
        var answer = farmer ? Loc.N("My hands stopped shaking. I still haven't forgiven you.") :
            variant == 0 ? Loc.N("The fever broke last night. They brought me clean sheets this morning.") :
            variant == 1 ? Loc.N("They check my temperature every hour. I could do it myself by now.") :
            Loc.N("Better. The woman on nights smuggled me a real cup of tea.");
        if (ringer)
        {
            greeting = day == LampDay ? Loc.N("I can still hear the bell from here.") : Loc.N("You keep looking at my face.");
            answer = day == LampDay ? Loc.N("It burns. She told me it would pass by dawn.") :
                Loc.N("The fever broke before sunrise. The nurse ran the counter over me three times. Quiet every time.");
        }
        var dialogueToday = new SuspectWorldDialogue.DaySet
        {
            day = day,
            greetingLine = greeting,
            options = new[]
            {
                new SuspectWorldDialogue.DialogueOption { playerLine = Loc.N("How are you feeling?"), npcResponse = answer },
                ringer && day > LampDay ?
                    new SuspectWorldDialogue.DialogueOption { playerLine = Loc.N("Where will you go tomorrow?"),
                        npcResponse = Loc.N("Back to the grove. Someone has to ring the bell.") } :
                    new SuspectWorldDialogue.DialogueOption { playerLine = Loc.N("When do they let you out?"),
                    npcResponse = Loc.N("Two days under observation. That's what they told me when I came in.") }
            }
        };
        var tomorrow = new SuspectWorldDialogue.DaySet
        {
            day = day + 1,
            greetingLine = farmer ? Loc.N("You were right about the water. That's all I'll give you.") : Loc.N("One more night."),
            options = new[]
            {
                dialogueToday.options[0],
                new SuspectWorldDialogue.DialogueOption { playerLine = Loc.N("Where will you go tomorrow?"),
                    npcResponse = farmer ? Loc.N("My sister has a spare room. She'd better have room for two cows.") :
                        Loc.N("Home. I want to open a door from my side for a change.") }
            }
        };
        dialogue.Configure(patient.Speaking, patient.animator, new[] { dialogueToday, tomorrow }, true,
            patient.lookAnimator, patient.Data, cameraVerticalOffset: -.52f);
        patient.SetWorldDialogue(dialogue);
    }
}
