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
| 5 | Authored | Lamp Day procession, cult recruitment and gate disturbance, behavioral anomalies. 2026-12-29 corrected supply box to Behavior notebook. Three Day 5 unlocks verified in Play Mode, fresh delivery pending. |
| 6 | Authored | X-ray feed and controls unlock together on Day 6. Internal anomalies, district radio visit and repair |
| 7 | Authored | Personal effects, contraband, bribes, camera anomaly and bakery investigation |
| 8 | Authored | Hunting board and first two contracts, evacuation fax, radiation survey, roach nests, water repair, rabbit encounter and farmer decision |
| 9 | Partial | Hyperactive, distracted and laughing anomalies. Farmer symptoms can begin. |
| 10 | Partial | Hunt two mutant rabbits for 20 |
| 11 | Basic | Shared midgame difficulty band begins |
| 12 | Partial | Hunt three sea monsters for 75 |
| 13 | Partial | Farmer outcome and fax depend on Day 8 |
| 14 | Basic | Recurring shift only |
| 15 | Partial | Delayed farmer mutation. Generic campaign completion follows the last registered day. No dedicated finale found. |
| 16–30 | Unregistered | Script placeholders only |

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

- 2026-12-26 source review only. Prior Codex sessions report Day 6 studio and Day 8 mission walkthroughs, Day 7 bakery footage and a host plus two clients for item inspection. No full campaign sign-off recorded here.
- Verify Days 1–8 in sequence, including save/resume, late join, clock-out and next-day transitions. Check each farmer route through Days 13 and 15.
- Inspect the Day 2 and 4 mid-shift entries and Day 3 pre-shift entry. They reference NetworkObject components instead of IDailyTask. Separate triggers exist. Check for duplicate objectives before rewiring.
- Confirm whether Day 3 should have a breach. The script comments describe one, but Main disables it. Day 4 is the only enabled scheduled breach.
- Review recurring content coverage. Newspaper assets stop at 4, scheduled mail runs on 2 and 4, and authored supply deliveries stop at 6 apart from Day 8 cuffs. Latest anomaly unlock is 9 and latest hunt is 12.
