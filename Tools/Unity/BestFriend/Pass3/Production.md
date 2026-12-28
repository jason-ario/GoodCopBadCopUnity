# Best Friend Test, third cut

The two vertical masters run 43.8 seconds at 60 fps, 1080 × 1920. `Best-Friend.mp4` includes captions and a results board. `Best-Friend-Clean.mp4` retains the decision icons and omits the captions and board. `Best-Friend.srt` follows the spoken words. Only the graphic says “A PSYCHOPATH” while the voice says “a sociopath.”

## Shot order

| Frames | Action |
| --- | --- |
| 0–219 | Begin mid-burst on Chichiko. Retreat inside the booth, then turn once to seated Giorgi. Keep his mouth at rest. His hand gesture, head turn and the grayscale glitch carry the last word. |
| 220–763 | Push in from the two chairs as Sandro reaches the window. Show the split, his attempt to hide it, then the decision. |
| 764–1273 | Follow the worm on Nini’s cheek and let her hand lead the eye toward her temple. |
| 1274–2627 | The inspector beside the viewer covers his mouth, then reveals both symptoms. The last choice determines the result for every path, including three quarantines. Keep the results together until the last question. |

The camera stays level. End the outgoing captions at each cut. The temporary Porcelain material lightens the gray walls and counter inside the booth, with a gradual transition at the window. It keeps the outside wire, snow, stamps, actors and practical lighting distinct. The lighting change is confined to this shoot.

Sandro uses his playable split mesh. The partner uses the custom seam fitted to his different head topology for this scene only. Nini’s cheek animation shares the gameplay worm’s motion and segmented profile.

## Capture in Unity

Use Unity Pipeline with `Tools/Unity/BestFriend/Pass3/Take.cs` in a dedicated offline Quick Play session on Main. Leave existing sessions alone. Start with one local host, save slot −1, an empty window and no capture clock override. Entry points belong to `CheckpointTake`.

1. Run `PrepareSnow()` and check the runtime Snowy - Day preset and SnowySkybox. Run `CallToWindow()` and let Chichiko reach his mark.
2. Run `Shoot(1440, folder)` with a fresh absolute folder. This starts the actual `SuspectController.Kill` sequence. Wait for `Finished` in `live.txt` and for the actor to despawn. The selected take starts in Shot Up with the shield, guns and audio active at a clip position of 0.320 seconds. The log samples five points in the burst. The kill machine disables the solid fragments on each spawned body-hit instance. Its other particles and the shared effect asset stay intact.
3. Run `Master(1440, first, last, 1, folder)` for the rest of the sequence in the same directory. Use inclusive frame ranges in batches of roughly 175 frames. A separate `Render` preview uses the 30 Hz guide clock.
4. Check the lens CSVs, material restoration, capture rate, temporary objects and empty booth. End only the offline capture session you started. Leave the Editor open.

## Audio and assembly

The voice takes are in `Docs/Marketing/TikTok/BestFriend` and its `Pass2` subfolder. `Read.txt` holds the transcript. `Words.txt` uses guide seconds at 56.25 output frames per second of guide time. The edit reorders the two visits, joins the pickup at the third choice and mixes in the game’s effects without music. The first gun sample follows the recorded playhead in `live.txt`.

From the project root, use NumPy, Pillow, imageio-ffmpeg, Impact and DIN Alternate Bold. Set `FRAMES` to the absolute folder containing the live take and rendered frames.

```sh
python3 Tools/Unity/BestFriend/Pass3/Mix.py "$FRAMES"
python3 Tools/Unity/BestFriend/Pass3/Edit.py "$FRAMES" --hook
python3 Tools/Unity/BestFriend/Pass3/Edit.py "$FRAMES" --both
python3 Tools/Unity/BestFriend/Pass3/Verify.py "$FRAMES"
```

Exports replace the corresponding files in `Shorts/BestFriend/Pass-3`. Without `--both`, the default export is captioned and `--clean` selects the clean master. The verifier checks the transcript, shot boundaries, camera motion, burst samples, decoded frame counts, adjacent duplicates, black frames and matching audio.

## Gameplay review

`Anomaly-Check.mp4` shows Sandro. `All-Four-Rigs.mp4` shows Sandro and Nini above Lasha and Chichiko. Each view runs for 240 consecutive frames at 30 fps in offline Main, with Black Eyes and the worm active. UV reveals the veins and the lesion appears afterward. Split Jaw switches off at frame 206 and returns at 225. Read the camera target at the end of the frame, after normal skinning. Forcing a manual render immediately after the mesh swap can read a stale vertex buffer.

## Verification of the original 43.8-second cut

Both exports decoded to 2,628 frames, with matching AAC audio, no black frames and no identical adjacent frames. The largest frame changes occurred at the three cuts. All 60 SRT cues matched the transcript. The captioned video measured −14.5 LUFS integrated and −1.7 dB true peak. All five live hit samples had spray particles and zero active fragments.

Unity compiled in 21 seconds with no errors. SplitJawTests passed 10/10 in 1.15 seconds, SubdermalWormTests 4/4 in 0.57 seconds and DisplacedOrgansTests 2/2 in 0.57 seconds. Four of six separate ExamPageSnapshotTests failed against a page with snapshot rendering disabled. The Physical checkbox was tested directly in offline Main. No remote client was connected.

The final recording had no console errors. There were disabled NetworkAnimator warnings on suspect spawn. Startup logged Steam, Facepunch, BunkerMap and GrabLever errors. The final exit logged 236 NetworkRigidbodyBase despawn exceptions. These also occurred during an earlier stop. The Editor returned to Edit Mode with a clean scene.

