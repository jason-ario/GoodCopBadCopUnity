# Full-mutant suspects

**Design proposal · Free pursuit after transformation**

Keep one human habit alive in each body. The player should recognize Jana by the way she walks down an imaginary aisle, then realize that backing straight down it is the worst possible choice. The habit should be visible through fog, with the sound off, before the first attack.

The [All Suspects set](../../Assets/_GoodCopBadCop/_Data/Suspects/Suspect%20Database/All%20Suspects.asset) has 29 entries. The first 27 designs below draw on their [character records](../../Assets/_GoodCopBadCop/_Data/Suspects/Suspect%20Datas) and [full-mutant lines](../../Assets/_GoodCopBadCop/Localization/Sheets). The final section covers other suspect records separately. None of these proposals changes who can mutate.

## Production status

Work on one suspect at a time. Preview the attack on the actual transformed rig. After approval, integrate the animation and its server-side movement, hit timing, dodge and recovery before starting the next preview. Check both direct spawns and the booth handoff.

Pavle, Jana, Bidzina, Dionise, Guram, Lasha, Nini, Temur, Murat, Diko, Ivan, Noe, Tina, Sandro, Mzia, Gvantsa, Ia, Ksenia, Irina, Shorena, Nona, Chichiko, Emzar, Luka, Mariam, Petre, Shota, Elizabeth Holmes and Rumpelt use their own mutant Animator overrides and the fullMutantStyle field on SuspectData. The server picks Bidzina’s quick or delayed strike before the windup. His delayedAttackController uses the same base controller and shuffle as the quick strike. Dionise leads the target, locks his direction when he points and lunges up to 0.65 m along that line. Guram switches between a planted block and a forward shuffle. The server sends the selected attack and start time to clients. Lasha uses the Corner and Ram clips. His mutant controller retains the other Drunk overrides. The server checks the whole path of each charge step and ends the attack on first contact. Nini locks her facing at frame 10 and sweeps her mouth from frame 18 through 32. The server checks a capsule along the mouth path sampled from her mutant rig. Temur draws once on first pursuit and keeps the axe ready across target changes. His chop locks on frame 13 and steps up to 0.55 m. Only the descending edge deals damage, on frames 18 through 22. Murat locks his passing line on frame 6, leaving the player to his right. The server follows the returning knuckles on frames 19 through 21. Diko locks his direction on frame 10 and lunges up to 1.2 m. His left shoulder can hit once on frames 18 through 22. Ivan walks at up to 1.45 m/s. He locks his direction on frame 20 of the ambush and lunges up to 1.15 m. The server follows his right middle finger on frames 33 through 38. Noe sprints with his arms folded. His headbutt locks on frame 6, closes up to 1.4 m and hits once along the animated head path on frames 11 through 14. Tina locks her aim on frame 2 and steps up to 1.25 m. Her right hand can hit once on frames 8 through 12. Sandro plants and locks his heading on frame 12. His right hand hits once during frames 25 through 40, reaching straight ahead on frame 28. Mzia shuffles forward with open arms. She locks her aim on frame 18. Only her right palm can hit, once on frames 29 through 33. Gvantsa locks her heading on frame 10 and launches on frame 16. Her straight dive can hit once through frame 34. On a miss she slides to a stop five metres from launch by frame 42 and recovers through frame 84. Ia locks her aim on frame 4, steps up to 0.6 m and grabs once between her palms on frames 11 through 16. Ksenia locks aim on frame 9, leaps up to 1.97 m and catches on frame 24. She bites on frame 37, pushes off on frame 52 and lands by frame 70. Irina runs at 4.25 m/s and bursts to 6.4 m/s for one second when her target loses health, with a four-second cooldown. She commits on frame 1, steps 0.85 m right and jabs inward once on frames 18–23. A miss leaves her checking her wrist until recovery on frame 64. Shorena runs at 4.5 m/s, locks on frame 12 and steps up to 1.65 m. Right and left swipes each deal half damage once on frames 23–28 and 34–39 respectively. Nona marches at 3 m/s and locks her heading on frame 5. She steps up to 1.45 m and hits once along her right fingertip path on frames 13–18. Chichiko prances at 3.45 m/s, locks on frame 10 and lunges up to 1.98 m. Both pairs of shears share a single hit on frames 23–25. He switches sides after a miss. Emzar stops within 5.4 m and dispatches his bees on frame 19. The swarm tracks one target at 4.6 m/s for up to 2.1 seconds. A sting deals one hit and triggers 0.85 seconds of swatting with movement still available. Luka walks at 1.76 m/s, locks his facing on frame 4 and steps up to 0.4 m. The right and left swipes each deal half damage once on frames 11–16 and 20–25 respectively. Mariam runs at 3.12 m/s, commits her heading on frame 1 and slashes once with her scalpel on frames 12–17. She continues forward through frame 36 if the lane is open. Petre bounds at 3.04 m/s and locks his heading and distance on frame 10. He travels up to 4.1 m over frames 17–37, strikes once on frame 38 and slides up to 0.58 m on a miss. He recovers through frame 76. Shota hovers at 3.59 m/s and locks on frame 12. He accelerates on frame 14. His claws can connect once during frames 18–25 before he drifts back into a hover. Elizabeth runs at 3.21 m/s, commits on frame 1 and steps up to 1.48 m. Her right hook can hit once during frames 13–19. Rumpelt dances at 1.45 m/s, commits on frame 3 and rushes up to 3.57 m. His right, left and descending right swipes each deal one third damage on frames 20–24, 29–33 and 38–42 respectively.

