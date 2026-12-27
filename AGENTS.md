# GoodCopBadCopUnity Agent Guidance

## Project Overview

- This is a Unity project. Main product content lives under `Assets/_GoodCopBadCop`.
- Treat other top-level `Assets/*` folders as vendor, imported package, demo, or support content unless the task explicitly targets them.
- Bezi Sidekick may be installed in this repo, but these instructions do not require Bezi and should not change Bezi users' workflow.

## Project AI Context

For AI-assisted project coding tasks:

- Read `Docs/AI/SESSION_START.md` for compact shared project context.
- When changing campaign days, scheduled events, or their verification status, read and update `Docs/Design/CampaignAudit.md` in the same task. Record each day’s first implementation milestone only once.
- For architecture-sensitive work, read `Docs/AI/ARCHITECTURE.md`.
- For process, tests, or verification, read `Docs/AI/WORKFLOW.md`.
- For any Git-related work, read `Docs/AI/GIT.md` before running commands that modify repository state.
- Do not read every file in `Docs/AI` by default.
- Inspect actual source files before making code changes.
- Tool-specific context may exist under `Docs/AI/<ToolName>`; use it only when it matches the current tool/task.

## Working Pattern

- For each task, identify: goal, relevant context, constraints, and done-when criteria.
- Before editing, run `git status --short` and preserve unrelated user changes.
- Keep changes scoped to the requested behavior and the smallest relevant subsystem.
- Before implementing a mechanic, find a comparable working feature and inspect its scripts, prefabs, and scene wiring. Reuse or extend the existing system whenever it covers the requested behavior. Do not build a parallel controller, interaction mode, input path, or UI for it. If a new system is necessary, explain the specific gap first.
- Keep physical tasks in first person. Use the existing pickup, carry, placement, throw, and deposit systems for world objects. Reserve `DiegeticViewController` for interactions that actually need a dedicated close-up, such as the fridge and tool locker.

## Casual co-op design

- Simple is always best. Give players a clear goal, familiar actions and immediate feedback that the whole team can follow.
- Keep required tasks easy to understand and complete together. Complicated puzzles can stall the group and drive players away. Keep deeper puzzles and secrets optional.

## Art direction

- Check level geometry for z-fighting and clipping before handoff. Remove duplicate faces, fit openings to their frames, and give mounted details real clearance. Inspect both sides and move past joins at shallow angles in Play Mode, including at typical viewing distances.

- Start color choices from the game's deep pastel swatches in `Assets/_GoodCopBadCop/_Textures/color_palate.png` and the surrounding scene. Avoid defaulting to teal and yellow. Check the result under gameplay lighting.
- Do not use AI-generated artwork for this project. Use only existing artwork for texture and decal sources. Procedural work, modeled geometry, gameplay code and shaders are fine.
- For level dressing, find and use finished models first. Check the project’s asset packs before sourcing more. Reserve primitive shapes for blockouts, collision, and simple structural details. Check prop scale against characters and texture density from the player camera.

## Terrain and vegetation instancing

- For every level-design pass, check new and revised terrain, grass, trees, bushes, rocks and other repeated scenery for GPU instancing. Keep Terrain **Draw Instanced** enabled. Use Terrain's **Paint Trees** tool for repeated decorative meshes, including grass patches, so `Assets/_GoodCopBadCop/_Scripts/Environment/TerrainTreeInstancedRenderer.cs` batches them in Play Mode.
- Keep compatible prototypes out of `terrainDrawnPrototypes`, which bypasses instancing. Where individual GameObjects are needed for gameplay or placement, reuse shared meshes and instancing-compatible materials. Preserve collisions, interaction, density, wind, shadows and authored LODs.
- Before handoff, verify instanced draws in Play Mode with the Frame Debugger or renderer counters. Compare draw calls and gameplay views up close and at distance. Report any exceptions or checks that could not be run.

## Animation quality baseline

- Use the polished Rabbit Monster as the minimum quality reference for all new and revised animations. See `Assets/_GoodCopBadCop/_Scripts/Enemies/RabbitPose.cs` and `Assets/_GoodCopBadCop/_Prefabs/Monsters/Rabbit Monster.prefab`. Adapt the timing and personality to the subject.
- Make the action readable through silhouette, anticipation, acceleration, contact, follow-through and recovery. Match gameplay events to visible contact. Blend cleanly into and out of the action, including interruptions.
- Animate the whole body. Show weight moving through the feet, knees, hips, spine and shoulders. Give idles subtle shifts and asymmetric secondary motion. Let limbs compress before takeoff and absorb the landing.
- Keep supporting feet planted on uneven terrain while allowing deliberate steps, pivots and airborne motion. Reuse IK and Legs Animator where appropriate for the rig.
- Review motion at gameplay speed from the player's view and a side angle when practical. Check for sliding, floating, clipping, joint pops and abrupt transitions in Play Mode.

