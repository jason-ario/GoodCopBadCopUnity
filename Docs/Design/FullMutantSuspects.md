# Full-mutant suspects

**Design proposal · Free pursuit after transformation**

Keep one human habit alive in each body. The player should recognize Jana by the way she walks down an imaginary aisle, then realize that backing straight down it is the worst possible choice. The habit should be visible through fog, with the sound off, before the first attack.

The [All Suspects set](../../Assets/_GoodCopBadCop/_Data/Suspects/Suspect%20Database/All%20Suspects.asset) has 29 entries. The first 27 designs below draw on their [character records](../../Assets/_GoodCopBadCop/_Data/Suspects/Suspect%20Datas) and [full-mutant lines](../../Assets/_GoodCopBadCop/Localization/Sheets). Two entries still need character direction. The final section covers other suspect records separately. None of these proposals changes who can mutate.

## Production status

Work on one suspect at a time. Preview the attack on the actual transformed rig. After approval, integrate the animation and its server-side movement, hit timing, dodge and recovery before starting the next preview. Check both direct spawns and the booth handoff.

Pavle, Jana, Bidzina, Dionise, Guram, Lasha, Nini, Temur, Murat, Diko, Ivan, Noe, Tina, Sandro and Mzia use their own mutant Animator overrides and the fullMutantStyle field on SuspectData. The server picks Bidzina’s quick or delayed strike before the windup. His delayedAttackController uses the same base controller and shuffle as the quick strike. Dionise leads the target, locks his direction when he points and lunges up to 0.65 m along that line. Guram switches between a planted block and a forward shuffle. The server sends the selected attack and start time to clients. Lasha uses the Corner and Ram clips. His mutant controller retains the other Drunk overrides. The server checks the whole path of each charge step and ends the attack on first contact. Nini locks her facing at frame 10 and sweeps her mouth from frame 18 through 32. The server checks a capsule along the mouth path sampled from her mutant rig. Temur draws once on first pursuit and keeps the axe ready across target changes. His chop locks on frame 13 and steps up to 0.55 m. Only the descending edge deals damage, on frames 18 through 22. Murat locks his passing line on frame 6, leaving the player to his right. The server follows the returning knuckles on frames 19 through 21. Diko locks his direction on frame 10 and lunges up to 1.2 m. His left shoulder can hit once on frames 18 through 22. Ivan walks at up to 1.45 m/s. He locks his direction on frame 20 of the ambush and lunges up to 1.15 m. The server follows his right middle finger on frames 33 through 38. Noe sprints with his arms folded. His headbutt locks on frame 6, closes up to 1.4 m and hits once along the animated head path on frames 11 through 14. Tina locks her aim on frame 2 and steps up to 1.25 m. Her right hand can hit once on frames 8 through 12. Sandro plants and locks his heading on frame 12. His right hand hits once during frames 25 through 40, reaching straight ahead on frame 28. Mzia shuffles forward with open arms. She locks her aim on frame 18. Only her right palm can hit, once on frames 29 through 33. Other suspects retain the standard attack. Gvantsa’s diagonal pounce is in animation review.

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
| **Gvantsa Edisherashvili · Student** | Staccato sprint with quick head checks. Mirrors the target's first strafe, then overcommits to that side. | Frames her face with both hands and springs diagonally into the mirrored lane. | Switch sides once her hands rise. She lands on her palms. |
| **Ia Lomidze · Librarian** | Glances over her shoulder as if reading ahead. On approach she briefly pauses to remember where you stood. | Raises a finger to her lips. Lunges back to that remembered spot after you leave it or the pause expires. | Keep moving away from the old spot. Doubling back walks into the hit. She slowly turns the page. |
| **Ksenia Darnik · Student** | Skips while you're near. When you retreat she stretches both arms out and bounds after you. | Heels lift together. A short forward hop ends in a two-handed catch at arm's length. | Move sideways or pass close beside her during the hop. She holds the empty pose. |
| **Irina Kakulia · Nurse** | Runs with one hand steady at pulse height. Accelerates briefly when her target takes damage, with a cooldown. | Fingers stop fluttering. Steps to the target's exposed side and jabs inward from there. | Turn across her approach before the jab. She checks her own wrist on a miss. |
| **Shorena Maisuradze · Teacher** | Marches briskly with hands behind her back. Raises one finger when the player keeps running away. | Continued flight earns a long step and downward reprimand. If you stop, she stops too, then switches to a visibly shorter slap. | Briefly stop outside slap range, then move when her hand descends. She straightens her cuffs. |
| **Nona Beridze · Census recorder** | Rigid quick march. Turns her head to count visible targets, choosing the nearest uncounted one each cycle. | Salutes the selected target, locks that choice, then strides into a stiff two-palm shove. | Split up and let the saluted player sidestep. Alone, she recounts after each attempt. No mid-swing switch. |

