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
///   ... -e perf walk
///     nothing scripted: someone walks the scene, usually unplugged, which
///     ends logcat. Every second also goes to a file on the headset: FPS,
///     missed frames, longest frame, CPU main thread, GPU time (the XR
///     runtime's counter, as VrApi's App=), how much of the second smoke or
///     flames were drawn, where the head was, and the render settings. Get it
///     with adb pull /sdcard/Android/data/&lt;package&gt;/files/ once plugged in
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
            return;

        var probe = host.AddComponent<QuestPerfProbe>();
        probe.probe = mode == "probe" || mode == "house" || mode == "fire" || mode == "smoke";
        probe.steps = mode == "house" ? HouseSteps : mode == "fire" ? FireSteps : mode == "smoke" ? SmokeSteps : Steps;
        if (mode == "smoke")
            QuestPerformanceSettings.SharpWithoutSmoke = false;
        probe.oldSettings = mode == "old";
        probe.walk = mode == "walk";
        Debug.Log("[QuestPerf] started, mode=" + mode + ", frame timing stats " + (FrameTimingManager.IsFeatureEnabled() ? "on" : "off"));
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

        Debug.Log("[QuestPerf] step " + (stepIndex / steps.Length + 1) + "/" + ProbeRounds + " " + steps[stepIndex % steps.Length].label + ": " + step.Describe());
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
