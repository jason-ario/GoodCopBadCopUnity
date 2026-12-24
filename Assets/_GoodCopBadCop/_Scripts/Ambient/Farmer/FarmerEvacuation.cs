using GoodCopBadCop.Enemies;
using GoodCopBadCop.CockroachSwarm;
using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace GoodCopBadCop.Ambient
{
    public enum FarmerDecision : byte { Undecided, Evacuate, Stay, Saved }
    public enum FarmStatus : byte { Chores, AwaitingOrder, WaitingForTruck, Staying, Vacant, Mutated, Harvest }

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
        RabbitMonster _rabbit;
        CockroachSwarmManager _swarm;
        bool _talking;
        int _generation;

        public static FarmStatus StatusFor(int day, FarmerDecision decision, bool dusk)
        {
            if (day < 8) return FarmStatus.Chores;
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
            _swarm = CockroachSwarmManager.Instance;
            if (IsServer && _swarm) _swarm.ObjectiveKills += OnCropKills;
            _survey.OnValueChanged += PresentSurvey;
            _status.OnValueChanged += Present;
            Present(FarmStatus.Chores, Status);
        }

        public override void OnNetworkDespawn()
        {
            EndHazards();
            ++_generation;
            CampaignManager.OnDayChanged -= BeginDay;
            if (_swarm)
            {
                _swarm.ObjectiveKills -= OnCropKills;
                _swarm.SetObjectiveSwarm(default, 0);
            }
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
            if (slot != null || day <= 8) _survey.Value = slot?.FarmSurvey ?? default;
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
            _status.Value = StatusFor(8, _decision, true);
            const string meterId = "Farm/FieldMeter";
            if (!PickableObjectRegistry.Instance.TryGetPickable(meterId, out _))
                PickableObjectRegistry.SpawnRuntimeItemServer(irrigation.counter,
                    irrigation.equipmentShelf.position, irrigation.counter.PickUpPrefab.transform.rotation, meterId);
        }

        void ClearObjective()
        {
            if (_objective != null && TaskRegistry.IsRegistered(_objective))
                TaskRegistry.Instance.RemoveThreat(_objective);
            _objective = null;
        }

        void PresentSurvey(FarmSurvey before, FarmSurvey after)
        {
            if (after.Roaches != before.Roaches)
            {
                SyncInfestation();
                if (after.Samples == before.Samples) { RefreshObjective(); return; }
            }
            irrigation.Show(after, true);
            if (SurveyActive) irrigation.OnSurveyChanged(before, after);
            if (after.Interviewed != before.Interviewed || after.Samples != before.Samples)
                RefreshObjective();
            if (after.GiftDelivered != before.GiftDelivered && Status == FarmStatus.Harvest)
                _farmer.SetDialogueInteractionDisabled(after.GiftDelivered);
        }

        void SyncInfestation()
        {
            if (!_swarm) return;
            Vector3 nest = irrigation.transform.TransformPoint(irrigation.garden.center);
            nest.y = irrigation.transform.position.y + .14f;
            _swarm.SetObjectiveSwarm(nest, SurveyActive ? _survey.Value.Roaches : 0);
        }

        void OnCropKills(uint survivors)
        {
            var state = _survey.Value;
            if (!IsServer || !SurveyActive || state.Roaches == 0) return;
            state.Roaches &= survivors;
            SaveSurvey(state);
        }

        void RefreshObjective()
        {
            ClearObjective();
            if (Status != FarmStatus.AwaitingOrder) return;
            var state = _survey.Value;
            if (!state.Interviewed)
                _objective = new ScriptedObjectiveThreat(Loc.N("Deliver the evacuation order"), Loc.N("Talk to the farmer by the barn"));
            else if (state.Roaches != 0)
                _objective = new ScriptedObjectiveThreat(Loc.N("Kill the crop roaches") + " (" + state.BugsLeft + ")",
                    Loc.N("Shoot, hit or land on each roach"));
            else if (state.Complete)
                _objective = new ScriptedObjectiveThreat(Loc.N("Return to the farmer"), Loc.N("Decide whether to enforce the order"));
            else
            {
                var sites = new System.Collections.Generic.List<string>();
                if (!state.Sampled(FarmSite.House)) sites.Add(Loc.T("Farmhouse"));
                if (!state.Sampled(FarmSite.Trough)) sites.Add(Loc.T("Trough"));
                if (!state.Sampled(FarmSite.Garden)) sites.Add(Loc.T("Pumpkin patch"));
                _objective = new ScriptedObjectiveThreat(Loc.N("Scan with the Geiger counter"), string.Join(" • ", sites));
            }
            TaskRegistry.Instance.AddThreat(_objective);
        }

        void Present(FarmStatus previous, FarmStatus next)
        {
            SyncInfestation();
            irrigation.Show(_survey.Value, false);
            if (!SurveyActive) irrigation.StopVisit();
            RefreshObjective();

            _farmer.Speaking.SetMutantVoice(next == FarmStatus.Mutated);
            if (previous == FarmStatus.Mutated && next != previous) _farmer.ShowBaseVariantLocal(0);
            if (_farmer.AreVisualsHidden != (next == FarmStatus.Vacant))
                _farmer.SetVisualsHiddenLocal(next == FarmStatus.Vacant);
            _farmer.SetDialogueInteractionDisabled((next == FarmStatus.Harvest && _survey.Value.GiftDelivered) || next is FarmStatus.WaitingForTruck or FarmStatus.Staying or FarmStatus.Vacant);
            if (next == FarmStatus.Chores)
            {
                chores.StartChores();
                return;
            }

            chores.StopChores();
            if (TryGetComponent(out NavMeshAgent agent)) agent.enabled = false;
            if (next == FarmStatus.Vacant) return;
            if (IsServer) transform.SetPositionAndRotation(barnLane.position, Quaternion.LookRotation(Vector3.left));
            if (next == FarmStatus.Mutated) _farmer.ShowMutatedVisualsLocal();
        }

        public bool TryHandleTalk(SuspectCharacter character)
        {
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
            FarmerDecision answer = FarmerDecision.Undecided;
            bool inspect = !gift && !_survey.Value.Complete;
            var script = gift ? irrigation.harvest : inspect ? irrigation.inspection : order;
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
                else if (inspect && !state.Interviewed)
                {
                    state.Interviewed = true;
                    SaveSurvey(state);
                }
                else if (answer != FarmerDecision.Undecided && Status == FarmStatus.AwaitingOrder)
                    Resolve(answer);
            }, lockOutsidePlayers: true, initialParticipantClientId: id, joinByInteractionOnly: true,
                allowParticipantExit: true, hideNonParticipantUI: false, useWorldDialogueCamera: true,
                onAbandoned: () => { if (generation == _generation) _talking = false; },
                onChoiceAnswered: index => answer = _survey.Value.Decide(index));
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
            // Only a new, server-accepted sample can start an encounter. Restoring the
            // checkpoint or joining an existing survey never replays a completed scan.
            if (site == FarmSite.Trough)
                StartCoroutine(RabbitEncounter(_generation));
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

        System.Collections.IEnumerator RabbitEncounter(int generation)
        {
            // Give the footsteps time to approach. Never pile the ambush on a live infestation.
            yield return new WaitForSeconds(2.5f);
            while (generation == _generation && SurveyActive && (_talking || _survey.Value.Roaches != 0))
                yield return null;
            if (generation != _generation || !SurveyActive) yield break;

            // Same networked wilderness prefab as the churchyard. Keep the barn outside its territory.
            var run = irrigation.rabbitRun;
            _rabbit = Instantiate(irrigation.rabbit, run.position, run.rotation);
            _rabbit.TerritoryRadius = 19f;
            _rabbit.NetworkObject.Spawn();
        }

        void EndHazards()
        {
            StopAllCoroutines();
            if (_rabbit && _rabbit.IsSpawned && IsServer && !NetworkManager.ShutdownInProgress)
                _rabbit.NetworkObject.Despawn();
            _rabbit = null;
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
            _farmer.SetInteractionLockedServer(true);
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
