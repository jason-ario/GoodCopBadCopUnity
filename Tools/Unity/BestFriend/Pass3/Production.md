# Best Friend Test, second cut

The two 1080 × 1920 masters run 43.8 seconds at 60 fps. The captioned master contains the three spoken results as one accumulating board. The clean master retains the gameplay decision symbols and has a matching literal SRT. The opening graphic deliberately says “A PSYCHOPATH” when the recording says “a sociopath.”

## Direction

- Start on the kill machine in motion. Stay inside the booth. Turn once to Giorgi, who finishes the sentence. Keep the horizon level. There is no lineup in this version.
- Cut at frames 220, 730 and 1274. Start each visitor from between the two chairs. The lens moves in when a clue becomes visible and settles back to the desk for each decision.
- On the last cut, turn the viewer’s attention to the inspector beside them. The first two decisions establish the viewer’s usual rules. Their choice about this friend determines the result for every combination, including three quarantines. Hold his face in view while all three interpretations appear. Bring back eye contact for the question.
- Use the existing Snowy - Day preset. Porcelain.shader softens the live environmental surfaces and places the distant gray falloff beyond the wire. The character shading, practical lights, snowfall, stamps, shield and live effects remain distinct.
- The mouth parts along lip and chin edges of the two actual baked head meshes. The blade-like teeth, recessed palate and inner membranes follow those edges. The skin and UVs come from the game. Tooth lengths and root spacing vary between the upper arch and each half of the lower jaw. The worm uses the character shader’s eight moving samples. No imported meshes, shaders, scenes or prefabs were changed.

## Capture

Run Take.cs with Unity Pipeline from the project root in a dedicated offline Quick Play session on Main. Leave existing playtests alone. Keep the Editor open. The capture requires one local host, no active save slot, an empty booth and no other recording. All scripted entry points are on CheckpointTake.

1. Run PrepareSnow. Confirm the runtime preset, then CallToWindow. Wait for Tina to stop at the checkpoint. 
2. Run Shoot with width 1440 and an empty absolute frame directory. This starts the actual SuspectController.Kill coroutine. The script samples a continuous independent lens in the booth. The real machine drives its own shield, guns, particles, timing, hit animation and audio source. Wait for Finished in live.txt and for the suspect to despawn. Check whether the onset of the first sound and the shot pose moved after a retake.
3. The selected take had 220 consecutive ticks. The shield was up at the first visible frame. The machine source started at frame 16, the Shot Up state began at 32, and Die followed at 156 after the camera was on Giorgi. The edit uses the machine’s own 50-caliber-mg clip with the recorded onset.
4. Run Master with width 1440, first and last frames inclusive, stride 1 and the same directory. Cover 220–729, 730–1273 and 1274–2627 in batches of about 150 frames. Each batch restores the original materials, lamps and visibility. The lens CSVs provide camera motion checks across batch boundaries. Render is a separate preview entry point using the 30 Hz narration clock.
5. Verify all 2,628 frames and clean up the dedicated session. The stage, material overrides and capture rate should all be back to zero first.

## Sound and edit

The dry reads and matching continuation files are in Docs/Marketing/TikTok/BestFriend and its Pass2 subfolder. Read.txt is the spoken transcript. Words.txt uses guide seconds. At final speed each guide second corresponds to 56.25 output frames. Mix.py rejoins the two performances at the third decision. It uses the game’s own audio clips, without a music bed.

From the project root, with NumPy, Pillow, imageio-ffmpeg, Impact and DIN Alternate Bold available, set FRAMES to the absolute frame directory and run

```sh
python3 Tools/Unity/BestFriend/Pass2/Mix.py
python3 Tools/Unity/BestFriend/Pass2/Edit.py "$FRAMES" --hook
python3 Tools/Unity/BestFriend/Pass2/Edit.py "$FRAMES"
python3 Tools/Unity/BestFriend/Pass2/Edit.py "$FRAMES" --clean
python3 Tools/Unity/BestFriend/Pass2/Verify.py
```

Exports go to Shorts/BestFriend/Pass-2. Earlier cuts remain in their own directories. Use a fresh frame directory for a new shoot and preserve any export you wish to keep before rerunning the encoder.

## Verification of the delivered cut

All capture batches compiled through the Editor's script runner with no compiler diagnostics. These are standalone marketing scripts. No game assemblies or project assets were edited. The active scene was clean on return to Edit Mode. Before shutdown, there were no capture stage objects, no temporary material overrides, no active suspect and no capture clock override.

Tina's prefab reported two warning types on spawn, the unassigned BlackEyesAnomaly head renderer and the disabled NetworkAnimator. Her visible reaction was verified on the main animator in offline play. There were no Unity errors during the recording. Stopping the dedicated session logged 236 NetworkRigidbodyBase.OnNetworkDespawn errors and one missing Volume in GlitchController.OnDisable. These messages were left in the console.

Both delivered masters decoded to 2,628 distinct consecutive frames with matching AAC audio, no black frames and 60 literal subtitle cues. The three biggest frame changes in each version were the cuts at 220, 730 and 1274. The captioned master measured −14.5 LUFS integrated and −1.7 dB true peak.
