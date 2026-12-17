using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Cycles the flashlight through three states on each use: Off → Regular → UV → Off.
/// </summary>
public class Flashlight : PickableObject
{
    /// <summary>
    /// True while any Flashlight instance's replicated light state currently reports UV mode
    /// active. Updated on every peer (server and clients) whenever any Flashlight's state
    /// changes, since the underlying NetworkVariable is replicated. Used by tutorial gating
    /// (e.g. Day 2's "switch to UV mode" step) to detect the initial state without needing to
    /// wait for a fresh transition.
    /// </summary>
    public static bool AnyFlashlightInUVMode { get; private set; }

    /// <summary>
    /// Fired on every peer (server and clients) whenever any Flashlight's light state
    /// transitions into UV mode (state 2). Used by tutorial gating.
    /// </summary>
    public static event System.Action OnAnyFlashlightSwitchedToUV;

    [SerializeField] GameObject flashlightLight;
    [SerializeField] GameObject uvLight;
    [SerializeField] AudioClip flashlightOnClip;
    [SerializeField] AudioClip flashlightOffClip;
    [SerializeField] private AudioSource audioSource;

    private InternalBattery internalBattery;

    private Light _flashlightLightComp;
    private Light _uvLightComp;
    private float _baseFlashlightIntensity;
    private float _baseUVIntensity;

    private float _flickerTimer;
    private const float FLICKER_THRESHOLD = 0.25f; // Battery level where flickering starts
    private const float MIN_DIM_THRESHOLD = 0.5f;   // Battery level where dimming starts to be noticeable

    // 0 = Off, 1 = Regular, 2 = UV
    private NetworkVariable<int> _lightState = new NetworkVariable<int>(0);

    [SerializeField] private MeshRenderer _meshRenderer;
    [SerializeField] Material offMaterial;
    [SerializeField] Material onMaterial;
    [SerializeField] Material uvMaterial;

    protected override void CaptureMutableSaveData(PickableObjectSaveData data)
    {
        data.SecondaryState = _lightState.Value;
    }

    protected override void RestoreMutableSaveData(PickableObjectSaveData data)
    {
        _lightState.Value = Mathf.Clamp(data.SecondaryState, 0, 2);
    }


    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _lightState.OnValueChanged += OnLightStateChanged;

