# Phone Play

Play this checkout from the normal Loading scene in Unity. The PC runs the game and sends the Game view to Safari. The phone sends the physical controller state back to Unity. No phone app, player build or Windows controller driver is needed.

## Run from Codex

In a Codex chat for this project, say **Start Phone Play**, **Start Phone Play on Day 5 in the booth**, **Show my Phone Play PIN**, or **Stop Phone Play**. The project skill is `$phone-play`. Ask to open the Phone Play picker to select a scripted start interactively.

The same launcher works from PowerShell 7.3+ in the project root with the Unity CLI on PATH.

```powershell
./Tools/PhonePlay/PhonePlay.ps1 Start
./Tools/PhonePlay/PhonePlay.ps1 Start -Day 5 -Mode BoothReady
./Tools/PhonePlay/PhonePlay.ps1 Start -Point Day6RadioStationMission
./Tools/PhonePlay/PhonePlay.ps1 List
./Tools/PhonePlay/PhonePlay.ps1 Open
./Tools/PhonePlay/PhonePlay.ps1 Status
./Tools/PhonePlay/PhonePlay.ps1 Stop
```

Start reuses a running session. Stop it before changing the start point. If the PC has multiple private networks, add `-Address` with the IPv4 address on your phone’s network.

## Start manually

1. Connect the PC and iPhone to the same trusted home network. Pair your controller with the phone. This Windows tool uses Node.js 24 on PATH and Windows PowerShell.
2. In Unity, open **Good Cop Bad Cop → Phone Play**. Choose the PC address on your phone’s network. The loopback address 127.0.0.1 is for PC testing only.
3. Choose any Game Start Point preset or day and starting mode. **Clear (Normal Start)** returns to the main menu. Phone Play keeps its own selection. Click **PHONE PLAY**. Keep the Game tab visible and focused. If Windows prompts about Node, restrict access to your private network.
4. Open the exact HTTPS address shown in the window in Safari. The server creates a temporary self-signed certificate each session, so expect a certificate warning. Only continue for your own PC on a network you trust. Enter the six-digit code from Unity and tap **Connect to game**.
5. Turn your phone sideways and press a controller button. Tap the picture to show **Mute**, **Fill** and **Full screen**. **Fill** crops the picture to the phone. **Fit** restores the whole frame.
6. On iPhones offering only video fullscreen, Phone Play stays interactive in the page. For a borderless view use **Share → Add to Home Screen → Open as Web App**, launch that icon and reconnect.
7. Tap the picture, choose **End session** and confirm to stop the stream and exit Unity Play Mode. Unsaved progress will be lost. The Unity Editor stays open.

## Limits and troubleshooting

- Video defaults to 1280 × 720 at up to 30 fps for a 16:9 Game view. Tap the picture and then **720p** to switch to **540p** for a slower connection. Tap again to restore detail. Other aspect ratios fit inside that size. A smaller source will be upscaled.
- The browser receives audio and video over one continuous response. If video stops updating for 2.5 seconds, the page switches to separate frame and audio requests, even if sound still works. Stalled controller requests expire after 1.2 seconds so input can recover without re-pairing.
- The phone plays the Unity listener mix in stereo. PC playback is unchanged. Audio resumes when returning to the page unless muted. If Safari requires a gesture, tap the picture. The stream does not capture system audio or the phone microphone.
- Use Safari in the foreground. If you see video and no controls, press a face button and check the controller connection. Safari must expose a standard gamepad to the page. The Unity Input System device only exists during a connection. After half a second without packets the Editor releases it.
- If pairing fails, check the address, private network firewall settings for TCP 8443 and Wi-Fi client isolation. Only one phone can control a session. After disconnecting wait two seconds before pairing again. Eight failed codes require restarting Play Mode.
- No desktop capture, remote shell or external relay. Keep port 8443 off the public internet. The temporary certificate is not independently trusted by the phone.
- To check the transport locally with Unity stopped, run `node Tools/PhonePlay/test.mjs`. Run `PhonePlayStreamTests` in Edit Mode to verify Unity button and axis mapping.
