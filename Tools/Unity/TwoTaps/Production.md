# Two Taps • Night Watch

This 22.8-second version follows Giorgi and his sister Nini. Chichiko, Murat, Ia and Shorena appear at the checkpoint alongside the two inspectors. The two final taps have no spoken answer.

## Voice and timing

The voice source is Adam1.mp3 in Docs/Marketing/TikTok/TwoTaps/NightWatch. The mix plays the original 44.1 kHz take at 1.32× with the pitch rise intact. Score.wav and Shush.wav are original Sound cues. All other effects come from the project. Type.py holds frame-accurate caption groups.

> In this town, everybody can see the monsters. Except me. So of course they put me in charge of the checkpoint. Growing up, my sister and I had a code. One tap. Human. Two taps. Monster. I taught it to my partner. Tonight, my sister came running up to the gate. He tapped once. But when I tried to let her in, she shook her head. She pointed at my partner. Then she did this.

## Pass 3

Cut from the monster on frame 76 to Giorgi on frame 77, matching their eyes. Pull back as he puts his palm to his chest on “me” at frame 87. Keep the two words on separate caption cards. Give the last two taps and the partner's shush a clear frame without narration or text.

Use Glacial Blue - Day with snow for every shot, including the checkpoint, the memory and the final reveal. The line “Tonight” stays in the original read and does not trigger a lighting change. The capture uses the same SnowySkybox throughout, with a copy of the game's emitter at Snowy - Day density. The desk lighting eases off on the tap and stamp inserts to protect highlights on the hands. The game presets stay unchanged.

## Revising the edit

Run `NightWatch.cs` with Unity Pipeline in a dedicated offline Quick Play session in Main. Pass width 1440, inclusive first and last frame, step 1 and the same absolute output directory to `CheckpointTake.Render`. Each call cleans up the stage.

1. Call `CheckpointTake.PrepareGlacial(0)` once. Confirm `Glacial Blue - Day dusk 0` and let the lighting settle.
2. Render 0–76, 77–179, 180–247, 248–373, 374–471, 472–575 and 576–683. Check that every batch reports `Glacial Blue - Day | SnowySkybox`.
3. Verify frames 0000–0683 and the six contact cues before ending the dedicated Quick Play session.

The .cue files provide the projected contact points of the actual fingertip. If retiming, keep frames 263, 294, 305, 465, 608 and 624 aligned across NightWatch.cs, Mix.py and Edit.py, and adjust the narration timings in Type.py. The taps on glass close the story. Review the partner's reply on frames 634–683.

Run from the project root with numpy, imageio-ffmpeg and the Impact font available. Back up both edits before rebuilding in the same folder.

```sh
python3 Tools/Unity/TwoTaps/Mix.py
python3 Tools/Unity/TwoTaps/Edit.py /private/tmp/nw3Master
python3 Tools/Unity/TwoTaps/Edit.py /private/tmp/nw3Master --clean
```

The exports are in `Shorts/TwoTapsNightWatch/Pass-3`. Use `Two-Taps.mp4` for the finished cut with word highlights. `Two-Taps-Clean.mp4` retains sound and fingertip accents without text. Pair it with `Two-Taps.srt` for a separate spoken subtitle track. Both edits are 1080 × 1920 at 30 fps with stereo sound. Pass 2 remains available for comparison.
