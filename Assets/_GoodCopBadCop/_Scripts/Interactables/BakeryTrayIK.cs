using UnityEngine;

// Unity sends OnAnimatorIK to the GameObject holding the serving character's Animator.
public sealed class BakeryTrayIK : MonoBehaviour
{
    internal BakeryCounter Counter;
    private Animator _actor;

    private void Awake() => _actor = GetComponent<Animator>();

    private void OnAnimatorIK(int layerIndex)
    {
        if (Counter) Counter.PoseTray(_actor);
    }
}
