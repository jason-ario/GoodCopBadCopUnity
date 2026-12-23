using UnityEngine;

// Both ends use the same rung origin. The ladder's +Z points out from the mast.
public sealed class ServiceLadder : Interactable
{
    public Transform Foot;
    public Collider LandingGuard;
    public bool Descending;
    public AudioClip Step;

    // The guard sits at the last rung. Both directions read the same landing settings.
    [Min(.1f)] public float RungSpacing = Spacing;
    [Min(0)] public float LipClearance;
    public Vector2 DeckOffset = new(0, 1.05f);

    public void PlayStep(int step)
    {
        if (!Step || !SFXController.Instance) return;
        // Alternate boot strikes and let the steel ring out between contacts.
        bool heavy = (step & 1) == 0;
        SFXController.Instance.Play(Step, heavy ? .32f : .25f, heavy ? .78f : .91f);
    }

    public const float Spacing = .36f;
    public const float Height = 90 * Spacing;
    public const float Clearance = .76f;

    // The landing guard also blocks falls. Only offer descent when looking
    // down into the opening, leaving the view across the forest unobstructed.
    public override bool IsInteractable => base.IsInteractable && (!Descending ||
        (PlayerInstance.Instance && PlayerInstance.Instance.CameraTransform &&
         PlayerInstance.Instance.CameraTransform.forward.y < -.36f));

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (player.pickupController.IsHoldingObject) return Loc.N("Free both hands to climb");
        return Descending ? Loc.N("Climb down") : Loc.N("Climb tower");
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (!player.IsOwner || player.pickupController.IsHoldingObject) return;
        player.playerMovementController.MountLadder(this);
    }
}
