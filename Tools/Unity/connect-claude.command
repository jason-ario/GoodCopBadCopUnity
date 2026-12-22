#!/bin/bash
# macOS counterpart of connect-claude.cmd/.ps1.
# Connects this Unity project to the Claude desktop app via Unity's official MCP server.
#  1. Installs the Unity CLI (from unity.com) if it isn't found
#  2. Checks that com.unity.pipeline is in Packages/manifest.json (never changes packages)
#  3. Registers "unity mcp" in Claude desktop's config, pinned to this project
# Safe to re-run. Unity can stay open. Output is mirrored to Logs/cli/connect-claude.txt.
set -o pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
mkdir -p "$ROOT/Logs/cli"

find_unity() {
  # A login shell picks up PATH changes the installer made to the user's profile.
  local p
  p="$(command -v unity || "${SHELL:-/bin/zsh}" -ilc 'command -v unity' 2>/dev/null | grep '^/' | tail -1)"
  if [ -z "$p" ]; then
    for c in "$HOME/.unity/bin/unity" "$HOME/.local/bin/unity" /opt/homebrew/bin/unity /usr/local/bin/unity; do
      [ -x "$c" ] && p="$c" && break
    done
  fi
  [ -n "$p" ] && [ -x "$p" ] && printf '%s\n' "$p"
}

main() {
  echo "Project: $ROOT"
  echo "=== 1. Unity CLI ==="
  UNITY="$(find_unity)"
  if [ -z "$UNITY" ]; then
    echo "Unity CLI not found - installing from https://unity.com/install.sh ..."
    curl -fsSL https://unity.com/install.sh | bash || { echo "RESULT: FAILED (CLI install)"; return 1; }
    UNITY="$(find_unity)"
  fi
  if [ -z "$UNITY" ]; then
    echo "Unity CLI still not found. Open a new Terminal window and run this again."
    echo "RESULT: FAILED"
    return 1
  fi
  echo "unity at: $UNITY"
  "$UNITY" --version

  echo "=== 2. Pipeline package ==="
  if ! grep '"com.unity.pipeline"' "$ROOT/Packages/manifest.json"; then
    echo "com.unity.pipeline is missing. Add it with: unity pipeline install --project-path \"$ROOT\""
    echo "RESULT: FAILED"
    return 1
  fi

  echo "=== 3. Register MCP server in Claude desktop ==="
  "$UNITY" mcp configure claude --project-path "$ROOT" --yes || { echo "RESULT: FAILED (mcp configure)"; return 1; }

  echo "=== 4. Editor status (informational) ==="
  "$UNITY" status --project-path "$ROOT" || echo "Editor not reachable yet. Open the project, then check Window > Pipeline > Start Server."

  echo "RESULT: OK"
  echo "Now fully quit the Claude app (Cmd+Q) and reopen it."
}

main 2>&1 | tee "$ROOT/Logs/cli/connect-claude.txt"
exit "${PIPESTATUS[0]}"
