# Campaign audit

2026-12-29 source and Main scene review — removed Day 3’s two forced full mutants and the day override settings. Normal shifts allow at most one randomly drawn turned resident on a 50% roll. Scripted encounters and feral intruders are separate. Playthrough pending.

Day 1 bus stop gate reviewed 2026-12-27 in Main.unity and gameplay source at `3c6464dfe` with local changes. Full inventory last reviewed 2026-12-26 at `6a6923508`.

**8 authored days, 5 partial days, 2 basic shifts.** Main has 15 registered days. Day 9 is the next gap in the main storyline.

## How to maintain this file

Update the review date and affected rows when gameplay changes. Check the active scene, prefabs and shared systems as well as the day script. CampaignManager collects direct children in Main. A numbered script alone does not register a day.

Count a day once when its main playable event and supporting mechanics are implemented and wired. Record the date and evidence below. Keep later polish, fixes and branch outcomes separate. A partial day has specific content without a main event. A basic shift has only recurring systems. Track playthroughs separately with date, build, route, host/client coverage and any blockers.

## Campaign inventory

Direct Day 5 playtest starts receive 100 coupons. Normal campaign progression keeps the team's earned balance.

| Day | State | Implemented content |
| --- | --- | --- |
| 1 | Authored | Bus stop gate unlocks at first clock-in. Vlad and booth tutorial, documents, verdicts, soldier encounter, mutant attack and cleanup |
| 2 | Authored | UV and mutation checks, disposition chart, mail, tool locker, dead animal investigation and first-kill Ocho encounter |
| 3 | Authored | Vitals, Vlad aftermath, cleanup, HQ outage call and fuse box repair |
| 4 | Authored | Replacement voice, mail delivery and Ocho breach. Both demo-ending flags are off. |
| 5 | Authored | Lamp Day procession, cult recruitment and gate disturbance, behavioral anomalies. 2026-12-29 corrected supply box to Behavior notebook. Three Day 5 unlocks verified in Play Mode, fresh delivery pending. 2026-12-31 residents stop during attacks, flinch and counter without dying. Their counters cannot finish a mutant. Players must clear each attack. Moved vigil decorations outside the military yard, fixed hanging carpets and shortened the bridge. Local Day5LampDayProcession host check at 2× speed reached Arrived with 16/16 alive in 191 game seconds. All 16 stopped at each of six attacks. Observed a hit reaction and 0.5 HP counter per encounter before scripted kills released the crowd. Bridge navigation and player-sized controller traversal passed. A second local host check with attacks disabled and scripted arrival confirmed two male performers, lead lute, continuous song playback into the bonfire and looping. Reviewed revised bridge masonry and water mist from the crossing. The campfire and six other POI caches each dispensed two reachable items once. The campfire lid and two pickups were captured in checkpoint JSON, and restoring the lid kept the other six caches available. Full disk reload and multiplayer playthrough pending. Added the bell ringer trial before completion. The seven gate actors return from the tree line. Approaching Irakli triggers the unmasking. The player can pass, kill or use equipped cuffs and escort the prisoner to intake. The outcome changes the conversation at the fire. Host checks from a staged end of march verified mercy, cuff consumption, following and admission with a jump to intake. Tested death through both dialogue voting and the weapon hit handler. Final run settled all 16 residents. The witness registered 110 radiation and 49.5 °C target temperature in Play Mode. Verified the gold marker, kneeling shot, masked and revealed models, the original post-verdict pause and the fearful response. Saved the softer water fog and checked it in Play Mode. Checked the native dialogue, mercy vote and unobstructed kneeling shot in Game view. Adjusted the lute grip and checked strumming from the front and side. Verified both bell ringer models in Play Mode with head-tracked framing, double-sided robes, and nine tumors and six tentacles revealed on mask removal. Checked the wrist grip through the reveal and the Ambient v1 cue from the opening address through the verdict, fading back to the choir on mercy. Staged host runs verified the seven cultists start their approach in the last 11 metres of the march, the bell ringer accepts each verdict, and Irakli questions each choice. Verified pass and kill through dialogue, plus equipped cuffs, escort and admission after jumping to intake. The choir now waits 30 seconds after the last departure. Two torchless cultists drag the dead bell ringer into the woods. Verified 13 simulated bodies and two wrist anchors from pickup through the climb, with despawn at the exit. Eased both grips in physics steps, damped the initial lift and delayed the turn. Checked pickup and pivot in two offline host runs including a 20 fps capture setting. Checked the centered push-in during unmasking at six points, from 2.43 m to 2.06 m. The 42 hanging lamps share a textured kerosene lantern mesh and instancing-enabled material. Checked both sides and the approach at dusk. Removed the 16 floor carpets and kept the hanging screens. Staged host checks confirmed 16% twitch weight while alive, zero on death, and silence before the choir resumed. Checked field-bed admission on Day 5, then invoked the ward refresh for Days 6 and 7 with a serialized patient key. Radiation returned from 110 to 10, the growths cleared, and the bed emptied. Checked distinct recovered faces for both ringer models from the front and side in the ward. Full overnight save/load, remote client and morning-to-night run pending. 2027-01-02 added three First Root sentries on all days. The shared Lamp Day verdict grants passage for mercy, keeps the outsider warning for custody, or triggers hostility for death. Hitting a guard also turns the watch hostile. Checkpoints store standing and same-day casualties. Local Day 6 host probes with staged verdicts confirmed warning, damage on trespass, safe passage, hostile pursuit, retreat, and a defeated sentry missing after JSON restore. Full campaign and remote client checks pending. After the heightmap and camp pass, all three approaches and the camp path returned PathComplete. The host renderer reported 1,536 instanced parts in 138 draws near the grove and 546 in 115 draws at 81 metres, with sentry renderers culled at distance. |
| 6 | Authored | X-ray feed and controls unlock together on Day 6. Internal anomalies and district radio repairs. 2027-01-02 restore the archive breaker, patch and tune the studio, align the tower relay and return after the Watcher. The protected operator strains against the belts, breaks free and splits the news desk. The fan shatters the booth window. He stalks through breakable furniture at 1.5 m/s. At half health the hook lashes up to 5.9 m along a locked heading. Sidestep the lash. Overload the transmitter to stun him. Defeat ends the mission and the repeating 93.7 FM bulletin. Offline Play Mode verified repair order, captive protection, breakout, route through the desk, overload, rupture lighting, lash damage, dodge and completion. The save and Netcode payload retain broken props. Live co-op and full campaign continuity pending. |
| 7 | Authored | Replacement Vlad appears with the replacement face and no arrival glitch or sting. He opens the queue and teaches contraband sorting with his own three belongings at the window. He jokes about his break, returning to his old work and his Day 2 warning at the locker. No clock-in briefing. Bribes, camera anomaly and bakery investigation remain. |
| 8 | Authored | Hunting board and first two contracts, evacuation order, radiation survey, roach nests, water repair, rabbit encounter and farmer decision |
| 9 | Partial | Hyperactive, distracted and laughing anomalies. Farmer symptoms can begin. |
| 10 | Partial | Hunt two mutant rabbits for 20 |
| 11 | Basic | Shared midgame difficulty band begins |
| 12 | Partial | Hunt three sea monsters for 75 |
| 13 | Partial | Farmer outcome depends on Day 8 |
| 14 | Basic | Recurring shift only |
| 15 | Partial | Delayed farmer mutation. Generic campaign completion follows the last registered day. No dedicated finale found. |
| 16–30 | Unregistered | Script placeholders only |

