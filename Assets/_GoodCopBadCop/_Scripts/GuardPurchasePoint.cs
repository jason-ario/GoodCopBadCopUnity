using Unity.Netcode;
using UnityEngine;

using UnityEngine.AI;

/// <summary>Server-owned guard slot. The sign stays usable while the soldier is on duty.</summary>
public class GuardPurchasePoint : Interactable
{
    [Header("Purchase Settings")]
    [Tooltip("Cost in coupons to purchase a guard.")]
    [SerializeField] private int _guardPrice = 20;

    [SerializeField, Min(1)] private int _riflePrice = 30;
    [SerializeField, Min(1)] private int _trashPrice = 20;
    [SerializeField, Min(1)] private int _graffitiPrice = 20;
    [SerializeField, Min(1)] private int _fencePrice = 20;
    [SerializeField, Min(1)] private int _armorPrice = 25;

    // The checkpoint fences split the baked NavMesh into separate lanes.
    [Tooltip("World offset from the checkpoint gate to this post's walkable entrance.")]
    [SerializeField] private Vector3 _entranceOffset = new Vector3(4, 0, 0);
    [Tooltip("Optional intermediate destination relative to the gate for long routes.")]
    [SerializeField] private Vector3 _approachOffset;
    [SerializeField] private bool _throughShiftGate;

    [Header("Guard Spawning")]
    [Tooltip("Networked guard prefab spawned by the server when a purchased guard arrives. Must have " +
             "a NetworkObject and SoldierMutantResponder on its root and be registered in the " +
             "NetworkPrefabsList (e.g. Suspect_Soldier_At post Variant).")]
    [SerializeField] private GameObject _guardPrefab;
    internal GameObject GuardPrefab => _guardPrefab;
    [Tooltip("Optional spawn position/facing for the guard. Defaults to this post's own transform " +
             "(only its yaw is used, so the guard always stands upright).")]
    [SerializeField] private Transform _guardSpawnPoint;

    [Header("Scene References")]
    [Tooltip("Child GameObject representing the purchase post — deactivated while a guard is on duty.")]
    [SerializeField] private GameObject _guardPurchasePost;
    [Tooltip("Child GameObject with the sign mesh and its interaction collider. Hidden and " +
             "non-interactable while locked, alongside the post.")]
    [SerializeField] private GameObject _guardSign;
    [Tooltip("Optional story placeholder guard standing at this post before it unlocks (e.g. the " +
             "soldier who is dead by Day 3). Deactivated on every peer, including late joiners, as " +
             "soon as this post is unlocked. Never reactivated.")]
    [SerializeField] private GameObject _placeholderGuard;

    [Header("Pending Arrival Visual")]
    [Tooltip("Renderer of the purchase post sign whose material is swapped while a purchased " +
             "guard is pending arrival. Defaults to the Renderer on the purchase post if left empty.")]
    [SerializeField] private Renderer _postRenderer;
    [Tooltip("Material shown on the purchase post once a guard has been purchased but hasn't " +
             "arrived yet (e.g. a 'GUARD PENDING' sign). The post's original material is restored " +
             "when the slot becomes purchasable again.")]
    [SerializeField] private Material _pendingArrivalMaterial;

    private Material _defaultPostMaterial;

    [Header("Persistence")]
    [SerializeField] private string _guardPointId;

    [System.Flags]
    public enum Gear : byte { None = 0, Rifle = 1, Armor = 2, TrashTraining = 4, GraffitiTraining = 8, FenceTraining = 16 }
    public enum Duty : byte { Security, Trash, Graffiti, Fence }

    private readonly NetworkVariable<Duty> _duty = new();
    public Duty Assignment => _duty.Value;

    // Security is the default between jobs. Only maintenance needs training.
    private static Gear TrainingFor(Duty duty) => duty switch
    {
        Duty.Trash => Gear.TrashTraining,
        Duty.Graffiti => Gear.GraffitiTraining,
        Duty.Fence => Gear.FenceTraining,
        _ => Gear.None
    };

    public static bool IsTrained(Gear gear, Duty duty) =>
        duty == Duty.Security || (gear & TrainingFor(duty)) != 0;

