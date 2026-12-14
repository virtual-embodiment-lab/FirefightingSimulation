using System.Collections.Generic;
using Ignis;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

/// <summary>
/// Applies standalone Quest rendering budgets at startup. Only runs in Android
/// player builds, so PC / Quest Link sessions keep their current look.
/// </summary>
/// <remarks>
/// Every scene gets one: on Android it installs itself when a scene has none,
/// so a newly generated scene cannot lose it. An installed one leaves the fire
/// alone, since IgnisSmokeDiffusion already budgets the flames it contains;
/// only one placed in a scene by hand applies the fire budget below.
///
/// Launching the app with the intent extra perf (log or probe) also starts
/// QuestPerfProbe, which writes frame timings to logcat.
/// </remarks>
[DisallowMultipleComponent]
public sealed class QuestPerformanceSettings : MonoBehaviour
{
    [Header("Foveated Rendering")]
    [Tooltip("0 = off, 1 = strongest. Needs the OpenXR Foveated Rendering feature set to SRP Foveation.")]
    [SerializeField, Range(0f, 1f)] private float foveationLevel = 0.5f;
    [Tooltip("Foveation while smoke or flames are in view. Smoke fills the whole view and costs the most per pixel, and the edge of the view is soft smoke anyway. Not below Foveation Level.")]
    [SerializeField, Range(0f, 1f)] private float smokeFoveationLevel = 1f;
    [Tooltip("Seconds the smoke foveation stays after the last smoke leaves the view, so glancing past the edge of a plume does not switch it back and forth.")]
    [SerializeField, Min(0f)] private float smokeFoveationHoldSeconds = 2f;

    /// <summary>False keeps Foveation Level throughout, for comparing on the headset.</summary>
    public static bool SmokeFoveation = true;

    [Header("Eye Resolution")]
    [Tooltip("Size of the eye buffers while the GPU has room for it and no smoke or flames are in view, as a share of the headset's default (1680x1760 per eye on Quest 3). 1.2 is close to the Quest 3 display's own 2064x2208, for sharper text and edges. 0 leaves the render pipeline asset's Render Scale.")]
    [SerializeField, Range(0f, 2f)] private float sharpRenderScale = 1.2f;
    [Tooltip("Size of the eye buffers otherwise: with smoke or flames in view, where 1.2 would cost 6-9 ms a frame, or when the GPU is busy. 0 leaves the render pipeline asset's Render Scale.")]
    [SerializeField, Range(0f, 2f)] private float smokeRenderScale = 1f;
    [Tooltip("Seconds without smoke or flames in view before the eye buffers may grow again. Each switch drops about one frame, so it should not follow every turn of the head.")]
    [SerializeField, Min(0f)] private float sharpDelaySeconds = 10f;
    [Tooltip("The sharp size is tried only when the GPU frame time it would take stays under this share of the frame (13.9 ms at 72 Hz): the time at the normal size times what the sharp size cost the last time it was tried in this scene.")]
    [SerializeField, Range(0.3f, 1f)] private float sharpEnterGpuShare = 0.9f;
    [Tooltip("At the sharp size, a GPU frame time above this share of the frame goes back to the normal size and waits Sharp Retry Seconds (doubled after each failed try) before trying again.")]
    [SerializeField, Range(0.5f, 1f)] private float sharpLeaveGpuShare = 0.92f;
    [SerializeField, Min(1f)] private float sharpRetrySeconds = 20f;
    [Tooltip("How much more GPU time the sharp size is assumed to take before it is first measured in a scene: 1.1 at the AnotherScene spawn, more where pixels cost more.")]
    [SerializeField, Range(1f, 2f)] private float sharpCostGuess = 1.1f;

    /// <summary>False keeps the render pipeline asset's Render Scale throughout, for comparing on the headset.</summary>
    public static bool SharpWithoutSmoke = true;

    [Header("OAVA Fire VFX")]
    [Tooltip("Switches the fire to the budget below. Off on the copy installed automatically.")]
    [SerializeField] private bool applyFireBudget = true;
    [SerializeField] private FlameEngine flameEngine;
    [Tooltip("Lively is OAVA's lightweight textured flame (~6.6k particles per fire vs ~31.6k for Wild).")]
    [SerializeField] private FlameEngine.FireVFXVariant fireVariant = FlameEngine.FireVFXVariant.Lively;
    [SerializeField, Range(0.1f, 1f)] private float fireParticleMultiplier = 0.6f;
    [SerializeField, Min(5f)] private float flameCullDistance = 40f;

