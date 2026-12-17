# Uncanny Valley Checkpoint — Booth reactions

Roster implementation and original encounter design

**What did I do to make them react, and what still doesn't add up?** Give the player a way to test that question. Put the tool down, work on the papers and watch where the suspect looks. A careful officer should learn something without having to provoke anyone.

## Authoring a suspect

In the character's **Suspect Data → Booth reactions → Booth Voice**, choose a temperament and write four short lines. Temperature is a possible first reading. Repeat refers to another temperature reading. Distress can follow any scan, so avoid naming a tool there. Recovery plays when the character settles. These lines belong to the individual. Light, delay, partner and Fearful responses draw on shared dialogue.

| Temperament | Example | Repeat multiplier | Pressure per long wait | Casual comment chance |
| --- | --- | ---: | ---: | ---: |
| Steady | Dionise | 0.75 | 6 | 35% |
| Nervous | Ksenia | 1.50 | 10 | 35% |
| Impatient | Guram | 1.00 | 15 | 35% |
| Reserved | Petre | 0.85 | 6 | 15% |
| Playful | Murat | 1.00 | 6 | 55% |
| Defiant | Lasha | 1.35 | 12 | 35% |

The server starts a fresh visit when booth reactions begin. Reusing a suspect cancels any unfinished reaction gesture while keeping active anomaly loops. Fearful uses quiet intervals for clues. Other behavior profiles retain their routine reactions and timed outbursts. Drunk and full mutant encounters retain their separate handling. The examples and proposed features below are design references. Attacks, scoring and a visible pressure meter are outside this rollout.

## Play the same inspection four ways

These are draft performances. Ksenia already talks about the city as though it can think. Guram already jokes about the queue at his parking lot. Keep those voices even when an anomaly is present.

| Beat | Ksenia | Guram |
| --- | --- | --- |
| First temperature reading | Peers at the display. “Can it tell if I’m cold, too?” | “Do I get a receipt?” |
| Officer checks again | Watches the thermometer. “Was I supposed to hold my breath?” | “Same forehead as a minute ago.” |
| Partner repeats it | Pulls back. “I can stand really still. Look.” Goes rigid. | Points at the other officer. “He’s got the number. Ask him.” |
| Both officers switch to paperwork | Watches the tool until it’s put away. Unclenches her hands, then peeks at the papers. | Stops pointing. Checks the queue and mutters to himself. |
| If **Fearful** is active during that quiet interval | Starts to relax, then ducks as if something passed just above her. A little later, tracks the same empty space. “Is it gone?” | Loses his train of thought, ducks and glances up. Tries to laugh it off. “Low ceiling you’ve got here.” Later checks the same spot again. |

Play only a selection of these lines. The emotional progression should still read with the sound off. The overhead glance is one possible authored clue, subject to animation and sightline checks. Vary the focus across encounters so players cannot memorize a single gesture.

### What counts as evidence

- **Cause.** Ksenia recoiling from a bright light is ordinary. Recoiling twice from the same empty spot while the booth is quiet deserves attention. A loud noise, shutter movement or another officer using a tool breaks that quiet interval.
- **Recovery.** A frightened person can stay frightened. Look for a new response with no apparent cause. Slow recovery alone proves nothing.
- **Corroboration.** Give each active behavioral anomaly a second chance to show itself during normal work. Neither a particular line nor a single flinch should settle the verdict. Avoid requiring players to know a named character's usual behavior.
- **Fairness.** Pressure never adds or removes an anomaly, changes test results or changes the correct verdict. An ordinary suspect can cry, complain loudly or fall silent. Those reactions must have a plausible cause.

Suggested guidebook hint for Fearful — *Watch what frightens them. Put the equipment away and follow their gaze.*

## Character direction

Give recurring characters a consistent temperament. Vary patience and talkativeness slightly per visit. Let the anomaly change timing, attention or intensity while the character keeps their vocabulary and mannerisms.

| Temperament | Sensitive to | Under strain | At the limit | Early recovery cue |
| --- | --- | --- | --- | --- |
| Curious, easily frightened — Ksenia | Unexplained repeats, lights, long uncertain waits | Tries harder to cooperate | Freezes, answers in whispers | Starts asking questions again |
| Proud, impatient — Guram | Duplicate work, delays | Corrects the officer | Argues, demands another officer | Returns to dry humor |
| Guarded | Close inspection, sudden noise | Gives shorter replies | Falls silent | Resumes eye contact |
| Playful | Being ignored, repeated checks | Jokes become defensive | Stops joking entirely | Makes a tentative joke |

Use the first two for the prototype. A character's silence can be as meaningful as a line. Suppress cheerful idle chatter while the character is distressed.

## Encounter rules

Track one hidden **pressure** value per visit. It measures how much strain the officers have caused. The character determines how that strain looks. Separately remember recent actions, their source, and any unexplained behavior still due. The numbers below are playtest starting points.

