using System.Collections.Generic;
using Ignis;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.VFX;
using UnityEngine.XR;

/// <summary>
/// Measures the frame in a Quest build and writes it to logcat (tag Unity,
/// lines starting [QuestPerf]), for tuning performance on the headset.
/// QuestPerformanceSettings adds it only when the app was launched with an
/// intent extra, so normal runs never pay for it:
///   adb shell am start -n &lt;package&gt;/&lt;activity&gt; -e perf log
///     every 2 s: FPS and the CPU main thread, CPU render thread and GPU time
///   ... -e perf old
///     the same, with the Quest render settings from before 2026-12-11, to
///     compare a walk through a scene with the old and the new settings
///   ... -e perf probe
///     also turns likely costs off one at a time, with the untouched scene
///     measured between each, and logs what each one saves. The view is held
///     at the spawn facing the house, then (once the probe has lit the nearest
///     stove, see Steps) about 2 m from the fire at standing eye height, so
///     the headset can rest on a table (with its proximity sensor off or covered)
///   ... -e perf house
///     the same with no fire, inside the house next to the stove (HouseSteps)
///   ... -e perf fire
///     the probe's fire, with occlusion culling on and off (FireSteps)
///   ... -e perf smoke
///     the smoke's parts one at a time, where a walk through Base needed the
///     most GPU time (SmokeSteps), after the house has filled with smoke
///   ... -e perf look
///     the Quest smoke look against the one before 2026-12-13 (LookSteps),
///     at the burning stove and two walk spots, for screenshot pairs
///   ... -e perf wall
///     the fix for grey streaks of smoke on the outside of Base's front wall
///     (WallSteps): the smoke's depth copy with and without both sides of
///     each triangle, and the smoke at full resolution, outside and inside
///   ... -e perf fog
///     the view in the smoke with and without the fog that hides the room
///     while the head is in the smoke layer (FogSteps), standing and crouched
///   ... -e perf flames
///     the fire seen through the smoke with the flames fading out sooner, and
///     the flames drawn sharper, at the stove and across the kitchen (FlameSteps)
///   ... -e perf outside
///     the house seen from the yard on a 360 size-up, where a walk dropped to
///     40 FPS facing west: what the skyline, street, truck, smoke depth copy,
///     foveation and eye resolution each cost there (OutsideSteps)
///   ... -e perf rooms
///     how thick the smoke is around the viewer in five rooms, standing and
///     lower down to a crouch (RoomSteps)
///   ... -e perf walk
///     nothing scripted: someone walks the scene, usually unplugged, which
///     ends logcat. Every second also goes to a file on the headset: FPS,
///     missed frames, longest frame, CPU main thread, GPU time (the XR
///     runtime's counter, as VrApi's App=), how much of the second smoke or
///     flames were drawn, where the head was, and the render settings. Get it
///     with adb pull /sdcard/Android/data/&lt;package&gt;/files/ once plugged in
///   ... -e perf walk -e smokescale 0.25
///     any mode, with the smoke and flames drawn at that share of the frame's
///     resolution instead of QuestPerformanceSettings' Smoke Resolution, to
///     compare settings without a new build
///   ... -e perf walk -e plumespeed 1
///     any mode, with the plume over the fire at that speed instead of
///     IgnisSmokeDiffusion's Plume Speed
/// GPU and render thread times need Frame Timing Stats in Player Settings;
/// the GPU time Unity reports reads 0 on Quest, so use VrApi's App= in logcat.
/// </summary>
public sealed class QuestPerfProbe : MonoBehaviour
{
    const float LogSeconds = 2f;
    // Each probe step settles for this long, then is measured for this long.
    // A plume change reaches only new particles, which replace the old ones
    // within a few seconds.
    const float SettleSeconds = 4f;
    const float MeasureSeconds = 4f;
    // Time for the scene to load and settle before the first step.
    const float ProbeStartSeconds = 25f;
    // Time for the smoke to build around a newly lit fire before measuring.
    const float FireBuildSeconds = 45f;
    // Two rounds agreed to about 1 FPS; one keeps the run under 3 minutes.
    const int ProbeRounds = 1;

    readonly FrameTiming[] timings = new FrameTiming[1];
    readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();
    bool probe;
    Step[] steps = Steps;
    bool oldSettings;
    Window log;
    Window step;
    int stepIndex = -1;
    float stepStart;
    System.Action undo;
    float switchSeconds;
    float switchScale;
    float switchBase;
    float nextSwitch;

    // "-e perf walk": one line a second to a file.
    const float WalkLogSeconds = 1f;
    const string GpuTimeStat = "perfmetrics.appgputime";
    bool walk;
    System.IO.StreamWriter walkFile;
    Window walkWindow;
    double walkGpu;
    int walkGpuSamples;
    int walkSmokeFrames;
    float walkStart;

    struct Window
    {
        public int frames, hitches;
        public double seconds, cpuMain, cpuRender, gpu, longest;

        public void Add(float delta, FrameTiming timing)
        {
            frames++;
            seconds += delta;
            cpuMain += timing.cpuMainThreadFrameTime;
            cpuRender += timing.cpuRenderThreadFrameTime;
            gpu += timing.gpuFrameTime;
            if (delta > longest)
                longest = delta;
            // Longer than 1.5 frames at 72 Hz: at least one refresh was missed.
            if (delta > 1.5f / 72f)
                hitches++;
        }

        public string Describe()
        {
            if (frames == 0)
                return "no frames";
            return "fps=" + (frames / seconds).ToString("F1") +
                   " cpuMain=" + (cpuMain / frames).ToString("F2") +
                   " cpuRender=" + (cpuRender / frames).ToString("F2") +
                   " gpu=" + (gpu / frames).ToString("F2") + " ms" +
                   " longest=" + (longest * 1000.0).ToString("F1") + " ms missed=" + hitches + "/" + frames;
        }
    }

    struct Step
    {
        public string label;
        public System.Func<QuestPerfProbe, System.Action> apply;
    }

    const string LightFireLabel = "light-fire";
    const string GoInsideLabel = "go-inside";
    const string TurnAroundLabel = "turn-around";

