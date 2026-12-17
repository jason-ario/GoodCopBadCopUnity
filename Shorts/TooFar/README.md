# I think I’ve gone too far

Use Timing Guide.mp4 to rehearse and Too Far.mp4 for the edit. Both contain the same 48 kHz stereo backing track. Sound.wav is a separate copy for mixing. Mute the video track’s audio if you use the WAV. Voiceover.srt is a timing draft. Adjust it to the recorded delivery.

## Rebuilding

Run from the project root with Main open in Edit Mode and no active Anomaly Lab simulation. Capture runs synchronously in Unity and can occupy the Editor for several minutes. It renders into /private/tmp/georgieRushes and replaces the numbered frames on each run.

```sh
unity command script run --file Shorts/TooFar/Capture.cs --entry TooFar.Main --timeout 300
python3 Shorts/TooFar/Edit.py
```

The capture should report 1100 frames. The Python edit expects FFmpeg with libass and libx264. Set FFMPEG to an executable path if necessary. The capture uses the host appearance and default inspection hat, samples the player rig, and stages symptoms on the Gambler. It uses the Main scene background and a temporary additive scene for the actors. No network session or recorded speech is required. The temperature label in the guide is an editorial overlay using the suspect’s configured fever value.
