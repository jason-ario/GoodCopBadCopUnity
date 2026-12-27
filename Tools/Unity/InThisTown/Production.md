# Two Taps

This first cut uses 34 seconds of in-game animation and a timed silent read. The recording script is in Docs/Marketing/TikTok/TwoTaps/Record.txt. Record the inspector dry and leave the two final glass taps to Foley. Keep the last look unexplained. Retiming the voice requires updating Words.txt, Shot and the contact frames in Edit.py together.

Run python3 Tools/Unity/InThisTown/Build.py /private/tmp/TwoTaps.cs from project root to combine the episode with the SecondSuspect camera rig. Use the compiled script through Unity Pipeline in a dedicated offline Main Quick Play session. Call CheckpointTake.PrepareNight once and wait for Glacial Blue - Night. Call CheckpointTake.Render with width 1080, inclusive first and last frames, step 1 and a fresh absolute folder. Use frames 0–1019 in batches of 170. End the dedicated shoot. The original takes were stored in /private/tmp/townMaster.

Run python3 Tools/Unity/InThisTown/Edit.py with the frame folder using numpy, imageio-ffmpeg and the local checkpoint-short skill. Preserve the current deliverable before re-encoding. The edit uses four desk hits on frames 318, 392, 405 and 680, then glass contacts on 924 and 941. Check the screen positions of the impact accents after any camera change.
