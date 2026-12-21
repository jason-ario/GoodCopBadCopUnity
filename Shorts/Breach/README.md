# Breach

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
