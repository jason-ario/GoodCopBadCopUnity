# The Mimic, camera lean correction

The shot stays in first person for 900 frames. Giorgi trails by one frame through the opening wave, camera lean and hat test. His empty palm lights up when the flashlight disappears. The count starts in sync, then he leads the unscripted sign by 11 frames. His fist pulls the inspector toward the red stamp. The free hand tries to stop the lift, waves against the inspector's will, then points back before the opening repeats.

The left palm is reflected from the player’s stamp grip across the plane of the glass. The original dialogue timing stays intact. Recording-Cues.txt in Shorts/MimicV4 gives the voiceover timings.

The viewpoint follows the lean with nine degrees of roll at full tilt. Cinemachine 6D Wobble runs on the shot clock with 0.24 amplitude and 0.15 frequency, reduced during the count and stamp pickup. The final second blends into the opening noise sample.

## Capture

Use a dedicated Main offline Quick Play session with the checkpoint loaded. Let the preset settle between commands. Use a fresh output directory.

```sh
unity command --result-only script run --file Tools/Unity/MimicV4/MimicTake.cs --entry MimicTake.PrepareDay
unity command --timeout 600 --result-only script run --file Tools/Unity/MimicV4/MimicTake.cs --entry MimicTake.OfflineRender --args '[1440,0,899,1,"/private/tmp/MimicV4POV"]'
```

OfflineRender occupies the dedicated editor until capture completes. End that session after capture. For incremental previews, Render schedules one frame per editor update without switching the environment. Let the editor keep running until 0899.jpg appears. Check for failure.txt if interrupted. Short previews of up to 60 frames run synchronously. The shoot borrows the active sky and scene, applies Glacial Blue daylight and fog color around camera renders, then restores the live values. The Replaced face is generated on a temporary copy. The native Holding Flashlight and Holding Stamp poses use the player's authored grip transforms.

## Edit

Run from the repo root with numpy, imageio-ffmpeg, Impact and the local checkpoint-short caption helper. The editor reads the supplied recording from Shorts/MimicV4/mimic.wav and the project sounds. Pauses are trimmed and the opening sentence and left/right cue run at 1.11x and 1.14x speed respectively. Narration.wav contains the edited voice alone. Words.txt gives each word's onset in seconds. The final marker ends the last caption. Rebuilding replaces the two V4 exports.

```sh
python3 Tools/Unity/MimicV4/Edit.py /private/tmp/MimicV4POV
```