    [Header("Smoke And Flames Up Close")]
    [Tooltip("A smoke card is drawn at most this many times as wide as its distance from the eyes, so a card right at the face covers part of the view instead of all of it. Inside a smoke layer dozens of such cards stack on every pixel. 0 leaves the smoke as on PC.")]
    [SerializeField, Min(0f)] private float smokeNearCardWidth;
    [Tooltip("Smoke cards closer to the eyes than this, in meters, are not drawn. 0 draws them all.")]
    [SerializeField, Min(0f)] private float smokeNearSkip;
    [Tooltip("Share of the contained Wild flame particles on Quest, in place of IgnisSmokeDiffusion's Flame Particles. Drawn at low resolution, the PC's 0.6 blurs into one solid sheet of flame; fewer leaves gaps between the tongues. 0 keeps that value.")]
    [SerializeField, Range(0f, 1f)] private float questFlameParticles = 0.3f;
    [Tooltip("Flame brightness on Quest, in place of IgnisSmokeDiffusion's Flame Brightness. 1 keeps the plugin's own; above it, stacked flames wash out to yellow. 0 keeps IgnisSmokeDiffusion's value.")]
    [SerializeField, Range(0f, 3f)] private float questFlameBrightness = 1f;
    [Tooltip("Size of the plume's particles on Quest, in place of IgnisSmokeDiffusion's Plume Particle Size: a narrower, more defined column over the fire that costs far less up close. 0.4 (until 2026-12-13) gave a stove fire a column that looked too big for it. 0 keeps that value.")]
    [SerializeField, Range(0f, 1f)] private float questPlumeParticleSize = 0.3f;
    [Tooltip("How opaque the plume's particles are on Quest, in place of IgnisSmokeDiffusion's Plume Opacity. 4 (until 2026-12-13) made a solid column that hid the stove fire and looked too intense for it. Opacity costs no GPU time. 0 keeps that value.")]
    [SerializeField, Range(0f, 6f)] private float questPlumeOpacity = 2.5f;
    [Tooltip("How opaque the lingering room smoke's particles are on Quest, in place of IgnisSmokeDiffusion's Lingering Opacity. At its 3 the smoke on Quest was too easy to see through. Opacity costs no GPU time. 0 keeps that value.")]
    [SerializeField, Range(0f, 8f)] private float questLingeringOpacity = 4.5f;