Daily faxes list only newly unlocked anomalies. The Day 8 evacuation and Days 13 and 15 farmer updates no longer appear on the fax. Verify mission discoverability separately.

### Day 8 consequences

| Choice | Day 13 | Day 15 |
| --- | --- | --- |
| Evacuate | Vacant farm and resettlement confirmation | Vacant |
| Leave water contaminated and let him stay | Mutated | Mutated |
| Repair water and let him stay | Harvest gift | Mutated |
| Quarantine | Quarantined until the detention period expires, then vacant | Same duration rule |

## Implementation milestones and pace

Dates below are local calendar dates with Git evidence of the features together. Multiple days may land in one batch. They do not measure hours worked or the date QA finished.

| Day | Evidence date | Evidence | Codex attribution |
| --- | --- | --- | --- |
| 1–4 | Before review window | Existing campaign baseline | Excluded |
| 5 | 2026-12-07 | Lamp Day `4f389165c` and cult gate `b927f12bd` | Earlier implementation unconfirmed. Later Codex fixes excluded. |
| 6 | 2026-12-20 | X-ray `178ce7c14`, radio logic `bc4744b88`, studio in Main by `d182bdb09` | Codex session “Map day-six radio station event” |
| 7 | 2026-12-24 | Inspections `1424d4fca` and bakery `3a34d0707` | Codex sessions “Find day 7 game status” and “Summarize day 7 work” |
| 8 | 2026-12-24 | Board `156d1ef36` and farmer `3485479f3` | Codex session “Add day 8 hunting board” |

