using GoodCopBadCop.Enemies;
using GoodCopBadCop.Effects;
using Unity.Netcode;
using UnityEngine;

public partial class SuspectController
{
    [Header("Roof watcher")]
    [Tooltip("Rolled once per shift on the first eligible inspection, starting on Day 2.")]
    [SerializeField, Range(0, 1)] private float roofWatcherDailyChance = 0.15f;
    [SerializeField, Min(1)] private float roofReactionSeconds = 3f;
    [SerializeField, Min(0)] private float roofDamage = 25f;

    private readonly NetworkVariable<RoofVisit> _roof = new();
    private SuspectCharacter _roofCandidate, _roofResident;
    private RoofWatcherView _watcher;
    private float _gaze;
    private Lever _roofLever;

    private void TryScheduleRoofWatcher()
    {
        if (!IsServer || !_roofCandidate || _roofCandidate != suspectCharacter) return;
        _roofCandidate = null;
        var day = CampaignManager.Instance?.ActiveDay;
        if (IsDay1Active() || _activeStandPos != standPos || suspectCharacter.IsInfected ||
            suspectCharacter.IsReplacement || suspectCharacter.GetComponent<OchoBoothEncounter>() ||
            dailySuspectManager.IsDoppelgangerSlot(SuspectIndex, out _) ||
            (day?.GuaranteedSuspects != null && System.Array.IndexOf(day.GuaranteedSuspects, suspectCharacter.Data) >= 0) ||
            _roof.Value.Stage != RoofStage.None) return;

        if (!_roofLever) _roofLever = FindAnyObjectByType<Lever>();
        if (!_roofLever || !_roofLever.IsUsable || !_roofLever.IsUp ||
            !IsShutterOpen() || shutterController.ShutterLockedOpen) return;

        var shift = ShiftManager.Instance;
        if (!shift || !shift.TryRollRoofWatcher(roofWatcherDailyChance)) return;

        _roofResident = suspectCharacter;
        _roof.Value = new RoofVisit
        {
            Stage = RoofStage.Crawl, Side = Random.value < .5f ? -1 : 1,
            Start = NetworkManager.ServerTime.Time + Random.Range(2f, 7f)
        };
    }

    private void UpdateRoofWatcherPose()
    {
        if (!IsSpawned) return;
        var visit = _roof.Value;
        if (visit.Stage == RoofStage.None)
        {
            if (_watcher != null) ClearRoofWatcher();
            return;
        }

        double now = NetworkManager.ServerTime.Time;
        float age = (float)(now - visit.Start);
        var glass = BreakableGlassController.Instance;
        if (IsServer && !CanContinueRoofVisit(visit, glass))
        {
            _roof.Value = default;
            ClearRoofWatcher();
            return;
        }
        if (!glass || age < 0) return;
        if (_watcher == null)
            _watcher = new RoofWatcherView(glass.GetPaneWorldBounds(), visit.Side);

        PlayerInstance victim = null;
        if (visit.HasTarget && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(visit.TargetObject, out var obj))
            victim = obj.GetComponent<PlayerInstance>();

        var local = PlayerInstance.Instance;
        var cam = IsClient ? Camera.main : null;
        Vector3 focus = _watcher.Face + Vector3.back;
        if (victim && victim.CameraTransform) focus = victim.CameraTransform.position;
        if (cam && (!visit.HasTarget || visit.Target == NetworkManager.LocalClientId)) focus = cam.transform.position;
        _watcher.Pose(visit, age, focus, roofReactionSeconds);

        if (visit.Stage == RoofStage.Watch && cam && local && local.CanControl &&
            !local.IsOutsideLocal && !local.IsProtectedFromHarm && local.PlayerHealth && !local.PlayerHealth.IsDead &&
            !DiegeticViewController.IsAnyViewActive && !ScriptedDialogueRunner.IsScriptedModeActive &&
            !DialogueChoiceSystem.IsInDialogueMode && _watcher.InSight(cam))
        {
            _gaze += Time.deltaTime;
            if (_gaze >= .15f)
            {
                NoticeRoofRpc(visit.Start);
                _gaze = 0;
            }
        }
        else _gaze = 0;

        if (!IsServer || _roof.Value.Stage != visit.Stage) return;
        // Looking away to operate the lever must not break the lock. The server
        // observes the existing lever state so either player can save the target.
        RoofStage next = visit.Next(age, roofReactionSeconds, TargetPresent(victim), IsShutterOpen());
        if (next == visit.Stage) return;
        if (next == RoofStage.Flee || next == RoofStage.Repelled) visit.Impact = _watcher.Head.position;
        _roof.Value = next == RoofStage.None ? default : visit.Enter(next, now);
        if (next == RoofStage.Flee && victim)
            victim.PlayerHealth.TakeDamage(roofDamage, EffectKeys.MutantMeleeDamage, visit.Impact);
    }

    private bool CanContinueRoofVisit(RoofVisit visit, BreakableGlassController glass)
    {
        if (!glass || !shutterController) return false;
        if (visit.Stage == RoofStage.Flee || visit.Stage == RoofStage.Repelled) return true;
        if (!_roofLever || !_roofLever.IsUsable || shutterController.ShutterLockedOpen) return false;
        if (visit.HasTarget) return true;
        if (_watcher == null && !IsShutterOpen()) return false;
        return _roofResident && _roofResident == suspectCharacter && _paperworkGateSuspect == _roofResident &&
               _roofResident.IsAtBooth && !_roofResident.IsDead && !_roofResident.HasFled &&
               !_roofResident.IsVerdictClosed && !ScriptedDialogueRunner.IsSpeakerInActiveDialogue(_roofResident.NetworkObjectId);
    }

    private static bool TargetPresent(PlayerInstance player) =>
        player && !player.IsOutside && !player.IsProtectedFromHarm &&
        player.PlayerHealth && !player.PlayerHealth.IsDead && player.CameraTransform;

    private bool CanReach(PlayerInstance player)
    {
        if (!TargetPresent(player)) return false;
        Vector3 eye = player.CameraTransform.position;
        return Vector3.Distance(eye, _watcher.Face) <= 3.5f && !_watcher.Blocked(eye);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void NoticeRoofRpc(double start, RpcParams rpc = default)
    {
        var visit = _roof.Value;
        if (visit.Stage != RoofStage.Watch || visit.Start != start || _watcher == null || !IsShutterOpen()) return;
        visit.Target = rpc.Receive.SenderClientId;
        if (!NetworkManager.ConnectedClients.TryGetValue(visit.Target, out var client) ||
            !client.PlayerObject || !CanReach(client.PlayerObject.GetComponent<PlayerInstance>())) return;
        visit.TargetObject = client.PlayerObject.NetworkObjectId;
        _roof.Value = visit.Enter(RoofStage.Locked, NetworkManager.ServerTime.Time);
    }

    private void ClearRoofWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        _roofResident = null;
        _gaze = 0;
    }
}