## Attack demo room

Open [MutantDemoRoom](../../Assets/_GoodCopBadCop/_Scenes/MutantDemoRoom.unity) by itself in the Editor and press Play. Choose **Solo** for first person. **F2** switches the attack to a stationary teammate using the player prefab variant. Walk around the target to watch the hit from another angle.

For co-op, open the same scene on both machines. One person chooses **Host on LAN** and the other enters the host’s IPv4 address and chooses **Join**. Use a trusted LAN with UDP port 7791 available. The host can cycle the target between connected players. Only the selected player draws attacks.

| Host control | Action |
|---|---|
| Left / Right | Cycle the 29 suspects, starting with Rumpelt |
| F2 | Change the player under attack |
| Enter | Restore health, return everyone to their marks and launch the selected mutant |
| Backspace | Stop the encounter and reset |
| F1 | Hide or show the local panel on either peer |

The white stripe marks the victim’s start. Orange ticks mark metres. The demo uses the direct full-mutant spawn path and runs until reset. The room-only player variant omits voice chat and carried exam props. No campaign progress or booth sequence is needed.

## First three encounters

Try all three at the same starting distance, with the same health and damage. Put the player in a lane with a side exit. Each encounter should teach a different use of that exit.

| Suspect | Loop and transition into attack | Proposed key poses at 30 fps, starting at attack frame 0 | Test for a fair miss |
|---|---|---|---|
| **Pavle Asatiani · Butcher** | Hunched and off balance. His oversized left arm hangs low, lunges ahead, then swings wide. His right tentacle lashes up and drops on a different beat. Vary the swing across two strides. | 0 plant, 3 lock facing, 6 arms spread, 20 hold wide, 30 crush inward, 36 start pulling apart, 60 resume chase. | Back out of the short, broad crush. A small sidestep should still get caught. He stays planted while untangling. |
| **Jana Sokolova · Florist** | Sways slowly down the aisle. Hands cradle an invisible bouquet. She tilts toward her partner, then covers the last few metres in a frantic straight run. | 0 hands open, 15 chin lifts and heading locks, 21 rush starts, 34 arms close at the end of the rush, 60 she finishes swaying alone. | Step across the aisle after the chin lifts. She passes the player and hugs empty air. Only the closing embrace hits. A wall cuts the rush short. |
| **Bidzina Chkonia · Card player** | Shuffles diagonally, counting on his fingers. Deals from either hand. A raised fist means one extra beat before the deal. | 0 presents hand, 9 open palm locks aim or fist holds, 18 quick palm strikes or fist opens and locks aim, 27 delayed palm strikes, recover for 24 frames after contact. | Keep moving until the palm opens, then reverse. The delayed version can track an early dodge. Both versions show the choice before impact. |

These timings are starting points. Give the windup enough screen time on a remote client. If the hand pose is too small to read, lift the entire elbow on the delayed deal. Never hide the outcome behind a random roll after the tell.

## Cut off the player's route