        // Sync state for late-joining clients.
        ApplyLightState(_lightState.Value);
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _lightState.OnValueChanged -= OnLightStateChanged;
    }

    void Start()
    {
        internalBattery = GetComponent<InternalBattery>();
        internalBattery.OnBatteryDrained += TurnOffServerRpc;

        if (flashlightLight != null)
        {
            _flashlightLightComp = flashlightLight.GetComponent<Light>();
            if (_flashlightLightComp != null) _baseFlashlightIntensity = _flashlightLightComp.intensity;
        }

        if (uvLight != null)
        {
            _uvLightComp = uvLight.GetComponent<Light>();
            if (_uvLightComp != null) _baseUVIntensity = _uvLightComp.intensity;
        }
    }

    void Update()
    {
        if (_lightState.Value != 0 && IsOwner && internalBattery != null)
        {
            internalBattery.DrainBattery();
        }

        UpdateLightVisuals();
        UpdateBeamInFaceReaction();
    }

    // -------------------------------------------------------------------------
    // Suspect reaction: beam in face
    // -------------------------------------------------------------------------

    private const float BeamCheckInterval = 0.25f;
    private const float BeamLeaveResetSeconds = 2f;
    private const float BeamMaxDistance = 6f;
    /// <summary>Hit height above the suspect's feet that counts as upper body / head.</summary>
    private const float BeamUpperBodyHeight = 1.1f;

    private float _beamCheckTimer;
    private float _nextBeamSample;
    private SuspectCharacter _beamTarget;
    private float _beamLastOnTargetTime = -999f;

    /// <summary>
    /// Local player only: while this flashlight is on and in the local player's hand, throttled-raycasts
    /// the look ray and reports <see cref="SuspectStimulus.FlashlightInFace"/> /
    /// <see cref="SuspectStimulus.UVLightInFace"/> when the beam enters a suspect's upper body. Reports
    /// again only after the beam has been off the suspect for <see cref="BeamLeaveResetSeconds"/>.
    /// </summary>
    private void UpdateBeamInFaceReaction()
    {
        int state = _lightState.Value;
        if (state == 0 || !IsOwner || !IsInLocalHand())
        {
            _beamTarget = null;
            return;
        }

        _beamCheckTimer -= Time.deltaTime;
        if (_beamCheckTimer > 0f) return;
        _beamCheckTimer = BeamCheckInterval;

        SuspectCharacter hitSuspect = FindSuspectInBeam();
        if (hitSuspect == null)
        {
            if (Time.time - _beamLastOnTargetTime >= BeamLeaveResetSeconds)
                _beamTarget = null;
            return;
        }

        _beamLastOnTargetTime = Time.time;
        if (hitSuspect == _beamTarget)
        {
            if (Time.time >= _nextBeamSample && SuspectReactionController.UsesPrototype(hitSuspect))
            {
                _nextBeamSample = Time.time + 0.5f;
                if (hitSuspect.TryGetComponent<SuspectReactionController>(out var reactions) && reactions.IsSpawned)
                    reactions.BeamSampleRpc();
            }
            return;
        }
        _nextBeamSample = Time.time + 0.5f;

        _beamTarget = hitSuspect;
        SuspectReactionController.Report(hitSuspect,
            state == 2 ? SuspectStimulus.UVLightInFace : SuspectStimulus.FlashlightInFace);
    }

    private bool IsInLocalHand()
    {
        PlayerInstance local = PlayerInstance.Instance;
        return local != null
            && local.PlayerPickupController != null
            && local.PlayerPickupController.HeldObject == this;
    }

    /// <summary>
    /// Same approach as <c>Thermometer.FindSuspectAlongLookRay</c>: casts through everything (booth glass,
    /// shutters' frame, ...) and returns the closest suspect whose hit point is at upper-body height.
    /// The server additionally gates on the suspect being at the booth.
    /// </summary>
    private static SuspectCharacter FindSuspectInBeam()
    {
        Camera cam = Camera.main;
        if (cam == null) return null;

        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        RaycastHit[] hits = Physics.RaycastAll(ray, BeamMaxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (hits.Length == 0) return null;

        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            SuspectCharacter suspect = hit.collider.GetComponentInParent<SuspectCharacter>();
            if (suspect == null) continue;
            return hit.point.y - suspect.transform.position.y >= BeamUpperBodyHeight ? suspect : null;
        }

        return null;
    }

    private void UpdateLightVisuals()
    {
        if (internalBattery == null) return;

        float batteryLevel = internalBattery.GetBatteryPercentage();
        int state = _lightState.Value;

        if (state == 0) return;

        Light targetLight = (state == 1) ? _flashlightLightComp : _uvLightComp;
        float baseIntensity = (state == 1) ? _baseFlashlightIntensity : _baseUVIntensity;

        if (targetLight == null) return;

        // Calculate dimming
        // We start dimming when battery is below MIN_DIM_THRESHOLD
        float dimFactor = 1f;
        if (batteryLevel < MIN_DIM_THRESHOLD)
        {
            dimFactor = Mathf.Lerp(0.1f, 1f, batteryLevel / MIN_DIM_THRESHOLD);
        }

        float currentIntensity = baseIntensity * dimFactor;

        // Calculate flickering
        if (batteryLevel < FLICKER_THRESHOLD)
        {
            // The lower the battery, the more aggressive the flicker
            float flickerChance = Mathf.Lerp(0.8f, 0.1f, batteryLevel / FLICKER_THRESHOLD);
            _flickerTimer -= Time.deltaTime;

            if (_flickerTimer <= 0)
            {
                // Randomly drop intensity to near zero or keep it
                bool isOn = UnityEngine.Random.value > (1f - flickerChance);
                targetLight.intensity = isOn ? currentIntensity : currentIntensity * UnityEngine.Random.Range(0f, 0.3f);
                _flickerTimer = UnityEngine.Random.Range(0.02f, 0.15f);
            }
        }
        else
        {
            targetLight.intensity = currentIntensity;
        }
    }

    /// <summary>Applies the given light state to GameObjects and the emissive mesh material.</summary>
    private void ApplyLightState(int state)
    {
        flashlightLight.SetActive(state == 1);
        uvLight.SetActive(state == 2);

        Material[] materials = _meshRenderer.materials;
        if (state == 1)
        {
            materials[1] = onMaterial;
        }
        else if (state == 2)
        {
            materials[1] = uvMaterial != null ? uvMaterial : onMaterial;
        }
        else
        {
            materials[1] = offMaterial;
        }
        _meshRenderer.materials = materials;
    }

    /// <summary>Reacts to _lightState changes on all clients, driving lights and audio.</summary>
    private void OnLightStateChanged(int previous, int current)
    {
        bool turningOn  = previous == 0 && current != 0;
        bool turningOff = current == 0;

        if (turningOn)
            audioSource.PlayOneShot(flashlightOnClip);
        else if (turningOff)
            audioSource.PlayOneShot(flashlightOffClip);

        ApplyLightState(current);

        if (current == 2)
        {
            AnyFlashlightInUVMode = true;
            OnAnyFlashlightSwitchedToUV?.Invoke();
        }
        else if (previous == 2)
        {
            AnyFlashlightInUVMode = false;
        }
    }

    /// <summary>LMB cycles Off, Regular, UV, Off; does nothing with a dead battery.</summary>
    public override string GetHeldUseVerb()
    {
        if (internalBattery != null && internalBattery.IsBatteryEmpty()) return null;
        return _lightState.Value switch
        {
            0 => Loc.N("Turn on"),
            1 => Loc.N("Switch to UV"),
            _ => Loc.N("Turn off"),
        };
    }

    public override void OnStartUse()
    {
        base.OnStartUse();
        CycleFlashlightServerRpc();
    }

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) => Loc.N("Recharge");

    public override void InteractWithItem(PlayerInteractionController playerInteractionController, PickableObject item)
    {
        base.InteractWithItem(playerInteractionController, item);

        if (item.GetComponent<Battery>() != null)
        {
            if (internalBattery.GetBatteryLevel() < 1)
            {
                internalBattery.Recharge(1);
                playerInteractionController.pickupController.DestroyEquippedItem();
            }
            else
            {
                Debug.Log("Battery is already full");
            }
        }
    }

    [Rpc(SendTo.Server)]
    private void CycleFlashlightServerRpc()
    {
        if (internalBattery.IsBatteryEmpty())
        {
            return;
        }

        // Cycle: Off(0) → Regular(1) → UV(2) → Off(0)
        _lightState.Value = (_lightState.Value + 1) % 3;
    }

    [Rpc(SendTo.Server)]
    private void TurnOffServerRpc()
    {
        _lightState.Value = 0;
    }

    /// <summary>Sends a server RPC to turn the flashlight off. Safe to call from any client.</summary>
    public void TurnOff()
    {
        TurnOffServerRpc();
    }

    public override void OnStowed() => TurnOff();

    /// <summary>
    /// Disables lights directly on the local ghost clone so the placement preview
    /// never shows the flashlight as active, regardless of the real item's state.
    /// </summary>
    public override void OnSpawnedAsPlacementClone()
    {
        flashlightLight.SetActive(false);
        uvLight.SetActive(false);
    }

    /// <summary>Returns the current battery level from the internal battery component.</summary>
    public float GetBatteryLevel()
    {
        return internalBattery?.GetBatteryLevel() ?? 0f;
    }

    /// <summary>Returns true if the regular white light is currently active.</summary>
    public bool IsRegularLightOn() => _lightState.Value == 1;

    /// <summary>Returns true if the UV light is currently active.</summary>
    public bool IsUVLightOn() => _lightState.Value == 2;
}
