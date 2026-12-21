using GoodCopBadCop.SuspectBehaviorAnimation;
using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    public sealed class ChurchServicePlace : MonoBehaviour
    {
        [SerializeField] private SuspectCharacter prefab;
        [SerializeField] private BehaviorAnimationPreset behaviour;

        public SuspectCharacter Prefab => prefab;
        public BehaviorAnimationPreset Behaviour => behaviour;

        public void Pose(SuspectCharacter person)
        {
            person.SetDialogueInteractionDisabled(true);
            if (person.lookAnimator != null)
                person.lookAnimator.enabled = false;

            var poses = person.GetComponent<SuspectBehaviorAnimationAdapter>();
            if (!poses)
            {
                poses = person.gameObject.AddComponent<SuspectBehaviorAnimationAdapter>();
                poses.UpdateAnimatorReference(person.animator);
            }
            poses.Apply(this, behaviour);
        }
    }
}
