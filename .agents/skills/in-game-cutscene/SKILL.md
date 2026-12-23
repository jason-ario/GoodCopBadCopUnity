---
name: in-game-cutscene
description: Build, revise, or preview playable Unity Timeline cutscenes in GoodCopBadCop, including first-person camera acting, in-world lighting and audio, subtitles, skip behavior, and the handoff to gameplay.
---

# In-game cutscenes

Read the repository guidance and trace the trigger through the current controller before editing. Start with the closest working sequence. For the Day 1 intro, follow GameManager and IntroCinematicController into Resources/SaplaviIntro/Opening.prefab under Assets/_GoodCopBadCop. Inspect the PlayableDirector bindings, Timelines/Saplavi Apartment.playable, and _Scripts/Cutscenes/SaplaviIntro.cs together. Keep the preview scene and gameplay on the same assets.

## Direct the shot

- Block the viewer's attention beat by beat. Establish a sound or movement, allow a reaction, then settle long enough for the viewer to read the subject. For POV shots check eye height, visible body, near clipping, weight, and the direction of each sound. Let the movement accelerate and settle. Reserve abrupt turns for a clear cue.
- Keep authored timing on Timeline. Scrub backward and jump directly to the middle of a shot to catch effects that incorrectly depend on frame history. Bind audio to the game's mixer and use existing character clips when appropriate. Route speech through the shared localized subtitle system. Check that markers clear on completion and skip.
- Match gameplay by inspecting an actual material, its shader, enabled keywords and import settings. The custom User/Sketch Shader can run with TCP2_SKETCH disabled. Keep crosshatching off for Saplavi. Preserve point sampling and the intended texel density per surface. Keep changes to package assets local to the cutscene.
- Give each light a visible source. Check key, fill and exposure at the brightest flash and darkest pause. A RawImage fed by a separate render target bypasses the gameplay camera volume. Check the final composite for duplicate grading, unreadable diegetic text, and effects leaking onto captions.

## Verify and show

Use the project Unity loop and check the console against its baseline. In the Saplavi preview scene, sample the director and inspect the actual RawImage output. Check track bindings, subtitle timing, fades, and sound sync. Review motion at normal speed and test the real entry, interruption, and return to gameplay when possible. Preserve the current Editor session. Confirm that input, HUD, mixer, cameras and network ownership recover correctly.

When asked to show motion, provide a playable preview outside Assets. Distinguish a live recording from Timeline frames exported with separately assembled sound or captions. Report any unverified paths and keep preview-only changes out of shipped scenes.
