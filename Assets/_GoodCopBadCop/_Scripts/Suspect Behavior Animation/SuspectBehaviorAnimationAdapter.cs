using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace GoodCopBadCop.SuspectBehaviorAnimation
{
    public sealed class SuspectBehaviorAnimationAdapter : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private AudioSource audioSource;

        private readonly Dictionary<object, ActivePreset> activePresets = new();
        private RuntimeAnimatorController originalController;
        private PlayableGraph graph;
        private AnimationLayerMixerPlayable mixerPlayable;
        private AnimatorControllerPlayable controllerPlayable;
        private AnimationClipPlayable clipPlayable;
        private AnimationClipPlayable baseClipPlayable;
        private AnimationClipPlayable overrideClipPlayable;
        private AnimationPlayableOutput output;
        private Coroutine playbackCoroutine;
        private Coroutine transitionCoroutine;
        private Coroutine audioCoroutine;
        private object currentSource;
        private BehaviorAnimationPreset currentPreset;
        private AnimationClip currentClip;
        private bool isInPause;
        private object oneShotToken;
        private Coroutine suspendCoroutine;
        private bool isSuspended;

        public BehaviorAnimationPreset CurrentPreset => currentPreset;
        public AnimationClip CurrentClip => currentClip;
        public bool IsInPause => isInPause;

        /// <summary>True while a reaction one-shot (see <see cref="PlayOneShot"/>) is layered over the looping preset.</summary>
        public bool IsPlayingOneShot => oneShotToken != null;

        /// <summary>True while presets are suspended so an Animator trigger can play (see <see cref="SuspendForTrigger"/>).</summary>
        public bool IsSuspended => isSuspended;

        private void Awake()
        {
            // Some prefabs serialize the hidden mutant rig before the visible resident.
            if (!animator || !animator.isActiveAndEnabled)
            {
                var resident = GetComponentInParent<SuspectCharacter>();
                if (resident && resident.animator && resident.animator.isActiveAndEnabled)
                    animator = resident.animator;
                else if (!animator)
                    animator = GetComponentInChildren<Animator>(true);
            }

            if (audioSource == null)
                audioSource = GetComponent<AudioSource>();

            if (audioSource == null)
                audioSource = gameObject.AddComponent<AudioSource>();

            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 1f;

            if (animator != null)
                originalController = animator.runtimeAnimatorController;
        }

        private AvatarMask upperBody;
        private void ConfigureLayers()
        {
            if (!originalController || !animator.isHuman) return;
            if (!upperBody)
            {
                upperBody = new AvatarMask();
                foreach (var part in new[] { AvatarMaskBodyPart.Root, AvatarMaskBodyPart.LeftLeg,
                    AvatarMaskBodyPart.RightLeg, AvatarMaskBodyPart.LeftFootIK, AvatarMaskBodyPart.RightFootIK })
                    upperBody.SetHumanoidBodyPartActive(part, false);
            }
            for (uint i = 1; i < mixerPlayable.GetInputCount(); i++)
                mixerPlayable.SetLayerMaskFromAvatarMask(i, upperBody);
            foreach (var p in animator.parameters)
                if (p.type == AnimatorControllerParameterType.Bool)
                    controllerPlayable.SetBool(p.nameHash, animator.GetBool(p.nameHash));
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash != 0 && controllerPlayable.HasState(0, state.fullPathHash))
                controllerPlayable.Play(state.fullPathHash, 0, state.normalizedTime);
        }

        private void OnDestroy()
        {
            if (upperBody) Destroy(upperBody);
        }

        private float speechWeight;
        private float speechTime;

        // Reaction clips were authored in open space. At the inspection window,
        // tuck the arm back from the sill without translating the hips or the feet.
        private void LateUpdate()
        {
            if (!graph.IsValid() || !animator || !animator.isHuman || !animator.isActiveAndEnabled)
                return;
            var booth = SuspectController.Instance;
            if (!booth || !booth.StandPoint || !booth.CurrentSuspect ||
                booth.CurrentSuspect.animator != animator || booth.CurrentSuspect.IsDead ||
                booth.CurrentSuspect.IsFullMutantInPlay) return;
            var stand = booth.StandPoint;
            if ((booth.CurrentSuspect.transform.position - stand.position).sqrMagnitude > .36f) return;

            // Follow the actual voice bursts, including pauses between syllables.
            var speaker = booth.CurrentSuspect.Speaking;
            bool voiced = speaker && speaker.AudioSource && speaker.AudioSource.isPlaying;
            speechWeight = Mathf.MoveTowards(speechWeight, voiced ? 1f : 0f, Time.deltaTime * (voiced ? 7f : 4f));
            if (speechWeight > 0f && Time.deltaTime > 0f && animator.speed > 0f)
            {
                speechTime += Time.deltaTime;
                float nod = Mathf.Sin(10f * speechTime) + .35f * Mathf.Sin(16f * speechTime);
                float turn = Mathf.Sin(4f * speechTime);
                var chest = animator.GetBoneTransform(HumanBodyBones.Chest);
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (chest) chest.Rotate(stand.up, turn * 3f * speechWeight, Space.World);
                if (head) head.Rotate(stand.right, (1f + nod * 3.5f) * speechWeight, Space.World);
            }

            ClearSill(stand, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm,
                HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleDistal);
            ClearSill(stand, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm,
                HumanBodyBones.RightHand, HumanBodyBones.RightMiddleDistal);
        }

        private void ClearSill(Transform stand, HumanBodyBones arm, HumanBodyBones elbow,
            HumanBodyBones wrist, HumanBodyBones finger)
        {
            var shoulder = animator.GetBoneTransform(arm);
            var hand = animator.GetBoneTransform(wrist);
            if (!shoulder || !hand) return;
            var tip = animator.GetBoneTransform(finger);
            var forward = stand.forward;
            var origin = stand.position;
            // The ledge begins 0.37 m in front of the stand, 1.78 m above it.
            // Leave space for the sleeve and taper the constraint above the ledge.
            void Limit(Transform joint, float radius)
            {
                if (!joint) return;
                Vector3 delta = joint.position - origin;
                float height = delta.y - radius;
                float limit = .37f - radius + Mathf.SmoothStep(0f, 1f, (height - 1.78f) / .42f);
                float excess = Vector3.Dot(delta, forward) - limit;
                if (excess <= 0f) return;
                Vector3 reach = joint.position - shoulder.position;
                float length = reach.magnitude;
                if (length < .001f) return;
                float along = Vector3.Dot(reach, forward);
                float target = Mathf.Clamp(along - excess, -length, length);
                Vector3 tangent = reach - forward * along;
                if (tangent.sqrMagnitude < .0001f) tangent = Vector3.down;
                Vector3 safe = forward * target + tangent.normalized *
                    Mathf.Sqrt(Mathf.Max(0f, length * length - target * target));
                shoulder.rotation = Quaternion.FromToRotation(reach, safe) * shoulder.rotation;
            }
            Limit(animator.GetBoneTransform(elbow), .105f);
            Limit(hand, tip ? .13f : .23f);
            Limit(tip, .085f);
        }

        private void OnDisable()
        {
            StopGraph();
            StopPlaybackCoroutine();
            StopTransitionCoroutine();
            StopAudioCoroutine();
            ClearOneShotAndSuspend();
            activePresets.Clear();
            currentSource = null;
            currentPreset = null;
            currentClip = null;
            isInPause = false;

            if (animator != null && originalController != null)
                animator.runtimeAnimatorController = originalController;
        }

        /// <summary>
        /// Replaces the Animator reference at runtime — used when the active mesh switches
        /// (e.g. civilian → mutated form on a SuspectCharacter prefab).
        /// Stops any active playable graph first so the old animator is cleanly released,
        /// then caches the new animator's original controller for the next restore.
        /// </summary>
        public void UpdateAnimatorReference(Animator newAnimator)
        {
            if (newAnimator == null) return;

            // Release the old graph before swapping so the previous animator isn't left in a broken state.
            StopGraph();
            StopPlaybackCoroutine();
            StopTransitionCoroutine();
            ClearOneShotAndSuspend();
            activePresets.Clear();
            currentSource = null;
            currentPreset = null;
            currentClip = null;
            isInPause = false;

            animator = newAnimator;
            originalController = newAnimator.runtimeAnimatorController;
        }

        /// <summary>
        /// Plays a single clip of <paramref name="preset"/> once on top of any looping anomaly preset,
        /// then restores the highest-priority looping preset. <paramref name="clipIndex"/> is explicit so
        /// every client plays the same clip. Ignored while another one-shot is playing or while suspended.
        /// </summary>
        public void PlayOneShot(BehaviorAnimationPreset preset, int clipIndex)
        {
            if (preset == null || preset.Clips == null || preset.Clips.Length == 0)
                return;
            if (IsPlayingOneShot || isSuspended || animator == null || !isActiveAndEnabled)
                return;

            clipIndex = Mathf.Clamp(clipIndex, 0, preset.Clips.Length - 1);
            AnimationClip clip = preset.Clips[clipIndex];
            if (clip == null)
                return;

            oneShotToken = new object();
            activePresets[oneShotToken] = new ActivePreset(oneShotToken, preset, clip, 0, true);
            ApplyHighestPriorityPreset();
        }

        /// <summary>
        /// Releases the playable graph for <paramref name="durationSeconds"/> so an Animator trigger
        /// (e.g. "BangOnShutters") can drive the character, then restores the active preset.
        /// Must be called on every client that receives the trigger.
        /// </summary>
        public void SuspendForTrigger(float durationSeconds)
        {
            if (!isActiveAndEnabled)
                return;

            if (oneShotToken != null)
            {
                activePresets.Remove(oneShotToken);
                oneShotToken = null;
            }

            StopPlaybackCoroutine();
            StopTransitionCoroutine();
            StopAudioCoroutine();
            StopGraph();
            currentSource = null;
            currentPreset = null;
            currentClip = null;
            isInPause = false;
            isSuspended = true;

            if (suspendCoroutine != null)
                AnomalyRoutines.Stop(this, suspendCoroutine);
            suspendCoroutine = AnomalyRoutines.Start(this, ResumeAfter(Mathf.Max(0f, durationSeconds)));
        }

        private IEnumerator ResumeAfter(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            suspendCoroutine = null;
            isSuspended = false;
            ApplyHighestPriorityPreset();
        }

        private IEnumerator PlayOneShotRoutine(ActivePreset active)
        {
            Play(active, 0f);
            yield return FadeClipWeight(0f, 1f, Mathf.Max(.32f, active.Preset.BlendInSeconds));

            float clipSeconds = active.Clip.length / active.Preset.PlaybackSpeed;
            if (active.Preset.MaxPlaySeconds > 0f)
                clipSeconds = Mathf.Min(clipSeconds, active.Preset.MaxPlaySeconds);

            float playSeconds = Mathf.Max(0f, clipSeconds - Mathf.Max(.32f, active.Preset.BlendInSeconds) - active.Preset.BlendOutSeconds);
            if (playSeconds > 0f)
                yield return new WaitForSeconds(playSeconds);

            yield return FadeClipWeight(1f, 0f, active.Preset.BlendOutSeconds);

            playbackCoroutine = null;
            if (ReferenceEquals(oneShotToken, active.Source))
                oneShotToken = null;
            activePresets.Remove(active.Source);
            currentSource = null;
            ApplyHighestPriorityPreset();
        }

        // A new visit can reuse this character. Cancel the transient gesture only,
        // leaving any current anomaly loops and scripted animation ownership intact.
        public void CancelReaction()
        {
            if (oneShotToken == null) return;
            var previous = oneShotToken;
            oneShotToken = null;
            Release(previous);
        }

        private void ClearOneShotAndSuspend()
        {
            oneShotToken = null;
            isSuspended = false;
            if (suspendCoroutine != null)
            {
                AnomalyRoutines.Stop(this, suspendCoroutine);
                suspendCoroutine = null;
            }
        }

        public void Apply(object source, BehaviorAnimationPreset preset)
        {
            if (source == null || preset == null)
                return;

            int sequenceSeed = BuildSequenceSeed(source, preset);
            AnimationClip clip = preset.SelectClip(sequenceSeed);
            if (clip == null)
                return;

            activePresets[source] = new ActivePreset(source, preset, clip, sequenceSeed);
            ApplyHighestPriorityPreset();
        }

        public void Release(object source)
        {
            if (source == null)
                return;

            if (!activePresets.Remove(source))
                return;

            ApplyHighestPriorityPreset();
        }

        public void ReleaseAll()
        {
            ClearOneShotAndSuspend();
            activePresets.Clear();
            currentSource = null;
            currentPreset = null;
            currentClip = null;
            isInPause = false;
            StopPlaybackCoroutine();
            StopTransitionCoroutine();
            StopAudioCoroutine();
            StopGraph();
        }

        private void ApplyHighestPriorityPreset()
        {
            // While an Animator trigger owns the character, keep presets registered but don't drive the graph.
            if (isSuspended)
                return;

            if (activePresets.Count == 0)
            {
                currentSource = null;
                currentPreset = null;
                currentClip = null;
                isInPause = false;
                StopPlaybackCoroutine();
                StopTransitionCoroutine();
                StopAudioCoroutine();
                StopGraph();
                return;
            }

            object nextSource = null;
            ActivePreset next = default;
            bool hasNext = false;

            // A reaction one-shot always wins over looping presets, regardless of authored priority.
            if (oneShotToken != null && activePresets.TryGetValue(oneShotToken, out ActivePreset oneShot))
            {
                hasNext = true;
                nextSource = oneShotToken;
                next = oneShot;
            }
            else
            {
                foreach (KeyValuePair<object, ActivePreset> entry in activePresets)
                {
                    if (!hasNext || entry.Value.Preset.Priority >= next.Preset.Priority)
                    {
                        hasNext = true;
                        nextSource = entry.Key;
                        next = entry.Value;
                    }
                }
            }

            if (!hasNext)
                return;

            if (ReferenceEquals(currentSource, nextSource) && (graph.IsValid() || playbackCoroutine != null))
                return;

            currentSource = nextSource;
            Apply(next);
        }

        private void Apply(ActivePreset active)
        {
            StopPlaybackCoroutine();

            if (active.IsOneShot)
            {
                playbackCoroutine = AnomalyRoutines.Start(this, PlayOneShotRoutine(active));
                return;
            }

            if (active.Preset.PlayContinuously)
            {
                if (active.Preset.UseFirstClipAsContinuousBase && active.Preset.Clips != null && active.Preset.Clips.Length > 1)
                {
                    playbackCoroutine = AnomalyRoutines.Start(this, PlayBaseWithOverrides(active));
                    return;
                }

                Play(active, 0f);
                transitionCoroutine = AnomalyRoutines.Start(this, FadeClipWeight(0f, 1f, Mathf.Max(.32f, active.Preset.BlendInSeconds)));
                return;
            }

            playbackCoroutine = AnomalyRoutines.Start(this, PlayWithPauses(active));
        }

        private IEnumerator PlayWithPauses(ActivePreset active)
        {
            // Leave the normal Animator in control on arrival and after a one-shot.
            // Use a shorter first gap so the clue can surface early in the inspection.
            StopTransitionCoroutine();
            StopAudioCoroutine();
            StopGraph();
            currentPreset = active.Preset;
            currentClip = null;
            isInPause = true;
            yield return new WaitForSeconds(active.Preset.SelectPauseSeconds(active.SequenceSeed, -1) * 0.5f);

            int cycleIndex = 0;
            AnimationClip previousClip = null;

            while (ReferenceEquals(currentSource, active.Source))
            {
                AnimationClip clip = active.Preset.SelectClip(active.SequenceSeed, cycleIndex, previousClip);
                if (clip == null)
                    yield break;

                previousClip = clip;
                ActivePreset cycle = new(active.Source, active.Preset, clip, active.SequenceSeed);
                Play(cycle, 0f);
                yield return FadeClipWeight(0f, 1f, Mathf.Max(.32f, active.Preset.BlendInSeconds));

                float clipSeconds = clip.length / active.Preset.PlaybackSpeed;
                if (active.Preset.MaxPlaySeconds > 0f)
                    clipSeconds = Mathf.Min(clipSeconds, active.Preset.MaxPlaySeconds);

                float playSeconds = Mathf.Max(0f, clipSeconds - Mathf.Max(.32f, active.Preset.BlendInSeconds) - active.Preset.BlendOutSeconds);
                if (playSeconds > 0f)
                    yield return new WaitForSeconds(playSeconds);

                yield return FadeClipWeight(1f, 0f, active.Preset.BlendOutSeconds);
                isInPause = true;
                currentClip = null;
                StopGraph();
                yield return new WaitForSeconds(active.Preset.SelectPauseSeconds(active.SequenceSeed, cycleIndex));
                cycleIndex++;
            }
        }

        private IEnumerator PlayBaseWithOverrides(ActivePreset active)
        {
            AnimationClip baseClip = active.Preset.SelectBaseClip();
            if (baseClip == null)
                yield break;

            ActivePreset baseActive = new(active.Source, active.Preset, baseClip, active.SequenceSeed);
            CreateBaseOverrideGraph(baseActive, null, 0f, 0f);
            yield return FadeBaseOverrideWeights(0f, 1f, 0f, 0f, Mathf.Max(.32f, active.Preset.BlendInSeconds));

            int cycleIndex = 0;
            AnimationClip previousOverrideClip = null;

            while (ReferenceEquals(currentSource, active.Source))
            {
                isInPause = false;
                currentClip = baseClip;
                yield return new WaitForSeconds(active.Preset.SelectPauseSeconds(active.SequenceSeed, cycleIndex));

                AnimationClip overrideClip = active.Preset.SelectOverrideClip(active.SequenceSeed, cycleIndex, previousOverrideClip);
                if (overrideClip == null)
                {
                    cycleIndex++;
                    continue;
                }

                previousOverrideClip = overrideClip;
                ActivePreset overrideActive = new(active.Source, active.Preset, overrideClip, active.SequenceSeed);
                CreateBaseOverrideGraph(baseActive, overrideActive, 1f, 0f);
                currentClip = overrideClip;
                yield return FadeBaseOverrideWeights(1f, 0f, 0f, 1f, Mathf.Max(.32f, active.Preset.BlendInSeconds));

                float clipSeconds = overrideClip.length / active.Preset.PlaybackSpeed;
                if (active.Preset.MaxPlaySeconds > 0f)
                    clipSeconds = Mathf.Min(clipSeconds, active.Preset.MaxPlaySeconds);

                float playSeconds = Mathf.Max(0f, clipSeconds - Mathf.Max(.32f, active.Preset.BlendInSeconds));
                if (playSeconds > 0f)
                    yield return new WaitForSeconds(playSeconds);

                yield return FadeBaseOverrideWeights(0f, 1f, 1f, 0f, active.Preset.BlendOutSeconds);
                currentClip = baseClip;
                cycleIndex++;
            }
        }

        private void Play(ActivePreset active, float initialClipWeight)
        {
            if (animator == null || active.Clip == null)
                return;

            StopTransitionCoroutine();
            StopGraph();
            currentPreset = active.Preset;
            currentClip = active.Clip;
            isInPause = false;

            graph = PlayableGraph.Create($"{nameof(SuspectBehaviorAnimationAdapter)}:{gameObject.name}");
            graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);

            clipPlayable = AnimationClipPlayable.Create(graph, active.Clip);
            clipPlayable.SetApplyFootIK(false);
            clipPlayable.SetSpeed(active.Preset.PlaybackSpeed);

            int clipInputIndex = 0;
            if (originalController != null)
            {
                mixerPlayable = AnimationLayerMixerPlayable.Create(graph, 2);
                controllerPlayable = AnimatorControllerPlayable.Create(graph, originalController);
                graph.Connect(controllerPlayable, 0, mixerPlayable, 0);
                mixerPlayable.SetInputWeight(0, 1f);
                clipInputIndex = 1;
            }
            else
            {
                mixerPlayable = AnimationLayerMixerPlayable.Create(graph, 1);
            }

            graph.Connect(clipPlayable, 0, mixerPlayable, clipInputIndex);
            mixerPlayable.SetInputWeight(clipInputIndex, Mathf.Clamp01(initialClipWeight));

            ConfigureLayers();
            output = AnimationPlayableOutput.Create(graph, "Behavior Animation", animator);
            output.SetSourcePlayable(mixerPlayable);
            graph.Play();
            PlayPresetAudio(active.Preset);
        }

        private void CreateBaseOverrideGraph(ActivePreset baseActive, ActivePreset? overrideActive, float baseWeight, float overrideWeight)
        {
            if (animator == null || baseActive.Clip == null)
                return;

            StopTransitionCoroutine();
            StopGraph();
            currentPreset = baseActive.Preset;
            currentClip = overrideActive.HasValue ? overrideActive.Value.Clip : baseActive.Clip;
            isInPause = false;

            graph = PlayableGraph.Create($"{nameof(SuspectBehaviorAnimationAdapter)}:{gameObject.name}:BaseOverride");
            graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);

            int inputCount = originalController != null ? 3 : 2;
            mixerPlayable = AnimationLayerMixerPlayable.Create(graph, inputCount);

            int baseInputIndex = originalController != null ? 1 : 0;
            int overrideInputIndex = originalController != null ? 2 : 1;

            if (originalController != null)
            {
                controllerPlayable = AnimatorControllerPlayable.Create(graph, originalController);
                graph.Connect(controllerPlayable, 0, mixerPlayable, 0);
            }

            baseClipPlayable = AnimationClipPlayable.Create(graph, baseActive.Clip);
            baseClipPlayable.SetApplyFootIK(false);
            baseClipPlayable.SetSpeed(baseActive.Preset.PlaybackSpeed);
            graph.Connect(baseClipPlayable, 0, mixerPlayable, baseInputIndex);

            if (overrideActive.HasValue && overrideActive.Value.Clip != null)
            {
                overrideClipPlayable = AnimationClipPlayable.Create(graph, overrideActive.Value.Clip);
                overrideClipPlayable.SetApplyFootIK(false);
                overrideClipPlayable.SetSpeed(overrideActive.Value.Preset.PlaybackSpeed);
                graph.Connect(overrideClipPlayable, 0, mixerPlayable, overrideInputIndex);
            }

            SetBaseOverrideWeights(baseWeight, overrideWeight);

            ConfigureLayers();
            output = AnimationPlayableOutput.Create(graph, "Behavior Animation", animator);
            output.SetSourcePlayable(mixerPlayable);
            graph.Play();

            if (overrideActive.HasValue)
                PlayPresetAudio(overrideActive.Value.Preset);
        }

        private void PlayPresetAudio(BehaviorAnimationPreset preset)
        {
            StopAudioCoroutine();

            if (audioSource == null || preset == null)
                return;

            AudioClip clip = preset.SelectAudioClip(GetSuspectSex());
            if (clip == null)
                return;

            if (preset.AudioStartDelaySeconds <= 0f && preset.AudioRepeatCount == 0)
            {
                audioSource.PlayOneShot(clip, preset.AudioVolume);
                return;
            }

            audioCoroutine = AnomalyRoutines.Start(this, PlayPresetAudioSequence(preset, clip));
        }

        private IEnumerator PlayPresetAudioSequence(BehaviorAnimationPreset preset, AudioClip clip)
        {
            if (preset.AudioStartDelaySeconds > 0f)
                yield return new WaitForSeconds(preset.AudioStartDelaySeconds);

            audioSource.PlayOneShot(clip, preset.AudioVolume);

            for (int i = 0; i < preset.AudioRepeatCount; i++)
            {
                if (preset.AudioRepeatDelaySeconds > 0f)
                    yield return new WaitForSeconds(preset.AudioRepeatDelaySeconds);

                audioSource.PlayOneShot(clip, preset.AudioVolume);
            }

            audioCoroutine = null;
        }

        private string GetSuspectSex()
        {
            SuspectCharacter suspectCharacter = GetComponentInParent<SuspectCharacter>();
            return suspectCharacter != null && suspectCharacter.Data != null
                ? suspectCharacter.Data.Sex
                : string.Empty;
        }

        private IEnumerator FadeClipWeight(float from, float to, float duration)
        {
            if (!graph.IsValid() || !mixerPlayable.IsValid())
                yield break;

            if (duration <= 0f)
            {
                SetClipWeight(to);
                yield break;
            }

            float elapsed = 0f;
            while (elapsed < duration && graph.IsValid() && mixerPlayable.IsValid())
            {
                elapsed += AnomalyRoutines.DeltaTime;
                float t = Mathf.SmoothStep(0f, 1f, elapsed / duration);
                SetClipWeight(Mathf.Lerp(from, to, t));
                yield return null;
            }

            SetClipWeight(to);
        }

        private void SetClipWeight(float weight)
        {
            if (!mixerPlayable.IsValid())
                return;

            float clamped = Mathf.Clamp01(weight);
            int clipInputIndex = originalController != null ? 1 : 0;
            if (originalController != null)
                mixerPlayable.SetInputWeight(0, 1f);

            mixerPlayable.SetInputWeight(clipInputIndex, clamped);
        }

        private IEnumerator FadeBaseOverrideWeights(
            float fromBase,
            float toBase,
            float fromOverride,
            float toOverride,
            float duration)
        {
            if (!graph.IsValid() || !mixerPlayable.IsValid())
                yield break;

            if (duration <= 0f)
            {
                SetBaseOverrideWeights(toBase, toOverride);
                yield break;
            }

            float elapsed = 0f;
            while (elapsed < duration && graph.IsValid() && mixerPlayable.IsValid())
            {
                elapsed += AnomalyRoutines.DeltaTime;
                float t = Mathf.SmoothStep(0f, 1f, elapsed / duration);
                SetBaseOverrideWeights(
                    Mathf.Lerp(fromBase, toBase, t),
                    Mathf.Lerp(fromOverride, toOverride, t));
                yield return null;
            }

            SetBaseOverrideWeights(toBase, toOverride);
        }

        private void SetBaseOverrideWeights(float baseWeight, float overrideWeight)
        {
            if (!mixerPlayable.IsValid())
                return;

            float baseClamped = Mathf.Clamp01(baseWeight);
            float overrideClamped = Mathf.Clamp01(overrideWeight);
            if (originalController != null)
            {
                // Override is composited over the base layer, which already includes locomotion.
                mixerPlayable.SetInputWeight(0, 1f);
                mixerPlayable.SetInputWeight(1, overrideClamped < 1f ? Mathf.Clamp01(baseClamped / (1f - overrideClamped)) : 0f);
                mixerPlayable.SetInputWeight(2, overrideClamped);
            }
            else
            {
                mixerPlayable.SetInputWeight(0, baseClamped);
                mixerPlayable.SetInputWeight(1, overrideClamped);
            }
        }

        private void StopGraph()
        {
            if (graph.IsValid())
                graph.Destroy();
        }

        private void StopPlaybackCoroutine()
        {
            if (playbackCoroutine == null)
                return;

            AnomalyRoutines.Stop(this, playbackCoroutine);
            playbackCoroutine = null;
        }

        private void StopTransitionCoroutine()
        {
            if (transitionCoroutine == null)
                return;

            AnomalyRoutines.Stop(this, transitionCoroutine);
            transitionCoroutine = null;
        }

        private void StopAudioCoroutine()
        {
            if (audioCoroutine == null)
                return;

            AnomalyRoutines.Stop(this, audioCoroutine);
            audioCoroutine = null;
        }

        private int BuildSequenceSeed(object source, BehaviorAnimationPreset preset)
        {
            string sourceType = source != null ? source.GetType().FullName : "null";
            string presetName = preset != null ? preset.name : "null";

            if (TryGetNetworkObjectId(source, out ulong networkObjectId))
                return StableHash($"net:{networkObjectId}:{sourceType}:{presetName}");

            return StableHash($"local:{sourceType}:{GetHierarchyPath(source)}:{presetName}");
        }

        private bool TryGetNetworkObjectId(object source, out ulong networkObjectId)
        {
            NetworkObject networkObject = null;
            if (source is Component component)
                networkObject = component.GetComponentInParent<NetworkObject>();

            if (networkObject == null)
                networkObject = GetComponentInParent<NetworkObject>();

            if (networkObject != null && networkObject.IsSpawned)
            {
                networkObjectId = networkObject.NetworkObjectId;
                return true;
            }

            networkObjectId = 0;
            return false;
        }

        private static string GetHierarchyPath(object source)
        {
            Transform transform = source switch
            {
                Component component => component.transform,
                GameObject gameObject => gameObject.transform,
                _ => null
            };

            if (transform == null)
                return source is Object unityObject ? unityObject.name : "null";

            string path = transform.name;
            while (transform.parent != null)
            {
                transform = transform.parent;
                path = $"{transform.name}/{path}";
            }

            return path;
        }

        private static int StableHash(string value)
        {
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < value.Length; i++)
                    hash = hash * 31 + value[i];

                return hash;
            }
        }

        private readonly struct ActivePreset
        {
            public readonly object Source;
            public readonly BehaviorAnimationPreset Preset;
            public readonly AnimationClip Clip;
            public readonly int SequenceSeed;
            public readonly bool IsOneShot;

            public ActivePreset(object source, BehaviorAnimationPreset preset, AnimationClip clip, int sequenceSeed, bool isOneShot = false)
            {
                Source = source;
                Preset = preset;
                Clip = clip;
                SequenceSeed = sequenceSeed;
                IsOneShot = isOneShot;
            }
        }
    }
}