## Change the danger at close range

| Suspect | Chase silhouette and decision | Attack tell and impact | Escape and opening |
|---|---|---|---|
| **Chichiko Beridze · Salon owner** | Prances toward one ear, wrists high and fingers snipping. Repositions to the other ear after a miss. | Tilts his head to inspect the cut, then clips a tight V on the chosen side. | Cross to the opposite shoulder. He pauses to inspect the result. |
| **Emzar Jalaghonia · Assistant beekeeper** | Torso drifts almost motionless over pattering feet. Hands orbit farther out as he closes. | Both hands rise and the humming stops. A single expanding ring passes outward from him. | Stay close inside the ring or get beyond it. His hands fall limp afterward. No lingering damage. |
| **Luka Tsereteli · Schoolchild** | Runs looking backward at something following him. Veers away as he reaches you. | Covers his head and spins into a blind kick behind him as he flees. | Let him turn away. Chasing immediately puts you in the kick. He has to peek before returning. |
| **Mariam Beridze · Aspiring doctor** | Precise fencing steps, one finger measuring the jaw. Keeps retreating to ideal reach if crowded. | Thumb and forefinger line up. A straight jab only hits in the outer part of her reach. | Crowd her before she measures again. She retracts the hand one joint at a time. |
| **Petre Dolidze · Hermit priest** | Drops onto his hands for two bounding strides like the dog he lost, then rises to listen. | Head cocks sideways. Pounces to a fixed patch of ground and strikes on landing. | Move off the landing patch. His hands skid and he takes time to stand. |
| **Shota Eradze · Priest** | Runs upright with arms spread in blessing. Slows dramatically as he reaches a group. | Raises both palms overhead, then kneels and drives them down in a short frontal fan that can hit several people. | Scatter behind him or clear the fan. He finishes the blessing on his knees. |

## Provisional entries in All Suspects

Both character records have blank descriptions and no assigned full-mutant dialogue. These are movement studies pending a story hook.

| Suspect | Chase | Attack and response |
|---|---|---|
| **Elizabeth Holmes** | Body tilted sideways, one hand skimming the nearest wall. Gains ground along a wall, loses pace in open space. | Plants that hand and pivots out across the lane. Pull her into the open to reduce the pivot to a short hook. |
| **Rumpelt** | Folds at the waist on each stride, then springs upright to look for you. | Folds completely still, then topples forward like a plank. Step around his feet and pass while he pushes himself up. |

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
4. **Special geometry and decisions.** Prototype arcs, rings, minimum reach and multiple victims with visible debug shapes before polishing those clips. Limit all shapes by solid cover. For Emzar and Shota, track victims once per attack. Test any prediction, orbit or flanking destination in a narrow booth exit, with a direct pursuit fallback if unreachable.

**Acceptance checks.** Record the same encounter on host and remote client. Join mid-windup and check the correct variant, heading, phase and remaining time. Keep damage on the server. Cancel pending contact on death, despawn or interrupting knockback. Check protected players, soldiers and escorted villagers, and ensure closed shutters and walls block hits. Test solo and with two targets crossing. Compare the three pilots without audio or nameplates. Players should be able to describe what warned them, why they got hit and when they could safely pass.