| Suspect | Chase silhouette and decision | Attack tell and impact | Escape and opening |
|---|---|---|---|
| **Dionise Chkonia · Professor** | His left hand traces a figure eight as he runs. The extra arm stays folded back. He aims ahead of a steadily moving target. | Left hand points at the predicted crossing on frame 5. Right arm snaps forward from frame 8 to impact on frame 12 (0.40 s). | Reverse when he points. He stays facing his failed prediction. |
| **Guram Kopaliani · Parking attendant** | Shuffles diagonally toward the player. If they are directly ahead and outside arm’s reach, he can step into the strike. | Waves you through, then drops his arm to the left or takes two steps straight ahead while swinging. Both hit once on frame 23. The forward version commits on frame 2 and travels up to 1.55 m. | Pass on his right for the side block. Sidestep the advancing palm. He has to lift his arm before turning. |
| **Lasha Gagua · Taxi driver** | Leans hard into corners. Builds speed only on an uninterrupted straight. | Dips his shoulder as the spike on his torso lifts. After a 12-frame warning, he charges straight ahead for up to 24 frames. First contact ends the charge. | Break around a corner when the spike rises. He skids for 24 frames on a miss and reels on wall contact. |
| **Nini Bitsadze · Artist** | Runs a widening arc to frame the player between raised hands. | She frames the player with her hands, pulls both arms back and coils her neck to one side. Her head whips across the player’s path. Only the mouth can hit during the sweep. | Move toward the centre of the circle. Her head swings past you before she can turn. |
| **Temur Gelashvili · Woodsman** | Draws the wood axe from behind his hip once when he spots the player. Charges with the axe diagonally across his chest, his enlarged left hand higher on the shaft and his right hand near the butt. | Releases his right hand, raises the axe overhead and steps into a fast one-handed chop. Only the descending blade can hit. | Sidestep when the axe goes overhead. On a miss he has to swing it out to the side to lift it again. |
| **Murat Çelik · Trader** | Trots sideways, offering a hand. Tries to pass just outside your shoulder. | Offered hand curls shut as he draws level. Backhands behind himself on that side as he passes. | Stop short and let him pass out of reach. He has to turn around to haggle again. |

## Make the player change rhythm

| Suspect | Chase silhouette and decision | Attack tell and impact | Escape and opening |
|---|---|---|---|
| **Diko Kozlov · Coal miner** | Limps forward with one arm tucked against his ribs. | Braces, then drives his left shoulder forward in a short lunge. | Sidestep as he braces. He stumbles past and has to catch his weight. |
| **Ivan Tarkov · The Serial Killer** | Smiles and waves with his left hand while concealing his right behind his back. | Stops, tilts his head, then lunges with a single diagonal slash of his right hand. | Move off his line when the wave stops. He lowers his hand and hides it again. |
| **Noe Barbaqadze · Clerk** | Sprints straight at the player with his arms folded and gaze fixed. | Bends his knees and leans back briefly, then drives his forehead forward in four frames. His arms stay folded. | Sidestep as he leans back. He stays bent over for a moment before breaking into another sprint. |
| **Tina Meskhi · Accountant** | Glides forward with crossing steps and her face turned toward the player. | Drives straight out of her crossover step into a long right-arm thrust. | Sidestep as her right shoulder comes forward. She stays bent over while she retracts her arm. |
| **Sandro Kakhidze · Mechanic** | Runs with his left arm swinging freely until he braces his right forearm. | Twists to his right, whips his arm straight out in front and keeps it extended through the turn. | Get outside his reach when he plants. He folds forward after the spin. |
| **Mzia Kakulia · Seamstress** | Shuffles toward you with her head tilted and both arms open for a hug. | Just as her hands start to close, she pulls her right hand back and slaps across your face. | Back away as her right hand rises. Only the slap can hit. She drops her arms and stoops before opening them again. |

## React to what the player does

