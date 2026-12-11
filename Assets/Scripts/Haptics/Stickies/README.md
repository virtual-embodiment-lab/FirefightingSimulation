# Wall-proximity haptics with Sensorimotor Stickies

Participants wear **two feedback Sensorimotor Stickies on each hand**
(https://stickies.catherineyu.com). When a hand comes near a wall of the virtual house, the
Stickies on that hand vibrate: gently when the wall is near, stronger the closer it gets. This
lets a participant feel walls in zero-visibility smoke, much like a firefighter keeping a hand
on the wall during a search.

**Connecting real Stickies?** Follow `CONNECTING_STICKIES.md` in this folder.

## How it works

```
Tracked hand + Sticky offset  ->  wall colliders around that point  ->  distance to the nearest
      -> strength  ->  one short Motor Command (Play) over BLE  ->  Sticky vibrates
```

* **Where a Sticky is.** Each slot belongs to the left or right hand, with an offset from the
  wrist (x = right, y = out of the back of the hand, z = toward the fingertips, palm down). The
  hand comes from `HandTrackingAvatarTarget`, so it follows controllers and tracked hands alike.
  When tracking is lost, that hand's Stickies go quiet.
* **What counts as a wall.** Only the hard parts of the virtual house: any solid collider under an
  object named `Walls` (the house generator merges each room's walls into one), closed doors
  (`Door`, `Door_Interior`...) and windows whose collider is enabled, and furniture. Each of doors,
  windows and furniture has its own toggle. You can add layers.
* **How furniture is felt.** Never through its own colliders, but through one of two stand-ins (see
  `Assets/Scripts/PlayerBlocker.cs`):
  * **Haptic shape**, for intricate pieces: Lamp, Small Lamp, Wall Lamp, Small Table, vase, Table,
    Dining Table, Long Table and Chair. A `HapticShape` child in the prefab holds one mesh collider
    per part, following the real shape, so a hand feels the lamp post, not a box around the whole
    lamp. It sits on the `HapticShape` layer, which collides with nothing and which only the
    Stickies read, so movement is unchanged.
  * **PlayerBlocker box**, for everything else: the box that also stops the player walking through
    the piece. A piece with a haptic shape keeps its box for movement, but the Stickies ignore it.
  * Rugs and paintings have neither.
  * To give another prefab a haptic shape, select it in the Project window and use
    **Tools > Player Blockers > Add Haptic Shape To Selection** (or *Remove...*). Then run
    **Tools > Player Blockers > Add To Furniture In Open Scenes** in each scene with a saved house:
    saved houses hold copies of the furniture, not prefab links, so they need the shape copied in.
    You can also tweak the shape by hand in the prefab, for example swap a part for a simpler collider.
* **What never counts.** Other Stickies (they have no colliders and cannot sense each other),
  hands, other players, floors, and the real room. Triggers are ignored because every
  `Walls` object also carries a room-sized fire trigger, and so is the `NoCollision` layer, which
  holds the fire hitboxes.
* **How distance is found.** A sphere around the Sticky is shrunk until it only just touches a
  wall collider. Unlike a ray this works in every direction, on the house's non-convex wall
  meshes, and from both sides of a wall.

## Feedback: stronger when closer (default)

**Feedback Style = Continuous Proximity.** A Sticky vibrates for as long as a wall is in range.

| Zone  | Wall closer than (from the Sticky) | Vibration                             | Strength |
|-------|------------------------------------|---------------------------------------|----------|
| Near  | 0.30 m                             | pulses, 120 ms on / 80 ms off         | 110, rising to 255 on the way in |
| Close | 0.10 m                             | same pulses, as strong as they go     | 255      |

* **Stronger When Closer** off gives one fixed strength per zone instead of the smooth rise.
* A 2 cm hysteresis means swaying at a zone edge does not switch on and off.
* Zones are editable in the Inspector (distance, pulse length, gap, strength), and *Master
  Intensity* / each slot's *Intensity Scale* adjust strength for comfort.
* **Feedback Style = Alert On Approach** plays one buzz on entering a zone and then stays silent
  until the hand moves away and back (*Remind Every* repeats it).

Each pulse is one 8-byte `Motor Command (Play)` that ends before the next is sent, so it carries
the strength for the current distance and a dropped link never leaves a motor buzzing. That is
about 5 writes per second per Sticky while near a wall and none otherwise. Motors are stopped on
app pause (headset off) and on quit.

## Setup in Unity

1. **Tools > Stickies > Add Wall Proximity Haptics to Scene.** This creates a
   `Stickies Wall Haptics` object. It stays alive across scene loads and finds the local player's
   hands by itself. Monitor and commander clients ignore it. `Scenarios/building/S1 11.18` (the
   scene `dev` builds) and `Scenarios/Base` already have it. Only scenes in the build count.
2. In the Inspector, check the four default slots (left palm, left back of hand, right palm,
   right back of hand) and adjust each *Offset* to match where you tape the Stickies.
3. Choose the **Transport**:
   * `Auto`: Android BLE on the Quest, PC bridge in the Editor.
   * `AndroidBle`: the Quest talks to the Stickies directly.
   * `PcBridge`: a Windows PC talks to them (see `Tools/StickiesBridge/README.md`). Use this in
     the Editor / Quest Link, or from a standalone Quest by setting *Bridge Host* to the PC's IP.
   * `Simulated`: no hardware; one fake Sticky per slot. Turn on *Log Simulated Writes* to see
     the bytes that would be sent.
4. Press Play. In the **Scene view** each Sticky draws a sphere reaching to the nearest wall,
   coloured by zone (red = close, orange = near, green = none), with the live distance. The slots'
   *Live* fields show the assigned Sticky, connection state, wall distance and zone.

If you added the component before this change, right-click its header > **Reset** to pick up the
hand slots and new zones.

## Testing without hardware

The self-test (`Assets/Scripts/Editor/StickiesSelfTest.cs`) builds throwaway hands and a room
5 km above the scene, put together like the generated houses (non-convex wall mesh, room-sized
fire trigger and hitbox). It runs the component with simulated Stickies, real Unity physics and a
simulated clock, and checks, among others: two Stickies per hand, silence away from walls, gentle
near and stronger at every step closer, pulses that never overlap, stopping on leaving or lost
tracking, no reaction to other Stickies or people, and furniture felt through its box or, for a
floor lamp, through its haptic shape (the post, not the box around it). It also checks that Android
builds only get the Bluetooth permissions when a scene uses Stickies. Nothing is saved to your scene.

* **In the Editor:** Tools > Stickies > **Run Self-Test (no hardware)**. Results go to the Console.
* **Headless, while the Editor stays open** (also what Claude runs):
  ```
  powershell -ExecutionPolicy Bypass -File Tools/StickiesSelfTest/run.ps1
  ```
  This copies the Stickies code, `PlayerBlocker.cs` and the project's layer names into a small
  temporary Unity project (with stand-ins for the hand target and monitor mode from
  `Tools/StickiesSelfTest/Stubs.cs`) and runs it in batch mode.
  About 35 s; exit code 0 means every check passed.
* **Headless against this project** (Unity must be closed on it):
  ```
  Unity.exe -batchmode -nographics -projectPath <this folder> -executeMethod StickiesSelfTest.RunBatch -logFile selftest.log
  ```

## Pairing Stickies to slots

* **One at a time (no setup).** Leave *Device Filter* empty. Switch Stickies on in slot order;
  each one goes to the next empty slot. When a Sticky connects it pulses **its slot number** of
  times (left palm 1, left back 2, right palm 3, right back 4), so you can check it is in the
  right place.
* **Fixed mapping.** Put part of a Sticky's BLE name or address in *Device Filter* (run the
  bridge with `--list` to see names). Filtered slots always get their own Sticky.
* Right-click the component header for **Stickies > Pulse every connected Sticky** and
  **Stickies > Forget assignments (re-pair)**.

## Quest builds

* The Java plugin is `Assets/Plugins/Android/StickiesBle.java`. Unity compiles it into the APK.
  Select it once and check that **Android** is ticked in the Inspector.
* `Assets/Scripts/Editor/StickiesAndroidManifest.cs` adds `BLUETOOTH_SCAN`
  (`neverForLocation`), `BLUETOOTH_CONNECT` and legacy permissions to the generated manifest,
  **only when the build uses Stickies**. No custom manifest template is needed.
  * A build uses Stickies when a scene in it has an enabled Wall Proximity Haptics on an active
    GameObject, with **Transport** on `Auto` or `Android BLE`. Every other build keeps Unity's
    manifest unchanged, so scenes and branches without Stickies never ask for Bluetooth.
  * To build without Bluetooth from a scene that has the component, untick the component (or set
    Transport to `PC Bridge` or `Simulated`).
  * To force the permissions in (for a component added or switched on at runtime), add
    `STICKIES_BLUETOOTH` under *Player Settings > Android > Other Settings > Scripting Define Symbols*.
  * Each Android build logs which way it went: `[Stickies] Bluetooth permissions added to the
    Android manifest: scene S1 11.18 uses Wall Proximity Haptics.` or `... left out ...`.
  * If a build without them still tries to use Android BLE, Transport Status (and logcat) says
    `This build has no Bluetooth permissions` instead of failing quietly.
* The first time the component starts on the headset, Horizon OS asks for "Nearby devices"
  permission. Accept it once in the headset. If it was denied, enable it under
  *Settings > Apps > (this app) > Permissions*.

## Hooks for data logging

* `WallProximityHaptics.Instance.ZoneChanged += (slot, zoneIndex, distance) => ...` fires on every
  zone change (`zoneIndex` is -1 when no wall is in range).
* `CommandSent += (slot, payload) => ...` fires for every vibration command actually sent, so
  `DataLogger` can record exactly when each participant was cued.
* `HapticsEnabled` turns all feedback off and on, for control conditions.

## BLE reference (from the Stickies docs and the StickyDebugger app)

| Item                    | Value                                                     |
|-------------------------|-----------------------------------------------------------|
| Advertised name         | starts with `STICKY`; feedback boards show `FB`           |
| Feedback service        | `00020000-7374-6963-6b79-535449434b59`                    |
| Motor Command (write)   | `00020001-7374-6963-6b79-535449434b59`                    |
| Play                    | `01, motor, u16 duration_ms, u8 count, u16 gap_ms, u8 intensity` (little-endian) |
| Stop                    | `00, motor` (`motor = 0xFF` stops all)                    |

## Not verified yet

Confirmed on 2026-12-04 with two feedback Stickies and a Quest 3 (Android BLE transport):

* They advertise as `STICKY-FB-` plus six hex characters, using Bluetooth 5 **extended
  advertising** only (the reference app scans with `setLegacy(false)`). So they never appear in
  system Bluetooth lists, and scanners must ask for extended advertisements: `StickiesBle.java`
  calls `setLegacy(false)` and the bridge sets `AllowExtendedAdvertisements`.
* Both were found, connected and pulsed on motor 0.

Still to check with real hardware:

* Wall cues on a participant. Whether a second motor exists, and which `motorId` it is.
* The PC bridge with real Stickies. The lab PC's Bluetooth heard nothing, even next to them.
* Whether strength 110 is enough to start the motor and feels clearly weaker than 255. The docs
  do not give the intensity range or say whether it is linear.
* That the cues feel comfortable for your participants (zone distances, pulse lengths,
  intensities), and that four links at about 5 writes per second each stay responsive.
