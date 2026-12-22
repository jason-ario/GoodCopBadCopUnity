@AGENTS.md

## Claude notes

- `AGENTS.md` above is the shared source of truth. Put rules for every agent there, and only Claude-specific notes here.
- Read the Unity version from `ProjectSettings/ProjectVersion.txt` and package versions from `Packages/manifest.json`. Version numbers written in docs can be stale.
- To work in the open Editor, use the Unity MCP tools or the Unity CLI (`unity command ... --project-path <repo root>`). Always target this checkout, because a ParrelSync clone may also be open. Connect the Claude desktop app with `Tools/Unity/connect-claude.command` (macOS) or `connect-claude.cmd` (Windows).
- `Tools/Unity/UnityLoop.ps1` only accepts Pipeline 0.8.x. If the manifest has a newer version, its Editor actions stop with a version error; use the MCP tools or CLI instead.
- `Tools/Unity/unity.cmd` runs batch mode and cannot be used while the project is open in the Editor.
- Avoid whole-repo searches: the project is very large. Start in `Assets/_GoodCopBadCop/_Scripts`.
- Put one-off Editor scripts in `AgentScripts/`, outside `Assets/`, so they don't trigger an import.
