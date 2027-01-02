using GoodCopBadCop.Effects;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Networked player health component.
/// The server is the sole writer of <see cref="_networkHealth"/>; all clients receive
/// the updated value via <see cref="NetworkVariable{T}"/> replication and fire the
/// local <see cref="OnHealthChanged"/> / <see cref="OnDeath"/> events so UI stays in sync.
/// </summary>
public class PlayerHealth : NetworkBehaviour
{

    // Configuration

    private const float DefaultMaxHealth = 100f;

    public float MaxHealth => DefaultMaxHealth;

    private readonly NetworkVariable<double> _coffeeUntil = new();
    public bool HasCoffee => IsSpawned && !IsDead && _coffeeUntil.Value > NetworkManager.ServerTime.Time;

    internal void DrinkCoffeeServer()
    {
        if (IsServer && !IsDead) _coffeeUntil.Value = NetworkManager.ServerTime.Time + 60d;
    }

    [Header("Hit Effects")]
    [Tooltip("Particle prefab (e.g. blood spray) instantiated on all clients at the point of " +
             "impact whenever this player takes damage — mirrors MutantEnemy/SuspectCharacter's " +
             "hit-particle behaviour. Plays whether the hit kills the player or not. Optional.")]
    [SerializeField] private GameObject _hitParticlePrefab;

    [Tooltip("Random hurt/pain sound played on all clients (at the hit point) whenever this " +
             "player takes damage. Optional.")]
    [SerializeField] private AudioClip[] _hurtSounds;


    // Events

    /// <summary>Fired on every client whenever health changes.</summary>
    public UnityAction OnHealthChanged;

    /// <summary>Fired on every client when health reaches zero for the first time.</summary>
    public UnityAction OnDeath;

    /// <summary>Fired on every client when health is reset and the player is no longer dead.</summary>
    public UnityAction OnRespawn;


    // Networked State

