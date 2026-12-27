# The Mimic

A continuous 30-second shot at 30 fps. The outside character uses Giorgi's player rig with the project's ReplacementFace shader applied to his original head texture. The shoot exports the generated albedo to Shorts/Mimic/Giorgi-Replaced.png. The inside hands use the first-person Giorgi Arms rig. The cold exterior uses Glacial Blue – Day with extra snowfall on the temporary capture emitter.

## Capture

Use an idle editor with Main open. Start an offline Quick Play session, let the services initialize and run the following from the project root. Use a fresh output folder for each take. The render is synchronous and occupies the editor for roughly a minute.

```sh
unity command script run --file Tools/Unity/Mimic/MimicTake.cs --entry MimicTake.PrepareDay
# Let the daylight settle before rendering.
unity command --timeout 600 script run --file Tools/Unity/Mimic/MimicTake.cs --entry MimicTake.Render --args '[1440,0,899,1,"/private/tmp/GiorgiMimicFinal"]'
```

End the dedicated Quick Play session after the shoot. The environment changes are temporary.

## Edit

Run with numpy, imageio-ffmpeg, Impact and the installed checkpoint-short captions helper. Edit.py reads two dry Sound recordings in Shorts/Mimic, mixes the project Foley and writes a captioned The-Mimic.mp4 plus The-Mimic-Clean.mp4 with game sounds only. Words.txt holds absolute word onsets in seconds. Keep the matching Sound files with the recordings. Rebuilding replaces the edit in Shorts/Mimic.

```sh
python3 Tools/Unity/Mimic/Edit.py /private/tmp/GiorgiMimicFinal
```

The first wave leads by 0.51 seconds. The delay shrinks through the fist sequence, then Giorgi raises two fingers 0.66 seconds before the player. The camera looks down to follow the red stamp, then returns to the opening wave.
