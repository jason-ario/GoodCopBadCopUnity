# Pursuit

Run `python3 Pursuit.py` for Pursuit-v2.mp4. It uses the counter take with the delayed handover and Day 1 contrast adjustments, plus the stationary sleeve take with cloth and steps only for quarantine. Use `python3 Pursuit.py --original` to assemble the 360-frame edit at 1080p30 from the original temporary Play Mode frames. Gameplay.cs records the booth and Ocho with `movingDesk`, and the lit trail and quarantine with `walking`. Only the shutter interval uses alternate frames. The lamp is hidden temporarily in the booth take. The cut uses the existing Irina and yard captures and project sound effects.

| Start frame | Action |
| ---: | --- |
| 0 | Irina and thermometer |
| 53 | Red stamp |
| 75 | Partner, shutter and gunfire |
| 142 | Flashlight trail walk |
| 195 | Yard fight |
| 245 | Day 2 quarantine |
| 297 | Ocho breach |

# Trails

Run `python3 Trails.py --12s` for Trails12.mp4 (360 frames), without flags for Trails.mp4 (395 frames), or with `--quarantine` for Day2.mp4 (165 frames). All three use 1080p30 Play Mode takes in /private/tmp/actual and /private/tmp/breach and a mix of project sounds. Rebuilding requires those temporary frames.

Both edits open with Irina, cut from the stamp to the shutter, follow a partner on the trail, and continue through the yard, Day 2 quarantine, station and Ocho breach. The offline capture replays partner movement. Gameplay.cs times Sandro’s Shot Up state and adds recoil during fire for the recording. The quarantine arm changes live in SuspectController.

# Lockdown

Lockdown.mp4 is the revised 397-frame cut. Detention.mp4 shows the 165-frame quarantine take. Both exports are 1920 × 1080 at 30 fps. Lockdown.py selects Play Mode frames from the temporary capture folders, reframes the joystick view, and mixes project sound effects. The previous exports are preserved.

| Frame | Action |
| ---: | --- |
| 0 | Red stamp on the repositioned folder |
| 18 | Sandro and partner, followed by shutter closure at 22 and fire at 67 |
| 92 | Gambler face reveal, joystick sweep and skull close-up |
| 150 | Yard |
| 200 | Quarantine |
| 247 | Thermometer |
| 272 | Window impact |
| 299 | Station |
| 340 | Ocho |

The quarantine changes run in SuspectController on the shared timeline. The other changes are staged for filming. The existing Shot Up state blends in just before gunfire with competing gesture layers muted. The scanner uses three face paths from the subdermal anomaly, a narrower feed lens, and a moving crop. Ocho uses the game's breach animation with a local neck and head aim correction for the filming camera. The teammate uses recorded player motion in a single-host session.

# Nightshift

Nightshift.mp4 runs 12.7 seconds at 1920 × 1080, 30 fps. Escort.mp4 is the longer quarantine take. Director.py lists the source frames and mixes the sound from the project audio library. Both cuts depend on temporary JPEG sequences.

| Frame | Play Mode source |
| ---: | --- |
| 0 | Red stamp, Sandro, kill machine and teammate in one take |
| 88 | Day 1 Gambler, joystick camera in Skeletal mode, enlarged in the edit |
| 124 | Rainy Gray yard chase |
| 176 | Farmer and quarantine guards |
| 221 | Irina thermometer |
| 251 | Previously approved window impact |
| 281 | Power station partner and creature patrol, one continuous view |
| 327 | Day 4 Ocho breach, continuous frames 46–99 |

Gameplay.cs runs through Unity Pipeline in a disposable offline host session. The session uses temporary save data and controls the player, verdict timing, day, equipment, location, HUD and enemy staging. Partner movement is recorded in a separate pass and replayed on the remote player prefab. The water monster follows a staged patrol toward the railing. The booth shield remains in place.

Capture-only adjustments include SMAA and grading, a brighter flashlight with station power off, 14% more height for the farmer, and a larger, brighter worm pattern with faster motion on the live X-ray feed. The joystick is temporarily enabled on Day 1. The rain particle textures are loaded from local PNG copies during the take. The prohibited goods sign materials are a game change.

# Checkpoint

