# Connecting the physical Stickies to the VR world

Step-by-step directions for getting four vibrating Sensorimotor Stickies, two on each hand, to
buzz when a hand comes near a wall of the virtual house. No programming needed. For how it works
inside, see `README.md` in this folder.

**Tried on 2026-12-04 with two blue (feedback) Stickies and a Quest 3 (Route A):** both were found,
connected and pulsed. Walls have not been tried with them yet. The rest comes from the code, the
[Stickies docs](https://stickies.catherineyu.com/docs/intro) and simulated runs. Please correct
this file as you find differences. Section 10 lists what to watch for.

There are two ways to connect. Both do the same thing in VR:

| | Route A: headset only | Route B: through a PC |
|---|---|---|
| Use it for | Real sessions | Setting up, testing, and Quest Link |
| How it connects | Stickies -> Quest Bluetooth -> app | Stickies -> PC Bluetooth -> bridge program -> Unity |
| You run | The app built onto the Quest | The bridge program, and Play in Unity |
| You can see the connection status | In a log, over USB | Live, in the Unity Inspector |

Route B shows more of what is happening, but it needs a PC whose Bluetooth can hear the Stickies.
The lab PC's could not, even with them next to it, so **use Route A** there. If a phone app sees a
Sticky and the bridge does not, the PC's Bluetooth is the problem: use Route A.

## 1. What you need

* 4 **feedback** Stickies (the vibrating kind), each with a charged battery. Feedback Stickies are
  **blue** with an **F** on the board. Sensing Stickies are yellow or orange with an **S**; they do
  not vibrate and are ignored. With only two, use the two back-of-hand slots (section 3, step 5).
* Skin-safe tape, such as silicone medical tape or kinesiology tape, and the fabric pouches.
* A pen and labels.
* The Unity project on `dev`. The scene that gets built must contain the `Stickies Wall Haptics`
  object. `Scenarios/building/S1 11.18` (the scene `dev` builds) and `Scenarios/Base` already do.
  Check the scene list under **File > Build Profiles**. For a scene without it, use
  **Tools > Stickies > Add Wall Proximity Haptics to Scene**.
* A Quest headset. The Stickies only react to tracked hands (controllers or hand tracking).
* **Route B only:** a Windows 10 (2004 or later) or 11 PC with **Bluetooth switched on**, and the
  **.NET 8 SDK or newer**. Check with `dotnet --list-sdks`: one line must start with `8.` or higher.
  The first run needs internet, to download one Microsoft package (about 50 MB).

## 2. Get each Sticky ready (once per Sticky)

1. Switch the Sticky on: plug the battery into the white socket, then slide the small switch on
   the bottom edge. **Two blue flashes** (and a short buzz) mean it started. No light means a flat
   battery or no firmware.
2. Check that it is a feedback Sticky: its Bluetooth name looks like `STICKY-FB-A1B2C3`. A sensing
   Sticky says `SENSE` instead of `FB`. You can see the name with step 1 of section 3.
3. If it has no firmware, flash `feedback_sticky.hex` with a J-Link programmer, following
   [the firmware page](https://stickies.catherineyu.com/docs/use/firmware-setup). Its authors have
   only tested that on macOS and Linux.
4. **Label it** with the last six characters of its name (`A1B2C3`). They come from the chip, so
   they stay the same.
5. Do **not** pair it in Windows or Quest Bluetooth settings. The app connects to it directly.
   **Stickies never appear in those Bluetooth lists, on phones either.** They announce themselves
   with Bluetooth 5 "extended advertising", which those lists do not show. That is normal. The
   bridge, the headset app, the Stickies app and nRF Connect all find them.

## 3. Tell Unity which Sticky goes where (once)

Without this step, Stickies are handed out in the order they are found, and that is forgotten
every time you stop. With it, each Sticky always lands in the same place.

1. Find the names. On a PC with Bluetooth on, switch the Stickies on, open PowerShell in the
   project folder, and run:

   ```powershell
   dotnet run --project Tools/StickiesBridge -- --list
   ```

   It lists every feedback Sticky it hears for 15 seconds. A phone Bluetooth scanner, such as nRF
   Connect, shows the names too.
2. In Unity, open the scene that gets built (`Assets/Scenes/Scenarios/building/S1 11.18` on `dev`).
   **Stay out of Play mode**, or your typing is lost.
3. Select **Stickies Wall Haptics** in the Hierarchy and open **Slots** in the Inspector.
4. In each slot, type that Sticky's six characters into **Device Filter**:

   | Slot | Goes on | Pulses when it connects |
   |------|---------|-------------------------|
   | 1. Left palm | Left hand, palm side | 1 time |
   | 2. Left back of hand | Left hand, back | 2 times |
   | 3. Right palm | Right hand, palm side | 3 times |
   | 4. Right back of hand | Right hand, back | 4 times |

5. Fewer than four Stickies? Untick **Enabled** on the empty slots so the app stops searching.
6. Save the scene (Ctrl+S).

**Skipping the names:** leave Device Filter empty. Every time you start, begin with all Stickies
off (and the bridge restarted, for Route B), then switch them on one at a time in slot order,
waiting for each one's pulses before the next.

## 4. Route B: connect through a PC

1. Turn Bluetooth on in Windows.
2. Close the Stickies phone apps, and any headset app that is using these Stickies.
3. In PowerShell, in the project folder, start the bridge and leave the window open:

   ```powershell
   dotnet run --project Tools/StickiesBridge
   ```

   Wait for `Stickies bridge listening on udp://127.0.0.1:47800. Waiting for Unity...`
4. In Unity, select **Stickies Wall Haptics** and leave **Transport** on `Auto`.
5. Put the headset on through Quest Link and press **Play**.
6. Switch the Stickies on, one at a time.
7. Watch for these lines:

   | Where | What it says |
   |-------|--------------|
   | Bridge window | `Unity connected from ...`, then `Scanning for feedback Stickies` |
   | Bridge window | `Found STICKY-FB-A1B2C3 (...)`, then `... ready` |
   | Unity Console | `[Stickies] 'Left palm' connected; it should pulse 1 time(s).` |
   | Inspector, each slot | **Connection** changes to `Ready` |

## 5. Route A: connect straight to the Quest

1. Do section 3 first. The names are saved into the scene and built into the app.
2. Stop the bridge (Ctrl+C) and close the Stickies phone apps, so nothing else holds the Stickies.
3. In Unity, leave **Transport** on `Auto`, then go to **File > Build Profiles**, choose
   **Android**, and press **Switch Platform** (slow the first time).
4. Connect the Quest by USB and press **Build And Run**.
5. Make sure Bluetooth is on in the headset **before** starting the app. If you turn it on later,
   restart the app.
6. The first time, the headset asks for permission for nearby devices. **Allow it.** If it was
   refused, turn it on in the headset under **Settings > Apps > (this app) > Permissions**.
7. Switch the Stickies on, one at a time. Each one pulses its slot number: 1, 2, 3, 4.

To see what the headset is doing, keep USB connected and run:

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.0.66f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe" logcat -s Stickies Unity
```

**Two participants at once:** make one build per participant, each with that participant's own four
names in Device Filter. Without names, a headset takes whichever Stickies it finds first.

## 6. Put them on the hands

1. Seal each Sticky and its battery in its fabric pouch.
2. Face the side with the electronics and the letter (S or F) toward the **tape**, and the battery
   side toward the **skin** ([attaching page](https://stickies.catherineyu.com/docs/use/attaching-to-body)).
3. Tape each one in its slot's place, about 7 cm from the wrist toward the fingers.
4. Check that the participant can still make a fist, hold the controllers and be seen by hand
   tracking. If the palm Sticky gets in the way, put both on the back of the hand.

If you tape them anywhere else, change each slot's **Offset** to match. It is measured in metres
from the wrist with the palm facing down: X = right, Y = out of the back of the hand, Z = toward the
fingertips. For both on the back of the hand:

| Slot | Place | Offset X, Y, Z |
|------|-------|----------------|
| 1 | Left hand, thumb side | 0.02, 0.03, 0.07 |
| 2 | Left hand, little-finger side | -0.02, 0.03, 0.07 |
| 3 | Right hand, thumb side | -0.02, 0.03, 0.07 |
| 4 | Right hand, little-finger side | 0.02, 0.03, 0.07 |

## 7. Check that it works in VR

1. Stand in the middle of a room of the virtual house. **All four should be still.**
2. Move one hand slowly toward a wall. From about **30 cm** that hand's Stickies pulse gently.
3. Keep going. They get stronger, up to full strength at about **10 cm**.
4. Pull the hand away. They stop. The other hand should never have buzzed.
5. Hold both hands together, away from any wall. **Nothing should buzz.**
6. Repeat with the other hand.

To test the link without walking to a wall, right-click the **Wall Proximity Haptics** title in the
Inspector during Play and choose **Stickies > Pulse every connected Sticky (identify)**.

## 8. Every session

1. Charge the batteries and check that all four blink blue.
2. Route B only: turn Bluetooth on and start the bridge.
3. Start the app (Route A) or press Play (Route B).
4. Switch the Stickies on and feel for 1, 2, 3 and 4 pulses in the right places.
5. Tape them on and do section 7.
6. **To stop:** close the app (Route A), or stop Play or untick **Haptics Enabled** (Route B). Ctrl+C
   in the bridge also stops every motor. Then switch the Stickies off.

**Too strong or too weak?** Change **Master Intensity** for everyone, or a slot's **Intensity
Scale** for one Sticky. Change the distances and strengths under **Zones**. Set them outside Play
mode and save.

## 9. If something goes wrong

| What you see | Try this |
|--------------|----------|
| No blinking blue light | Charge or replace the battery. Still nothing: it needs firmware (section 2). |
| `No .NET SDKs were found`, or `error NETSDK1045`, when starting the bridge | Install the .NET 8 SDK or newer (section 1). |
| Bridge repeats `Bad message 'SCAN 1'` while Unity says `0 feedback Stickies seen` | Bluetooth is off in Windows. Turn it on. If nothing changes after a few seconds, restart the bridge. |
| `--list` stops with `COMException (0x800710DF)` | Bluetooth is off in Windows. Turn it on and run it again. |
| `Only one usage of each socket address` | The bridge is already running in another window. Use that one or close it. |
| Inspector **Transport Status** says `No bridge at 127.0.0.1:47800` | Start the bridge and leave its window open. |
| Slot stays on `Waiting for a feedback Sticky` | Is it on, close by, and named `FB`? Does Device Filter match? Is another app or headset holding it? |
| Bridge says `no feedback service (Unreachable)` | It lost contact. Move the Sticky closer and switch it off and on. |
| Bridge says `no feedback service (Success)` | It is a sensing Sticky, or has the wrong firmware. |
| `Connection` goes between `Connecting` and `Disconnected` | Move it closer, switch it off and on, and close other apps using it. It retries by itself. |
| `Ready`, but it never vibrates | Set that slot's **Motor Id** to 1 and identify again. A feedback Sticky can have up to two motors. Also check both intensity sliders. |
| It pulses on connecting, but not near walls | Is the hand tracked? Without a headset, hands are not tracked and stay silent. Is **Haptics Enabled** ticked? |
| Only buzzes very close to the wall | The gentle level may be too weak to start the motor. Raise **Intensity** in the `Near` zone (110 now). |
| The wrong Sticky buzzes | Match the pulse counts to section 3 and fix the Device Filters outside Play mode. Not using names? Switch all Stickies off, stop Play, restart the bridge, and switch them on again in slot order. |
| Route A finds nothing | Was Bluetooth on before the app started? Restart the app. Is a phone app (Stickies app, nRF Connect) still connected to it? Close it. |
| Route A finds nothing, and the build log said `Bluetooth permissions left out` | The scene that was built has no `Stickies Wall Haptics` object. Add it (section 1) and build again. |
| The bridge finds nothing, but a phone app sees the Sticky | The PC's Bluetooth cannot hear it. Use Route A. |
| Transport Status or logcat says `This build has no Bluetooth permissions` | The build left them out because no scene in it has an enabled Wall Proximity Haptics on `Auto` or `Android BLE`. Fix the scene (or add the `STICKIES_BLUETOOTH` scripting define) and build again. |
| The headset never asks for permission | Allow it by hand under Settings > Apps > (this app) > Permissions. |

Still stuck? Run **Tools > Stickies > Run Self-Test (no hardware)** in Unity. If it passes, the Unity
side is fine and the problem is in the Stickies, Bluetooth or permissions.

**Running the app on a headset but using a PC's Bluetooth:** start the bridge with
`dotnet run --project Tools/StickiesBridge -- --bind 0.0.0.0`, set **Transport** to `PcBridge` and
**Bridge Host** to the PC's IP address before building, and allow it through the firewall. Use a
trusted network only: anyone on it could send vibration commands. Campus Wi-Fi may block it.

## 10. Not confirmed yet

* Whether a Sticky accepts only one connection at a time. These steps assume it does.
* Which Motor Id is which, and whether strength 110 is enough to start the motor.
* Charging, battery life and how far Bluetooth reaches. The Stickies docs do not say.
* Four Stickies connected to a Quest at once, and two participants in the same room.
* Switching all four on together. The app then connects to all of them at the same moment, so switch
  them on one at a time.
* Whether a palm Sticky disturbs hand tracking.