| Suspect | Chase silhouette and decision | Attack tell and impact | Escape and opening |
|---|---|---|---|
| **Gvantsa Edisherashvili · Student** | Sprints with quick head checks, then frames her face with both hands and crouches. | Locks onto the player’s position and dives straight ahead with both hands out. She covers five metres in 0.87 seconds. | Sidestep when she crouches. She cannot turn in the air and needs time to push herself up after landing. |
| **Ia Lomidze · Librarian** | Walks unnaturally fast with her arms hanging rigidly and her eyes fixed on the player. | At close range her arms fly up and both hands snap inward around the player’s face. | Sidestep as her arms rise. She pulls her hands down and apart before resuming pursuit. |
| **Ksenia Darnik · Student** | Skips toward you, spreading her arms before a two-footed leap. | Clings to the shoulders, bites the neck once, then pushes off and lands backward. The player braces against her, recoils at the bite and pushes her away. | Sidestep the leap. Only a confirmed latch stops movement. Look remains available. Movement resumes at push-off. |
| **Irina Kakulia · Nurse** | Runs with one hand steady at pulse height. Accelerates briefly when her target takes damage, with a cooldown. | Fingers stop fluttering. Steps to the target's exposed side and jabs inward from there. | Turn across her approach before the jab. She checks her own wrist on a miss. |
| **Shorena Maisuradze · Teacher** | Runs with her upper arms flailing overhead while her lower arms rake underneath. | Steps forward and swipes right then left, twisting through both swings. | Dodge across the first swipe and keep moving through the return. |
| **Nona Beridze · Census recorder** | Marches straight at the player with her gaze fixed ahead. | Raises her right arm without stopping and swings overhead, trailing her left arm behind her. | Sidestep as she raises her arm. Her hand follows through to the floor. |

**Ksenia’s timing.** At 30 fps the preview shows a latch at frame 56, bite at 69 and push-off at 84. On a server-confirmed catch, sync the player reaction and Ksenia’s animation to the same clock. Block only the caught player’s movement for those 28 frames, leaving camera look available. A miss never locks the player. Deal damage once on the bite if still attached. Release the hold immediately on interruption, knockback, death, disconnect or despawn. Expire the lock at push-off even if the release cue is lost. Preserve unrelated movement restrictions.

## Change the danger at close range

| Suspect | Chase silhouette and decision | Attack tell and impact | Escape and opening |
|---|---|---|---|
| **Chichiko Beridze · Salon owner** | Prances toward one ear with his forearm shears snipping. Switches sides after a miss. | Tilts his head, opens the blades and lunges to snip at head height. | Sidestep after his head tilts. He pauses to inspect the result. |
| **Emzar Jalaghonia · Assistant beekeeper** | Pattering steps with a buzzing swarm circling him. | Plants his feet and raises his right arm. Bees stream from his hand to pursue one moving target. | Break around solid cover or outrun them until they disperse. A caught player swats at the bees and can still run. |
| **Luka Tsereteli · Schoolchild** | Walks fast, head tilted to one side, elbows bent and hands swinging loosely. | Straightens his head, plants his feet and whips his right arm across, then his left. | Back out of reach when his head straightens. Wait for the second swipe before closing in. |
| **Mariam Beridze · Aspiring doctor** | Runs straight at you, scalpel low in her right hand. | Lifts the blade and slashes diagonally across her body without breaking stride. | Sidestep as the blade rises. She runs past on a miss. |
| **Petre Dolidze · Hermit priest** | Drops onto his hands for two bounding strides like the dog he lost, then rises to listen. | Head cocks sideways. Pounces to a fixed patch of ground and strikes on landing. | Move off the landing patch. His hands skid and he takes time to stand. |
| **Shota Eradze · Priest** | Floats above the floor with his head tilted and his tentacles moving. | His jaw opens and his eyes glow as he rises, then he swoops forward with both hands. | Sidestep as the jaw opens. He commits to a straight line and drifts past on a miss. |
| **Elizabeth Holmes** | Runs straight toward you with a sideways lean and her left arm hanging loose. | Plants her left foot, straightens and swings a right hook across your path. | Step back as her right arm rises. Move past her during the follow-through. |
| **Rumpelt** | Dances toward you on his toes, swiveling his knees and letting his wrists hang loose. | Breaks into a rush and steps through three quick swipes, right, left, then a descending right. | Sidestep as he breaks out of the dance and stay clear until the third swipe passes. |

## Other suspect records outside All Suspects

Keep these as optional designs for scripted encounters. Preserve existing guard, event and special encounter roles.