    [Header("Smoke Resolution")]
    [Tooltip("Draws the house smoke at a lower resolution than the rest of the frame (LowResSmokeFeature on the Quest renderer), so up close it fills far fewer pixels. Soft smoke looks nearly the same.")]
    [SerializeField] private bool lowResSmoke = true;
    [Tooltip("Width and height of the smoke and flames as a share of the frame's. 0 keeps the renderer feature's own setting (0.35). On Quest 3 with the effects batched (2026-12-13), 0.35 took 13.3 ms of GPU time at the burning stove against 10.8 ms at 0.25, and dropped it to 70 FPS; the flames are sharper at 0.35. The perf probe's -e smokescale launch extra overrides it for a test run.")]
    [SerializeField, Range(0f, 1f)] private float smokeResolution = 0.25f;
    [Tooltip("Width and height of the flames as a share of the frame's, when more than Smoke Resolution, while the viewer is inside the house: the flames get a texture and a depth-only copy of the scene of their own. 0 draws them with the smoke. On Quest 3 (2026-12-13), 0.35 cost about 0.7 ms of GPU time at the burning stove (11.5 against 10.8 ms) and kept 72 FPS; 0.5 dropped to 68 FPS crouched beside it. Outside, where the flames only show through windows, the extra depth copy draws the street again and cost 2-2.7 ms, so there they share the smoke's.")]
    [SerializeField, Range(0f, 1f)] private float flameResolution = 0.35f;
    [Tooltip("Scene objects, by name, whose renderers move to the FarScenery layer, which the low-resolution smoke's depth-only copy of the scene leaves out. Only scenery that can never stand in front of the smoke: the skyline. Not the neighbor houses, which can hide the smoke venting from a window. Objects with a collider are left alone.")]
    [SerializeField] private string[] farSceneryRoots = { "Silhouettes" };
    [Tooltip("Draws the far scenery into the sky once at startup and stops drawing it as geometry (FarSceneryBackdrop). Around Base the skyline is 1.34M triangles over 300 m away: it cost most of the GPU time looking west from the front yard (20-24 ms, 40 FPS) and shimmered.")]
    [SerializeField] private bool bakeFarScenery = true;
    [Tooltip("Scenery outside the house that the smoke's depth copy leaves out, though from a few places it could stand in front of smoke venting from the house, which then shows over it. On a 360 size-up their triangles cost most of the GPU time: on Quest 3 (2026-12-13) the street took 4-5 ms, drawn once for the frame and again for each depth copy. Not the pickup truck across the street: left out (2026-12-14), the house's smoke showed as a grey patch on its cab seen from behind it. Renderers with a collider of their own stay, to keep their physics layer. They are not baked into the sky.")]
    [SerializeField] private string[] depthCopySkipRoots = { "ENVIRONMENT/Buildings", "Neighborhood/OneSideOfStreet", "Neighborhood/OtherSideOfStreet" };
    [Tooltip("Houses, by name (paths allowed), whose furniture is not drawn on Quest: every mesh renderer under them whose mesh has a name. Their generated walls, floors and roofs have unnamed meshes and stay drawn, and every collider stays, for movement and haptics. Around Base the two rows of neighbor houses hold about 480k triangles of furniture (gas stoves alone 184k) that does not show from the street; on Quest 3 (2026-12-14) hiding it took facing southwest from the front yard from 12.9 to 10.8 ms of GPU time, 69 to 72 FPS. Never the burning house: empty this for a scenario that sets one of these houses on fire.")]
    [SerializeField] private string[] hiddenFurnitureRoots = { "Neighborhood/OneSideOfStreet", "Neighborhood/OtherSideOfStreet" };

    [Header("Post Processing")]
    [Tooltip("Renders the headset camera's post-processing only while the PlayerHeatCue vignette shows (QuestPostProcessing). Saves about 1.6 ms a frame on Quest 3; the scene's tonemapping, bloom and light vignette barely show there.")]
    [SerializeField] private bool postProcessingOnlyForHeatCue = true;
    [Tooltip("Turns Bloom off in the scene's volumes. Without HDR almost nothing is bright enough to bloom, but its blur passes still cost several full-screen draws.")]
    [SerializeField] private bool disableBloom;

    private const string FarSceneryLayer = "FarScenery";
    private static readonly int SmokeNearBudgetId = Shader.PropertyToID("_SmokeNearBudget");
    private readonly List<XRDisplaySubsystem> displays = new();
    private float appliedFoveation = -1f;
    private float lastSmokeTime = float.NegativeInfinity;
    private bool viewerInside = true;
    private UniversalRenderPipelineAsset scaledAsset;
    private float authoredRenderScale;
    private float appliedRenderScale = -1f;
    // GPU frame time, from the headset's own counters (XR_META_performance_metrics).
    private const string GpuTimeStat = "perfmetrics.appgputime";
    private const float GpuSampleSeconds = 1f;
    private float gpuSum;
    private int gpuSamples;
    private float gpuWindowStart;
    private float gpuMilliseconds = -1f;
    private bool sharp;
    private float sharpAllowedAt;
    private float sharpRetry;
    private float sharpCost = -1f;
    private float gpuBeforeSharp = -1f;
    private bool reportedGpuCounter;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallIfMissing()
    {
        if (Application.platform != RuntimePlatform.Android || FindAnyObjectByType<QuestPerformanceSettings>() != null)
            return;

        // Inactive while it is set up, so Awake sees the fire budget turned off.
        var host = new GameObject("Quest Performance Settings");
        host.SetActive(false);
        host.AddComponent<QuestPerformanceSettings>().applyFireBudget = false;
        host.SetActive(true);
    }

