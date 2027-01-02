using System.Collections;
using Unity.Netcode;
using UnityEngine;

public class CoffeeMug : PickableObject, IAmmoProvider
{
    private const int MaxSips = 5;
    private readonly NetworkVariable<int> _sipsRemaining = new(MaxSips);
    public bool IsEmpty => _sipsRemaining.Value <= 0;

    // IAmmoProvider: shows sips left in the HUD ammo counter / inventory slot.
    public float CurrentAmmo => _sipsRemaining.Value;
    public float MaxAmmo => MaxSips;
    public event System.Action OnAmmoChanged;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _sipsRemaining.OnValueChanged += OnSipsRemainingChanged;
        ApplyLiquidState();
    }

    public override void OnNetworkDespawn()
    {
        _sipsRemaining.OnValueChanged -= OnSipsRemainingChanged;
        base.OnNetworkDespawn();
    }

    private void OnSipsRemainingChanged(int previous, int current)
    {
        ApplyLiquidState();
        OnAmmoChanged?.Invoke();
    }

    private void ApplyLiquidState()
    {
        Transform surface = transform.Find("Coffee Surface");
        if (!surface) return;
        surface.gameObject.SetActive(!IsEmpty);
        surface.localPosition = Vector3.down * (.0039f * (MaxSips - _sipsRemaining.Value));
    }

    protected override void CaptureMutableSaveData(PickableObjectSaveData data)
    {
        data.HasResourceAmount = true;
        data.ResourceAmount = _sipsRemaining.Value;
    }

    protected override void RestoreMutableSaveData(PickableObjectSaveData data)
    {
        if (data.HasResourceAmount)
            _sipsRemaining.Value = Mathf.Clamp(Mathf.RoundToInt(data.ResourceAmount), 0, MaxSips);
    }

    [SerializeField] private AudioClip _drinkSound;
    private const float Duration = 2.5f;
    private Coroutine _sipCoroutine;
    private float _started;
    public float SipPhase => _sipCoroutine == null ? 0f : Mathf.Clamp01((Time.time - _started) / Duration);

    public override string GetHeldUseVerb() => IsEmpty ? null : Loc.N("Drink");

    public override void OnStartUse()
    {
        if (IsEmpty || isUsing || !IsHeld || playerPickupController == null) return;

        base.OnStartUse();
        _sipCoroutine = StartCoroutine(TakeSip());
    }

    /// <summary>
    /// A sip commits on click, like the pill bottle: releasing LMB (delivered as OnStopUse) must
    /// not cancel it. Real interruptions (unequip, stow, force-clear) go through <see cref="CancelSip"/>.
    /// </summary>
    public override void OnStopUse()
    {
        if (_sipCoroutine != null) return;

        base.OnStopUse();
    }

    public override void OnUnequip(PlayerPickupController player)
    {
        CancelSip();
        base.OnUnequip(player);
    }

    public override void ForceClearUseState()
    {
        base.ForceClearUseState();
        CancelSip();
    }

    private IEnumerator TakeSip()
    {
        _started = Time.time;
        SetDrinkPose(true);
        yield return new WaitForSeconds(.76f);
        if (_drinkSound != null && SFXController.Instance != null)
            SFXController.Instance.Play(_drinkSound, .65f);

        yield return new WaitForSeconds(Duration - .76f);
        SetDrinkPose(false);

        isUsing = false;
        _sipCoroutine = null;
        if (playerPickupController && playerPickupController.HeldObject == this)
            DrinkServerRpc();
    }

    /// <summary>Aborts an in-progress sip and restores the arm mask, anim bool and near clip plane.</summary>
    private void CancelSip()
    {
        if (_sipCoroutine == null) return;

        StopCoroutine(_sipCoroutine);
        _sipCoroutine = null;
        isUsing = false;
        SetDrinkPose(false);
    }

    private void SetDrinkPose(bool drinking)
    {
        if (playerPickupController == null) return;

        PlayerAnimationController anim = playerPickupController.PlayerAnimationController;
        if (anim != null)
        {
            if (drinking) anim.EnableHoldObjectTwoArmsMask();
            anim.SetAnimBool("DrinkingVodka", drinking);
            if (!drinking) anim.EnableRightArmMask();
        }

        // Keeps the mug from clipping through the camera when it reaches the mouth.
        PlayerCameraController cameraController = playerPickupController.GetComponent<PlayerCameraController>();
        if (cameraController != null) cameraController.SetNearClipPlaneTightened(drinking);
    }

    [Rpc(SendTo.Server)]
    private void DrinkServerRpc(RpcParams rpcParams = default)
    {
        ulong id = rpcParams.Receive.SenderClientId;
        if (!IsSpawned || !IsHeld || OwnerClientId != id || !gameObject.activeInHierarchy ||
            !NetworkManager.ConnectedClients.TryGetValue(id, out var client) || !client.PlayerObject ||
            !client.PlayerObject.TryGetComponent(out PlayerHealth health) || health.IsDead) return;

        if (IsEmpty) return;
        _sipsRemaining.Value--;
        health.DrinkCoffeeServer();
    }
}
