#!/bin/zsh
cd "$(dirname "$0")" || exit 1
engine=godot
for candidate in "$HOME/Applications/Godot/Godot.app/Contents/MacOS/Godot" /Applications/Godot.app/Contents/MacOS/Godot; do
    if [[ -x "$candidate" ]]; then
        engine="$candidate"
        break
    fi
done
for model in people/*.glb; do
    if ! imported_model=$(find .godot/imported -name "${model:t}-*.scn" -print -quit 2>/dev/null) || [[ -z "$imported_model" ]]; then
        "$engine" --headless --path "$PWD" --import || exit 1
        break
    fi
done
exec "$engine" --path "$PWD"