| Event | Proposed effect |
| --- | --- |
| First completed reading with each instrument | Free. Optional comment or physical response. |
| Same instrument within 20 seconds of its previous reading | Add 12, then 18 for each further repeat in the chain. Both officers count. |
| Brief flashlight or UV pass | Free. A squint is enough. |
| Sustained light in the face | After 3 seconds add 4 per second, capped at 20 per exposure. Allow brief aim jitter. |
| Deliberate window hit | Add 15 once per distinct hit. |
| Long wait | At the existing 75 and 150 second beats, add 10 for sensitive characters. Ksenia worries, Guram complains. Waiting alone cannot trigger danger. |
| Quiet work | After 4 seconds without pressure or a startling event, recover 3 per second. Paperwork counts. |
| Departure, verdict or interrupted visit | Cancel queued reactions and clear encounter state. |

Clamp to 0–100. Start at zero. Use comfortable (0–14), uneasy (15–39), distressed (40–69) and overwhelmed (70–100). For the prototype, multiply Ksenia's repeat pressure and Guram's delay pressure by 1.5. Move down a band only after falling 5 points below its entry value to avoid rapid switching.

**Worked example.** Three quick temperature checks bring Ksenia from 0 to 18 to 45. After eight quiet seconds she is at 33 and begins to relax. With Fearful, the same pressure calculation applies. An unexplained startle can interrupt the recovery performance without counting as player mistreatment.

### Choosing a reaction

1. Validate the action and current booth target. Count completed readings once, even when speech is busy. Holding the thermometer on a completed reading is one check.
2. Update memory and pressure. Choose a performance that fits the cause, current temperament and pressure band. Where appropriate, the active anomaly changes the performance or schedules a separate cue.
3. Give scripted scenes priority. Then prioritize safety warnings, anomaly clues, changes in mood, repeat acknowledgements and casual remarks, in that order. Defer a clue if the booth becomes noisy. Drop stale jokes.
4. Pair speech and movement intentionally. Use the existing 35% ordinary temperature line chance as a starting point. Let silent responses remain common. Never repeat a line in one visit. Fall back to movement or silence if the available lines clash with the character.
5. For the prototype, offer the first Fearful cue during a quiet window after an inspection, including a single routine check. If the players keep working, use a natural pause between tools. Offer a second related cue at the next distinct pause. Never delay a verdict to force a performance.

## Later expansion — Easy to Anger

Anger is possible for ordinary people. Reserve a provoked attack for an eligible suspect with the existing Easy to Anger anomaly. Keep this separate from full mutant encounters.

- At high pressure, show an unmistakable boundary through voice and posture. A random threat from the current dialogue pool cannot arm an attack.
- Only arm escalation after the warning has actually played and both officers have had time to react. Require a fresh deliberate provocation. Ignore queued inputs, ongoing tool holds, necessary first checks and waiting.
- Backing off disarms the threat. If the warning is blocked, the suspect leaves or a scripted beat starts, cancel escalation. No attack from a timer or a hidden random roll.
- Prototype the warning and recovery before deciding damage, shutter interaction or scoring. An ordinary suspect at maximum strain must remain inspectable.

## Build and evaluate

**Current foundation.** The shared suspect prefab references the reaction library. The reaction controller handles server decisions, dialogue cooldowns and one-shot animation. Suspect data supports per-character line overrides. The library already has six behavioral profiles and timed outbursts. Its existing random outbursts and idle barks need coordination with the new performances.

**First playable scope.** Ksenia and Guram, with and without Fearful, using the thermometer, flashlight and quiet paperwork. No attacks, scoring changes or visible pressure meter. Use existing animations where possible. Verify any new gaze or ducking motion before relying on it as evidence.

1. Author temperament defaults and a small set of character lines and gestures. Keep visit state out of character assets. Tag lines by context so a generic character override cannot mask a crucial clue.
2. Add a testable pressure and memory service. Feed it validated actions before presentation cooldowns in the existing controller. Check sustained light duration separately from the current flashlight report. Preserve scripted, drunk and full mutant behavior.
3. Have the server resolve each beat once. Track the acting officer for partner-specific lines. Replicate the selected performance to everyone. Late joiners need the current sustained pose and any active warning, without replaying past comments.
4. Add a developer-only trace of action, source, pressure change, performance choice and blocked cues. Compare against what players actually noticed.

### Playtest checklist

- [ ] Run all four character and anomaly combinations with routine checks, repeated checks and a quiet interval. Shuffle the order and hide the condition.
- [ ] Ask players what caused the reaction and what they would do next before revealing the answer. Record false accusations of ordinary Ksenia and missed Fearful cues separately.
- [ ] Confirm careful players can see a clue without excessive inspection. Confirm a noisy partner cannot accidentally create an unexplained cue.
- [ ] Verify rapid repeats count during dialogue cooldowns, held readings count once and recovery resets between suspects.
- [ ] Compare solo, host and remote officer behavior. Check simultaneous actions, a late join, scripted interruption and departure.
- [ ] If players classify by intensity alone, revise the cause and recovery cues before expanding to more personalities or attacks.
