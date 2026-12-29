using GoodCopBadCop.Input;
using UnityEngine;

/// <summary>
/// Interactable entry point for the whole bunker door (frame, door leaf, and both wheel
/// knobs all route here via <see cref="InteractableCollider"/>).
/// When the door is closed, opens whichever wheel's diegetic view sits on the interacting
/// player's side of the door (the nearest wheel to the player wins). When the door is
/// already open, gamepad players turn clockwise and keyboard players can slam it shut.
/// Triggered by the Interact key (E / gamepad West), which works whether or not the player
/// is holding an item.
/// </summary>
[RequireComponent(typeof(BunkerDoorController))]
public class BunkerDoorInteractable : Interactable
{
    [Header("References")]
    [Tooltip("The bunker door controller used to check whether the door is already open, and to open/close it.")]
    [SerializeField] private BunkerDoorController _bunkerDoor;

    [Tooltip("Tracks whether another player is currently using this door. Prevents two players from opening a wheel view at once.")]
    [SerializeField] private DiegeticOccupancy _occupancy;

    [Header("Wheel Views")]
    [Tooltip("The diegetic wheel views available on this door, one per side. Whichever is nearest to the interacting player is opened.")]
    [SerializeField] private DoorWheelDiegeticController[] _wheelViews;

    /// <summary>Replicated open state of the door this interactable drives (false if unassigned).</summary>
    public bool IsDoorOpen => _bunkerDoor != null && _bunkerDoor.IsOpen;

    // ─── Interactable override ────────────────────────────────────────────────

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        return _bunkerDoor != null && _bunkerDoor.IsOpen ? Loc.N("Close") : Loc.N("Turn wheel");
    }

    /// <summary>
    /// With keyboard input an open door slams shut. Otherwise opens the wheel view on the
    /// player's side of the door, provided no other player is currently occupying it.
    /// </summary>
    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        if (IsDoorOpen && !ActiveInputDeviceTracker.IsGamepad)
        {
            _bunkerDoor.Close();
            return;
        }

        if (DiegeticViewController.IsAnyViewActive)
            return;

        // Never claim for a view that won't open during dialogue.
        if (DiegeticViewController.IsLocalPlayerInDialogue())
            return;

        DoorWheelDiegeticController nearestView = GetNearestWheelView(player.transform.position);
        if (nearestView == null)
            return;

        if (_occupancy != null && !_occupancy.TryClaim(player, nearestView))
            return;

        if (!nearestView.Open(player))
            _occupancy?.Release();
    }

    /// <summary>
    /// Hides (or restores) this door's persistent hold highlight (e.g. the Day 1 "open the bunker"
    /// tutorial arrow) while a wheel diegetic view is open. The door's HighlightEffect uses the
    /// <c>Children</c> group, so its outline encloses the wheel renderers and swallows the wheel's
    /// own hover outline. Any claimed hold is kept, so the glow returns on close if still required.
    /// </summary>
    public void SetWheelViewOpen(bool open) => SetHoldHighlightSuppressed(open);

    // ─── MonoBehaviour ────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();

        if (_bunkerDoor == null)
            _bunkerDoor = GetComponent<BunkerDoorController>();
    }

    // ─── Private helpers ─────────────────────────────────────────────────────

    /// <summary>Returns whichever configured wheel view's Transform is closest to <paramref name="fromPosition"/>.</summary>
    private DoorWheelDiegeticController GetNearestWheelView(Vector3 fromPosition)
    {
        DoorWheelDiegeticController nearest = null;
        float nearestSqrDist = float.MaxValue;

        if (_wheelViews == null) return null;

        foreach (DoorWheelDiegeticController view in _wheelViews)
        {
            if (view == null) continue;

            float sqrDist = (view.transform.position - fromPosition).sqrMagnitude;
            if (sqrDist < nearestSqrDist)
            {
                nearestSqrDist = sqrDist;
                nearest = view;
            }
        }

        return nearest;
    }
}