    public int TrainingPrice(Duty duty) => duty switch
    {
        Duty.Trash => _trashPrice,
        Duty.Graffiti => _graffitiPrice,
        Duty.Fence => _fencePrice,
        _ => 0
    };

    private readonly NetworkVariable<bool> _unlocked = new();
    private readonly NetworkVariable<bool> _guardPurchased = new();
    private readonly NetworkVariable<bool> _guardArrived = new();
    private readonly NetworkVariable<Gear> _gear = new();
    private readonly NetworkVariable<ulong> _guardId = new();
    private SoldierMutantResponder _guard;
    private bool _pendingUnlock;

    public bool Hired => _guardPurchased.Value;
    public bool Arrived => _guardArrived.Value;
    public Gear Equipment => _gear.Value;
    public int RiflePrice => _riflePrice;
    public int ArmorPrice => _armorPrice;
    public event System.Action Changed;

    protected override void Awake()
    {
        base.Awake();
        if (_postRenderer == null && _guardPurchasePost != null)
            _postRenderer = _guardPurchasePost.GetComponent<Renderer>();
        if (_postRenderer != null) _defaultPostMaterial = _postRenderer.sharedMaterial;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (IsServer)
        {
            var saved = string.IsNullOrEmpty(_guardPointId) ? null :
                SaveDataManager.Instance?.GetGuardPurchasePointState(_guardPointId);
            _unlocked.Value = _pendingUnlock || saved?.Unlocked == true || saved?.Purchased == true;
            _guardPurchased.Value = saved?.Purchased == true;
            _guardArrived.Value = Hired && saved.Arrived;
            _gear.Value = Arrived ? (Gear)saved.Equipment : Gear.None;
            Duty duty = Arrived ? (Duty)saved.Assignment : Duty.Security;
            _duty.Value = IsTrained(Equipment, duty) ? duty : Duty.Security;
            if (Hired) StartCoroutine(RestoreGuard());
            if (_pendingUnlock) PersistState();
        }
        _pendingUnlock = false;
        _guardPurchased.OnValueChanged += RefreshPost;
        _guardArrived.OnValueChanged += RefreshPost;
        _unlocked.OnValueChanged += RefreshPost;
        _gear.OnValueChanged += GearChanged;
        _duty.OnValueChanged += DutyChanged;
        RefreshVisualState();
    }

    private System.Collections.IEnumerator RestoreGuard()
    {
        // Let scene networking and navigation finish initializing before restoring old pending hires.
        yield return null;
        if (!IsSpawned || !Hired || _guard != null) yield break;
        if (!TrySpawn(Arrived))
            Debug.LogError($"Cannot restore guard at {_guardPointId}. Check the entrance and post.", this);
    }

    public override void OnNetworkDespawn()
    {
        StopAllCoroutines();
        _guardPurchased.OnValueChanged -= RefreshPost;
        _guardArrived.OnValueChanged -= RefreshPost;
        _unlocked.OnValueChanged -= RefreshPost;
        _gear.OnValueChanged -= GearChanged;
        _duty.OnValueChanged -= DutyChanged;
        if (IsServer && _guard != null && _guard.IsSpawned && !NetworkManager.ShutdownInProgress)
            _guard.NetworkObject.Despawn();
        _guard = null;
        base.OnNetworkDespawn();
    }

    private void RefreshPost(bool oldValue, bool newValue)
    {
        RefreshVisualState();
        Changed?.Invoke();
    }

    private void DutyChanged(Duty previous, Duty current) => Changed?.Invoke();
    private void GearChanged(Gear previous, Gear current) => Changed?.Invoke();

    public override string GetInteractVerb(PlayerInteractionController player) =>
        Hired ? (Arrived ? Loc.N("Upgrade guard") : Loc.N("Inspect")) : Loc.N("Hire guard");

    public override void Interact(PlayerInteractionController player)
    {
        if (!_unlocked.Value) return;
        base.Interact(player);
        if (Hired) UIController.Instance.OpenGuardPurchaseScreenHired(this);
        else UIController.Instance.OpenGuardPurchaseScreen(_guardPrice, HireServerRpc);
    }

