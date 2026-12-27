# The Mimic, stamp grip correction

The shot stays in first person for 900 frames. Giorgi trails by one frame through the opening wave, reversed camera roll and hat test. His empty palm lights up when the flashlight disappears. The count starts in sync, then he leads the unscripted sign by 11 frames. His fist pulls the inspector toward the red stamp. The free hand tries to stop the lift, waves against the inspector's will, then points back before the opening repeats.

The left palm is reflected from the player’s stamp grip across the plane of the glass. The original dialogue timing stays intact. Recording-Cues.txt in Shorts/MimicV3 gives the voiceover timings.

## Capture

Use a dedicated Main offline Quick Play session with the checkpoint loaded. Let the preset settle between commands. Use a fresh output directory.

```sh
unity command --result-only script run --file Tools/Unity/MimicV3/MimicTake.cs --entry MimicTake.PrepareDay
unity command --timeout 600 --result-only script run --file Tools/Unity/MimicV3/MimicTake.cs --entry MimicTake.OfflineRender --args '[1440,0,899,1,"/private/tmp/MimicFastMaster"]'
```

OfflineRender occupies the dedicated editor until capture completes. End that session after capture. For incremental previews, Render schedules one frame per editor update without switching the environment. Let the editor keep running until 0899.jpg appears. Check for failure.txt if interrupted. Short previews of up to 60 frames run synchronously. The shoot borrows the active sky and scene, applies Glacial Blue daylight and fog color around camera renders, then restores the live values. The Replaced face is generated on a temporary copy. The native Holding Flashlight and Holding Stamp poses use the player's authored grip transforms.

## Edit

Run from the repo root with numpy, imageio-ffmpeg, Impact and the local checkpoint-short caption helper. The editor reads the dry Sound performance from Shorts/MimicV2 and the project sounds. Words.txt gives each word's onset in seconds. The final marker ends the last caption. Rebuilding replaces the two V3 exports.

```sh
python3 Tools/Unity/MimicV3/Edit.py /private/tmp/MimicFastMaster
```