Checkpoint.mp4 is the earlier 12.7 second reel. Quarantine.mp4 is the separate 176-frame Play Mode take. Both exports are 1920 × 1080 at 30 fps. The previous exports remain intact.

| Frame | Take |
| ---: | --- |
| 0 | Red stamp |
| 23 | Day 1 Sandro and partner, with a closer cut during the live gun burst |
| 69 | Day 1 Skeletal scan, temporarily enabling the joystick's repaired state and cropping the 2880 × 1620 take |
| 101 | Yard chase with the three original rain textures loaded on runtime material instances |
| 158 | Farmer and the revised quarantine escort |
| 208 | Irina scan |
| 250 | Original Irina impact and crawl |
| 284 | Partner at the station railing, then the water monster targeting the swimming player |
| 330 | Day 4 Ocho breaking a panel and crossing the perimeter |

The partner is a separate pass recorded with the player's controls and replayed through the remote player prefab's animation fields. There was one offline host. The monster was placed in the power station's flooded channel before capture. Ocho used the Day 4 breach preset and a selected rear fence approach. Gameplay audio assets were mixed in the edit.

Reel.py uses the original temporary frame sequences in /private/tmp/actual and /private/tmp/breach. Run with --quarantine for the standalone take. Gameplay.cs runs outside the product assemblies in an isolated offline Play Mode session. The rain textures originally checked out as Git LFS pointers. The capture used temporary PNG conversions of WaterRipplesParticle.tif, WaterDropParticle.tif and ImpactSplashParticle.tif from LFS. Vendor files remain untouched.

## Previous gameplay cut

Gameplay.mp4 is the revised 360-frame short. The original Breach.mp4 is preserved below. Cut.py lists the selected JPEG ranges at 30 fps and mixes audio from project assets. It depends on temporary capture files in /private/tmp/actual and the original impact frames in /private/tmp/breach.

Gameplay.cs is a Unity Pipeline capture helper outside Assets for a disposable single-host offline Play Mode session. It changes live state, including the save destination, day, equipment, player location, HUD visibility and enemy placement. Stop Play Mode after capture. Each take requires live setup and inspection. The helper uses the player camera, Autopilot stick and trigger inputs, and direct calls to gameplay actions.

| Frame | Take |
| ---: | --- |
| 0 | Day 1 kill stamp on the desk |
| 30 | Day 1 kill verdict, cut across the shutter closing |
| 60 | Day 4 joystick with the Day 6 repair temporarily enabled and five worms active |
| 98 | Yard pack and two shotgun blasts |
| 160 | Live quarantine verdict and escort |
| 203 | Mutated Irina and the player's forehead thermometer |
| 245 | Approved impact and crawl from frames 229 through 262 of the original capture |
| 279 | Flashlight at the power station during a fuse outage |
| 314 | Day 4 Ocho breach preset, with the boss repositioned outside the rear fence before the take and other mutants held back |

Both the booth and station were filmed solo. The station shows the approach to the controls. No character animations or production game scripts were modified for this cut.

## Original Breach cut

Breach.mp4 is a 12-second, 1920 × 1080 reel at 30 fps. Effects.wav contains the same stereo mix including the ambient bed. Use one audio track in an edit.

| First frame | Action |
| ---: | --- |
| 0 | Red stamp |
| 23 | Kill machine and Giorgi |
| 57 | Joystick camera and deep tissue scan |
| 99 | Yard chase |
| 155 | Quarantine |
| 207 | Mutated Irina at the window |
| 263 | Power station |
| 305 | Ocho |

## Capture

The shots run synchronously in an offline Main Play Mode session with a local player and the booth loaded. The capture temporarily drives the main camera and the real X-ray rail, stages actors in an additive scene and renders individual frames. Camera input, character poses and impact timing are scripted. Day presets affect the look without advancing the campaign. The quarantine and crawl choreography is local to this reel.

Run from the project root. The first command temporarily occupies the Editor and replaces the numbered JPEGs in /private/tmp/breach. Check for “complete” in its result before encoding. The edit requires Python 3 and FFmpeg with libx264. Set FFMPEG to the executable path if needed.

```sh
~/.unity/bin/unity command script run --caller plugin --skill unity-cli --file Shorts/Breach/Capture.cs --entry Breach.Main --timeout 300
python3 Shorts/Breach/Edit.py
```