    /// <summary>
    /// Health and the effect key that caused its latest change, replicated as ONE value.
    /// They used to be two NetworkVariables; clients deserialized health first and fired
    /// OnHealthChanged while the key was still stale, so a hit after a heal/reset replayed
    /// the green Heal preset. Keeping them together makes the pair atomic on every client.
    /// </summary>
    private struct HealthState : INetworkSerializable, System.IEquatable<HealthState>
    {
        public float Health;
        public FixedString64Bytes EffectKey;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Health);
            serializer.SerializeValue(ref EffectKey);
        }

        public bool Equals(HealthState other) => Health.Equals(other.Health) && EffectKey.Equals(other.EffectKey);
        public override bool Equals(object obj) => obj is HealthState other && Equals(other);
        public override int GetHashCode() => System.HashCode.Combine(Health, EffectKey);
    }

    private readonly NetworkVariable<HealthState> _networkHealth = new NetworkVariable<HealthState>(
        new HealthState { Health = DefaultMaxHealth, EffectKey = EffectKeys.DefaultPlayerDamage },
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _networkIsDead = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// True when this player object was spawned already dead because its owner died earlier
    /// today, left the session and rejoined. Such an object never fires <see cref="OnDeath"/>
    /// (no ragdoll, corpse, item drop or death analytics) and has no visible body; see
    /// <see cref="PlayerInstance"/> for the bodiless presentation and the spectate hand-off.
    /// </summary>
    private readonly NetworkVariable<bool> _networkSpawnedDead = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);


    // Local accessors

    /// <summary>Current health, readable on all clients.</summary>
    public float Health => _networkHealth.Value.Health;

    /// <summary>Whether this player is dead, readable on all clients.</summary>
    public bool IsDead => _networkIsDead.Value;

    /// <summary>Whether this player object was spawned dead for a rejoining dead player. Readable on all clients.</summary>
    public bool SpawnedDead => _networkSpawnedDead.Value;

    /// <summary>The gameplay effect key associated with the latest health mutation.</summary>
    public string LastHealthEffectKey => _networkHealth.Value.EffectKey.ToString();

    /// <summary>When true, all incoming damage is ignored. Server-side only.</summary>
    public bool IsInvincible { get; set; }

    private PlayerInstance _playerInstance;


    // Lifecycle

    private void Awake()
    {
        _playerInstance = GetComponent<PlayerInstance>();

        // Shared blood for gore hits (gore pieces have no character to supply their own).
        if (_hitParticlePrefab != null && CombatHitUtility.SharedBloodHitPrefab == null)
            CombatHitUtility.SharedBloodHitPrefab = _hitParticlePrefab;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Applied before subscribing so no value change is observed: OnDeath never fires, and
        // the dead state reaches every client as part of the initial spawn sync.
        if (IsServer && _spawnDeadPending)
        {
            _spawnDeadPending = false;
            _networkIsDead.Value = true;
            _networkSpawnedDead.Value = true;
        }

        _networkHealth.OnValueChanged += HandleHealthChanged;
        _networkIsDead.OnValueChanged += HandleDeadChanged;

        // Sync initial state immediately on late-joining clients.
        OnHealthChanged?.Invoke();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();

        _networkHealth.OnValueChanged -= HandleHealthChanged;
        _networkIsDead.OnValueChanged -= HandleDeadChanged;
    }


    // Public API

    /// <summary>
    /// Reduces health by the given amount.
    /// Can be called from any client - routes through a ServerRpc when not on the server.
    /// </summary>
    public void TakeDamage(float damage, string effectKey)
    {
        TakeDamage(damage, effectKey, transform.position);
    }

    /// <summary>
    /// Reduces health by the given amount, spawning the hit particle/sound at
    /// <paramref name="hitPoint"/> (e.g. the exact spot a shovel swing or gunshot connected)
    /// instead of the player's own position.
    /// Can be called from any client - routes through a ServerRpc when not on the server.
    /// </summary>
    public void TakeDamage(float damage, string effectKey, Vector3 hitPoint)
    {
        if (IsServer)
            ApplyDamageServer(damage, effectKey, hitPoint);
        else
            TakeDamageServerRpc(damage, effectKey, hitPoint);
    }

    /// <summary>
    /// SERVER ONLY. Cosmetic blood spray on this player's dead body when a weapon strikes it — the
    /// same hit particle a living player bleeds, minus the hurt sound. No damage, no state change.
    /// No-op while alive or once the corpse has been burned away.
    /// </summary>
    public void PlayCorpseHitEffect(Vector3 hitPoint)
    {
        if (!IsServer || !_networkIsDead.Value)
            return;

        CorpseResurrectionController corpse = GetComponent<CorpseResurrectionController>();
        if (corpse != null && corpse.IsBurnedAway)
            return;

        SpawnHitEffectClientRpc(hitPoint, false);
    }

    /// <summary>Restores health by the given amount. Has no effect while the player is dead.</summary>
    public void Heal(float healAmount)
    {
        Heal(healAmount, EffectKeys.PlayerHeal);
    }

    public void Heal(float healAmount, string effectKey)
    {
        if (IsServer)
            ApplyHealServer(healAmount, effectKey);
        else
            HealServerRpc(healAmount, effectKey);
    }

    /// <summary>Resets health to max and clears the dead state.</summary>
    public void ResetHealth()
    {
        if (IsServer)
            ApplyResetServer();
        else
            ResetHealthServerRpc();
    }

    /// <summary>
    /// SERVER ONLY, and only BEFORE this object is spawned. Marks the player to spawn already dead
    /// so every peer receives the dead state as its initial value. Because no value change is
    /// observed, <see cref="OnDeath"/> never fires for this object.
    /// </summary>
    public void PrepareToSpawnDeadServer()
    {
        if (IsSpawned)
        {
            Debug.LogError("[PlayerHealth] PrepareToSpawnDeadServer must be called before the player object is spawned.");
            return;
        }

        _spawnDeadPending = true;
    }

    private bool _spawnDeadPending;


    // ServerRpcs

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeDamageServerRpc(float damage, FixedString64Bytes effectKey, Vector3 hitPoint)
    {
        ApplyDamageServer(damage, effectKey.ToString(), hitPoint);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void HealServerRpc(float healAmount, FixedString64Bytes effectKey)
    {
        ApplyHealServer(healAmount, effectKey.ToString());
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ResetHealthServerRpc()
    {
        ApplyResetServer();
    }


    // Server-only logic

    private void ApplyDamageServer(float damage, string effectKey, Vector3 hitPoint)
    {
        if (_networkIsDead.Value)
            return;

        if (IsInvincible || DebugGodMode.Enabled)
            return;

        // Players locked into (or otherwise participating in) a scripted dialogue must be
        // fully immune to damage from every source (mutants, radiation, fire, etc.) — this
        // is a server-authoritative backstop in addition to the mutant-side targeting/hit
        // checks in MutantEnemy and MutantAttackHitbox.
        // Same immunity applies while the end-of-shift report is on screen (IsProtectedFromHarm).
        if (_playerInstance != null && _playerInstance.IsProtectedFromHarm)
            return;

        if (HasCoffee && effectKey != EffectKeys.PlayerDeath) damage *= .8f;
        SetHealthServer(Health - damage, ToNetworkEffectKey(effectKey, EffectKeys.DefaultPlayerDamage));

        // Blood/impact feedback plays on every real hit, whether or not it's the killing blow —
        // mirrors MutantEnemy.TakeDamage / SuspectCharacter.TakeDamage.
        // Radiation is internal poisoning (and ticks every frame), so it never bleeds or plays hurt SFX.
        if (effectKey != EffectKeys.RadiationTickDamage)
            SpawnHitEffectClientRpc(hitPoint, true);

        if (Health <= 0f)
            _networkIsDead.Value = true;
    }

    private void ApplyHealServer(float healAmount, string effectKey)
    {
        if (_networkIsDead.Value)
            return;

        SetHealthServer(Health + healAmount, ToNetworkEffectKey(effectKey, EffectKeys.PlayerHeal));
    }

    private void ApplyResetServer()
    {
        _coffeeUntil.Value = 0;
        _networkIsDead.Value = false;
        SetHealthServer(DefaultMaxHealth, EffectKeys.PlayerHeal);
    }

    /// <summary>Writes health and its cause together so clients never see one without the other.</summary>
    private void SetHealthServer(float health, FixedString64Bytes effectKey)
    {
        _networkHealth.Value = new HealthState
        {
            Health = UnityEngine.Mathf.Clamp(health, 0f, DefaultMaxHealth),
            EffectKey = effectKey
        };
    }

    private static FixedString64Bytes ToNetworkEffectKey(string effectKey, string fallback)
    {
        string safeKey = string.IsNullOrWhiteSpace(effectKey) ? fallback : effectKey;
        return safeKey.Length > 63 ? safeKey.Substring(0, 63) : safeKey;
    }


    // Effects

    /// <summary>
    /// Spawns the hit particle (e.g. blood spray) and plays a random hurt sound at
    /// <paramref name="hitPoint"/> on all clients. Fires on every damage-dealing hit regardless
    /// of whether the player survives it — mirrors MutantEnemy/SuspectCharacter's hit feedback.
    /// </summary>
    [ClientRpc]
    private void SpawnHitEffectClientRpc(Vector3 hitPoint, bool playHurtSound)
    {
        if (_hitParticlePrefab != null)
        {
            GameObject fx = Instantiate(_hitParticlePrefab, hitPoint, Quaternion.identity);
            if (fx.GetComponentInChildren<AutoDestroy>() == null)
                fx.AddComponent<AutoDestroy>();
        }

        if (playHurtSound && _hurtSounds != null && _hurtSounds.Length > 0)
        {
            AudioClip clip = _hurtSounds[UnityEngine.Random.Range(0, _hurtSounds.Length)];
            if (clip != null)
                SFXController.Instance?.PlayAtPosition(clip, hitPoint);
        }
    }


    // NetworkVariable callbacks

    private void HandleHealthChanged(HealthState previousValue, HealthState newValue)
    {
        OnHealthChanged?.Invoke();
    }

    private void HandleDeadChanged(bool previousValue, bool newValue)
    {
        if (newValue)
        {
            OnHealthChanged?.Invoke();
            OnDeath?.Invoke();

            // Analytics: track player deaths — which day, and to what/whom (the effect key
            // that dealt the killing blow, e.g. "MutantMeleeDamage", "RadiationTickDamage").
            // Guarded by IsOwner so each death is only reported once, by the player who died,
            // rather than by every remote client that also observes this NetworkVariable.
            if (IsOwner)
            {
                int day = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : -1;
                string killer = LastHealthEffectKey;

                GameAnalyticsSDK.GameAnalytics.NewDesignEvent($"Player:Death:{day}:{killer}");
                GameAnalyticsSDK.GameAnalytics.NewProgressionEvent(
                    GameAnalyticsSDK.GAProgressionStatus.Fail,
                    $"Day{day}",
                    killer);
            }
        }
        else if (previousValue && !newValue)
        {
            OnHealthChanged?.Invoke();
            OnRespawn?.Invoke();
        }
    }
}
