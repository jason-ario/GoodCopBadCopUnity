using System.Collections;
using GoodCopBadCop.RoomSystem;
using UnityEngine;

/// <summary>
/// Supernatural anomaly: shortly after the suspect reaches the booth window, blood starts seeping
/// out of the booth walls and running down them. The visuals live on the scene-level
/// <see cref="BoothBloodDripController"/>; this component only decides when to start and stop.
///
/// Seeded (<see cref="ISeededAnomaly"/>): the server's seed is relayed in the anomaly snapshot, so
/// every peer picks the same delay, wall spots and drip pattern. Each peer starts locally from the
/// <see cref="SuspectController.OnSuspectArrived"/> ClientRpc, like <see cref="InsectSwarmAnomaly"/>.
/// </summary>
public class BloodDrippingWallsAnomaly : SupernaturalAnomaly, ISeededAnomaly
{
    [Tooltip("Fallback when RoomService isn't injected (e.g. editor tools). Resolved from the scene if empty.")]
    [SerializeField] private BoothBloodDripController dripController;

    [Header("Trigger Delay")]
    [Tooltip("Minimum seconds after the suspect arrives at the booth before the walls start bleeding.")]
    [SerializeField] private float minDelay = 4f;

    [Tooltip("Maximum seconds after the suspect arrives at the booth before the walls start bleeding.")]
    [SerializeField] private float maxDelay = 15f;

    [VContainer.Inject] private IRoomService roomService;

    private int _seed;
    private bool _subscribed;
    private bool _isDripping;
    private Coroutine _delayCoroutine;

    public int PickSeed() => Random.Range(1, int.MaxValue); // 0 means "no seed relayed"

    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());

    public void ActivateWithSeed(int seed)
    {
        base.ActivateAnomaly();
        Cleanup();

        _seed = seed != 0 ? seed : PickSeed();

        if (roomService == null && ResolveController() == null)
        {
            Debug.LogWarning("[BloodDrippingWallsAnomaly] RoomService was not injected and no BoothBloodDripController was found.", this);
            return;
        }

        // Already standing at the window (e.g. toggled on mid-visit on the host): start the countdown now.
        SuspectCharacter suspect = GetComponentInParent<SuspectCharacter>();
        if (suspect != null && suspect.IsAtBooth)
        {
            StartCountdown();
            return;
        }

        SuspectController.OnSuspectArrived += OnSuspectArrived;
        _subscribed = true;
    }

    public override void DeactivateAnomaly()
    {
        base.DeactivateAnomaly();
        Cleanup();
    }

    public override void InitializeDisabled()
    {
        Cleanup();
    }

    private void OnDestroy()
    {
        Cleanup();
    }

    private void OnSuspectArrived(int suspectIndex)
    {
        // Fires once per visit.
        Unsubscribe();
        StartCountdown();
    }

    private void StartCountdown()
    {
        if (_delayCoroutine != null)
            AnomalyRoutines.Stop(this, _delayCoroutine);

        _delayCoroutine = AnomalyRoutines.Start(this, BleedAfterDelay());
    }

    private IEnumerator BleedAfterDelay()
    {
        // Delay from the seed so every peer starts at (roughly) the same moment.
        var rng = new System.Random(_seed);
        float delay = Mathf.Lerp(minDelay, Mathf.Max(minDelay, maxDelay), (float)rng.NextDouble());
        yield return new WaitForSeconds(delay);

        _delayCoroutine = null;
        StartBleeding();
    }

    private void StartBleeding()
    {
        if (_isDripping)
            return;

        _isDripping = true;
        if (roomService != null)
            roomService.StartBloodDrip(this, _seed);
        else
            ResolveController()?.StartDripping(_seed);
    }

    private void Cleanup()
    {
        Unsubscribe();

        if (_delayCoroutine != null)
        {
            AnomalyRoutines.Stop(this, _delayCoroutine);
            _delayCoroutine = null;
        }

        if (!_isDripping)
            return;

        _isDripping = false;
        if (roomService != null)
            roomService.StopBloodDrip(this);
        else
            ResolveController()?.StopDripping();
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
            return;

        SuspectController.OnSuspectArrived -= OnSuspectArrived;
        _subscribed = false;
    }

    private BoothBloodDripController ResolveController()
    {
        if (dripController == null)
            dripController = FindFirstObjectByType<BoothBloodDripController>();
        return dripController;
    }

    [ContextMenu("Activate Anomaly")]
    private void ActivateAnomalyDebug() => ActivateAnomaly();

    [ContextMenu("Start Bleeding Now")]
    private void StartBleedingDebug()
    {
        if (_seed == 0)
            _seed = PickSeed();
        Unsubscribe();
        StartBleeding();
    }
}
