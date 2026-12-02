// Gives the local VR player a red edge vignette near fire, in the hot smoke layer, or in suppression steam.
// Samples visible hazards and floor-relative headset height without changing shared gameplay state.
using Ignis;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Red edge vignette that tells the local player how hot the air around their head is.
///
/// The steady heat comes from the strongest of: a nearby fire, the room smoke of a
/// <see cref="RoomSmokeController"/>, and the hot layer of the house-wide smoke
/// (<see cref="IgnisSmokeDiffusion"/>), which only reaches a head the layer has banked
/// down to. Up to Maximum Intensity.
///
/// Water on a fire turns to steam, which hits the player as a surge of heat on top of
/// that: while steam rises near them it builds up over Steam Build Seconds, holds for
/// Steam Heat Hold Seconds after the last puff, then cools over Steam Cool Seconds. The
/// surge fills Steam Heat Share of whatever intensity the steady heat leaves, so it is
/// felt even right next to the fire, and the vignette throbs with it. Fire and steam
/// heat are strongest standing up and fade as the player gets low.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerHeatCue : MonoBehaviour
{
    // A steam puff counts as steam rising now for this long; puffs come every
    // 0.06 s while water hits a fire, and remote ones are held for 0.25 s.
    private const float SteamContactSeconds = 0.3f;

    [Header("Local Player")]
    [SerializeField] private Camera headsetCamera;
    [Tooltip("Optional on the scene's local XR Origin. Assign only when this rig also has a PlayerController for network ownership.")]
    [SerializeField] private PlayerController playerController;
    [SerializeField] private RoomSmokeController smokeController;
    [SerializeField, Tooltip("Create this dedicated layer in Tags and Layers. Only the headset camera receives its volume.")]
    private string heatVolumeLayer = "HeatCue";

    [Header("Head Height Above Floor")]
    [SerializeField, Min(0f)] private float safeHeadHeight = 0.3f;
    [SerializeField, Min(0f)] private float fullHeatHeadHeight = 1.2f;
    [SerializeField, Min(0.1f)] private float floorRayLength = 3f;
    [SerializeField, Min(0f)] private float floorGracePeriod = 0.3f;

    [Header("Hazard Sensing")]
    [Tooltip("Distance from a fire at which its heat is no longer felt. Heat falls off slowly near the fire and quickly towards this edge.")]
    [SerializeField, Min(0.1f)] private float fireRange = 4f;
    [Tooltip("Horizontal distance from a Room Smoke Controller zone at which its smoke is no longer felt.")]
    [SerializeField, Min(0.1f)] private float smokeRange = 5f;
    [Tooltip("How hot the house-wide smoke layer (Ignis Smoke Diffusion) feels with the head fully inside it, relative to standing next to a fire.")]
    [SerializeField, Range(0f, 1f)] private float smokeLayerHeat = 0.8f;
    [Tooltip("Distance from rising steam at which its heat is no longer felt. Heat falls off slowly near the steam and quickly towards this edge.")]
    [SerializeField, Min(0.1f)] private float steamRange = 5f;
    [SerializeField, Min(0.1f)] private float fireRefreshInterval = 1f;

    [Header("Vignette")]
    [SerializeField] private Color edgeColor = new Color(0.8f, 0.08f, 0.08f, 1f);
    [Tooltip("Strongest vignette from fire and smoke heat alone. Steam heat adds on top of it.")]
    [SerializeField, Range(0f, 1f)] private float maximumIntensity = 0.32f;
    [SerializeField, Range(0f, 1f)] private float edgeSmoothness = 0.65f;

    [Header("Steam Heat Surge")]
    [Tooltip("Share of the intensity left above the fire and smoke heat that full steam heat fills. At 1 a full surge drives the vignette to full intensity.")]
    [SerializeField, Range(0f, 1f)] private float steamHeatShare = 0.7f;
    [Tooltip("Seconds of steam rising nearby for its heat to build up to full. A short burst of water gives a smaller surge than steady spraying.")]
    [SerializeField, Min(0.01f)] private float steamBuildSeconds = 1.2f;
    [Tooltip("Seconds the steam heat stays at its peak after the last puff, before it cools.")]
    [SerializeField, Min(0f)] private float steamHeatHoldSeconds = 3f;
    [Tooltip("Seconds the steam heat takes to cool from full to nothing once the hold is over.")]
    [SerializeField, Min(0.01f)] private float steamCoolSeconds = 2.5f;
    [Tooltip("How much the vignette throbs during a steam surge, as a share of its intensity. 0 turns the throb off.")]
    [SerializeField, Range(0f, 0.3f)] private float steamThrob = 0.08f;
    [Tooltip("Throbs per second during a steam surge.")]
    [SerializeField, Min(0.1f)] private float steamThrobRate = 1.4f;
    [SerializeField, Min(0.01f)] private float fadeInSeconds = 0.5f;
    [SerializeField, Min(0.01f)] private float fadeOutSeconds = 0.8f;

    private FlammableObject[] fireSources = System.Array.Empty<FlammableObject>();
    private float nextFireRefreshTime;
    private float lastFloorY;
    private float lastFloorSampleTime = float.NegativeInfinity;
    private bool warnedAboutFloor;
    private bool warnedAboutPostProcessing;
    private bool warnedAboutSetup;
    private GameObject volumeObject;
    private VolumeProfile runtimeProfile;
    private Vignette vignette;
    private UniversalAdditionalCameraData cameraData;
    private int addedVolumeLayerBit;
    private float currentIntensity;
    private float steamHeat;
    private float lastSteamContactTime = float.NegativeInfinity;
    private float throbPhase;
    private readonly RaycastHit[] surfaceHits = new RaycastHit[64];

    /// <summary>
    /// Resolves the assigned local headset and creates a private URP volume once
    /// the player rig and its camera are ready.
    /// </summary>
    private void Update()
    {
        if (headsetCamera == null)
            headsetCamera = GetComponentInChildren<Camera>(true);
        if (playerController == null)
            playerController = GetComponentInParent<PlayerController>();

        if (headsetCamera == null || !headsetCamera.isActiveAndEnabled ||
            (playerController != null && !playerController.IsLocalPlayer))
        {
            SetIntensity(0f);
            return;
        }

        if (vignette == null && !TryCreateVolume())
            return;

        if (cameraData != null && !cameraData.renderPostProcessing && !warnedAboutPostProcessing)
        {
            Debug.LogWarning("PlayerHeatCue needs post processing enabled on the local headset camera.", this);
            warnedAboutPostProcessing = true;
        }

        float heightFactor = GetHeightFactor();
        float hazardFactor = heightFactor > 0f ? heightFactor * GetHazardExposure() : 0f;
        float smokeLayerFactor = smokeLayerHeat > 0f
            ? smokeLayerHeat * IgnisSmokeDiffusion.HotLayerExposureAt(headsetCamera.transform.position)
            : 0f;
        float steadyIntensity = maximumIntensity * Mathf.Max(hazardFactor, smokeLayerFactor);

        UpdateSteamHeat();
        float surge = heightFactor * steamHeat * steamHeatShare;
        float targetIntensity = Mathf.Clamp01(steadyIntensity + (1f - steadyIntensity) * surge);

        float transitionSeconds = targetIntensity > currentIntensity ? fadeInSeconds : fadeOutSeconds;
        currentIntensity = Mathf.MoveTowards(currentIntensity, targetIntensity,
            Time.deltaTime * Mathf.Max(maximumIntensity, currentIntensity, targetIntensity) /
            Mathf.Max(0.01f, transitionSeconds));
        SetIntensity(currentIntensity * Throb(surge));
    }

    /// <summary>
    /// Builds the steam heat up while steam rises near the head, holds it after
    /// the last puff, then lets it cool. Each puff only raises it towards how
    /// close that steam is, so standing farther back gives a smaller surge.
    /// </summary>
    private void UpdateSteamHeat()
    {
        float exposure = steamHeatShare > 0f ? GetSteamExposure() : 0f;
        if (exposure > 0f)
        {
            lastSteamContactTime = Time.time;
            if (exposure > steamHeat)
                steamHeat = Mathf.MoveTowards(steamHeat, exposure, Time.deltaTime / steamBuildSeconds);
        }
        else if (Time.time - lastSteamContactTime > steamHeatHoldSeconds)
        {
            steamHeat = Mathf.MoveTowards(steamHeat, 0f, Time.deltaTime / steamCoolSeconds);
        }
    }

    /// <summary>Slow pulse of the vignette while a steam surge is on, scaled by the surge.</summary>
    private float Throb(float surge)
    {
        if (steamThrob <= 0f || surge <= 0f)
        {
            throbPhase = 0f;
            return 1f;
        }

        throbPhase = Mathf.Repeat(throbPhase + Time.deltaTime * steamThrobRate, 1f);
        float pulse = 0.5f - 0.5f * Mathf.Cos(throbPhase * 2f * Mathf.PI);
        return 1f + steamThrob * surge * pulse;
    }

    /// <summary>
    /// Heat felt from a source at a distance, 1 at the source to 0 at Range. It
    /// falls off slowly at first, so a player working a few meters from a fire
    /// still feels most of its heat.
    /// </summary>
    private static float HeatFalloff(float distance, float range)
    {
        float share = Mathf.Clamp01(distance / range);
        return 1f - share * share;
    }

    /// <summary>
    /// Builds a vignette on a dedicated volume layer so other cameras and scene
    /// volume profiles do not inherit this player's heat cue.
    /// </summary>
    private bool TryCreateVolume()
    {
        int layer = LayerMask.NameToLayer(heatVolumeLayer);
        cameraData = headsetCamera.GetComponent<UniversalAdditionalCameraData>();
        if (layer < 0 || cameraData == null)
        {
            if (!warnedAboutSetup)
            {
                Debug.LogWarning("PlayerHeatCue needs a HeatCue layer and a URP headset camera. See the Unity Editor setup instructions.", this);
                warnedAboutSetup = true;
            }
            return false;
        }

        int layerBit = 1 << layer;
        if ((cameraData.volumeLayerMask.value & layerBit) == 0)
        {
            cameraData.volumeLayerMask = cameraData.volumeLayerMask.value | layerBit;
            addedVolumeLayerBit = layerBit;
        }

        volumeObject = new GameObject("Local Heat Cue Volume");
        volumeObject.layer = layer;
        volumeObject.transform.SetParent(headsetCamera.transform, false);
        Volume volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 100f;
        volume.weight = 1f;

        runtimeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
        runtimeProfile.name = "Local Heat Cue Profile";
        vignette = runtimeProfile.Add<Vignette>(true);
        vignette.color.Override(edgeColor);
        vignette.smoothness.Override(edgeSmoothness);
        vignette.intensity.Override(0f);
        volume.sharedProfile = runtimeProfile;
        return true;
    }

    /// <summary>
    /// Measures headset height above the nearest named floor or stair surface,
    /// ignoring furniture hits and tolerating brief raycast gaps.
    /// </summary>
    private float GetHeightFactor()
    {
        Vector3 head = headsetCamera.transform.position;
        Vector3 rayStart = head + Vector3.up * 0.1f;
        int hitCount = Physics.RaycastNonAlloc(rayStart, Vector3.down, surfaceHits,
            floorRayLength + 0.1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float nearestDistance = float.PositiveInfinity;
        float nearestFloorY = 0f;
        Transform localRig = playerController != null ? playerController.transform : transform.root;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = surfaceHits[i];
            if (hit.collider.transform.IsChildOf(localRig) ||
                !IsFloorOrStair(hit.collider.transform) || hit.distance >= nearestDistance)
                continue;

            nearestDistance = hit.distance;
            nearestFloorY = hit.point.y;
        }

        if (hitCount < surfaceHits.Length && nearestDistance < float.PositiveInfinity)
        {
            lastFloorY = nearestFloorY;
            lastFloorSampleTime = Time.unscaledTime;
            warnedAboutFloor = false;
        }
        else if (Time.unscaledTime - lastFloorSampleTime > floorGracePeriod)
        {
            if (!warnedAboutFloor)
            {
                Debug.LogWarning("PlayerHeatCue could not find a named floor or stair collider below the headset. Check the geometry names and ray length.", this);
                warnedAboutFloor = true;
            }
            return 0f;
        }

        float range = Mathf.Max(0.01f, fullHeatHeadHeight - safeHeadHeight);
        float fraction = Mathf.Clamp01((head.y - lastFloorY - safeHeadHeight) / range);
        return Mathf.SmoothStep(0f, 1f, fraction);
    }

    /// <summary>
    /// Takes the strongest unobstructed fire or smoke exposure; smoke strength
    /// comes from the controller's current opacity as it restores or disperses.
    /// </summary>
    private float GetHazardExposure()
    {
        if (Time.unscaledTime >= nextFireRefreshTime)
        {
            fireSources = FindObjectsByType<FlammableObject>(FindObjectsSortMode.None);
            nextFireRefreshTime = Time.unscaledTime + fireRefreshInterval;
        }

        Vector3 head = headsetCamera.transform.position;
        float strongest = 0f;
        foreach (FlammableObject source in fireSources)
        {
            if (source == null || !source.isActiveAndEnabled || !source.onFire)
                continue;

            Vector3 origin = source.GetFireOrigin();
            float distanceFactor = HeatFalloff(Vector3.Distance(head, origin), fireRange);
            if (distanceFactor <= strongest || IsBlocked(head, origin, source.transform))
                continue;

            // Follow the flames the player sees: they shrink with the fire's
            // health but never below half size, so spraying a fire does not
            // make it feel cold while it is still burning.
            FireProfileController profile = source.GetComponent<FireProfileController>();
            float fireStrength = profile != null
                ? profile.GetVisualScaleForTemperature(profile.currentTemperature)
                : 1f;
            strongest = Mathf.Max(strongest, distanceFactor * fireStrength);
        }

        if (smokeController == null)
            return strongest;

        for (int i = 0; i < smokeController.SmokeZoneCount; i++)
        {
            if (!smokeController.TryGetSmokeZoneExposure(i, out Transform emitter, out float smokeStrength) ||
                smokeStrength <= 0f)
                continue;

            Vector3 smokePosition = emitter.position;
            float horizontalDistance = Vector2.Distance(
                new Vector2(head.x, head.z), new Vector2(smokePosition.x, smokePosition.z));
            float distanceFactor = HeatFalloff(horizontalDistance, smokeRange);
            if (distanceFactor * smokeStrength <= strongest ||
                IsBlocked(head, new Vector3(smokePosition.x, head.y, smokePosition.z), emitter))
                continue;

            strongest = distanceFactor * smokeStrength;
        }

        return strongest;
    }

    /// <summary>How close the nearest steam rising right now is, 0 to 1, ignoring steam behind a wall or door.</summary>
    private float GetSteamExposure()
    {
        Vector3 head = headsetCamera.transform.position;
        float earliestPuffTime = Time.time - SteamContactSeconds;
        float strongest = 0f;
        var emitters = SuppressionSteam.EnabledEmitters;
        for (int i = 0; i < emitters.Count; i++)
        {
            SuppressionSteam emitter = emitters[i];
            if (!emitter.TryGetRecentImpact(earliestPuffTime, out Vector3 position))
                continue;

            float exposure = HeatFalloff(Vector3.Distance(head, position), steamRange);
            if (exposure > strongest && !IsBlocked(head, position, emitter.transform))
                strongest = exposure;
        }

        return strongest;
    }

    /// <summary>
    /// Ignores the player's own colliders and the source object while checking
    /// whether a configured wall or door lies between the head and hazard.
    /// </summary>
    private bool IsBlocked(Vector3 head, Vector3 target, Transform source)
    {
        Vector3 atHeadHeight = new Vector3(target.x, head.y, target.z);
        Vector3 path = atHeadHeight - head;
        float distance = path.magnitude;
        if (distance < 0.01f)
            return false;

        int hitCount = Physics.RaycastNonAlloc(head, path / distance, surfaceHits,
            distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (hitCount == surfaceHits.Length)
            return true;

        Transform localRig = playerController != null ? playerController.transform : transform.root;
        for (int i = 0; i < hitCount; i++)
        {
            Transform obstacle = surfaceHits[i].collider.transform;
            if (obstacle.IsChildOf(localRig) || obstacle.IsChildOf(source))
                continue;
            if (IsWallOrDoor(obstacle))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Recognizes the combined Floors objects, the authored stair prefab, and
    /// the separate ramps and landings created by the procedural generator.
    /// </summary>
    private static bool IsFloorOrStair(Transform hitTransform)
    {
        for (Transform current = hitTransform; current != null; current = current.parent)
        {
            string name = current.name;
            if (name == "Floors" || name == "Floor" || name == "Stair_Ramp" ||
                name == "Stair_Top_Landing" || name == "Stairs" ||
                name.StartsWith("Stairs (", System.StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Recognizes combined wall geometry and generated or authored door prefabs
    /// without treating furniture and other Default-layer objects as barriers.
    /// </summary>
    private static bool IsWallOrDoor(Transform hitTransform)
    {
        for (Transform current = hitTransform; current != null; current = current.parent)
        {
            string name = current.name;
            if (name == "Walls" || name == "Door" || name == "Door(Clone)" ||
                name == "Door_Interior" || name == "Door_Interior(Clone)")
                return true;
        }
        return false;
    }

    /// <summary>Applies the current strength to the local vignette.</summary>
    private void SetIntensity(float intensity)
    {
        if (vignette != null)
            vignette.intensity.value = Mathf.Clamp01(intensity);
    }

    /// <summary>Removes the private volume and restores the camera's volume layer mask.</summary>
    private void OnDisable()
    {
        SetIntensity(0f);
        currentIntensity = 0f;
        steamHeat = 0f;
        lastSteamContactTime = float.NegativeInfinity;
        throbPhase = 0f;
        if (cameraData != null && addedVolumeLayerBit != 0)
            cameraData.volumeLayerMask = cameraData.volumeLayerMask.value & ~addedVolumeLayerBit;
        addedVolumeLayerBit = 0;
        if (volumeObject != null)
            Destroy(volumeObject);
        if (runtimeProfile != null)
            Destroy(runtimeProfile);
        volumeObject = null;
        runtimeProfile = null;
        vignette = null;
    }

    /// <summary>Keeps the adjustable height limits and effect settings valid in the Inspector.</summary>
    private void OnValidate()
    {
        fullHeatHeadHeight = Mathf.Max(safeHeadHeight + 0.01f, fullHeatHeadHeight);
        floorRayLength = Mathf.Max(fullHeatHeadHeight + 0.2f, floorRayLength);
        if (vignette != null)
        {
            vignette.color.Override(edgeColor);
            vignette.smoothness.Override(edgeSmoothness);
        }
    }
}