## UI consistency

- Keep new and revised screens visually consistent with the rest of the game. Inspect the closest existing UI in Play Mode and its prefab before designing. Use the end-of-shift report, pause menu and main menu as references for textured panels and buttons.
- Reuse the game's textures, fonts, colors, spacing, icons and interaction states. Use the same icon for the same task or resource across screens. Check the relevant HUD first, including Checkpoint Integrity for maintenance tasks.
- Compare the finished screen with its reference in Play Mode. Check readability, hover, controller focus, disabled and selected states at gameplay size.

## Player interactions and station text

- Check comparable gameplay features before adding new UI or interaction code. For close-up panels, follow the fridge and tool locker pattern with `DiegeticViewController`, a saved Cinemachine view camera, and the shared Back button, input, HUD and control handling.
- Route spoken captions through the existing dialogue and subtitle system (`DialogueManager.SpawnSubtitles` for ambient lines). Respect other conversations, localization and subtitle visibility settings.
- Use English by default for all new or revised game text, including dialogue, signs, bulletin board notices, equipment labels, readouts and prompts, unless another language is explicitly requested. Preserve localization support. Use fonts with the required glyphs and the fog-aware 3D text shader for world text. Check readability in Play Mode.

## Dialogue cutscene cameras

- For new scripted dialogue tutorials and megaphone briefings, start with `Assets/_GoodCopBadCop/_Prefabs/Game Systems/Dialogue Cutscene Camera.prefab`. Register the inactive shot or its Timeline parent on `ScriptedDialogueRunner`.
- Use Cinemachine's **6D Wobble** noise profile throughout the sequence, including speaker shots, pans and inserts. The project's medium starting point is amplitude 0.24 and frequency 0.15. For tight shots of text, start at amplitude 0.08 to compensate for the shorter camera distance. Check the framing and readability in Play Mode.

## Unity Safety

- Do not edit `Library`, `Temp`, `Obj`, `Logs`, `UserSettings`, or generated Unity cache folders.
- Do not modify imported/vendor assets unless the user explicitly asks.
- Be careful with scene, prefab, `.asset`, and `.meta` files; they can carry large serialized changes.
- Do not create or hand-edit Unity `.meta` files manually. Let Unity generate/import them, and use Unity/AssetDatabase tooling when metadata must change.
- For Netcode changes, check ownership, host/client/server paths, RPC direction, and late-join behavior.

## Verification

- After script changes, verify Unity compilation when Unity/MCP tools are available.
- Check the Unity console for new errors or warnings after meaningful Unity edits.
- For visual, scene, prefab, or UI changes, use screenshots/play checks when practical.
- If verification cannot be run, say exactly what was not run and why.

## Codex iteration in an open Unity Editor

- Prefer PowerShell 7.3+ and `./Tools/Unity/UnityLoop.ps1 Status` from the repo root. This helper uses the project's local Unity Pipeline 0.8 API. Use it when CLI discovery misses the Editor. Keep the Editor open. Leave other users' Bezi and MCP workflows alone.
- Batch related C# edits, then run one `./Tools/Unity/UnityLoop.ps1 Test -Filter FarmDogBrainTests -CompileFirst`, substituting the relevant fixture from `Assets/_GoodCopBadCop/_Scripts/Editor/Tests`. If no fixture applies, run `./Tools/Unity/UnityLoop.ps1 Compile`. Skip -CompileFirst when Unity already compiled the change successfully. Avoid forcing recompilation for tuning data.
- For a requested runtime check use `./Tools/Unity/UnityLoop.ps1 Smoke` from Edit Mode. It plays the current scene, verifies frames advance, stops and checks new console output. This cannot verify a specific gameplay feature. Check the requested behavior separately. Use `./Tools/Unity/UnityLoop.ps1 Frames` during an existing game without stopping it. Preserve user sessions.
- For manual gameplay iteration, Good Cop Bad Cop > Quick Play supports an offline spawn marker. Respect existing settings. Inspect live values before changing code and persist only intended tuning changes.
- Report timing, test counts, errors and any missing verification. Separate baseline errors from new ones. Never clear the console. If disconnected, check Window > Pipeline > Start Server. Do not launch a second Editor on this checkout.