    private void Awake()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            enabled = false;
            return;
        }

        if (applyFireBudget)
            ApplyFireBudget();
        ApplyCloseUpBudget();
        ApplySmokeResolution();
        HideFurniture();
        if (disableBloom)
            DisableBloom();
        if (postProcessingOnlyForHeatCue && GetComponent<QuestPostProcessing>() == null)
            gameObject.AddComponent<QuestPostProcessing>();
        BudgetThermalCameras();
        DisableEmptyAnimators();
        QuestPerfProbe.StartIfRequested(gameObject);
    }

    private void Update()
    {
        if (LowResSmokeFeature.HasSmoke)
            lastSmokeTime = Time.unscaledTime;
        UpdateFlameResolution();

        bool smokeInView = SmokeFoveation && Time.unscaledTime - lastSmokeTime <= smokeFoveationHoldSeconds;
        float level = smokeInView ? Mathf.Max(foveationLevel, smokeFoveationLevel) : foveationLevel;
        // The XR display can come up a few frames after the scene loads.
        if (level != appliedFoveation && TryApplyFoveation(level))
            appliedFoveation = level;

        if (SharpWithoutSmoke)
            UpdateSharpness();
        else
            sharp = false;
        ApplyRenderScale(SharpWithoutSmoke ? (sharp ? sharpRenderScale : smokeRenderScale) : 0f);
    }

    /// <summary>
    /// Decides between the sharp and the normal eye buffer size. Sharp only
    /// with no smoke in view for a while and a GPU that measurably has room:
    /// the same view can cost 12 ms in one scene and 15 ms in another.
    /// </summary>
    private void UpdateSharpness()
    {
        float now = Time.unscaledTime;
        bool sampled = SampleGpuTime(now);
        bool smokeRecently = now - lastSmokeTime <= sharpDelaySeconds;
        float frameMilliseconds = 1000f / RefreshRate();
        if (sharpCost < 0f)
            sharpCost = sharpCostGuess;
        if (sharpRetry <= 0f)
            sharpRetry = sharpRetrySeconds;

        if (sharp)
        {
            if (smokeRecently)
            {
                SetSharp(false, "smoke or flames in view");
                return;
            }

            if (!sampled)
                return;

            // The first second at the sharp size shows what it costs here.
            if (gpuBeforeSharp > 0f)
            {
                sharpCost = Mathf.Clamp(gpuMilliseconds / gpuBeforeSharp, 1f, 2f);
                gpuBeforeSharp = -1f;
            }

            if (gpuMilliseconds > sharpLeaveGpuShare * frameMilliseconds)
            {
                SetSharp(false, "GPU " + gpuMilliseconds.ToString("F1") + " ms, sharp costs x" + sharpCost.ToString("F2"));
                sharpAllowedAt = now + sharpRetry;
                sharpRetry = Mathf.Min(sharpRetry * 2f, 8f * sharpRetrySeconds);
            }
            return;
        }

        if (smokeRecently || now < sharpAllowedAt || !sampled)
            return;

        if (gpuMilliseconds * sharpCost < sharpEnterGpuShare * frameMilliseconds)
        {
            gpuBeforeSharp = gpuMilliseconds;
            SetSharp(true, "GPU " + gpuMilliseconds.ToString("F1") + " ms, sharp costs x" + sharpCost.ToString("F2"));
        }
    }

    private void SetSharp(bool value, string reason)
    {
        if (sharp == value)
            return;

        sharp = value;
        // Starts a new GPU sample, so the next one is all at the new size.
        gpuSum = 0f;
        gpuSamples = 0;
        gpuWindowStart = Time.unscaledTime;
        Debug.Log("[QuestPerformanceSettings] eye buffers " + (value ? "sharp" : "normal") + " (" + reason + ")");
    }

    /// <summary>
    /// Averages the headset's GPU frame time over about a second. True when a
    /// new average is ready. Without the counter, the size stays normal.
    /// </summary>
    private bool SampleGpuTime(float now)
    {
        SubsystemManager.GetSubsystems(displays);
        foreach (XRDisplaySubsystem display in displays)
        {
            if (!display.running || !UnityEngine.XR.Provider.XRStats.TryGetStat(display, GpuTimeStat, out float value) || value <= 0f)
                continue;

            if (!reportedGpuCounter)
            {
                Debug.Log("[QuestPerformanceSettings] GPU frame time counter found, first value " + value);
                reportedGpuCounter = true;
            }

            // Seconds; a value of 1 or more can only be milliseconds.
            gpuSum += value < 1f ? value * 1000f : value;
            gpuSamples++;
            break;
        }

        if (now - gpuWindowStart < GpuSampleSeconds)
            return false;

        gpuMilliseconds = gpuSamples > 0 ? gpuSum / gpuSamples : -1f;
        gpuSum = 0f;
        gpuSamples = 0;
        gpuWindowStart = now;
        return gpuMilliseconds >= 0f;
    }

    private float RefreshRate()
    {
        foreach (XRDisplaySubsystem display in displays)
        {
            if (display.running && display.TryGetDisplayRefreshRate(out float rate) && rate > 0f)
                return rate;
        }

        return 72f;
    }

    /// <summary>
    /// Sets the eye buffer size through the render pipeline asset: URP passes
    /// its Render Scale to the XR display every frame, so the display's own
    /// scale cannot be set directly. 0 puts back the asset's own value.
    /// </summary>
    private void ApplyRenderScale(float scale)
    {
        UniversalRenderPipelineAsset asset = UniversalRenderPipeline.asset;
        if (asset == null)
            return;

        if (asset != scaledAsset)
        {
            scaledAsset = asset;
            authoredRenderScale = asset.renderScale;
            appliedRenderScale = -1f;
        }

        float target = scale > 0f ? scale : authoredRenderScale;
        if (target == appliedRenderScale)
            return;

        asset.renderScale = target;
        appliedRenderScale = target;
    }

    private void OnDestroy()
    {
        // The asset outlives the scene: give the next one its own value back.
        if (scaledAsset != null)
            scaledAsset.renderScale = authoredRenderScale;
    }

    private void ApplyFireBudget()
    {
        FlameEngine engine = flameEngine != null ? flameEngine : FlameEngine.instance;
        if (engine == null)
            return;

        engine.fireVFXVariant = fireVariant;
        engine.globalFireVFXMultiplier = fireParticleMultiplier;
        engine.flameLodCullDistance = flameCullDistance;
    }

    /// <summary>
    /// Limits what smoke and flames cost right in front of the eyes, where they
    /// cover the whole view: the smoke effects read the near budget as a global
    /// (SmokeNearBudget in SmokeCardFacing.hlsl), and the contained flames take
    /// their particle share and brightness from IgnisSmokeDiffusion.
    /// </summary>
    private void ApplyCloseUpBudget()
    {
        Shader.SetGlobalVector(SmokeNearBudgetId, new Vector4(smokeNearCardWidth, smokeNearSkip, 0f, 0f));

        if (questFlameParticles <= 0f && questFlameBrightness <= 0f && questPlumeParticleSize <= 0f && questPlumeOpacity <= 0f && questLingeringOpacity <= 0f)
            return;

        foreach (IgnisSmokeDiffusion diffusion in FindObjectsByType<IgnisSmokeDiffusion>(FindObjectsSortMode.None))
        {
            if (questFlameParticles > 0f)
                diffusion.flameParticles = questFlameParticles;
            if (questFlameBrightness > 0f)
                diffusion.flameBrightness = questFlameBrightness;
            if (questPlumeParticleSize > 0f)
                diffusion.SetPlumeParticleSize(questPlumeParticleSize);
            // Read whenever a volume's opacity is applied, so a burning plume takes it too.
            if (questPlumeOpacity > 0f)
                diffusion.plumeOpacity = questPlumeOpacity;
            if (questLingeringOpacity > 0f)
                diffusion.lingeringOpacity = questLingeringOpacity;
        }
    }

    private void ApplySmokeResolution()
    {
        LowResSmokeFeature.LowRes = true;
        if (smokeResolution > 0f)
            LowResSmokeFeature.ScaleOverride = smokeResolution;
        LowResSmokeFeature.FlameScale = viewerInside ? flameResolution : 0f;

        if (!lowResSmoke)
            return;

        if (GetComponent<LowResSmokeEffects>() == null)
            gameObject.AddComponent<LowResSmokeEffects>();
        MoveFarScenery();
    }

    private void MoveFarScenery()
    {
        int layer = LayerMask.NameToLayer(FarSceneryLayer);
        if (layer < 0 || farSceneryRoots == null)
            return;

        List<Renderer> far = MoveToLayer(farSceneryRoots, layer);
        List<Renderer> skipped = MoveToLayer(depthCopySkipRoots, layer);
        if (bakeFarScenery && far.Count > 0)
        {
            FarSceneryBackdrop backdrop = GetComponent<FarSceneryBackdrop>();
            if (backdrop == null)
                backdrop = gameObject.AddComponent<FarSceneryBackdrop>();
            backdrop.Bake(far, layer, skipped);
        }
    }

    /// <summary>Moves the renderers under the named roots (paths allowed) that have no collider of their own to Layer.</summary>
    private static List<Renderer> MoveToLayer(string[] roots, int layer)
    {
        var moved = new List<Renderer>();
        if (roots == null)
            return moved;

        foreach (string rootName in roots)
        {
            GameObject root = string.IsNullOrEmpty(rootName) ? null : GameObject.Find(rootName);
            if (root == null)
                continue;

            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.GetComponent<Collider>() != null)
                    continue;

                renderer.gameObject.layer = layer;
                moved.Add(renderer);
            }
        }

        return moved;
    }

    /// <summary>Stops drawing the furniture in the houses under Hidden Furniture Roots; their colliders stay.</summary>
    private void HideFurniture()
    {
        if (hiddenFurnitureRoots == null)
            return;

        int hidden = 0;
        foreach (string rootName in hiddenFurnitureRoots)
        {
            GameObject root = string.IsNullOrEmpty(rootName) ? null : GameObject.Find(rootName);
            if (root == null)
                continue;

            foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (!renderer.enabled || filter == null || filter.sharedMesh == null || string.IsNullOrEmpty(filter.sharedMesh.name))
                    continue;

                renderer.enabled = false;
                hidden++;
            }
        }

        if (hidden > 0)
            Debug.Log("[QuestPerf] hid " + hidden + " furniture renderers in the neighbors' houses");
    }

    /// <summary>
    /// The flames' own resolution and depth copy only while the viewer is
    /// inside the house; outside they share the smoke's. Set on a change
    /// only, so the perf probe can override it.
    /// </summary>
    private void UpdateFlameResolution()
    {
        Camera viewer = Camera.main;
        bool inside = viewer == null || IgnisSmokeDiffusion.InsideRoomsAt(viewer.transform.position);
        if (inside == viewerInside)
            return;

        viewerInside = inside;
        LowResSmokeFeature.FlameScale = inside ? flameResolution : 0f;
        Debug.Log(inside ? "[QuestPerf] viewer inside: flames at their own resolution" : "[QuestPerf] viewer outside: flames share the smoke's resolution");
    }

    private static void DisableBloom()
    {
        foreach (Volume volume in FindObjectsByType<Volume>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            VolumeProfile profile = volume.HasInstantiatedProfile() ? volume.profile : volume.sharedProfile;
            if (profile != null && profile.TryGet(out Bloom bloom))
                bloom.active = false;
        }
    }

    /// <summary>
    /// Gives every TIC camera a TicCameraBudget. Without one it renders the
    /// whole scene again every frame, whether or not its screen is in view.
    /// </summary>
    private static void BudgetThermalCameras()
    {
        Renderer[] renderers = null;
        foreach (ThermalTemperatureDisplay display in FindObjectsByType<ThermalTemperatureDisplay>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            Camera camera = display.GetComponent<Camera>();
            if (camera == null || camera.GetComponent<TicCameraBudget>() != null)
                continue;

            renderers ??= FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            camera.gameObject.AddComponent<TicCameraBudget>().Screen = FindScreen(renderers, camera.targetTexture);
        }
    }

    /// <summary>The renderer that shows a render texture, if any.</summary>
    private static Renderer FindScreen(Renderer[] renderers, Texture shown)
    {
        if (shown == null)
            return null;

        var ids = new List<int>();
        foreach (Renderer renderer in renderers)
        {
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null)
                    continue;

                material.GetTexturePropertyNameIDs(ids);
                foreach (int id in ids)
                {
                    if (material.GetTexture(id) == shown)
                        return renderer;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Imported furniture models carry Animators with no controller. They do
    /// nothing but still cost an update each frame.
    /// </summary>
    private static void DisableEmptyAnimators()
    {
        foreach (Animator animator in FindObjectsByType<Animator>(FindObjectsSortMode.None))
        {
            if (animator.runtimeAnimatorController == null)
                animator.enabled = false;
        }
    }

    private bool TryApplyFoveation(float level)
    {
        SubsystemManager.GetSubsystems(displays);
        bool applied = false;
        foreach (XRDisplaySubsystem display in displays)
        {
            if (!display.running)
                continue;

            display.foveatedRenderingLevel = level;
            display.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.GazeAllowed;
            applied = true;
        }

        return applied;
    }
}
