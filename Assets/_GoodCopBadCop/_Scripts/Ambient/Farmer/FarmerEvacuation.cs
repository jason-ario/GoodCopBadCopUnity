using GoodCopBadCop.Enemies;
using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace GoodCopBadCop.Ambient
{
    public enum FarmerDecision : byte { Undecided, Evacuate, Stay, Saved, Quarantined }
    public enum FarmStatus : byte { Chores, AwaitingOrder, WaitingForTruck, Staying, Vacant, Mutated, Harvest, AwaitingCuffs, Escorting, Quarantined }

    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    public sealed partial class FarmerEvacuation : NetworkBehaviour, IDailyTask, ISuspectTalkOverride
    {
        public const string TaskId = "Day8_Farmer";
        public string DailyTaskId => TaskId;
        public event Action OnDailyTaskCompleted;
        public static FarmerEvacuation Instance { get; private set; }

        [SerializeField] FarmerHayChoresView chores;
        [SerializeField] Transform barnLane;
        [SerializeField] ScriptedDialogue order;

        [SerializeField] FarmIrrigation irrigation;
        readonly NetworkVariable<FarmSurvey> _survey = new();
        public bool SurveyActive => IsSpawned && Status == FarmStatus.AwaitingOrder && _survey.Value.Interviewed;

        readonly NetworkVariable<FarmStatus> _status = new();
        public bool HasRepairedWater => _survey.Value.Restored;
        public FarmStatus Status => _status.Value;
        SuspectCharacter _farmer;
        ScriptedObjectiveThreat _objective;
        FarmerDecision _decision;
        bool _talking;
        int _generation;

        public static FarmStatus StatusFor(int day, FarmerDecision decision, bool dusk)
        {
            if (day < 8) return FarmStatus.Chores;
            if (decision == FarmerDecision.Quarantined)
                return day < 8 + SuspectRunRecords.QuarantineDurationDays ? FarmStatus.Quarantined : FarmStatus.Vacant;
            if (day == 8)
            {
                if (decision == FarmerDecision.Evacuate) return FarmStatus.WaitingForTruck;
                if (decision is FarmerDecision.Stay or FarmerDecision.Saved) return FarmStatus.Staying;
                return dusk ? FarmStatus.AwaitingOrder : FarmStatus.Chores;
            }
            if (decision == FarmerDecision.Evacuate) return FarmStatus.Vacant;
            if (day == 13 && decision == FarmerDecision.Saved) return FarmStatus.Harvest;
            int mutationDay = FarmSurvey.MutationDay(decision);
            return mutationDay > 0 && day >= mutationDay ? FarmStatus.Mutated : FarmStatus.Chores;
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            _farmer = GetComponent<SuspectCharacter>();
            if (IsServer)
            {
                CampaignManager.OnDayChanged += BeginDay;
                BeginDay(CampaignManager.Instance?.CurrentDay ?? 0);
            }
            _survey.OnValueChanged += PresentSurvey;
            _status.OnValueChanged += Present;
            Present(FarmStatus.Chores, Status);
        }

        public override void OnNetworkDespawn()
        {
            StopEscort();
            RemoveCuffs();
            EndHazards();
            foreach (var nest in irrigation.nests) nest.Show(false, false, false, false);
            ++_generation;
            CampaignManager.OnDayChanged -= BeginDay;
            _survey.OnValueChanged -= PresentSurvey;
            _status.OnValueChanged -= Present;
            ClearObjective();
            if (irrigation) irrigation.StopVisit();
            if (Instance == this) Instance = null;
        }

        void BeginDay(int day)
        {
            EndHazards();
            ++_generation;
            _talking = false;
            var slot = SaveDataManager.Instance?.ActiveSlot;
            if (slot != null) _decision = slot.FarmerDecision;
            else if (day <= 8) _decision = FarmerDecision.Undecided;
            if (slot != null || day <= 8)
            {
                var saved = slot?.FarmSurvey ?? default;
                // Retire unfinished inspections when loading a previous day-eight checkpoint.
                saved.Interviewed = false;
                saved.Roaches = 0;
                saved.Rabbit = FarmRabbit.Waiting;
                _survey.Value = saved;
            }
            var data = _farmer.Data;
            int score = _survey.Value.InfectionOn(day, _decision, data.startingInfectionScore, data.dailyInfectionProgression);
            if (score > 0 || _farmer.InfectionScore > 0)
                _farmer.SetFieldInfection(score, _survey.Value.ExposureSeed ^ day);
            _status.Value = StatusFor(day, _decision, false);
            _farmer.SetImmuneToDamage(true);
            _farmer.SetInteractionLockedServer(Status is FarmStatus.Vacant or FarmStatus.WaitingForTruck or FarmStatus.Staying);
        }

        public void TriggerDailyTask()
        {
            if (!IsServer || CampaignManager.Instance?.ActiveDay is not Day_08) return;
            if (_decision != FarmerDecision.Undecided)
            {
                OnDailyTaskCompleted?.Invoke();
                return;
            }
            ShiftManager.Instance.RegisterPendingDailyTask(this);
            _status.Value = _survey.Value.PendingOrder;
        }

        void ClearObjective()
        {
            if (_objective != null && TaskRegistry.IsRegistered(_objective))
                TaskRegistry.Instance.RemoveThreat(_objective);
            _objective = null;
        }

        void PresentSurvey(FarmSurvey before, FarmSurvey after)
        {
            bool dug = before.DugNests != after.DugNests;
            if (dug || after.Roaches != before.Roaches || after.Interviewed != before.Interviewed)
                SyncInfestation(dug && before.Interviewed && after.Roaches != 0);
            irrigation.Show(after, true);
            if (SurveyActive) irrigation.OnSurveyChanged(before, after);
            if (after.Interviewed != before.Interviewed || after.Rabbit != before.Rabbit ||
                dug || (before.Roaches != 0 && after.Roaches == 0))
            {
                if (!dug && before.Roaches != 0 && after.Roaches == 0)
                    _objective?.UpdateText(RoachProgress(after), string.Empty);
                RefreshObjective();
            }
            else if (SurveyActive && before.Roaches != after.Roaches)
                _objective?.UpdateText(RoachProgress(after), string.Empty);
            if (after.GiftDelivered != before.GiftDelivered && Status == FarmStatus.Harvest)
                _farmer.SetDialogueInteractionDisabled(after.GiftDelivered);
        }

        void SyncInfestation(bool impact = false)
        {
            var state = _survey.Value;
            for (int i = 0; i < irrigation.nests.Length; i++)
                irrigation.nests[i].Show(SurveyActive, state.Dug(i), state.Roaches == 0, impact && state.ActiveNest == i);
            if (IsServer && SurveyActive && state.Roaches != 0 && !_releasing)
                StartCoroutine(ReleaseRoaches(state.ActiveNest));
        }

        public void Dig(FarmNest nest, Shovel shovel)
        {
            int index = Array.IndexOf(irrigation.nests, nest);
            if (index >= 0) DigRpc(index, shovel.NetworkObject);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void DigRpc(int index, NetworkObjectReference tool, RpcParams rpc = default)
        {
            ulong id = rpc.Receive.SenderClientId;
            var state = _survey.Value;
            if (!SurveyActive || !state.Dig(index) || !tool.TryGet(out var obj) ||
                !obj.TryGetComponent<Shovel>(out var shovel) || !shovel.IsHeld || shovel.HolderClientId != id ||
                !NetworkManager.ConnectedClients.TryGetValue(id, out var client) || !client.PlayerObject) return;
            Vector3 feet = client.PlayerObject.transform.position;
            Vector3 mound = irrigation.nests[index].transform.position;
            if (Vector3.Distance(feet, mound) > 3.3f ||
                Physics.Linecast(feet + Vector3.up * 1.45f, mound + Vector3.up * .36f,
                    Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Player", "Body", "Arms"), QueryTriggerInteraction.Ignore)) return;
            SaveSurvey(state);
        }

        static string RoachProgress(FarmSurvey state) =>
            string.Format(Loc.N("Kill Roaches {0}/{1}"), state.RoachesKilled, FarmSurvey.RoachCount);

        void RefreshObjective()
        {
            ClearObjective();
            _objective = Status switch
            {
                FarmStatus.AwaitingOrder => new ScriptedObjectiveThreat(Loc.N("Deliver the evacuation order"), Loc.N("Bring the handcuffs from the checkpoint supply box. Talk to the farmer by the barn.")),
                FarmStatus.AwaitingCuffs => new ScriptedObjectiveThreat(Loc.N("Handcuff the farmer"), Loc.N("Equip the handcuffs from the checkpoint supply box")),
                FarmStatus.Escorting => new ScriptedObjectiveThreat(Loc.N("Escort the farmer to quarantine"), Loc.N("Take him through the quarantine gate. Talk to him at intake.")),
                _ => null
            };
            if (_objective == null) return;
            TaskRegistry.Instance.AddThreat(_objective);
        }

        void Present(FarmStatus previous, FarmStatus next)
        {
            if (previous == FarmStatus.Escorting && next != previous)
            {
                StopEscort();
                RemoveCuffs();
            }
            SyncInfestation();
            irrigation.Show(_survey.Value, false);
            if (!SurveyActive) irrigation.StopVisit();
            RefreshObjective();

            _farmer.Speaking.SetMutantVoice(next == FarmStatus.Mutated);
            if (previous == FarmStatus.Mutated && next != previous) _farmer.ShowBaseVariantLocal(0);
            if (_farmer.AreVisualsHidden != (next == FarmStatus.Vacant))
                _farmer.SetVisualsHiddenLocal(next == FarmStatus.Vacant);
            _farmer.SetDialogueInteractionDisabled((next == FarmStatus.Harvest && _survey.Value.GiftDelivered) || next is FarmStatus.AwaitingCuffs or FarmStatus.WaitingForTruck or FarmStatus.Staying or FarmStatus.Vacant);
            if (next == FarmStatus.Chores)
            {
                chores.StartChores();
                return;
            }

            chores.StopChores();
            if (TryGetComponent(out NavMeshAgent agent)) agent.enabled = false;
            if (next == FarmStatus.Vacant) return;
            if (next == FarmStatus.Quarantined)
            {
                var bed = QuarantineWard.Instance.fieldBed;
                if (IsServer) transform.SetPositionAndRotation(bed.position, bed.rotation);
                QuarantineWard.Seat(_farmer, 8, true);
                return;
            }
            if (next == FarmStatus.Escorting && previous == FarmStatus.AwaitingCuffs) return;
            if (IsServer) transform.SetPositionAndRotation(barnLane.position, Quaternion.LookRotation(Vector3.left));
            if (next == FarmStatus.Mutated) _farmer.ShowMutatedVisualsLocal();
        }

        public bool TryHandleTalk(SuspectCharacter character)
        {
            if (Status == FarmStatus.Quarantined) return false;
            if (IsEscort) EscortRpc();
            if (Status is FarmStatus.AwaitingOrder or FarmStatus.Harvest) RequestOrderRpc();
            return Status != FarmStatus.Mutated && Status != FarmStatus.Chores;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void RequestOrderRpc(RpcParams rpc = default)
        {
            var shift = ShiftManager.Instance;
            var runner = ScriptedDialogueRunner.Instance;
            ulong id = rpc.Receive.SenderClientId;
            bool gift = Status == FarmStatus.Harvest && !_survey.Value.GiftDelivered;
            if (!shift || _talking || !runner ||
                (!gift && (Status != FarmStatus.AwaitingOrder || shift.CurrentDay != 8 ||
                    shift.CurrentPhase != ShiftManager.DayPhase.PostShift)) ||
                !runner.CanStartSpeakerSequenceNow(_farmer) ||
                !NetworkManager.ConnectedClients.TryGetValue(id, out var client) || !client.PlayerObject ||
                Vector3.Distance(client.PlayerObject.transform.position, transform.position) > 6f) return;

            _talking = true;
            int generation = _generation;
            int choice = -1;
            var script = gift ? irrigation.harvest : order;
            runner.PlayDialogue(_farmer, script, onComplete: () =>
            {
                if (generation != _generation) return;
                _talking = false;
                var state = _survey.Value;
                if (gift && Status == FarmStatus.Harvest && !state.GiftDelivered)
                {
                    const string giftId = "Farm/Harvest";
                    if (!PickableObjectRegistry.Instance.TryGetPickable(giftId, out _) &&
                        !PickableObjectRegistry.SpawnRuntimeItemServer(irrigation.pumpkin,
                            irrigation.equipmentShelf.position + Vector3.right * .55f, Quaternion.identity, giftId)) return;
                    state.GiftDelivered = true;
                    _farmer.SetInteractionLockedServer(true);
                    SaveSurvey(state);
                }
                else if (!gift && Status == FarmStatus.AwaitingOrder)
                {
                    if (choice == 0)
                    {
                        state.ArrestOrdered = true;
                        _status.Value = state.PendingOrder;
                        SaveSurvey(state);
                    }
                    else if (choice == 1) Resolve(FarmerDecision.Stay);
                }
            }, lockOutsidePlayers: true, initialParticipantClientId: id, joinByInteractionOnly: true,
                allowParticipantExit: true, hideNonParticipantUI: false, useWorldDialogueCamera: true,
                onAbandoned: () => { if (generation == _generation) _talking = false; },
                onChoiceAnswered: index => choice = index);
        }

        public bool TryRead(Vector3 hit, out FarmSite site, out float reading)
        {
            site = SurveyActive ? irrigation.SiteAt(hit) : FarmSite.None;
            reading = _survey.Value.Reading(site);
            return site != FarmSite.None;
        }

        public bool NeedsSample(FarmSite site) => site <= FarmSite.Garden && !_survey.Value.Sampled(site);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void SampleRpc(NetworkObjectReference meter, Vector3 hit, RpcParams rpc = default)
        {
            ulong id = rpc.Receive.SenderClientId;
            if (!SurveyActive || !meter.TryGet(out var obj) || !obj.TryGetComponent<RadiationScanner>(out var scanner) ||
                scanner.HolderClientId != id || obj.GetComponent<InternalBattery>().IsBatteryEmpty() ||
                !NetworkManager.ConnectedClients.TryGetValue(id, out var client) || !client.PlayerObject ||
                !(Vector3.Distance(client.PlayerObject.transform.position, hit) <= 6f)) return;
            var state = _survey.Value;
            var site = irrigation.SiteAt(hit);
            if (!state.Record(site)) return;
            SaveSurvey(state);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void TurnValveRpc(FarmTap tap, bool wasOpen, RpcParams rpc = default)
        {
            var state = _survey.Value;
            if (!SurveyActive || (_talking && state.Complete) || state.IsOpen(tap) != wasOpen ||
                !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) ||
                !client.PlayerObject || !irrigation.NearTap(tap, client.PlayerObject.transform.position)) return;
            if (state.Turn(tap)) SaveSurvey(state);
        }

        void EndHazards()
        {
            StopAllCoroutines();
            ClearRoaches();
        }

        void SaveSurvey(FarmSurvey state)
        {
            _survey.Value = state;
            var save = SaveDataManager.Instance;
            if (save?.ActiveSlot == null) return;
            save.ActiveSlot.FarmSurvey = state;
            var shift = ShiftManager.Instance;
            if (shift && !shift.IsRestoringWorkdayState && shift.CurrentPhase == ShiftManager.DayPhase.PostShift &&
                save.CurrentDay == shift.CurrentDay)
                save.CommitDuskCheckpoint(shift.CaptureWorkdaySaveState());
        }

        void Resolve(FarmerDecision answer)
        {
            EndHazards();
            if (FarmSurvey.MutationDay(answer) > 0)
            {
                var exposed = _survey.Value;
                exposed.ExposureSeed = UnityEngine.Random.Range(1, int.MaxValue);
                _survey.Value = exposed;
                if (SaveDataManager.Instance?.ActiveSlot != null)
                    SaveDataManager.Instance.ActiveSlot.FarmSurvey = exposed;
            }
            _decision = answer;
            _farmer.SetInteractionLockedServer(answer != FarmerDecision.Quarantined);
            _status.Value = StatusFor(8, answer, true);
            var save = SaveDataManager.Instance;
            var shift = ShiftManager.Instance;
            if (save?.ActiveSlot != null) save.ActiveSlot.FarmerDecision = answer;
            OnDailyTaskCompleted?.Invoke();
            // As at the bakery, checkpoint the outcome together with the released clock-out gate.
            if (save?.ActiveSlot != null && save.CurrentDay == 8 && !shift.IsRestoringWorkdayState)
                save.CommitDuskCheckpoint(shift.CaptureWorkdaySaveState());
        }
    }
}
