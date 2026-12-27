# The Best Friend Test

The captioned master and clean version run 43.5 seconds each at 1080 × 1920, 30 fps. The edit uses 1,392 source frames played at 32 frames per second and resampled to 30. Read.txt is the original spoken copy. Words.txt times are in the guide recording's clock, before the speed change. The opening card deliberately reads “A PSYCHOPATH” while the read and SRT say “a sociopath.”

## Picture

Run Take.cs through Unity Pipeline script run in a dedicated offline Quick Play session in Main. Check for an existing playtest first. Run CheckpointTake.PrepareSnow once, wait for Snowy - Day at dusk 0, then use CheckpointTake.Render with width 1440, first frame, last frame inclusive, stride 1 and an absolute folder. For the first take the folder was /private/tmp/bfMaster. Use a fresh directory for each new cut.

Capture 0–116, 117–246, 247–388, 389–530, 531–678, 679–795, 796–909, 910–995, 996–1118, 1119–1203, 1204–1299 and 1300–1391. Verify all 1,392 JPGs, the current preset and zero temporary overrides after the last batch. Stop the dedicated session only.

Porcelain.shader is a temporary replacement on opaque scene meshes. Keep its depth passes so the fog respects the booth and fence. The capture restores the materials after every call. The actors, teeth, cheek segments, chairs, weapons and stamps are on the temporary stage. The worm samples the baked face triangles along its path. Keep the cheek scratch visible at frames 69–82. Review the reveal at 679–909 and the partner's gaze on 1300–1391. Preserve the 2.12-unit spacing and roughly 15-frame intervals between lineup reveals.

## Sound and edit

The Sound guide read is the WAV under Docs/Marketing/TikTok/BestFriend. Effects come from the game's audio library. Keep only one input WAV there. If replacing the guide, update the word onsets and effect times together, then check gestures and the three vote rows against the new recording. The mix and effects WAVs use the 46.4-second recording clock.

From the project root with numpy, Pillow, imageio-ffmpeg and Impact available, run

```sh
python3 Tools/Unity/BestFriend/Mix.py
python3 Tools/Unity/BestFriend/Edit.py /private/tmp/bfMaster --hook
python3 Tools/Unity/BestFriend/Edit.py /private/tmp/bfMaster
python3 Tools/Unity/BestFriend/Edit.py /private/tmp/bfMaster --clean
```

The clean export keeps the decision symbols, narration and sound effects. Pair it with Best-Friend.srt for literal spoken captions. The primary export already has captions. Back up the exports in Shorts/BestFriend before rebuilding.

