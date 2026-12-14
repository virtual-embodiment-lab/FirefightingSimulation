# Quest perf tests

Scripts that run `QuestPerfProbe` (Assets/Scripts/Rendering/QuestPerfProbe.cs)
on a Quest 3 over USB, hands-free, and read the results. Results and the
history of every change are in `APK_OPTIMIZATION_NOTES.md` at the repo root.
Run them from Git Bash. Logs and screenshots land next to the log path you
give, and are ignored by git in this folder.

## Build the test app

Build in the Editor (Unity MCP `Unity_RunCommand`, or an Editor script) with a
temporary app id and name, so it installs next to the real app instead of
over it:

```csharp
string id = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
string product = PlayerSettings.productName;
try
{
    PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.VirtualEmbodimentLab.questperf");
    PlayerSettings.productName = "Quest Perf Test";
    BuildPipeline.BuildPlayer(new BuildPlayerOptions
    {
        scenes = new[] { "Assets/Scenes/Scenarios/Base.unity" },
        locationPathName = "Builds/QuestPerf/walk8.apk",
        target = BuildTarget.Android,
        targetGroup = BuildTargetGroup.Android,
    });
}
finally
{
    PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, id);
    PlayerSettings.productName = product;
}
```

- The MCP reports the build as UNEXPECTED_ERROR because of compiler
  warnings; look for "build Succeeded" in its log.
- The build rewrites ProjectSettings/ProjectSettings.asset,
  ProjectSettings/EditorBuildSettings.asset and
  .utmp/tools/release/arm64-v8a/compile_commands.json. Copy them aside before
  and put them back after, so local uncommitted settings survive (Unity can
  hold ProjectSettings.asset for a few seconds: retry the copy).
- Never build for Android while a headset run is going: the build restarts
  adb and cuts the run's logcat.

## Run

```bash
# One scripted check (modes are listed at the top of QuestPerfProbe.cs):
PROBE_LIMIT=900 SHOTS="west-now southwest-now" bash run_probe.sh Builds/QuestPerf/walk8.apk out/outside.log outside
bash parse_probe.sh out/outside.log      # per step: vrFPS, GPU ms, CPU ms, missed frames, in-smoke
```

- `ADB` overrides the adb path (default: the one in Unity 6000.0.66f1 on D:).
- `SHOTS` takes a headset screenshot 2.5 s into the first step with each
  label, pulled as `<log>.<label>.jpg`.
- `run_when_light.sh <apk> [seconds between tries] [HHMM to give up]` waits for
  the room to have light, then runs the outside and rooms checks.
- `crop-sheet.ps1` lays screenshots side by side with labels: give `-log` and
  `-out` as absolute paths.

## What breaks a run

- **Dark room:** the headset stops tracking ("Images too dark" in logcat) and
  a boundary dialog holds the app. Check there is light before an
  unattended run.
- **Proximity sensor:** the script sends `prox_close` so the display stays on
  without anyone wearing the headset, and `automation_disable` at the end.
- **Someone wearing it:** the probe holds the camera at fixed spots. Don't
  start a scripted run while the headset is in use.
- **Walks:** `-e perf walk` logs every second to a CSV in
  `/sdcard/Android/data/com.VirtualEmbodimentLab.questperf/files/`, so a walk
  can be unplugged. Writing `walk` to `perf-mode.txt` there should start one
  from the app library too, but that is not yet seen working; start it over
  the cable with `am start -n com.VirtualEmbodimentLab.questperf/com.unity3d.player.UnityPlayerGameActivity -e perf walk`.