    // "-e perf house": what the house itself costs, with no fire. The view
    // moves inside, about 2 m from the burnable stove nearest the spawn and
    // facing it, then turns around to face the rest of the house. Each change
    // sits between two baselines. The house is one of the Neighborhood's, so
    // Neighborhood cannot be hidden as a whole. Run 2026-12-11 (commit
    // 3bc04c89, APK_OPTIMIZATION_NOTES.md) found lamps per object and
    // foveation within noise; these steps check the baked occlusion culling,
    // with screenshots (view-a/b against no-occlusion-a/b) to compare.
    static readonly Step[] HouseSteps =
    {
        new Step { label = "outside-baseline", apply = p => null },
        new Step { label = "outside-no-occlusion", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "outside-baseline", apply = p => null },
        new Step { label = GoInsideLabel, apply = p => null },
        new Step { label = "view-a", apply = p => null },
        new Step { label = "no-occlusion-a", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "no-skyline", apply = p => p.Hide("Silhouettes") },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "no-buildings", apply = p => p.Hide("Buildings") },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "msaa-2x", apply = p => p.WithMsaa(2) },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "no-sun-shadows", apply = p => p.WithoutSunShadows() },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = TurnAroundLabel, apply = p => null },
        new Step { label = "view-b", apply = p => null },
        new Step { label = "no-occlusion-b", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "no-skyline", apply = p => p.Hide("Silhouettes") },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "no-buildings", apply = p => p.Hide("Buildings") },
        new Step { label = "house-baseline", apply = p => null },
        new Step { label = "msaa-2x", apply = p => p.WithMsaa(2) },
        new Step { label = "house-baseline", apply = p => null },
    };

    // The run has two parts. First the view is held at the player's spawn,
    // facing the house, with no fire: the scene's own cost (geometry, shadows,
    // post-processing, eye buffer settings). Then light-fire sets the stove
    // nearest the spawn on fire (unless something already burns), waits for
    // the smoke to build, and the view moves next to it for the worst case.
    // Earlier runs (2026-11-19 and 2026-12-10, in APK_OPTIMIZATION_NOTES.md)
    // measured what each fire effect and render setting costs; these steps
    // check the Quest settings in QuestPerformanceSettings against the old ones.
    // "-e perf fire": the probe's view and fire, checking that the baked
    // occlusion culling leaves the smoke and flames alone. Screenshot pairs
    // (fire-view-a/b against fire-no-occlusion-a/b) sit next to each other, as
    // the smoke keeps changing.
    static readonly Step[] FireSteps =
    {
        new Step { label = "baseline", apply = p => null },
        new Step { label = "no-occlusion", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "baseline", apply = p => null },
        new Step { label = LightFireLabel, apply = p => p.LightFire() },
        new Step { label = "fire-baseline", apply = p => null },
        new Step { label = "fire-view-a", apply = p => null },
        new Step { label = "fire-no-occlusion-a", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "fire-baseline", apply = p => null },
        new Step { label = "fire-no-occlusion-b", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "fire-view-b", apply = p => null },
        new Step { label = "fire-no-occlusion", apply = p => p.WithoutOcclusionCulling() },
        new Step { label = "fire-baseline", apply = p => null },
    };

    // "-e perf smoke": what the smoke costs where the user's walk through Base
    // (2026-12-13, questperf-walk-20261213-184738.csv) needed the most GPU
    // time, 20-22 ms. The house fire burns from the start and its smoke fills
    // the house by about 150 s, so the run waits for that first. At each spot
    // the view is held where the head was, facing the same way (the walk log
    // has no pitch), and each change sits between two baselines. The eye
    // buffers stay at the render pipeline asset's scale all run, as in smoke.
    const string SmokeBuildsLabel = "smoke-builds";
    const float SmokeBuildSeconds = 170f;

    struct Spot
    {
        public string name;
        public Vector3 eye;
        public float yaw;
    }

    static readonly Spot[] WalkSpots =
    {
        new Spot { name = "a", eye = new Vector3(5.14f, 1.32f, 16.40f), yaw = 285f },
        new Spot { name = "b", eye = new Vector3(-0.99f, 1.31f, -0.72f), yaw = 76f },
        new Spot { name = "c", eye = new Vector3(12.29f, 1.31f, 15.02f), yaw = 231f },
    };

    static readonly Step[] SmokeSteps = BuildSmokeSteps();

    static Step[] BuildSmokeSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        foreach (Spot spot in WalkSpots)
        {
            Spot at = spot;
            list.Add(new Step { label = "go-" + at.name, apply = p => p.HoldAt(at) });
            void Change(string label, System.Func<QuestPerfProbe, System.Action> apply)
            {
                list.Add(new Step { label = at.name + "-" + label, apply = apply });
                list.Add(new Step { label = at.name + "-baseline", apply = p => null });
            }
            Change("no-lingering", p => p.HideEffects("Only_smoke_lingering"));
            Change("no-contained", p => p.HideEffects("Only_smoke_contained"));
            Change("no-plume", p => p.HideEffects("Only_smoke_plume"));
            Change("no-vent", p => p.HideEffects("Window_smoke"));
            Change("no-flames", p => p.HideEffects("Flame_box"));
            Change("no-fire-effects", p => p.HideAllFireEffects());
            // The smoke pass's own cost: its depth copy and composite with nothing to draw.
            Change("empty-pass", p => p.All(p.HideAllFireEffects(), p.WithLowResDebug(true, false, false)));
            Change("smoke-0.125", p => p.WithSmokeScale(0.125f));
            Change("no-depth-copy", p => p.WithLowResDebug(false, true, false));
            Change("eye-0.8", p => p.WithEyeResolution(0.8f));
        }
        return list.ToArray();
    }

    // "-e perf look": the Quest smoke look of 2026-12-13 (QuestPerformanceSettings:
    // thicker room smoke, a narrower and lighter plume over the stove) against
    // the one before it. After the house has filled, the view starts at the
    // burning stove, then moves to walk spots c (the bedroom through its
    // window) and b (the front of the house). Each place gets a pair, new then
    // old; the plume takes a few seconds to change size, so screenshots wait.
    static readonly Step[] LookSteps = BuildLookSteps();

    static Step[] BuildLookSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        // Base's stove burns from the start, so the probe lights no fire of its
        // own to find a view of: this is where the fire view of earlier runs stood.
        var stove = new Spot { name = "stove", eye = new Vector3(7.81f, 1.70f, 6.06f), yaw = 292f };

        // Outside the front wall, at the spawn facing the stove: with the fire
        // burning, dark streaks showed on the wall's upper part (2026-12-13),
        // and not in a run without fire. Each step takes one suspect away.
        var wall = new Spot { name = "wall", eye = new Vector3(5.60f, 1.58f, -3.05f), yaw = 1f };
        list.Add(new Step { label = "go-wall", apply = p => p.HoldAt(wall) });
        list.Add(new Step { label = "wall-new", apply = p => null });
        list.Add(new Step { label = "wall-no-smoke", apply = p => p.All(p.HideEffects("Only_smoke"), p.HideEffects("Window_smoke")) });
        list.Add(new Step { label = "wall-new", apply = p => null });
        list.Add(new Step { label = "wall-no-fire-effects", apply = p => p.HideAllFireEffects() });
        list.Add(new Step { label = "wall-new", apply = p => null });
        list.Add(new Step { label = "wall-no-light-shadows", apply = p => p.WithoutPointLightShadows() });
        list.Add(new Step { label = "wall-new", apply = p => null });

        foreach (Spot spot in new[] { stove, WalkSpots[2], WalkSpots[1] })
        {
            Spot at = spot;
            list.Add(new Step { label = "go-" + at.name, apply = p => p.HoldAt(at) });
            list.Add(new Step { label = at.name + "-new", apply = p => null });
            list.Add(new Step { label = at.name + "-old", apply = p => p.WithSmokeLook(3f, 4f, 0.4f) });
            list.Add(new Step { label = at.name + "-new", apply = p => null });
            // What drawing the smoke and flames sharper costs here, and how they look at 0.25.
            list.Add(new Step { label = at.name + "-smoke-0.25", apply = p => p.WithSmokeScale(0.25f) });
            list.Add(new Step { label = at.name + "-new", apply = p => null });
        }
        return list.ToArray();
    }

    // "-e perf wall": the streaks on the outside of Base's front wall. With the
    // fire burning, sharp-edged grey streaks showed on the part of the front
    // wall that sits back (the kitchen's, z 0.4), seen from the spawn
    // (2026-12-13). A run that took one suspect away per step found them only
    // in the low-resolution smoke, and only with the lingering smoke shown:
    // the smoke's depth-only copy held the wall's far face, so smoke inside
    // the wall showed. Each spot now compares the fix (both sides of every
    // triangle in the copy, LowResSmokeFeature.TwoSidedOccluders) with the old
    // copy and with the smoke at full resolution against the frame's own depth.
    // Outside the wall, 1.5 m from it, and inside, at the stove and at walk
    // spot c, where smoke in the next room could show through a wall the same way.
    static readonly Step[] WallSteps = BuildWallSteps();

    static Step[] BuildWallSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        var far = new Spot { name = "wall", eye = new Vector3(5.60f, 1.58f, -3.05f), yaw = 1f };
        var near = new Spot { name = "near", eye = new Vector3(8.50f, 1.58f, -1.10f), yaw = 0f };
        var stove = new Spot { name = "stove", eye = new Vector3(7.81f, 1.70f, 6.06f), yaw = 292f };
        foreach (Spot spot in new[] { far, near, stove, WalkSpots[2] })
        {
            Spot at = spot;
            string n = at.name;
            list.Add(new Step { label = "go-" + n, apply = p => p.HoldAt(at) });
            list.Add(new Step { label = n + "-new", apply = p => null });
            list.Add(new Step { label = n + "-one-sided", apply = p => p.WithTwoSidedOccluders(false) });
            list.Add(new Step { label = n + "-new", apply = p => null });
            list.Add(new Step { label = n + "-full-res", apply = p => p.WithLowRes(false) });
            list.Add(new Step { label = n + "-new", apply = p => null });
        }
        return list.ToArray();
    }

    // "-e perf fog": the fog that hides the room while the head is in the smoke
    // layer (SmokeImmersionFog). In a walk the smoke seemed to clear around
    // the viewer (2026-12-13): the cards nearest the eyes slip past them. Each
    // spot compares the view with and without the fog. First standing 2.5 to
    // 3 m from three of Base's windows (centered 2 m up, 1.5 m wide), where
    // the sky shows through and the fog does not reach it; then at the stove
    // and in the west hallway, looking down its length, where a walk needed
    // the most GPU time; then crouched at the stove, under the smoke layer,
    // where the fog should be off. A standing head was about 1.5 m up in the
    // walks. Walk spot c's bedroom had no smoke at that height by then.
    static readonly Step[] FogSteps = BuildFogSteps();

    // "-e perf outside": the 360 size-up. A walk on 2026-12-13 kept 72 FPS in
    // the front yard facing east (10-12 ms of GPU time) but dropped to 40 FPS
    // facing west along the front of the house and out of the front door
    // (20-24 ms), toward the street's houses, a 349k-triangle pickup truck and
    // the 1.34M-triangle skyline beyond. At each spot, with the house smoking:
    // the skyline as geometry instead of baked into the sky
    // (FarSceneryBackdrop), without the street, without the truck, the
    // smoke's depth copy shared with the flames or left out, and the weaker
    // foveation and larger eye buffers that look sharper. The first run
    // (outside1) found the skyline baked saved 3.5-3.9 ms facing southwest and
    // out of the door, and the truck and street cost 4-6 ms each, much of it
    // in the depth copies. Outside, the flames now share the smoke's depth
    // copy and the truck and the far buildings stay out of it
    // (QuestPerformanceSettings): each spot measures that against the flames'
    // own copy, the truck and buildings in the copy, no truck, no furniture
    // in the neighbors' houses (most of the street's triangles), the truck's
    // shadow cast by its body alone, no sun shadows, and the sharper eye
    // settings. Last, from behind the truck toward the house, whether smoke
    // shows over the truck now that the depth copy leaves it out.
    static readonly Step[] OutsideSteps = BuildOutsideSteps();

    static Step[] BuildOutsideSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        Spot[] spots =
        {
            new Spot { name = "west", eye = new Vector3(8.0f, 1.6f, -2.3f), yaw = 277f },
            new Spot { name = "southwest", eye = new Vector3(11.6f, 1.6f, -2.1f), yaw = 242f },
            new Spot { name = "door", eye = new Vector3(2.0f, 1.6f, -1.5f), yaw = 156f },
            new Spot { name = "east", eye = new Vector3(5.8f, 1.6f, -1.6f), yaw = 89f },
        };
        foreach (Spot spot in spots)
        {
            Spot at = spot;
            void Add(string label, System.Func<QuestPerfProbe, System.Action> apply) => list.Add(new Step { label = at.name + "-" + label, apply = apply });
            list.Add(new Step { label = "go-" + at.name, apply = p => p.HoldAt(at) });
            Add("now", p => null);
            Add("flames-own", p => p.WithFlameScale(0.35f, false));
            Add("scenery-in-depth", p => p.WithFarSceneryInDepthCopy());
            Add("no-truck", p => p.Hide("Ford F250"));
            Add("no-neighbor-furniture", p => p.WithoutFurnitureIn("Neighborhood/OneSideOfStreet", "Neighborhood/OtherSideOfStreet", "RoomGeneratorForNeighborhood"));
            Add("truck-body-shadow", p => p.WithShadowsOnlyFrom("Ford F250", "F250 Paint Red"));
            Add("no-sun-shadows", p => p.WithoutSunShadows());
            Add("fov-0.5", p => p.WithoutSmokeFoveation());
            Add("eye-1.2", p => p.WithEyeResolution(1.2f));
            Add("now", p => null);
        }

        // Across the street, with the truck between the eye and the house.
        var pastTruck = new Spot { name = "past-truck", eye = new Vector3(1.2f, 1.5f, -16.5f), yaw = 0f };
        list.Add(new Step { label = "go-past-truck", apply = p => p.HoldAt(pastTruck) });
        list.Add(new Step { label = "past-truck-now", apply = p => null });
        list.Add(new Step { label = "past-truck-scenery-in-depth", apply = p => p.WithFarSceneryInDepthCopy() });
        list.Add(new Step { label = "past-truck-now", apply = p => null });
        return list.ToArray();
    }

    /// <summary>
    /// Stops drawing the furniture in the houses under the roots: every mesh
    /// renderer whose mesh has a name. The houses' generated walls, floors and
    /// roofs have unnamed meshes and stay. Of the street's 526k triangles,
    /// about 480k are furniture (gas stoves alone 184k), in houses a trainee
    /// sees from outside.
    /// </summary>
    System.Action WithoutFurnitureIn(params string[] roots)
    {
        var hidden = new List<Renderer>();
        foreach (string root in roots)
        {
            GameObject found = GameObject.Find(root);
            if (found == null)
                continue;

            foreach (MeshRenderer renderer in found.GetComponentsInChildren<MeshRenderer>())
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (!renderer.enabled || filter == null || filter.sharedMesh == null || string.IsNullOrEmpty(filter.sharedMesh.name))
                    continue;

                renderer.enabled = false;
                hidden.Add(renderer);
            }
        }

        Debug.Log("[QuestPerf] hid " + hidden.Count + " furniture renderers in the neighbors' houses");
        return () =>
        {
            foreach (Renderer renderer in hidden)
            {
                if (renderer != null)
                    renderer.enabled = true;
            }
        };
    }

    /// <summary>Only the named renderer under Root casts shadows.</summary>
    System.Action WithShadowsOnlyFrom(string root, string keep)
    {
        GameObject found = GameObject.Find(root);
        if (found == null)
            return null;

        var changed = new List<(Renderer, UnityEngine.Rendering.ShadowCastingMode)>();
        foreach (Renderer renderer in found.GetComponentsInChildren<Renderer>())
        {
            if (renderer.name == keep || renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                continue;

            changed.Add((renderer, renderer.shadowCastingMode));
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        return () =>
        {
            foreach ((Renderer renderer, UnityEngine.Rendering.ShadowCastingMode mode) in changed)
            {
                if (renderer != null)
                    renderer.shadowCastingMode = mode;
            }
        };
    }

    // "-e perf rooms": how thick the smoke is around a viewer, room by room
    // and head height by head height. The user asked for the smoke to be
    // thickest in the fire's room and thinner away from it, yet in every room
    // (2026-12-13), and to sit lower, so a trainee has to get low to see
    // under it. In the kitchen (the fire), the hall beside it, and three
    // rooms away from it, standing (1.65 m), at 1.2 and 0.9 m, and crouched
    // at 0.7 m. The log's in-smoke column is the fog's share, 0 to 1.
    static readonly Step[] RoomSteps = BuildRoomSteps();

    static Step[] BuildRoomSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        Spot[] spots =
        {
            new Spot { name = "kitchen", eye = new Vector3(7.81f, 1.65f, 6.06f), yaw = 292f },
            new Spot { name = "hall", eye = new Vector3(2.20f, 1.65f, 4.50f), yaw = 0f },
            new Spot { name = "front", eye = new Vector3(-0.50f, 1.65f, 2.00f), yaw = 16f },
            new Spot { name = "back", eye = new Vector3(3.00f, 1.65f, 12.50f), yaw = 195f },
            new Spot { name = "corner", eye = new Vector3(-0.50f, 1.65f, 13.00f), yaw = 164f },
        };
        foreach (Spot spot in spots)
        {
            foreach (float height in new[] { 1.65f, 1.2f, 0.9f, 0.7f })
            {
                Spot at = spot;
                at.eye.y = height;
                string label = at.name + "-" + height.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                list.Add(new Step { label = "go-" + label, apply = p => p.HoldAt(at) });
                list.Add(new Step { label = label, apply = p => null });
            }
        }
        return list.ToArray();
    }

    System.Action WithLiveSkyline()
    {
        FarSceneryBackdrop backdrop = FarSceneryBackdrop.Active;
        if (backdrop == null || backdrop.Live)
            return null;

        backdrop.SetLive(true);
        return () => backdrop.SetLive(false);
    }

    static Step[] BuildFogSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        var frontWindow = new Spot { name = "front-window", eye = new Vector3(-0.50f, 1.60f, 2.00f), yaw = 196f };
        var backWindow = new Spot { name = "back-window", eye = new Vector3(3.00f, 1.60f, 12.50f), yaw = 15f };
        var cornerWindow = new Spot { name = "corner-window", eye = new Vector3(-0.50f, 1.60f, 13.00f), yaw = 344f };
        var stove = new Spot { name = "stove", eye = new Vector3(7.81f, 1.70f, 6.06f), yaw = 292f };
        var hall = new Spot { name = "hall", eye = new Vector3(2.20f, 1.65f, 4.50f), yaw = 0f };
        var crouch = new Spot { name = "crouch", eye = new Vector3(7.81f, 0.80f, 6.06f), yaw = 292f };
        foreach (Spot spot in new[] { frontWindow, backWindow, cornerWindow, stove, hall, crouch })
        {
            Spot at = spot;
            string n = at.name;
            list.Add(new Step { label = "go-" + n, apply = p => p.HoldAt(at) });
            list.Add(new Step { label = n + "-fog", apply = p => null });
            list.Add(new Step { label = n + "-no-fog", apply = p => p.WithoutImmersionFog() });
            list.Add(new Step { label = n + "-fog", apply = p => null });
        }
        return list.ToArray();
    }

    System.Action WithoutImmersionFog()
    {
        SmokeImmersionFog fog = FindAnyObjectByType<SmokeImmersionFog>();
        if (fog == null)
            return null;

        fog.enabled = false;
        return () => fog.enabled = true;
    }

    // "-e perf flames": the fire in the smoke. The user found the fire too easy
    // to see through the smoke and asked for sharper flames, but not at the
    // cost of frames (2026-12-13). Standing in the smoke 1.5 m and 2.5 m from
    // the stove and 4 m away across the kitchen, the flames fade out over 4,
    // 2.5, 2 and 1.5 m (SmokeImmersionFog's Flame Visibility). At 2.5 m,
    // and crouched 1.2 m from the stove under the smoke, the flames drawn
    // sharper: a sharper filter, and their own resolution (0.35, 0.5) instead
    // of the smoke's.
    static readonly Step[] FlameSteps = BuildFlameSteps();

    static Step[] BuildFlameSteps()
    {
        var list = new List<Step> { new Step { label = SmokeBuildsLabel, apply = p => p.LightFire() } };
        var stove = new Spot { name = "stove", eye = new Vector3(7.81f, 1.70f, 6.06f), yaw = 292f };
        var far = new Spot { name = "far", eye = new Vector3(7.00f, 1.60f, 3.00f), yaw = 343f };
        var close = new Spot { name = "close", eye = new Vector3(6.90f, 0.90f, 6.50f), yaw = 290f };
        var near = new Spot { name = "near", eye = new Vector3(6.99f, 1.65f, 6.39f), yaw = 292f };

        void Add(string label, System.Func<QuestPerfProbe, System.Action> apply) => list.Add(new Step { label = label, apply = apply });
        void Visibility(string n)
        {
            Add(n + "-vis-4", p => p.WithFlameVisibility(4f));
            Add(n + "-vis-2.5", p => p.WithFlameVisibility(2.5f));
            Add(n + "-vis-2", p => p.WithFlameVisibility(2f));
            Add(n + "-vis-1.5", p => p.WithFlameVisibility(1.5f));
        }
        void Sharpness(string n)
        {
            Add(n + "-sharp", p => p.WithFlameScale(0f, true));
            Add(n + "-flames-0.35", p => p.WithFlameScale(0.35f, false));
            Add(n + "-flames-0.35-sharp", p => p.WithFlameScale(0.35f, true));
            Add(n + "-flames-0.5", p => p.WithFlameScale(0.5f, false));
        }

        Add("go-stove", p => p.HoldAt(stove));
        Add("stove-now", p => null);
        Visibility("stove");
        Sharpness("stove");
        Add("stove-now", p => null);
        Add("go-far", p => p.HoldAt(far));
        Add("far-now", p => null);
        Visibility("far");
        Add("far-now", p => null);
        Add("go-near", p => p.HoldAt(near));
        Add("near-now", p => null);
        Visibility("near");
        Add("near-now", p => null);
        Add("go-close", p => p.HoldAt(close));
        Add("close-now", p => null);
        Sharpness("close");
        Add("close-now", p => null);
        return list.ToArray();
    }

    System.Action WithFlameVisibility(float visibility)
    {
        SmokeImmersionFog fog = FindAnyObjectByType<SmokeImmersionFog>();
        if (fog == null)
            return null;

        float before = fog.flameVisibility;
        fog.flameVisibility = visibility;
        return () => fog.flameVisibility = before;
    }

    System.Action WithFlameScale(float scale, bool sharpen)
    {
        float beforeScale = LowResSmokeFeature.FlameScale;
        bool beforeSharpen = LowResSmokeFeature.SharpenFlames;
        LowResSmokeFeature.FlameScale = scale;
        LowResSmokeFeature.SharpenFlames = sharpen;
        return () =>
        {
            LowResSmokeFeature.FlameScale = beforeScale;
            LowResSmokeFeature.SharpenFlames = beforeSharpen;
        };
    }

    System.Action WithTwoSidedOccluders(bool twoSided)
    {
        bool before = LowResSmokeFeature.TwoSidedOccluders;
        LowResSmokeFeature.TwoSidedOccluders = twoSided;
        return () => LowResSmokeFeature.TwoSidedOccluders = before;
    }

    System.Action WithLowRes(bool lowRes)
    {
        bool before = LowResSmokeFeature.LowRes;
        LowResSmokeFeature.LowRes = lowRes;
        return () => LowResSmokeFeature.LowRes = before;
    }

    /// <summary>The room smoke's and the plume's opacity and the plume's particle size, on every IgnisSmokeDiffusion.</summary>
    System.Action WithSmokeLook(float lingeringOpacity, float plumeOpacity, float plumeSize)
    {
        var changed = new List<(IgnisSmokeDiffusion diffusion, float lingering, float plume, float size)>();
        foreach (IgnisSmokeDiffusion diffusion in FindObjectsByType<IgnisSmokeDiffusion>(FindObjectsSortMode.None))
        {
            changed.Add((diffusion, diffusion.lingeringOpacity, diffusion.plumeOpacity, diffusion.plumeParticleSize));
            // Both opacities are applied every frame, to the particles already in the air too.
            diffusion.lingeringOpacity = lingeringOpacity;
            diffusion.plumeOpacity = plumeOpacity;
            diffusion.SetPlumeParticleSize(plumeSize);
        }

        return () =>
        {
            foreach (var (diffusion, lingering, plume, size) in changed)
            {
                if (diffusion == null)
                    continue;
                diffusion.lingeringOpacity = lingering;
                diffusion.plumeOpacity = plume;
                diffusion.SetPlumeParticleSize(size);
            }
        };
    }

    System.Action HoldAt(Spot spot)
    {
        viewPoint = spot.eye;
        viewTarget = spot.eye + Quaternion.Euler(0f, spot.yaw, 0f) * Vector3.forward;
        viewPlaced = true;
        Debug.Log("[QuestPerf] holding the view at walk spot " + spot.name + " " + viewPoint.ToString("F2") + ", heading " + spot.yaw.ToString("F0"));
        return null;
    }

    static readonly Step[] Steps =
    {
        new Step { label = "baseline", apply = p => null },
        new Step { label = "render-scale-1.0", apply = p => p.WithoutSharpRenderScale() },
        new Step { label = "baseline", apply = p => null },
        new Step { label = "render-scale-1.0", apply = p => p.WithoutSharpRenderScale() },
        new Step { label = "baseline", apply = p => null },
        // The Quest settings as they were before 2026-12-11.
        new Step { label = "old-settings", apply = p => p.WithOldQuestSettings() },
        new Step { label = "baseline", apply = p => null },
        new Step { label = "old-settings", apply = p => p.WithOldQuestSettings() },
        new Step { label = "baseline", apply = p => null },
        new Step { label = LightFireLabel, apply = p => p.LightFire() },
        // The smoke keeps building, so every change sits between two baselines.
        new Step { label = "fire-baseline", apply = p => null },
        new Step { label = "fire-old-settings", apply = p => p.WithOldQuestSettings() },
        new Step { label = "fire-baseline", apply = p => null },
        new Step { label = "fire-old-settings", apply = p => p.WithOldQuestSettings() },
        new Step { label = "fire-baseline", apply = p => null },
    };

    /// <summary>Post-processing on the headset camera all the time, as before QuestPostProcessing.</summary>
    System.Action WithoutQuestPostProcessing()
    {
        QuestPostProcessing manager = FindAnyObjectByType<QuestPostProcessing>();
        if (manager == null)
            return null;

        manager.enabled = false;
        return () => manager.enabled = true;
    }

    /// <summary>QuestPerformanceSettings keeps the render pipeline asset's Render Scale with no smoke in view.</summary>
    System.Action WithoutSharpRenderScale()
    {
        bool before = QuestPerformanceSettings.SharpWithoutSmoke;
        QuestPerformanceSettings.SharpWithoutSmoke = false;
        return () => QuestPerformanceSettings.SharpWithoutSmoke = before;
    }

    /// <summary>
    /// The Quest settings before 2026-12-11: post-processing all the time,
    /// foveation 0.5 in smoke too, smoke and flames at the renderer's 0.35 and
    /// the eye buffers at the render pipeline asset's scale.
    /// </summary>
    System.Action WithOldQuestSettings()
    {
        return All(WithoutQuestPostProcessing(), WithoutSmokeFoveation(), WithSmokeScale(0.35f), WithoutSharpRenderScale());
    }

    /// <summary>Switches the eye buffer between its scale and this one every so many seconds.</summary>
    System.Action WithEyeResolutionSwitching(float scale, float seconds)
    {
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        if (asset == null)
            return null;

        float before = asset.renderScale;
        switchBase = before;
        switchScale = scale;
        switchSeconds = seconds;
        nextSwitch = Time.realtimeSinceStartup + seconds;
        return () =>
        {
            switchSeconds = 0f;
            asset.renderScale = before;
        };
    }

    /// <summary>
    /// Static-batches the renderers under these scene objects at runtime, the
    /// way a build would with Batching Static set. Cannot be undone.
    /// </summary>
    System.Action WithBatchedScenery(params string[] roots)
    {
        long before = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong();
        foreach (string root in roots)
        {
            GameObject found = GameObject.Find(root);
            if (found != null)
                StaticBatchingUtility.Combine(found);
        }

        long added = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() - before;
        Debug.Log("[QuestPerf] batched " + string.Join(", ", roots) + ", memory " + (added >= 0 ? "+" : "") + added / (1024 * 1024) + " MB");
        return null;
    }

    System.Action WithoutFxaa()
    {
        Camera camera = Camera.main;
        if (camera == null)
            return null;

        UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
        AntialiasingMode before = data.antialiasing;
        data.antialiasing = AntialiasingMode.None;
        return () => data.antialiasing = before;
    }

    /// <summary>Bloom in every scene volume: on or off, with or without its high-quality filtering.</summary>
    System.Action WithBloom(bool on, bool highQualityFiltering)
    {
        var restore = new List<(Bloom bloom, bool active, bool overridden, bool highQuality)>();
        foreach (UnityEngine.Rendering.Volume volume in FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
        {
            UnityEngine.Rendering.VolumeProfile profile = volume.HasInstantiatedProfile() ? volume.profile : volume.sharedProfile;
            if (profile == null || !profile.TryGet(out Bloom bloom))
                continue;

            restore.Add((bloom, bloom.active, bloom.highQualityFiltering.overrideState, bloom.highQualityFiltering.value));
            bloom.active = bloom.active && on;
            bloom.highQualityFiltering.Override(highQualityFiltering);
        }

        return () =>
        {
            foreach (var (bloom, active, overridden, highQuality) in restore)
            {
                bloom.active = active;
                bloom.highQualityFiltering.overrideState = overridden;
                bloom.highQualityFiltering.value = highQuality;
            }
        };
    }

    System.Action WithoutShadowsFrom(params string[] roots)
    {
        var restore = new List<(Renderer renderer, UnityEngine.Rendering.ShadowCastingMode mode)>();
        foreach (string root in roots)
        {
            GameObject found = GameObject.Find(root);
            if (found == null)
                continue;
            foreach (Renderer renderer in found.GetComponentsInChildren<Renderer>())
            {
                restore.Add((renderer, renderer.shadowCastingMode));
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        return () =>
        {
            foreach (var (renderer, mode) in restore)
                if (renderer != null)
                    renderer.shadowCastingMode = mode;
        };
    }

    /// <summary>
    /// Turns off the per-frame fire scripts on every object that is not burning
    /// (hundreds per house: FlammableObject, FireProfileController,
    /// NetworkedFireState, HazardTemperature), to see what they cost the CPU.
    /// </summary>
    System.Action WithoutIdleFireScripts()
    {
        var off = new List<Behaviour>();
        foreach (FlammableObject flammable in FindObjectsByType<FlammableObject>(FindObjectsSortMode.None))
        {
            if (flammable.onFire)
                continue;
            foreach (MonoBehaviour behaviour in flammable.GetComponents<MonoBehaviour>())
            {
                string type = behaviour.GetType().Name;
                if (!behaviour.enabled || (type != "FlammableObject" && type != "FireProfileController" && type != "NetworkedFireState" && type != "HazardTemperature"))
                    continue;
                behaviour.enabled = false;
                off.Add(behaviour);
            }
        }
        Debug.Log("[QuestPerf] turned off " + off.Count + " idle fire scripts");
        return () =>
        {
            foreach (Behaviour behaviour in off)
                if (behaviour != null)
                    behaviour.enabled = true;
        };
    }

    System.Action WithMsaa(int samples)
    {
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        if (asset == null)
            return null;
        int before = asset.msaaSampleCount;
        asset.msaaSampleCount = samples;
        return () => asset.msaaSampleCount = before;
    }

    /// <summary>The headset camera ignores the scene's baked occlusion data, as before it was baked.</summary>
    System.Action WithoutOcclusionCulling()
    {
        Camera camera = Camera.main;
        if (camera == null)
            return null;
        int effects = 0, safe = 0;
        foreach (VisualEffect effect in FindObjectsByType<VisualEffect>(FindObjectsSortMode.None))
        {
            Renderer renderer = effect.GetComponent<Renderer>();
            if (renderer == null)
                continue;
            effects++;
            if (!renderer.allowOcclusionWhenDynamic)
                safe++;
        }
        Debug.Log("[QuestPerf] VFX Graph effects kept out of occlusion culling: " + safe + " of " + effects);

        bool before = camera.useOcclusionCulling;
        camera.useOcclusionCulling = false;
        return () => camera.useOcclusionCulling = before;
    }

    /// <summary>How many lamps (additional lights) may light each object: 5 since 2026-12-10, 2 before, 0 for none.</summary>
    System.Action WithLightsPerObject(int count)
    {
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        if (asset == null)
            return null;
        int before = asset.maxAdditionalLightsCount;
        asset.maxAdditionalLightsCount = count;
        return () => asset.maxAdditionalLightsCount = before;
    }

    /// <summary>
    /// Asks the runtime for a CPU and GPU performance level (XR_EXT_performance_settings).
    /// Needs the XR Performance Settings OpenXR feature in the build; without it
    /// the call does nothing and says so. There is no way back to the default.
    /// </summary>
    System.Action WithPerformanceLevel(UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.PerformanceLevelHint level)
    {
        bool cpu = UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.XrPerformanceSettingsFeature.SetPerformanceLevelHint(
            UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.PerformanceDomain.Cpu, level);
        bool gpu = UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.XrPerformanceSettingsFeature.SetPerformanceLevelHint(
            UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.PerformanceDomain.Gpu, level);
        Debug.Log("[QuestPerf] performance level " + level + ": cpu " + (cpu ? "set" : "refused") + ", gpu " + (gpu ? "set" : "refused"));
        return null;
    }

    FlammableObject litFire;

    /// <summary>Sets the stove nearest the spawn on fire, unless a fire already burns.</summary>
    System.Action LightFire()
    {
        foreach (FlammableObject candidate in FindObjectsByType<FlammableObject>(FindObjectsSortMode.None))
        {
            if (candidate.onFire)
            {
                Debug.Log("[QuestPerf] " + candidate.name + " already burns; not lighting another fire");
                return null;
            }
        }

        FlammableObject fire = FindStoveNear(spawnEye);
        if (fire == null)
        {
            Debug.Log("[QuestPerf] found nothing to set on fire");
            return null;
        }

        litFire = fire;
        fire.SetOnFireFromCenter();
        viewPlaced = false;
        Debug.Log("[QuestPerf] set " + fire.name + " at " + fire.transform.position.ToString("F2") + " on fire");
        return null;
    }

    /// <summary>The stove nearest a point, or the nearest flammable object when there is no stove.</summary>
    static FlammableObject FindStoveNear(Vector3 point)
    {
        FlammableObject nearestStove = null, nearest = null;
        float stoveDistance = float.MaxValue, distance = float.MaxValue;
        foreach (FlammableObject candidate in FindObjectsByType<FlammableObject>(FindObjectsSortMode.None))
        {
            float d = (candidate.transform.position - point).sqrMagnitude;
            if (d < distance)
            {
                distance = d;
                nearest = candidate;
            }
            if (d < stoveDistance && candidate.name.IndexOf("Stove", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                stoveDistance = d;
                nearestStove = candidate;
            }
        }
        return nearestStove != null ? nearestStove : nearest;
    }

    System.Action HideAllFireEffects()
    {
        return All(HideEffects("Only_smoke"), HideEffects("Window_smoke"), HideEffects("Flame_box"));
    }

    System.Action WithLowResFlames(bool lowRes)
    {
        bool before = LowResSmokeEffects.LowResFlames;
        LowResSmokeEffects.LowResFlames = lowRes;
        return () => LowResSmokeEffects.LowResFlames = before;
    }

    System.Action WithFarSceneryInDepthCopy()
    {
        LowResSmokeFeature.SkipFarScenery = false;
        return () => LowResSmokeFeature.SkipFarScenery = true;
    }

    System.Action WithLowResDebug(bool forceOn, bool skipOccluders, bool skipComposite)
    {
        LowResSmokeFeature.DebugForceOn = forceOn;
        LowResSmokeFeature.DebugSkipOccluders = skipOccluders;
        LowResSmokeFeature.DebugSkipComposite = skipComposite;
        return () =>
        {
            LowResSmokeFeature.DebugForceOn = false;
            LowResSmokeFeature.DebugSkipOccluders = false;
            LowResSmokeFeature.DebugSkipComposite = false;
        };
    }

    /// <summary>The plume's particle size as a multiple of the scene's Smoke Particle Size.</summary>
    System.Action WithPlumeSize(float particleSize)
    {
        var changed = new List<(IgnisSmokeDiffusion diffusion, float size)>();
        foreach (IgnisSmokeDiffusion diffusion in FindObjectsByType<IgnisSmokeDiffusion>(FindObjectsSortMode.None))
        {
            changed.Add((diffusion, diffusion.plumeParticleSize));
            diffusion.SetPlumeParticleSize(particleSize);
        }

        return () =>
        {
            foreach (var (diffusion, size) in changed)
                if (diffusion != null)
                    diffusion.SetPlumeParticleSize(size);
        };
    }

    System.Action WithoutPointLightShadows()
    {
        var changed = new List<(Light light, LightShadows shadows)>();
        foreach (Light light in FindObjectsByType<Light>(FindObjectsSortMode.None))
        {
            if (light.type == LightType.Directional || light.shadows == LightShadows.None)
                continue;
            changed.Add((light, light.shadows));
            light.shadows = LightShadows.None;
        }

        return () =>
        {
            foreach (var (light, shadows) in changed)
                if (light != null)
                    light.shadows = shadows;
        };
    }

    System.Action WithLowResSmoke(bool lowRes)
    {
        bool before = LowResSmokeFeature.LowRes;
        LowResSmokeFeature.LowRes = lowRes;
        return () => LowResSmokeFeature.LowRes = before;
    }

    System.Action WithSmokeHighPrecision(bool highPrecision)
    {
        bool before = LowResSmokeFeature.HighPrecision;
        LowResSmokeFeature.HighPrecision = highPrecision;
        return () => LowResSmokeFeature.HighPrecision = before;
    }

    System.Action WithSmokeScale(float scale)
    {
        float before = LowResSmokeFeature.ScaleOverride;
        LowResSmokeFeature.ScaleOverride = scale;
        return () => LowResSmokeFeature.ScaleOverride = before;
    }

    System.Action All(params System.Action[] undos)
    {
        return () =>
        {
            for (int i = undos.Length - 1; i >= 0; i--)
                undos[i]?.Invoke();
        };
    }

    public static void StartIfRequested(GameObject host)
    {
        string mode = LaunchExtra("perf");
        if (string.IsNullOrEmpty(mode))
            mode = ModeFile();
        if (string.IsNullOrEmpty(mode))
            return;

        var probe = host.AddComponent<QuestPerfProbe>();
        probe.probe = mode == "probe" || mode == "house" || mode == "fire" || mode == "smoke" || mode == "look" || mode == "wall" || mode == "fog" || mode == "flames" || mode == "outside" || mode == "rooms";
        probe.steps = mode == "house" ? HouseSteps : mode == "fire" ? FireSteps : mode == "smoke" ? SmokeSteps : mode == "look" ? LookSteps : mode == "wall" ? WallSteps : mode == "fog" ? FogSteps : mode == "flames" ? FlameSteps : mode == "outside" ? OutsideSteps : mode == "rooms" ? RoomSteps : Steps;
        if (mode == "smoke" || mode == "look" || mode == "wall" || mode == "fog" || mode == "flames" || mode == "outside" || mode == "rooms")
            QuestPerformanceSettings.SharpWithoutSmoke = false;
        probe.oldSettings = mode == "old";
        probe.walk = mode == "walk";
        // QuestPerformanceSettings has applied its Smoke Resolution by now.
        if (float.TryParse(LaunchExtra("smokescale"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float smokeScale) && smokeScale > 0f && smokeScale <= 1f)
            LowResSmokeFeature.ScaleOverride = smokeScale;
        string plumeSpeed = "";
        if (float.TryParse(LaunchExtra("plumespeed"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float speed) && speed > 0f && speed <= 1f)
        {
            foreach (IgnisSmokeDiffusion diffusion in FindObjectsByType<IgnisSmokeDiffusion>(FindObjectsSortMode.None))
                diffusion.plumeSpeed = speed;
            plumeSpeed = ", plume speed " + speed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        }
        Debug.Log("[QuestPerf] started, mode=" + mode + ", frame timing stats " + (FrameTimingManager.IsFeatureEnabled() ? "on" : "off")
            + ", smoke resolution " + LowResSmokeFeature.ScaleOverride.ToString("F2") + plumeSpeed);
    }

    /// <summary>
    /// The mode from perf-mode.txt in the app's files folder, for a launch
    /// from the headset's app library, which passes no extras: written there
    /// over adb (adb shell "echo walk > /sdcard/Android/data/PACKAGE/files/perf-mode.txt"),
    /// it lets someone start a walk on their own, unplugged.
    /// </summary>
    static string ModeFile()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, "perf-mode.txt");
            if (!System.IO.File.Exists(path))
                return null;

            string mode = System.IO.File.ReadAllText(path).Trim();
            Debug.Log("[QuestPerf] mode " + mode + " from " + path);
            return mode;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[QuestPerf] could not read the mode file: " + e.Message);
            return null;
        }
    }

    static string LaunchExtra(string key)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            return intent.Call<string>("getStringExtra", key);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[QuestPerf] could not read the launch intent: " + e.Message);
        }
#endif
        return null;
    }

    // Where the probe holds the viewer: standing eye height, facing the fire.
    const float EyeHeight = 1.7f;
    const float FireDistance = 2.2f;
    XROrigin origin;
    bool viewPlaced;
    Vector3 viewPoint;
    Vector3 viewTarget;
    float nextViewSearch;
    bool spawnFound;
    Vector3 spawnEye;
    bool reported;

    void Start()
    {
        // After QuestPerformanceSettings has added its own components.
        if (oldSettings)
        {
            WithOldQuestSettings();
            Debug.Log("[QuestPerf] old Quest settings for the whole run");
        }
        if (walk)
            OpenWalkFile();
    }

    void OpenWalkFile()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath,
                "questperf-walk-" + System.DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
            walkFile = new System.IO.StreamWriter(path) { AutoFlush = true };
            walkFile.WriteLine("# smoke resolution " + LowResSmokeFeature.ScaleOverride.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
            walkFile.WriteLine("time,seconds,fps,missed,frames,longest_ms,cpu_main_ms,gpu_ms,smoke_share,x,y,z,yaw,render_scale,foveation,pitch");
            walkStart = Time.realtimeSinceStartup;
            Debug.Log("[QuestPerf] walk log: " + path);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[QuestPerf] could not open the walk log: " + e.Message);
            walk = false;
        }
    }

    static readonly int SmokeRoomCountId = Shader.PropertyToID("_SmokeRoomCount");
    static readonly int SmokeRoomCentersId = Shader.PropertyToID("_SmokeRoomCenters");
    static readonly int SmokeRoomExtentsId = Shader.PropertyToID("_SmokeRoomExtents");
    readonly List<Vector4> roomCenters = new List<Vector4>();
    readonly List<Vector4> roomExtents = new List<Vector4>();
    string writtenRooms;

    /// <summary>
    /// Writes the boxes the smoke is clipped to (SmokeRoomClipVolumes, as the
    /// shaders get them) into the walk log whenever they change, to find a box
    /// that reaches outside the house: smoke showed in streaks on the outside
    /// of Base's front wall (2026-12-13).
    /// </summary>
    void WriteSmokeRoomsIfChanged()
    {
        int count = Mathf.RoundToInt(Shader.GetGlobalFloat(SmokeRoomCountId));
        if (count <= 0)
            return;
        Shader.GetGlobalVectorArray(SmokeRoomCentersId, roomCenters);
        Shader.GetGlobalVectorArray(SmokeRoomExtentsId, roomExtents);
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < count && i < roomCenters.Count && i < roomExtents.Count; i++)
        {
            // Center xyz, half size xyz, and the box's turn (its right axis, x and z).
            text.Append("# smoke room ").Append(i).Append(" center ")
                .Append(roomCenters[i].x.ToString("F2", c)).Append(' ').Append(roomCenters[i].y.ToString("F2", c)).Append(' ').Append(roomCenters[i].z.ToString("F2", c))
                .Append(" half ").Append(roomExtents[i].x.ToString("F2", c)).Append(' ').Append(roomExtents[i].y.ToString("F2", c)).Append(' ').Append(roomExtents[i].z.ToString("F2", c))
                .Append(" right ").Append(roomCenters[i].w.ToString("F2", c)).Append(' ').Append(roomExtents[i].w.ToString("F2", c))
                .Append('\n');
        }

        string rooms = text.ToString();
        if (rooms == writtenRooms)
            return;
        writtenRooms = rooms;
        walkFile.Write("# smoke rooms at " + System.DateTime.Now.ToString("HH:mm:ss") + ": " + count + "\n" + rooms);
    }

    /// <summary>Adds this frame to the walk log, and writes a line once a second.</summary>
    void RecordWalk(float delta)
    {
        walkWindow.Add(delta, timings[0]);
        if (LowResSmokeFeature.HasSmoke)
            walkSmokeFrames++;

        float foveation = -1f;
        SubsystemManager.GetSubsystems(displays);
        foreach (XRDisplaySubsystem display in displays)
        {
            if (!display.running)
                continue;
            foveation = display.foveatedRenderingLevel;
            // Seconds or milliseconds depending on the runtime, as in QuestPerformanceSettings.
            if (UnityEngine.XR.Provider.XRStats.TryGetStat(display, GpuTimeStat, out float gpu) && gpu > 0f)
            {
                walkGpu += gpu < 1f ? gpu * 1000f : gpu;
                walkGpuSamples++;
            }
            break;
        }

        if (walkWindow.seconds < WalkLogSeconds || walkFile == null)
            return;

        Camera camera = Camera.main;
        Vector3 head = camera != null ? camera.transform.position : Vector3.zero;
        float yaw = camera != null ? camera.transform.eulerAngles.y : 0f;
        // Positive looks down.
        float pitch = camera != null ? Mathf.DeltaAngle(0f, camera.transform.eulerAngles.x) : 0f;
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        walkFile.WriteLine(string.Join(",",
            System.DateTime.Now.ToString("HH:mm:ss"),
            (Time.realtimeSinceStartup - walkStart).ToString("F0", c),
            (walkWindow.frames / walkWindow.seconds).ToString("F1", c),
            walkWindow.hitches.ToString(c),
            walkWindow.frames.ToString(c),
            (walkWindow.longest * 1000.0).ToString("F1", c),
            (walkWindow.cpuMain / walkWindow.frames).ToString("F2", c),
            walkGpuSamples > 0 ? (walkGpu / walkGpuSamples).ToString("F2", c) : "",
            ((float)walkSmokeFrames / walkWindow.frames).ToString("F2", c),
            head.x.ToString("F2", c), head.y.ToString("F2", c), head.z.ToString("F2", c),
            yaw.ToString("F0", c),
            (asset != null ? asset.renderScale : 0f).ToString("F2", c),
            foveation.ToString("F2", c),
            pitch.ToString("F0", c)));

        walkWindow = default;
        walkGpu = 0;
        walkGpuSamples = 0;
        WriteSmokeRoomsIfChanged();
        walkSmokeFrames = 0;
    }

    // Taking the headset off pauses the app: the frame after it is long, and not a hitch.
    void OnApplicationPause(bool paused)
    {
        walkFile?.WriteLine("# " + (paused ? "paused" : "resumed") + " at " + System.DateTime.Now.ToString("HH:mm:ss"));
        walkWindow = default;
        walkGpu = 0;
        walkGpuSamples = 0;
        walkSmokeFrames = 0;
    }

    void OnDestroy()
    {
        walkFile?.Dispose();
        walkFile = null;
    }

    void Update()
    {
        if (probe)
            HoldView();
        if (!reported && Time.realtimeSinceStartup > 10f)
            ReportSetup();

        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, timings) < 1)
            timings[0] = default;

        float delta = Time.unscaledDeltaTime;
        if (walk)
            RecordWalk(delta);
        log.Add(delta, timings[0]);
        if (log.seconds >= LogSeconds)
        {
            Debug.Log("[QuestPerf] " + log.Describe());
            log = default;
        }

        if (probe)
            AdvanceProbe(delta);
    }

    /// <summary>The render settings the run measures against, once the XR display is up.</summary>
    void ReportSetup()
    {
        SubsystemManager.GetSubsystems(displays);
        string display = null;
        foreach (XRDisplaySubsystem subsystem in displays)
        {
            if (!subsystem.running)
                continue;
            subsystem.TryGetDisplayRefreshRate(out float refresh);
            display = "refresh=" + refresh.ToString("F0") + " Hz foveation=" + subsystem.foveatedRenderingLevel.ToString("F2");
        }
        if (display == null || XRSettings.eyeTextureWidth == 0)
            return;
        reported = true;

        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        Camera camera = Camera.main;
        Debug.Log("[QuestPerf] setup: eye " + XRSettings.eyeTextureWidth + "x" + XRSettings.eyeTextureHeight +
                  " scale=" + XRSettings.eyeTextureResolutionScale.ToString("F2") + " " + display +
                  " msaa=" + (asset != null ? asset.msaaSampleCount : 0) +
                  " renderScale=" + (asset != null ? asset.renderScale : 0f).ToString("F2") +
                  " quality=" + QualitySettings.names[QualitySettings.GetQualityLevel()] +
                  " post=" + (camera != null && camera.GetUniversalAdditionalCameraData().renderPostProcessing) +
                  " aniso=" + QualitySettings.anisotropicFiltering);
    }

    /// <summary>
    /// Keeps the camera at a fixed spot, by moving and turning the XR rig every
    /// frame, so the measurement does not depend on where the headset is or
    /// whether anyone is wearing it: at the spawn facing the stove that will
    /// burn, then next to the fire once one burns.
    /// </summary>
    void HoldView()
    {
        origin ??= FindAnyObjectByType<XROrigin>();
        if (origin == null || origin.Camera == null)
            return;

        if (!spawnFound)
        {
            // The camera's first spot is the spawn; the floor under it sets the eye height.
            spawnFound = true;
            spawnEye = origin.Camera.transform.position;
            // The nearest hit below that is not part of the player's own rig.
            float floorDistance = float.MaxValue;
            foreach (RaycastHit hit in Physics.RaycastAll(spawnEye + Vector3.up * 0.1f, Vector3.down, 4f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance < floorDistance && !hit.transform.IsChildOf(origin.transform))
                    floorDistance = hit.distance;
            }
            if (floorDistance < float.MaxValue)
                spawnEye.y = spawnEye.y + 0.1f - floorDistance + EyeHeight;
            FlammableObject stove = FindStoveNear(spawnEye);
            viewPoint = spawnEye;
            viewTarget = stove != null ? stove.transform.position : spawnEye + origin.Camera.transform.forward;
            Debug.Log("[QuestPerf] holding the view at the spawn " + viewPoint.ToString("F2") + ", facing " + viewTarget.ToString("F2"));
        }

        bool firePhase = StepReached(LightFireLabel);
        if (firePhase && !viewPlaced)
        {
            if (Time.realtimeSinceStartup < nextViewSearch)
                return;
            nextViewSearch = Time.realtimeSinceStartup + 1f;
            if (!TryFindViewOfFire(litFire, out viewPoint, out viewTarget))
                return;
            viewPlaced = true;
            Debug.Log("[QuestPerf] holding the view at the fire " + viewPoint.ToString("F2") + ", facing " + viewTarget.ToString("F2"));
        }

        if (!firePhase && StepReached(GoInsideLabel) && !viewPlaced)
        {
            FlammableObject stove = FindStoveNear(spawnEye);
            if (stove == null || !TryFindViewOf(stove, out viewPoint, out viewTarget))
                return;
            viewPlaced = true;
            Debug.Log("[QuestPerf] holding the view inside at " + viewPoint.ToString("F2") + ", facing " + viewTarget.ToString("F2"));
        }

        if (origin == null || origin.Camera == null)
            return;

        Vector3 wanted = Vector3.ProjectOnPlane(viewTarget - viewPoint, Vector3.up);
        if (StepReached(TurnAroundLabel))
            wanted = -wanted;
        Vector3 facing = Vector3.ProjectOnPlane(origin.Camera.transform.forward, Vector3.up);
        if (wanted.sqrMagnitude > 0.0001f && facing.sqrMagnitude > 0.0001f)
        {
            float turn = Vector3.SignedAngle(facing, wanted, Vector3.up);
            if (Mathf.Abs(turn) > 0.5f)
                origin.RotateAroundCameraUsingOriginUp(turn);
        }
        origin.MoveCameraToWorldLocation(viewPoint);
    }

    /// <summary>
    /// A spot in the open part of the burning room, a couple of meters from the
    /// first burning fire, at standing eye height: the way out of the fire with
    /// the most open floor, found with level rays.
    /// </summary>
    static bool TryFindViewOfFire(FlammableObject preferred, out Vector3 eye, out Vector3 target)
    {
        eye = target = Vector3.zero;
        FlammableObject fire = preferred != null && preferred.onFire ? preferred : null;
        if (fire == null)
        {
            foreach (FlammableObject candidate in FindObjectsByType<FlammableObject>(FindObjectsSortMode.None))
            {
                if (!candidate.onFire)
                    continue;
                fire = candidate;
                if (candidate.setThisOnFireOnStart)
                    break;
            }
        }
        return fire != null && TryFindViewOf(fire, out eye, out target);
    }

    /// <summary>True once the run has reached the step with this label (false when it has none).</summary>
    bool StepReached(string label)
    {
        int index = System.Array.FindIndex(steps, s => s.label == label);
        return index >= 0 && stepIndex >= 0 && index <= stepIndex % steps.Length;
    }

    /// <summary>
    /// A spot a couple of meters from this object, at standing eye height, in
    /// the direction with the most open floor, found with level rays.
    /// </summary>
    static bool TryFindViewOf(FlammableObject fire, out Vector3 eye, out Vector3 target)
    {
        // A ray that starts inside the burning object passes through it, so
        // the first hit below its middle is the floor it stands on.
        Vector3 center = fire.transform.position;
        float floorY = Physics.Raycast(center + Vector3.up * 0.05f, Vector3.down, out RaycastHit floorHit, 5f, ~0, QueryTriggerInteraction.Ignore)
            ? floorHit.point.y
            : center.y - 0.5f;
        Vector3 from = new Vector3(center.x, floorY + 1.2f, center.z);

        Vector3 bestDirection = Vector3.forward;
        float bestFree = -1f;
        for (int i = 0; i < 16; i++)
        {
            Vector3 direction = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
            float free = Physics.Raycast(from, direction, out RaycastHit hit, 6f, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : 6f;
            if (free > bestFree)
            {
                bestFree = free;
                bestDirection = direction;
            }
        }

        eye = from + bestDirection * Mathf.Clamp(bestFree - 0.6f, 1f, FireDistance);
        eye.y = floorY + EyeHeight;
        target = new Vector3(center.x, floorY + 0.8f, center.z);
        return true;
    }

    void AdvanceProbe(float delta)
    {
        float now = Time.realtimeSinceStartup;
        if (stepIndex < 0)
        {
            if (now < ProbeStartSeconds)
                return;
            BeginStep(0, now);
            return;
        }

        if (switchSeconds > 0f && now >= nextSwitch)
        {
            UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
            asset.renderScale = asset.renderScale == switchBase ? switchScale : switchBase;
            nextSwitch = now + switchSeconds;
        }

        // Lighting the fire waits for the smoke to build before the next step.
        string label = steps[stepIndex % steps.Length].label;
        float settle = label == LightFireLabel ? FireBuildSeconds : label == SmokeBuildsLabel ? SmokeBuildSeconds : SettleSeconds;
        if (now - stepStart >= settle)
            step.Add(delta, timings[0]);
        if (now - stepStart < settle + MeasureSeconds)
            return;

        Debug.Log("[QuestPerf] step " + (stepIndex / steps.Length + 1) + "/" + ProbeRounds + " " + steps[stepIndex % steps.Length].label + ": " + step.Describe()
            + " in-smoke=" + SmokeImmersionFog.Immersion.ToString("F2"));
        undo?.Invoke();
        undo = null;

        int next = stepIndex + 1;
        if (next >= steps.Length * ProbeRounds)
        {
            Debug.Log("[QuestPerf] probe finished");
            probe = false;
            return;
        }

        BeginStep(next, now);
    }

    void BeginStep(int index, float now)
    {
        stepIndex = index;
        stepStart = now;
        step = default;
        // Lets a script on the PC time a headset screenshot to the step.
        Debug.Log("[QuestPerf] begin " + steps[index % steps.Length].label);
        undo = steps[index % steps.Length].apply(this);
    }

    System.Action WithoutPostProcessing()
    {
        Camera camera = Camera.main;
        if (camera == null)
            return null;

        UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
        bool before = data.renderPostProcessing;
        data.renderPostProcessing = false;
        return () => data.renderPostProcessing = before;
    }

    System.Action Hide(params string[] roots)
    {
        var restore = new List<Renderer>();
        foreach (string root in roots)
        {
            GameObject found = GameObject.Find(root);
            if (found == null)
                continue;
            foreach (Renderer renderer in found.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled)
                    continue;
                renderer.enabled = false;
                restore.Add(renderer);
            }
        }

        return () =>
        {
            foreach (Renderer renderer in restore)
                if (renderer != null)
                    renderer.enabled = true;
        };
    }

    System.Action WithFlames(float share, float brightness)
    {
        var changed = new List<(IgnisSmokeDiffusion diffusion, float share, float brightness)>();
        foreach (IgnisSmokeDiffusion diffusion in FindObjectsByType<IgnisSmokeDiffusion>(FindObjectsSortMode.None))
        {
            changed.Add((diffusion, diffusion.flameParticles, diffusion.flameBrightness));
            diffusion.flameParticles = share;
            diffusion.flameBrightness = brightness;
        }

        return () =>
        {
            foreach (var (diffusion, before, beforeBrightness) in changed)
            {
                if (diffusion == null)
                    continue;
                diffusion.flameParticles = before;
                diffusion.flameBrightness = beforeBrightness;
            }
        };
    }

    System.Action WithSmokeNearBudget(float cardWidth, float skip)
    {
        int id = Shader.PropertyToID("_SmokeNearBudget");
        Vector4 before = Shader.GetGlobalVector(id);
        Shader.SetGlobalVector(id, new Vector4(cardWidth, skip, 0f, 0f));
        return () => Shader.SetGlobalVector(id, before);
    }

    System.Action WithoutBloom()
    {
        var changed = new List<UnityEngine.Rendering.Universal.Bloom>();
        foreach (UnityEngine.Rendering.Volume volume in FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
        {
            UnityEngine.Rendering.VolumeProfile profile = volume.HasInstantiatedProfile() ? volume.profile : volume.sharedProfile;
            if (profile != null && profile.TryGet(out UnityEngine.Rendering.Universal.Bloom bloom) && bloom.active)
            {
                bloom.active = false;
                changed.Add(bloom);
            }
        }

        return () =>
        {
            foreach (var bloom in changed)
                bloom.active = true;
        };
    }

    System.Action HideEffects(string assetNamePart)
    {
        var restore = new List<Renderer>();
        foreach (VisualEffect effect in FindObjectsByType<VisualEffect>(FindObjectsSortMode.None))
        {
            if (effect.visualEffectAsset == null || effect.visualEffectAsset.name.IndexOf(assetNamePart, System.StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            Renderer renderer = effect.GetComponent<Renderer>();
            if (renderer == null || !renderer.enabled)
                continue;
            renderer.enabled = false;
            restore.Add(renderer);
        }

        return () =>
        {
            foreach (Renderer renderer in restore)
                if (renderer != null)
                    renderer.enabled = true;
        };
    }

    System.Action WithoutSunShadows()
    {
        Light sun = RenderSettings.sun;
        if (sun == null)
            return null;

        LightShadows before = sun.shadows;
        sun.shadows = LightShadows.None;
        return () => sun.shadows = before;
    }

    System.Action WithoutThermalCamera()
    {
        var paused = new List<TicCameraBudget>();
        var cameras = new List<Camera>();
        foreach (ThermalTemperatureDisplay display in FindObjectsByType<ThermalTemperatureDisplay>(FindObjectsSortMode.None))
        {
            Camera camera = display.GetComponent<Camera>();
            if (camera == null)
                continue;
            TicCameraBudget budget = camera.GetComponent<TicCameraBudget>();
            if (budget != null && budget.enabled)
            {
                budget.enabled = false;
                paused.Add(budget);
            }
            camera.enabled = false;
            cameras.Add(camera);
        }

        return () =>
        {
            foreach (Camera camera in cameras)
                if (camera != null)
                    camera.enabled = true;
            foreach (TicCameraBudget budget in paused)
                if (budget != null)
                    budget.enabled = true;
        };
    }

    /// <summary>
    /// The eye buffer's resolution as a multiple of the runtime's recommended
    /// size. URP sets the XR display's scale from its asset's Render Scale every
    /// frame, so that is what has to change.
    /// </summary>
    System.Action WithEyeResolution(float scale)
    {
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        if (asset == null)
            return null;
        float before = asset.renderScale;
        asset.renderScale = scale;
        return () => asset.renderScale = before;
    }

    /// <summary>QuestPerformanceSettings keeps its normal foveation level even with smoke in view.</summary>
    System.Action WithoutSmokeFoveation()
    {
        bool before = QuestPerformanceSettings.SmokeFoveation;
        QuestPerformanceSettings.SmokeFoveation = false;
        return () => QuestPerformanceSettings.SmokeFoveation = before;
    }

    System.Action WithFoveation(float level)
    {
        SubsystemManager.GetSubsystems(displays);
        var changed = new List<(XRDisplaySubsystem display, float level)>();
        foreach (XRDisplaySubsystem display in displays)
        {
            if (!display.running)
                continue;
            changed.Add((display, display.foveatedRenderingLevel));
            display.foveatedRenderingLevel = level;
        }

        return () =>
        {
            foreach (var (display, before) in changed)
                display.foveatedRenderingLevel = before;
        };
    }
}