    public void SetUnlocked(bool unlocked)
    {
        if (!IsSpawned) { _pendingUnlock = unlocked; return; }
        if (!IsServer || _unlocked.Value == unlocked) return;
        _unlocked.Value = unlocked;
        PersistState();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void HireServerRpc()
    {
        var wallet = GlobalHostVariables.Instance;
        if (!_unlocked.Value || Hired || _guard != null || wallet == null ||
            _guardPrice < 0 || wallet.money.Value < _guardPrice) return;

        if (!TrySpawn(false))
        {
            NotifyClientRpc(false);
            return;
        }
        if (!wallet.SubtractMoney(_guardPrice))
        {
            _guard.NetworkObject.Despawn();
            _guard = null;
            return;
        }
        _guardPurchased.Value = true;
        PersistState();
        NotifyClientRpc(true);
    }

    [ClientRpc]
    private void NotifyClientRpc(bool success)
    {
        UIController.Instance?.ShowPurchaseNotification(success
            ? Loc.T("Guard hired. On the way from the checkpoint gate.")
            : Loc.T("Guard route blocked. No coupons spent."));
    }

    public void Assign(Duty duty) => AssignServerRpc(duty, _guardId.Value);

    private bool CanManage(ulong guardId) => _unlocked.Value && Hired && Arrived &&
        _guard != null && _guard.IsAlive && _guard.NetworkObjectId == guardId;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void AssignServerRpc(Duty duty, ulong guardId)
    {
        if (!CanManage(guardId) || Assignment == duty) return;
        if (!IsTrained(Equipment, duty))
        {
            int price = TrainingPrice(duty);
            if (price <= 0 || GlobalHostVariables.Instance == null ||
                !GlobalHostVariables.Instance.SubtractMoney(price)) return;
            _gear.Value |= TrainingFor(duty);
        }
        _duty.Value = duty;
        PersistState();
    }

    public void BuyUpgrade(Gear item) => UpgradeServerRpc(item, _guardId.Value);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void UpgradeServerRpc(Gear item, ulong guardId)
    {
        if (!CanManage(guardId) || (Equipment & item) != 0) return;
        int price = item == Gear.Rifle ? _riflePrice : item == Gear.Armor ? _armorPrice : 0;
        if (price <= 0 || GlobalHostVariables.Instance == null ||
            !GlobalHostVariables.Instance.SubtractMoney(price)) return;

        _gear.Value |= item;
        PersistState();
    }

    public void NotifyGuardArrived(SoldierMutantResponder soldier)
    {
        if (!IsServer || soldier != _guard || !Hired || Arrived) return;
        _guardArrived.Value = true;
        PersistState();
    }

    public void NotifyGuardDied(SoldierMutantResponder soldier)
    {
        if (!IsServer || soldier != _guard) return;
        // The corpse owns its own cleanup. A replacement can deploy before it is collected.
        _guard = null;
        _guardPurchased.Value = false;
        _guardArrived.Value = false;
        _duty.Value = Duty.Security;
        _gear.Value = Gear.None;
        PersistState();
    }

    private bool TrySpawn(bool atPost)
    {
        if (_guardPrefab == null || !_guardPrefab.TryGetComponent(out NavMeshAgent agent) ||
            !_guardPrefab.TryGetComponent<NetworkObject>(out _) ||
            !_guardPrefab.TryGetComponent<SoldierMutantResponder>(out _)) return false;

        Transform anchor = _guardSpawnPoint != null ? _guardSpawnPoint : transform;
        var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
        if (!NavMesh.SamplePosition(anchor.position, out var post, 2f, filter)) return false;
        Quaternion facing = Quaternion.Euler(0, anchor.eulerAngles.y, 0);
        Vector3 start = post.position;
        Vector3? via = null;
        GateStartShiftController passage = null;
        Vector3 exit = default;
        if (!atPost)
        {
            var gate = FindAnyObjectByType<CheckpointGateController>();
            if (gate == null || !NavMesh.SamplePosition(gate.transform.position + _entranceOffset,
                    out var entrance, 2f, filter)) return false;
            start = entrance.position;
            var path = new NavMeshPath();
            bool Reachable(Vector3 a, Vector3 b) => NavMesh.CalculatePath(a, b, filter, path)
                && path.status == NavMeshPathStatus.PathComplete;
            if (_throughShiftGate)
            {
                // The gate divides two separate baked surfaces. Check both walks before charging.
                passage = FindAnyObjectByType<GateStartShiftController>();
                if (passage == null) return false;
                var gateFrame = passage.transform;
                Vector3 center = gateFrame.position - gateFrame.forward;
                Vector3 side = gateFrame.right * 1.55f;
                if (!NavMesh.SamplePosition(center + side, out var outside, 0.6f, filter) ||
                    !NavMesh.SamplePosition(center - side, out var inside, 0.6f, filter) ||
                    !Reachable(start, outside.position) || !Reachable(inside.position, post.position))
                    return false;
                via = outside.position;
                exit = inside.position;
            }
            else if (!Reachable(start, post.position))
            {
                if (_approachOffset == Vector3.zero ||
                    !NavMesh.SamplePosition(gate.transform.position + _approachOffset, out var approach, 2f, filter)
                    || !Reachable(start, approach.position) || !Reachable(approach.position, post.position))
                    return false;
                via = approach.position;
            }
        }

        var rotation = atPost ? facing : Quaternion.LookRotation(Vector3.ProjectOnPlane(
            (via ?? post.position) - start, Vector3.up));
        var instance = Instantiate(_guardPrefab, start, rotation);
        _guard = instance.GetComponent<SoldierMutantResponder>();
        _guard.AssignPurchasePoint(this, post.position, facing, via, !atPost, passage, exit);
        _guard.NetworkObject.Spawn(destroyWithScene: true);
        _guardId.Value = _guard.NetworkObjectId;
        return true;
    }

    internal static bool TryGetShiftPassage(out Vector3 yard, out Vector3 perimeter, out GateStartShiftController gate)
    {
        yard = perimeter = default;
        gate = FindAnyObjectByType<GateStartShiftController>();
        if (gate == null) return false;
        var frame = gate.transform;
        var center = frame.position - frame.forward;
        yard = center + frame.right * 1.55f;
        perimeter = center - frame.right * 1.55f;
        return true;
    }

    internal bool TryGetWorkPassage(out Vector3 start, out Vector3 end,
        out GateStartShiftController gate, out Vector3? via)
    {
        start = end = default;
        gate = null;
        via = null;
        if (_throughShiftGate)
            return TryGetShiftPassage(out end, out start, out gate);
        if (_approachOffset == Vector3.zero) return false;
        var entrance = FindAnyObjectByType<CheckpointGateController>();
        if (entrance == null) return false;
        // Gap between the last barricade and the bus shelter on the outer patrol lane.
        var origin = entrance.transform.position;
        start = origin + new Vector3(8.97f, 0.38f, 8.41f);
        end = origin + new Vector3(9.45f, 0.29f, 4.25f);
        via = origin + _approachOffset;
        return true;
    }

    private void PersistState()
    {
        if (!string.IsNullOrEmpty(_guardPointId))
            SaveDataManager.Instance?.SaveGuardPurchasePointState(_guardPointId, Hired, Arrived,
                _unlocked.Value, (int)Equipment, (int)Assignment);
    }

    private void RefreshVisualState()
    {
        bool showPost = _unlocked.Value && !_guardArrived.Value;
        bool showPendingArrival = showPost && _guardPurchased.Value;

        if (_guardPurchasePost != null)
            _guardPurchasePost.SetActive(showPost);

        if (_guardSign != null)
            _guardSign.SetActive(_unlocked.Value);

        if (_unlocked.Value && _placeholderGuard != null && _placeholderGuard.activeSelf)
            _placeholderGuard.SetActive(false);

        if (_postRenderer != null && _pendingArrivalMaterial != null)
            _postRenderer.sharedMaterial = showPendingArrival ? _pendingArrivalMaterial : _defaultPostMaterial;
    }
}