## Spaced results and voice recording

Run `CheckpointTake.Outcomes(1440, first, last, folder)` into the `Outcomes` subdirectory of the original capture directory. Use the inclusive ranges 1817–2021, 2022–2256, 2257–2412 and 2413–2494. These inserts use the final 60 fps clock. Each stamp leads into a different consequence. Giorgi closes his fingers around the handle, then lifts the red stamp 3.9 cm clear of the pad. Cut before he stamps a verdict. At 2495 the edit returns to Misha. His eyebrows and eyelids narrow on the final question. In the pass shot Misha stands behind the civilians and his jaw opens while the lens pushes between them. In quarantine the shot starts at the barbed wire and settles with his eyes inside one diamond of the fence. Keep the office chairs enabled for seated angles, including the reverse shot.

For the 44.4-second edit, capture the live opening as above. Master only needs the ranges 220–1816 and 2459–2627 in addition to the four Outcomes ranges. Keep this new take in its own folder. The brighter booth and exterior use the same temporary material override. The edit leaves the scene, NPC and player assets unchanged.

Use `Edit.py "$FRAMES" --both --spaced` followed by `Verify.py "$FRAMES" --spaced` after the mix. This version writes to the Spaced subfolder and leaves the 43.8-second masters intact. The results sit 232 pixels apart. Two 0.30-second pauses extend the edit to 44.4 seconds. The three labels land at approximately 30.28, 33.70 and 37.62 seconds. The last question begins at 41.58 seconds.

Use Voiceover.txt as the read and Record-Over.mp4 as the picture with game sound only. The recording guide omits both the captions and the results board so the wording can change.

## Animated evidence

The Show version keeps the 44.4-second audio and results. Capture with Master as above. The revised ranges are 402–585, 586–763, 944–1117 and 1118–1273. Keep the face CSVs alongside the JPGs. Each contains the frame number, three projected head landmarks and eight cheek samples in normalized screen space.

Sandro raises the bone, snaps his jaw on “eats” at frame 605, chews, then lets the bone fall as he opens his hand. The food source stays ambiguous. Nini's scan sweeps upward from frame 1047. Scan.py uses her projected head axes to draw the radiograph in the edit. The segmented worm moves from the live cheek samples to the edge of the brain on frame 1126. The scan clears before the vote. The effect is specific to this shot.

Run `Edit.py "$FRAMES" --both --spaced --show` and `Verify.py "$FRAMES" --spaced --show`. Review the grip, bite, release and worm movement with captions hidden, then check the word timing in the captioned master. Output goes to Show alongside Spaced.

## Inspector POV and lighter gray set

The current capture supersedes the drawn scan. Use the dedicated offline session above. Master frames 944–1117 and 1118–1273 include a temporary copy of the actual booth monitor, driven by the swivel and aligned to the inspector's eye. Fit the game anatomy to Nini's rig and render the worm through the parasite layer. Use Skeletal until frame 1090, then Organs. The camera renders after skin baking so the body is present on the first frame of either batch. The camera copy uses a high-resolution target and reduced screen brightness. The worm path and timing are directed for the shot.

Use `Edit.py "$FRAMES" --both --spaced --monitor --light` and `Verify.py "$FRAMES" --spaced --monitor --light`. The Light subfolder contains the new masters. The grade raises low-saturation midtones before the captions and verdict graphics. Protect the monochrome hook and the close scanner view. Use --show only with the previous capture that supplied the face CSVs.

## Clear booth revision

Keep the local Quick Play player at the booth mark during the capture. The small set pieces are culled relative to the gameplay camera. For a pickup without the live opening, use the same offline player placement as CallToWindow and open the booth shutter before starting. Check frame 764 for the rail, window sill, counter and pad shadows. Confirm that Nini's hair and shoulder separate from the wire during the push in.

Recapture Master 220–1273 and Outcomes 1817–2256. The take reduces capture fog density to 31 percent of the preset, attenuates window reflections and suppresses the volumetric spotlight haze, then restores the scene. Only the copy of Nini's hair is tinted. Porcelain preserves directional shading and adds contact shadows under the three ink pads. Use `Edit.py "$FRAMES" --both --spaced --monitor --clear` and `Verify.py "$FRAMES" --spaced --monitor --clear` to export and verify Clear.

## 39 second cut

Use the Clear footage with `Edit.py "$FRAMES" --both --spaced --monitor --clear --39` and `Verify.py "$FRAMES" --spaced --monitor --clear --39`. Output goes to Cut39. Pace.py takes 218 frames of pauses out of the mix with short crossfades, then raises the remaining tempo by about 4.5 percent at constant pitch. The picture uses the caption and gesture markers to distribute frame removals across moves. Titles.ass is the pre-retime source for burn-in. Best-Friend.srt uses the final 39-second clock.

## Rabbit reveal and Steam pickup

This version replaces the eating gag. Sandro raises a limp rabbit by its hind legs, holds it beside his jaw on “what he eats” and lowers it behind the counter. The hare is modeled for the take. Its head and ears trail the motion of the carrying hand. Recapture Master 402–585 and 586–763 with the player at the booth mark. Keep the other Clear frames.

Run `Edit.py "$FRAMES" --both --spaced --monitor --clear --39 --steam` then `Verify.py "$FRAMES" --spaced --monitor --clear --39 --steam`. Hare contains 37.6 seconds of story followed by 1.4 seconds of the Second Suspect Steam animation at 60 fps. Use the original recorded Steam tag for both narrated exports. Record-Over keeps only the button click on the card. The simulated click lands at 38.5 seconds.
