using System.Collections;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A one-use key item that unlocks a matching <see cref="LockController"/>.
///
/// Setup (scene-placed key):
///  1. Set <see cref="_lockId"/> to the exact same value as the target
///     <see cref="LockController._lockId"/> (or use the padlock inspector's "Add Matching Key").
///  2. Assign the key's <see cref="PickableItemData"/> asset to the <c>itemData</c>
///     field (inherited from <see cref="PickableObject"/>).
///
/// Runtime-spawned keys get their ID (and optional "must be used" lock) from
/// <see cref="ConfigureServer"/>, called before Spawn so the values arrive with the spawn.
/// </summary>
public class KeyController : PickableObject
{
    [Tooltip("Must match the Lock ID on the target LockController.")]
    [SerializeField] private string _lockId;

    // Replicated overrides for runtime-spawned keys (see ConfigureServer).
    private readonly NetworkVariable<FixedString64Bytes> _runtimeLockId = new(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _mustBeUsed = new(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>The <see cref="LockController"/> ID this key opens. Empty = generic key (matched by item data only).</summary>
    public string LockId
    {
        get
        {
            string runtime = _runtimeLockId.Value.ToString();
            return string.IsNullOrEmpty(runtime) ? _lockId : runtime;
        }
    }

    /// <summary>
    /// A required key cannot be thrown or placed. The station key can travel in a
    /// hotbar slot while the officer uses other equipment on the way to the tower.
    /// </summary>
    public bool MustBeUsed => _mustBeUsed.Value;

    public override bool CanBeThrownByPlayer => !MustBeUsed && base.CanBeThrownByPlayer;
    public override bool CanBeStowedByPlayer => MustBeUsed
        ? LockId == GoodCopBadCop.Broadcast.RadioStudio.GateLockId
        : base.CanBeStowedByPlayer;
    public override bool CanBePlacedByPlayer => !MustBeUsed && base.CanBePlacedByPlayer;

    /// <summary>
    /// Server-only. Sets the Lock ID and "must be used" lock. Call it from the pre-spawn hook of
    /// <see cref="PickableObjectRegistry.SpawnRuntimeItemServer"/> so clients receive the values
    /// in the spawn message, before any pickup RPC.
    /// </summary>
    public void ConfigureServer(string lockId, bool mustBeUsed)
    {
        var netManager = NetworkManager.Singleton;
        if (netManager == null || !netManager.IsServer) return;

        _runtimeLockId.Value = new FixedString64Bytes(lockId ?? string.Empty);
        _mustBeUsed.Value = mustBeUsed;
    }

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Server only: if the matching lock was already unlocked in a previous session,
        // this key was already consumed — despawn it silently next frame.
        string lockId = LockId;
        if (IsServer && !string.IsNullOrEmpty(lockId) && SaveDataManager.Instance != null)
        {
            if (SaveDataManager.Instance.IsLockUnlocked(lockId))
                StartCoroutine(DespawnNextFrameCoroutine());
        }
    }

    public override void OnNetworkDespawn()
    {
        // The server consumes the key at the lock. Release the matching local
        // hand and slot before PickableObject tears down the network item.
        if (NetworkManager != null && !NetworkManager.ShutdownInProgress &&
            LockId == GoodCopBadCop.Broadcast.RadioStudio.GateLockId)
        {
            var player = PlayerInstance.Instance;
            var pickup = player ? player.PlayerPickupController : null;
            if (pickup && pickup.HeldObject == this)
                pickup.ReleaseHeldObjectLocallyForServerDrop();
        }
        base.OnNetworkDespawn();
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    /// <summary>Waits one frame so the NetworkObject is fully spawned before despawning.</summary>
    private IEnumerator DespawnNextFrameCoroutine()
    {
        yield return null;
        NetworkHelper.Despawn(NetworkObject);
    }
}
