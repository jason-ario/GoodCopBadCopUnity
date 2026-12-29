---
name: phone-play
description: "Start, check or stop Phone Play for GoodCopBadCopUnity, open the start-point picker, or get the iPhone Safari link and PIN. Use for requests like play on my phone, stream Day 5 to my iPhone, or launch Phone Play. For building or debugging the game itself use the Unity workflow."
---

# Phone Play

Run the project helper from the checkout root in PowerShell 7.3+. It uses the Unity CLI and the running Editor. Use local network and Editor access when needed. No build or package installation is needed.

- For "Phone Play", "run it on my iPhone" or a bare invocation, run `./Tools/PhonePlay/PhonePlay.ps1 Start`. This opens Unity if needed, defaults to the main menu, and reuses an existing session.
- For "start Day 5 in the booth", run `./Tools/PhonePlay/PhonePlay.ps1 Start -Day 5 -Mode BoothReady`. Other modes are `InsideBunker` (default) and `ShiftRunning` (free play).
- For scripted starts, use `./Tools/PhonePlay/PhonePlay.ps1 List` and pass the matching name, for example `Start -Point Day6RadioStationMission`. For an interactive choice or "open the picker", run `./Tools/PhonePlay/PhonePlay.ps1 Open`.
- To check the connection or recover the PIN, run `./Tools/PhonePlay/PhonePlay.ps1 Status`. For "stop phone play" or "close the stream", run `./Tools/PhonePlay/PhonePlay.ps1 Stop`. Leave the Editor open.

Return the live clickable Safari URL and current PIN from the helper. Keep the answer short. Use the same trusted Wi-Fi network. Mention the temporary certificate on first use. Never hardcode a previous address or PIN. The script checks the pairing page without taking over the controller.

If a different start point is already running, report the actual start point. Only stop and relaunch if the user requested a restart or switch. Preserve unrelated Play Mode sessions. If Unity is importing or a command times out, check Status before retrying. Never launch a second Editor on this checkout. When multiple private addresses exist, identify the phone's network before using `-Address`. See `Tools/PhonePlay/README.md` for troubleshooting.
