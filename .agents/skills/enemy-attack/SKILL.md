---
name: enemy-attack
description: Create, retime, or change enemy attacks in GoodCopBadCopUnity, including transformed suspects, roaming mutants, grapples, melee sweeps, and player reactions. Use for combat behavior, animation contact, interruption, and verification. For a trailer-only camera change, keep the attack unchanged.
---

# Enemy attacks

Start from the actual spawned attacker. Paths below are relative to Assets/_GoodCopBadCop/_Scripts.

## Find the owning behavior

- For a suspect who transforms, trace Suspect Controller/SuspectCharacter.cs through ActivateFullMutantForm, MutantEnemy.MarkAsFullMutant and SuspectData.fullMutantStyle. Inspect the suspect data, rig, controller overrides and attack clip. Check Editor/Tests/FullMutantAttackTests.cs for the mapping between names, styles and clips.
- For a breach, follow MutantBreachData.mutantPrefabs and uniqueMutantPrefabs to the variant and its MutantEnemyData. AlexeiController stages Day 1. MutantSuspectBehaviour handles the booth. Free combat runs in Enemies/MutantEnemy.cs. Keep those phases separate.
- For a specialist such as RabbitMonster or TreelineWatcher, follow its existing controller and replicated clock. Read Enemies/RabbitPose.cs and the Rabbit Monster prefab for pose quality, body weight and foot support.

## Author the attack

1. Reuse a matching FullMutantStyle or append a new numeric value in Enemies/FullMutantAttack.cs. Preserve serialized values and Standard fallback. Identify the tell, last tracking frame, active contacts, recovery, and a way to dodge or interrupt. Read the actual clip timing. The existing attack table uses a 30 fps timebase even when a capture is 60 fps.
2. Match the chase stopping distance, turn limit, path checks and cooldown in MutantEnemy to the contact envelope. Check both ChaseLoop and the per-frame approach check. Resolve moving contacts over the elapsed interval so a low frame rate cannot skip them. For multi-hit moves, track each contact once. Keep attacks on guards, fences and other registered targets functional.
3. Use BeginSignatureAttack, the replicated AttackCue and TickSignatureAttack for timing. Let the server choose the target and apply damage. Derive visuals on each peer from server time, including late joins. A victim ID update must not restart the animation. Use the existing zero sentinel and object ID plus one convention.
4. For holds, compare ClingBite and MutantEnemy.LiftSlash.cs. Recheck reach, obstruction, life, protection and competing holds at contact. Drive the owner through PlayerMovementController and the visual response through PlayerAnimationController. Keep the camera in first person. Release movement, interaction, pose and AI on misses, death of either participant, stun, despawn and timeout. Avoid permanent transform parenting.
5. Use existing rig animation, IK and procedural layers. Check skin deformation, planted feet, elbow poles, wrist contact, head tracking, momentum and recovery. Sync damage, particles and sound to visible contact. Keep shot staging and camera choreography out of gameplay code.

## Verify

Add timing, hit, miss and release cases to the relevant fixture. Follow AGENTS.md for Unity compilation, tests and console checks. Inspect real gameplay at speed and frame by frame from the victim and a side observer. Check dodging behind cover, interruption by a teammate and repeat attacks after recovery. Where practical compare host, remote owner, spectator and late join. Label offline stand-ins clearly. Report exactly which checks ran.
