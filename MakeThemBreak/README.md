# Good Cop Bad Cop • Make Them Break

Double-click Play.command on this Mac, or import project.godot in Godot 4.7.2 and press F5. The scene builds at runtime.

Each case starts in Observation 01. Watch through the one-way glass as an officer escorts the suspect into Interview 02 and seats them. You can walk around, review the case and handle props during the entrance. Questioning begins once the escort leaves.

In Observation 01, turn left for supplies. The desk beside the glass has coffee, evidence, a rubber duck and a terminal with a lead for the current step. F opens your notes. Look at an object and use E to pick it up. Aim at an empty spot on either desk and use E to put it down.

Use the door on your right, turn left in the hallway and enter Interview 02. E opens and closes either sliding door from both sides. Face the suspect with a prop to present it, or with empty hands to select a conversational approach. The recorder plays hold music, the thermostat controls the AC and an empty spot on the interview table lets you slam the desk. Every third miss gives another clue.

Press Tab to toggle a second officer on the same keyboard. Either officer can advance the case. Each confession earns $500 less $40 per miss, with a $100 minimum. Alternating officers on successful moves earns another $75 per handoff. Starting a new shift resets earnings.

| Action | Officer 1 | Officer 2 |
| --- | --- | --- |
| Walk | WASD | IJKL |
| Look | Mouse | Arrow keys |
| Cycle | Q / R | U / O |
| Use | E | Enter |
| File | F | P |

Esc pauses and releases the mouse. F10 while paused quits.

Run with `godot --path . -- --test` to exercise the case loop and co-op scoring. On Mac, `godot --path . -- --shot` saves preview PNGs under /private/tmp/precinct-*.png. Case data and ordered move IDs live in cases.gd. precinct.gd builds the set and characters. main.gd manages input, views and HUD.


## Character credits

Six rigged GLBs come from [Rohit Biradar's Avatar Studio, MakeHuman revision 97c5e18e8](https://github.com/memoriesrohit/avatar-studio/tree/97c5e18e8/models). The [source credits](https://github.com/memoriesrohit/avatar-studio/blob/97c5e18e8/README.md#credits-and-license) identify the MakeHuman character assets as CC0. The files also include animations from the CMU Graphics Lab Motion Capture Database. The data used in this project was obtained from mocap.cs.cmu.edu. The database was created with funding from NSF EIA-0196217. The game poses the rigs in actor.gd.

The officer uses vikram_formal. The five suspects use daniel_casual, sarah_smart, arjun_smart, marcus_formal and meera_casual, in that order.
