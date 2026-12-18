using System;
using System.Collections;
using DG.Tweening;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;

public class SwitchButton : Interactable
{
    [SerializeField] private AudioSource buttonPressSound;

    [Tooltip("Played whenever the button transitions into its ready/blinking state. Drives " +
             "the blink cue explicitly from code so it never depends on the Animator's " +
             "'Button Flashing' state (and its animation event) actually being reached.")]
    [SerializeField] private AudioSource readyBlinkSound;
    [SerializeField] private Animator anim;
    [SerializeField] Transform ikTarget;
    [SerializeField] private CinemachineCamera _camera;
    public bool buttonReady = false;
    private bool powerOn = true;

    /// <summary>Raised on all clients the moment the switch is successfully pressed.</summary>
    public static event Action OnPressed;
    
    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!IsServer) return;

        ShiftManager.OnNextSuspectReadyForBell += HandleNextSuspectReady;
    }

    public override void OnNetworkDespawn()
    {
        ShiftManager.OnNextSuspectReadyForBell -= HandleNextSuspectReady;
    }

    // NOTE: The switch used to also auto-arm itself the instant ShiftManager.OnShiftReady
    // fired (i.e. as soon as the day/night transition finished), independent of whether the
    // player had actually clocked in yet at the Time Card Machine. That raced ahead of the
    // clock-in gate — the switch could show "ready" before the shift had even started. The
    // switch's only real job is summoning the next suspect once one is actually ready, which
    // is already correctly gated behind the player clocking in via
    // TimecardMachine.HandleClockIn -> ShiftManager.TryStartShift -> OpenWindowSequence ->
    // OnNextSuspectReadyForBell (handled below). No separate OnShiftReady hook is needed.

    /// <summary>
    /// Called server-side when the next suspect is ready to be summoned.
    /// Defers one frame so that any scripted auto-summon (e.g. Vlad on Day 1) that runs
    /// synchronously on the same event can clear the flag before the switch lights up.
    /// </summary>
    private void HandleNextSuspectReady()
    {
        StartCoroutine(SetReadyIfStillPending());
    }

    private IEnumerator SetReadyIfStillPending()
    {
        yield return null;
        if (ShiftManager.NextSuspectReadyForBell)
            SetReady(true);
    }

    public void PowerOff()
    {
        powerOn = false;

        // Route through SetReady (not a bare anim.SetBool) so buttonReady and the visual
        // never diverge, and the server rebroadcasts the false state to every client.
        SetReady(false);
    }

    public void PowerOn()
    {
        powerOn = true;

        // Server-authoritative recompute: always re-derive from the live game state
        // (ShiftManager.NextSuspectReadyForBell) and always rebroadcast via SetReady, rather
        // than only reacting when a locally-cached buttonReady already happened to be true.
        //
        // Previously this only called SetReady(true) conditionally, so a client whose local
        // buttonReady cache had gone stale (e.g. a dropped/missed SetReadyClientRpc, or the
        // deferred one-frame HandleNextSuspectReady->SetReadyIfStillPending coroutine getting
        // aborted mid-flight by the outage) would never be told to re-sync — the button kept
        // working (HandleButtonPressServer only ever checks the server's own buttonReady) but
        // stayed visually dark on that client forever. Unconditionally rebroadcasting here
        // closes that gap: every power-restore is now a hard resync point for every client.
        if (IsServer)
        {
            SetReady(ShiftManager.NextSuspectReadyForBell);
        }
        else
        {
            // Non-server clients won't receive a fresh SetReadyClientRpc just from PowerOn
            // firing locally, so re-apply the last known buttonReady state now — otherwise the
            // Animator's "Ready" bool (and the blink it drives) stays stuck at whatever it was
            // computed as while powerOn was false, until the next unrelated SetReady call.
            ApplyReady(buttonReady);
        }
    }

    protected override string DefaultInteractVerb => Loc.N("Press");

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);
        StartCoroutine(PressButtonSequence(player));
    }

    IEnumerator PressButtonSequence(PlayerInteractionController player)
    {
        player.playerMovementController.SetCanControl(false);
        player.playerMovementController.LookAtTarget(transform);

        // Snapshot the held item's right-arm state so it can be restored after the press —
        // otherwise a held tool (e.g. the mop) is left with its hand IK pointed at the button,
        // the right-arm rig at 0 and its hold mask cleared.
        PlayerAnimationController anim   = player.playerAnimationController;
        PlayerPickupController    pickup = player.pickupController;
        PickableObject heldAtStart       = pickup != null ? pickup.HeldObject : null;
        Transform savedRightArmIKTarget  = anim.RightArmIKTarget;

        player.playerAnimationController.RightArmIKTarget = ikTarget;
        player.playerMovementController.CameraTransform.DOMove(_camera.transform.position, .5f);
        player.playerMovementController.CameraTransform.DORotate(_camera.transform.rotation.eulerAngles, .5f);

        // Lean the body forward as the camera moves toward the switch.
        player.playerAnimationController.SetBodyLeanDirect(1f, 1f);

        yield return new WaitForSeconds(.5f);
        player.playerAnimationController.EnableRightArmMask();
        player.playerAnimationController.TurnRightArmRigOnAndOff(.2f, .5f);
        player.playerAnimationController.SetAnimTrigger("PressButton");

        // Route the game-state logic through the server so it is authoritative on all clients.
        if (IsServer)
        {
            HandleButtonPressServer();
            PlayButtonSoundClientRpc();
        }
        else
        {
            RequestButtonPressServerRpc();
            // Sound and animation are triggered server-side via HandleButtonPressServer →
            // PlayButtonSoundClientRpc so all clients hear it, including the pressing client.
        }

        yield return new WaitForSeconds(1);

        // Release the lean as the camera returns.
        player.playerAnimationController.SetBodyLeanDirect(0f);
        player.playerMovementController.ResetCameraPos(false, .25f);

        yield return new WaitForSeconds(.25f);

        RestoreHeldItemArmPose(anim, pickup, heldAtStart, savedRightArmIKTarget);
        player.playerMovementController.SetCanControl(true);
    }

    /// <summary>
    /// Hands the right arm back to whatever item the player was holding before the press,
    /// mirroring the IK / mask setup in <see cref="PlayerPickupController"/>'s equip path.
    /// Falls back to the plain no-item state when nothing (or something different) is held.
    /// </summary>
    private static void RestoreHeldItemArmPose(PlayerAnimationController anim, PlayerPickupController pickup,
                                               PickableObject heldAtStart, Transform savedRightArmIKTarget)
    {
        PickableObject held = pickup != null ? pickup.HeldObject : null;

        if (held == null || held != heldAtStart || held.ItemData == null)
        {
            anim.RightArmIKTarget = null;
            anim.DisableRightArmMask();
            return;
        }

        PickableItemData data = held.ItemData;

        anim.RightArmIKTarget = savedRightArmIKTarget;
        if (data.useRightIK)
            anim.SetRightArmRigWeightSmooth(1f, .2f);

        if (data.usesTwoArms)
            anim.EnableHoldObjectTwoArmsMask();
        else
            anim.EnableRightArmMask();
    }

    /// <summary>
    /// Sends a button-press request to the server from a client.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestButtonPressServerRpc()
    {
        HandleButtonPressServer();
    }

    /// <summary>
    /// Authoritative button-press logic. Must run on the server only.
    /// The switch's sole function is summoning the next suspect once the shift signals one
    /// is ready — starting the shift itself is handled by <see cref="TimecardMachine"/>'s
    /// clock-in punch.
    /// </summary>
    private void HandleButtonPressServer()
    {
        if (!buttonReady || !powerOn || !ShiftManager.NextSuspectReadyForBell) return;
        if (ShiftManager.Instance == null || !ShiftManager.Instance.shiftStarted.Value) return;

        SetReady(false);
        NotifyPressedClientRpc();
        PlayButtonSoundClientRpc();

        ShiftManager.Instance.PlayBuzzerSoundNetworked();
        SuspectController.Instance.NextSuspect();
    }

    /// <summary>Broadcasts the press event to every client so local listeners can react.</summary>
    [ClientRpc]
    private void NotifyPressedClientRpc()
    {
        OnPressed?.Invoke();
    }

    [ClientRpc]
    private void PlayButtonSoundClientRpc()
    {
        if (buttonPressSound != null)
        {
            buttonPressSound.Play();
        }

        anim.SetTrigger("Push");
    }

    /// <summary>
    /// Sets the button's ready state on all clients. Must be called on the server.
    /// </summary>
    public void SetReady(bool b)
    {
        ApplyReady(b);

        if (IsServer)
        {
            SetReadyClientRpc(b);
        }
    }

    [ClientRpc]
    private void SetReadyClientRpc(bool b)
    {
        ApplyReady(b);
    }

    /// <summary>
    /// Applies the ready state locally: syncs <see cref="buttonReady"/>, always (re)drives the
    /// Animator's "Ready" bool on Button2 so the blink visual can never silently fall out of
    /// sync with the underlying state, and — only on the false->true edge, so it doesn't replay
    /// every time a redundant SetReady(true) call/resync comes in — plays the blink cue directly
    /// from code instead of depending on an animation event inside the "Button Flashing" state,
    /// which is only reachable at all if the Animator actually transitions there.
    ///
    /// The switch can never visually/audibly show "ready" before the player has actually clocked
    /// in for the shift (<see cref="ShiftManager.shiftStarted"/>), even if <paramref name="b"/>
    /// or a stale <see cref="ShiftManager.NextSuspectReadyForBell"/> says otherwise — e.g. a
    /// power-on recompute (see <see cref="PowerOn"/>) firing at level load, before clock-in.
    /// </summary>
    private void ApplyReady(bool b)
    {
        bool hasClockedIn = ShiftManager.Instance != null && ShiftManager.Instance.shiftStarted.Value;
        bool isNowReady = powerOn && b && hasClockedIn;
        bool wasReady = powerOn && buttonReady && hasClockedIn;

        buttonReady = b;
        anim.SetBool("Ready", isNowReady);

        if (isNowReady && !wasReady && readyBlinkSound != null)
        {
            readyBlinkSound.Play();
        }
    }
}
