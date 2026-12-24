using GoodCopBadCop.Bakery;
using DG.Tweening;
using UnityEngine;

// Local target like RadioTransmitter. The shared bakery NetworkObject validates each search.
public sealed class BakeryClue : Interactable
{
    public BakeryCounter Counter;
    public BakeryEvidence Evidence;
    public Transform Lid;
    private Tween _motion;

    public override bool IsInteractable => Counter && Counter.IsSpawned &&
        Counter.Case.Stage == BakeryStage.Search && !Counter.Case.Found(Evidence);
    protected override bool WhiteHoverOutline => true;
    protected override string DefaultInteractVerb => Loc.N("Inspect");

    public override void Interact(PlayerInteractionController player)
    {
        if (IsInteractable) Counter.InspectRpc(Evidence);
    }

    public void Show(BakeryCase state)
    {
        if (!IsInteractable) Highlight(false);
        if (!Lid) return;
        _motion?.Kill();
        float angle = state.Found(Evidence) ? -105f : 0f;
        _motion = Lid.DOLocalRotate(Vector3.right * angle, .62f).SetEase(Ease.OutCubic).SetLink(gameObject);
    }
}