On 2026-12-26, the available Codex project history covered December 17–26 inclusive. Three newly authored days in ten calendar days gives **2.1 game days per week**. The four-week window from November 29 through December 26 has three confirmed Codex milestones, a lower bound of **0.75 per week** because earlier attribution is incomplete. Count only days with Codex implementation evidence. Git authorship alone cannot identify the tool or establish exclusive use. Recalculate over a rolling 28 days as coverage improves.

## Verification and follow-up

- 2026-12-29, Main, offline Quick Play with no save slot. Recording Mzia’s death switched the interactive bakery counter to Tengiz. He also reached the checkpoint through the scripted suspect walk-in. Edit Mode tests cover the handoff across replacements, loss of both keepers and the Day 7 case outcomes. The full Day 7 sequence, save restore and remote clients remain unverified.

- 2026-12-27, Main, offline Quick Play with no save slot. Applying progression through Day 2 unlocked Split Jaw as the sixth Physical checkbox. Toggling it set bit 5 independently of Documentation. Sandro, Nini, Lasha and Chichiko kept Black Eyes through jaw changes with the worm and UV effects active. This check used direct progression and anomaly activation. It did not cover a full campaign, save restore or a remote client.

- 2026-12-27, Unity 6000.7.1f1 Main, offline host. Gate (12) rejected interaction before Day 1 clock-in and opened after TryStartShift. Setting Day 2 directly left it unlocked before work. Save restore and remote clients remain untested.

- 2027-01-01 Day 7 revision. Standalone runtime compilation passed. 1,000 isolated queue and sorting simulations passed with stubbed Unity dependencies. Offline Day 7 Play Mode verified Vlad first, replacement head texture and visible replacement eyes, all 16 lines, inspection cutaways and paperwork handoff. Replacement arrival glitch event and sting removed. Manual sorting, verdict and remote co-op still pending.
- 2026-12-26 source review only. Prior Codex sessions report Day 6 studio and Day 8 mission walkthroughs, Day 7 bakery footage and a host plus two clients for item inspection. No full campaign sign-off recorded here.
- Verify Days 1–8 in sequence, including save/resume, late join, clock-out and next-day transitions. Check each farmer route through Days 13 and 15.
- Inspect the Day 2 and 4 mid-shift entries and Day 3 pre-shift entry. They reference NetworkObject components instead of IDailyTask. Separate triggers exist. Check for duplicate objectives before rewiring.
- Confirm whether Day 3 should have a breach. The script comments describe one, but Main disables it. Day 4 is the only enabled scheduled breach.
- Review recurring content coverage. Newspaper assets stop at 4, scheduled mail runs on 2 and 4, and authored supply deliveries stop at 6 apart from Day 8 cuffs. Latest anomaly unlock is 9 and latest hunt is 12.