| Record | Movement and attack | Player response |
|---|---|---|
| **Vladislav Syrnikov** | Walks straight through your space with chin raised. Rolls his neck, then shoulder-checks twice along the same line. | Flank him during the neck roll and wait out the second check. |
| **Soldier** | Advances in short tactical bounds. At a heel click, braces for a straight two-handed thrust, then backpedals. | Sidestep at the click and follow his retreat. |
| **Farmer** | Plods in furrows, turning sharply at each end. Reaches forward and rakes a strip back toward his boots. | Cross the furrow while his arms extend. |
| **Irakli** | Elbows flutter like wings while he glides in a figure eight. Folds his arms and dives through the crossing. | Leave the crossing when the wings close. |
| **Female Cultist** | Circles clockwise, then plants one knee and sweeps inward with both arms. | Move outside the orbit as the knee drops. |
| **Male Cultist** | Runs backward toward you, glancing over alternate shoulders. Arches into a backward head strike. | Leave on the side opposite his last glance. |
| **Temporary Cultist** | Copies the target's last few steps with a delay. Claps and retraces the final step as a stomp. | Keep moving beyond that step. |
| **Ocho · booth encounter** | Takes exaggerated stage bows while approaching. Presents one side with a flourish, then lunges to the other. | Move toward the flourish. Keep the bespoke encounter intact. |

## Animation and gameplay handoff

**Scope.** Begin at free pursuit, including direct activation and the handoff after a booth breach. Keep normal walks, drunk and sick overrides, transformation dialogue, window banging, climbing, doors, fence attacks and unrelated mutant spawns intact. A missing profile keeps today's behaviour.

**Clip brief.** For each pilot, block an in-place chase loop, a readable windup through contact, and a recovery that blends back onto the correct foot. Bidzina needs both timings. Jana needs a separate rush segment. Use the fully mutated rig referenced by each suspect prefab for every preview. For Pavle, use [Mutant Butcher T-Pose](../../Assets/_GoodCopBadCop/_Models/Mutant%20Versions/Mutant%20Butcher/T-Pose.fbx). Check the enlarged arm and tentacle from the front and side. Mark foot plants, heading lock, impact and earliest turn on the timeline. Match stride length to agent travel. Use body motion to carry every cue even if facial animation or audio is unavailable.

**What can be reused.** [SuspectCharacter](../../Assets/_GoodCopBadCop/_Scripts/Suspect%20Controller/SuspectCharacter.cs) hands off to [MutantEnemy](../../Assets/_GoodCopBadCop/_Scripts/Enemies/MutantEnemy.cs). It already chooses between two attacks on the server, sends the choice to clients and schedules a delayed hit. [MutantAttackHitbox](../../Assets/_GoodCopBadCop/_Scripts/Enemies/MutantAttackHitbox.cs) checks a sphere at the attack point and stops at the first valid victim. Inspect the effective controller on each prefab before overriding the [NPC controller](../../Assets/_GoodCopBadCop/_Animators/NPC.controller) Run and Mutant Attack clips. Verify a second state exists before enabling it. Isolate overrides to the transformed instance.

**Build in this order**

1. **Planted contact.** Start with Pavle. Tune the forward sphere where the mutant arm and tentacle meet. Add a facing check if it catches players behind him. Hold movement through recovery on both hit and miss. Store per-suspect clip choices and timings alongside the suspect's data. Keep runtime state per enemy.
2. **Timing and aim.** Add Bidzina. The server chooses the variant before the tell, snapshots heading at the authored pose and releases movement after recovery. Reuse timed beats for Noe and Tina. For Ivan, lock his aim as the wave ends. Only the outward slash can hit.
3. **Committed travel.** Add Jana. The current planted windup needs a distinct travel phase. Move along a clear navigable segment, stop at obstructions and check contact at the actual endpoint. Lasha needs a swept check during travel. Petre checks only on landing. Keep a short, clearly signalled stationary alternative when there is no valid route.
4. **Special geometry and decisions.** Prototype arcs, minimum reach and multiple victims with visible debug shapes before polishing those clips. Limit all shapes by solid cover. For Shota, track victims once per attack. Test any prediction, orbit or flanking destination in a narrow booth exit, with a direct pursuit fallback if unreachable.

**Acceptance checks.** Record the same encounter on host and remote client. Join mid-windup and check the correct variant, heading, phase and remaining time. Keep damage on the server. Cancel pending contact on death, despawn or interrupting knockback. Check protected players, soldiers and escorted villagers, and ensure closed shutters and walls block hits. Test solo and with two targets crossing. Compare the three pilots without audio or nameplates. Players should be able to describe what warned them, why they got hit and when they could safely pass.
