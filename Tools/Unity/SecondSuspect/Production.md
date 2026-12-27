# Second Suspect

The 41.6-second vertical cut lives in `Shorts/SecondSuspectSteam`. Keep the first three suspects facing down the fenced lane to the inspector's right. The lens travels backward along the centreline, crossing two bodies before panning through the window. Reserve the push toward the face for Giorgi. Keep his mouth still. The spoken word “sociopath” is deliberately captioned “PSYCHOPATH”.

| Seconds | Picture and performance |
| --- | --- |
| 0–2.01 | Space the queue 1.70 Unity units apart. Start on Sandro, pull through Tina and Lasha, clear the gate and turn right to the window. |
| 2.01–3.90 | Push toward Giorgi seated on the in-game Office Chair. Cut to his left at frame 75. He turns toward the lens, lifts his left hand and points toward the viewer, peaking on frame 90. Desaturate the feed and break up the signal from frame 78 through 116. |
| 3.90–10.74 | Push between the two seated players toward Lasha. Use his generation-one replacement face with one worm moving under his cheek. Ease in as he sways, pan down to the grip around the neck, then push toward the sealed cap. |
| 10.74–13.04 | Drift lower to show the suspect above the stamps and pads. Build the choices as spoken. |
| 13.04–20.90 | Let Tina walk to center. Follow the inspector’s hand as he lifts the ID. Rise to her mask and follow the flashlight beam to her palms. |
| 20.90–23.12 | Repeat the decision framing. |
| 23.12–29.78 | Sandro shields his wound. Widen to show Tina beyond the closed exit gate as he points across the lane. Pan toward her, catch the head shake, then follow her hands as she explains the blood. Leave the accusation unresolved. |
| 29.78–32.10 | Hold for the third vote. |
| 32.10–40.20 | Return to each case with the corresponding verdict. End on Giorgi addressing the viewer. |
| 40.20–41.60 | Cut to the [Steam capsule](https://store.steampowered.com/app/3262820/Uncanny_Valley_Checkpoint/). Follow the cursor down to the simulated wishlist click at 41.10. |

## Camera timing

The [psychological test reference](https://www.youtube.com/shorts/cOHhdz8ESyU) holds the booth while the visitor crosses from the right. Repeat that composition on frames 117, 392 and 694. Each person reaches the mark in 16 frames, then turns over 11 frames. Start behind the two chairs and glide toward the window during the entrance. Keep each interview and vote in one continuous shot. Use the desk, mask and pointing arm to lead into the next detail.

Each camera move uses the cleaned voice clock in seconds. Land on the bottle at 9.25 and the seal at 10.00. Frame the ID at 14.58, the mask at 16.89, the lit hands at 18.55 and the blood at 20.20. Widen on “mask” at 25.94 and arrive on Tina at 27.36. Pull back for “pass” at 10.74, 20.90 and 29.78. Finish the final push on “for” at 39.50.

## Rebuild

Start a dedicated offline Quick Play session in Main and wait for MainSceneLifetimeScope. Run Unity Pipeline's `script run` with `Tools/Unity/SecondSuspect/CheckpointTake.cs` and entry `CheckpointTake.PrepareNight` once. This sets the environment service's night preset and forces dusk in memory. Let the scene settle before running `CheckpointTake.Render`. Pass arguments such as `[1440,0,200,1,"/private/tmp/uvSteamMaster"]` for width, inclusive first and last frame, stride and output folder. Continue with 201–401, 402–602, 603–803, 804–1004 and 1005–1205. Use a fresh output folder for a new take. The camera inherits the gameplay far plane. The Glacial Blue - Night preset supplies sky, ambient light and fog. The shooter refreshes the active preset through the runtime service because a camera inside the bunker receives separate black fog. A copy of the live snow emitter follows the booth and advances on the video clock. Hide the glass glare and early-day construction sign during the capture. Lighting, actor copies, skin overlays and props are temporary. End the dedicated test session after capture to discard its temporary environment settings.

Run from the repository root using Python with Pillow, numpy, imageio-ffmpeg and the local checkpoint-short caption helper. Temporary material copies use source textures with trilinear filtering. Downsample the 1440 × 2560 capture to 1080 × 1920 with Lanczos. The mix uses only the dry narration and project sound effects. The ID insert uses the game card, Tina's ID portrait, name, birth date and expiry with a prop serial number.

1. Run `python3 Tools/Unity/SecondSuspect/Mix.py` to rebuild the audio from `Docs/Marketing/TikTok/SecondSuspect/PQK.wav` and the adjacent `Steam.wav`.
2. Run `python3 Tools/Unity/SecondSuspect/Edit.py /private/tmp/uvSteamMaster` to composite and encode. Add `--opening` for a six-second preview.
3. Check the crossings, cap, UV palms, pointing hand, voting rows and title readability at phone size. The caption source is Words.txt. Each line is one group with absolute word onsets in seconds. Use Impact at 116 with 107% horizontal scale, 9 px outline and the active word in yellow. Keep the vote icons above the text.
