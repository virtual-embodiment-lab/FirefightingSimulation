using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// TIC-only surface heat transfer. This never ignites an Ignis object and never
/// changes fire-spread gameplay; it only supplies apparent surface temperature.
/// </summary>
[DefaultExecutionOrder(-50)]
public sealed class ThermalRadiationManager : MonoBehaviour
{
    private const float UpdateInterval = 0.2f;
    private const float RadiationRadius = 3f;
    private const float MaximumTransferredHeat = 0.28f;
    private const float MinimumSourceHeat = 0.02f;
    private const int MaximumNearbyColliders = 256;
    private const int MaximumNewReceiversPerUpdate = 24;
    private const int MaximumRayHits = 64;

    // A pass checks every heat source against every surface: with a spread
    // fire that is ~60 sources x ~550 surfaces, ~600 colliders and hundreds of
    // rays. Done in one frame every 0.2 s, it cost the Quest a missed refresh
    // five times a second, so a pass is spread over frames, each doing this
    // much work. Its result is applied all at once when it ends, as it was when
    // it ran in one frame. Work is counted in source-surface pairs: a physics
    // query or a collider's component lookups cost about 50 of them (~2 us in
    // the Editor), refreshing a surface's bounds about 20.
    private const int WorkPerFrame = 5000;
    private const int QueryWork = 50;
    private const int BoundsWork = 20;

    private static readonly List<HazardTemperature> Surfaces = new List<HazardTemperature>();
    private static readonly RaycastHit[] RayHits = new RaycastHit[MaximumRayHits];
    private static ThermalRadiationManager instance;

    private readonly Collider[] nearbyColliders = new Collider[MaximumNearbyColliders];
    private readonly List<HazardTemperature> discoverySources = new List<HazardTemperature>();
    private float nextUpdateTime;

    // The pass in progress, and what is left of this frame's share of it.
    private IEnumerator pass;
    private int workLeft;

    // Surfaces as they were when the pass began, with the heat and exposure
    // point each one is to receive once the pass ends.
    private HazardTemperature[] passSurfaces = new HazardTemperature[0];
    private Bounds[] passBounds = new Bounds[0];
    private bool[] passHasBounds = new bool[0];
    private Vector3[] passPositions = new Vector3[0];
    private float[] passHeat = new float[0];
    private Vector3[] passPoints = new Vector3[0];
    private int passCount;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void CreateRuntimeManager()
    {
        Surfaces.Clear();
        if (instance != null)
            return;

        GameObject managerObject = new GameObject("[TIC Thermal Radiation]");
        managerObject.hideFlags = HideFlags.DontSave;
        DontDestroyOnLoad(managerObject);
        instance = managerObject.AddComponent<ThermalRadiationManager>();
    }

    /// <summary>Registered surfaces, in the order a pass visits them as sources.</summary>
    public static IReadOnlyList<HazardTemperature> RegisteredSurfaces => Surfaces;

    public static void Register(HazardTemperature surface)
    {
        if (surface != null && !Surfaces.Contains(surface))
            Surfaces.Add(surface);
    }

    public static void Unregister(HazardTemperature surface)
    {
        Surfaces.Remove(surface);
    }

    public static void ResetAllTemperatures()
    {
        // A pass begun before the reset would bring back the old heat.
        if (instance != null)
            instance.CancelPass();

        // Full resets are rare, so favor completeness over the runtime registry:
        // this also catches inactive, late-created, and domain-reloaded surfaces.
        HazardTemperature[] allSurfaces = FindObjectsByType<HazardTemperature>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < allSurfaces.Length; i++)
            allSurfaces[i].ResetTemperature();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
    }

    private void Update()
    {
        if (pass == null)
        {
            if (Time.unscaledTime < nextUpdateTime)
                return;

            nextUpdateTime = Time.unscaledTime + UpdateInterval;
            pass = RunPass();
        }

        workLeft = WorkPerFrame;
        if (!pass.MoveNext())
            pass = null;
    }

    private void CancelPass()
    {
        pass = null;
        System.Array.Clear(passSurfaces, 0, passCount);
        passCount = 0;
    }

    /// <summary>
    /// One radiation update, yielding whenever this frame's share is used up.
    /// It finds new receivers near the active sources, gives every surface the
    /// strongest unobstructed heat any source sends it, and applies that.
    /// </summary>
    private IEnumerator RunPass()
    {
        RemoveMissingSurfaces();

        // Sources are taken from the surfaces registered when the pass began;
        // receivers found now join this pass, as they always have.
        discoverySources.Clear();
        discoverySources.AddRange(Surfaces);
        int receiversAdded = 0;
        for (int i = 0; i < discoverySources.Count && receiversAdded < MaximumNewReceiversPerUpdate; i++)
        {
            HazardTemperature source = discoverySources[i];
            if (!IsActiveSource(source))
                continue;
            if ((workLeft -= QueryWork) < 0)
            {
                yield return null;
                if (!IsActiveSource(source))
                    continue;
            }

            int hitCount = Physics.OverlapSphereNonAlloc(
                source.GetRadiationOrigin(),
                RadiationRadius,
                nearbyColliders,
                PlayerBlocker.Exclude(Physics.AllLayers),
                QueryTriggerInteraction.Ignore);

            for (int h = 0; h < hitCount && receiversAdded < MaximumNewReceiversPerUpdate; h++)
            {
                if ((workLeft -= QueryWork) < 0)
                {
                    yield return null;
                    if (source == null)
                        break;
                }

                if (TryAddReceiver(nearbyColliders[h], source))
                    receiversAdded++;
            }
        }
        discoverySources.Clear();

        // Every registered surface receives, those just found included.
        RemoveMissingSurfaces();
        BeginReceiving();
        for (int i = 0; i < passCount; i++)
        {
            if ((workLeft -= BoundsWork) < 0)
                yield return null;

            HazardTemperature surface = passSurfaces[i];
            if (surface == null)
                continue;
            passHasBounds[i] = surface.TryGetThermalBounds(out passBounds[i]);
            if (!passHasBounds[i])
                passPositions[i] = surface.transform.position;
        }

        for (int s = 0; s < passCount; s++)
        {
            HazardTemperature source = passSurfaces[s];
            if (!IsActiveSource(source))
                continue;

            // A source warmed earlier in this pass radiates from where that heat
            // reached it, exactly as when each exposure was applied at once.
            Vector3 origin = source.GetRadiationOrigin(passHeat[s] > 0f, passPoints[s]);
            float sourceHeat = source.RadiantHeat;

            for (int r = 0; r < passCount; r++)
            {
                if (--workLeft < 0)
                {
                    yield return null;
                    if (source == null)
                        break;
                }

                HazardTemperature receiver = passSurfaces[r];
                if (r == s || receiver == null)
                    continue;

                Vector3 receiverPoint = passHasBounds[r]
                    ? ClosestPoint(passBounds[r], origin)
                    : passPositions[r];
                float distance = Vector3.Distance(origin, receiverPoint);
                if (distance >= RadiationRadius)
                    continue;

                // Only the strongest heat a receiver gets counts, so a ray that
                // could only confirm a weaker one is not cast.
                float transferredHeat = Mathf.Clamp01(CalculateTransferredHeat(sourceHeat, distance));
                if (transferredHeat <= passHeat[r])
                    continue;

                if ((workLeft -= QueryWork) < 0)
                {
                    yield return null;
                    if (source == null)
                        break;
                    if (receiver == null)
                        continue;
                }

                if (IsObstructed(source, receiver, origin, receiverPoint))
                    continue;

                passHeat[r] = transferredHeat;
                passPoints[r] = receiverPoint;
            }
        }

        for (int i = 0; i < passCount; i++)
        {
            HazardTemperature surface = passSurfaces[i];
            if (surface == null)
                continue;

            surface.SetRadiantTarget(0f);
            if (passHeat[i] > 0f)
                surface.AccumulateRadiantTarget(passHeat[i], passPoints[i]);
        }

        CancelPass();
    }

    private bool TryAddReceiver(Collider nearby, HazardTemperature source)
    {
        if (nearby == null || IsPartOf(nearby.transform, source.transform))
            return false;

        HazardTemperature existing = nearby.GetComponentInParent<HazardTemperature>();
        if (existing != null)
            return false;

        Renderer targetRenderer = nearby.GetComponent<Renderer>();
        if (targetRenderer == null)
            targetRenderer = nearby.GetComponentInChildren<Renderer>();
        if (targetRenderer == null)
            targetRenderer = nearby.GetComponentInParent<Renderer>();
        // A compound prop can have its collider on the root and its heat receiver on a child mesh.
        if (!IsEligibleReceiver(targetRenderer) || targetRenderer.TryGetComponent<HazardTemperature>(out _))
            return false;

        targetRenderer.gameObject.AddComponent<HazardTemperature>();
        return true;
    }

    /// <summary>Takes the registered surfaces for this pass, with no heat yet.</summary>
    private void BeginReceiving()
    {
        passCount = Surfaces.Count;
        if (passSurfaces.Length < passCount)
        {
            int size = Mathf.NextPowerOfTwo(passCount);
            passSurfaces = new HazardTemperature[size];
            passBounds = new Bounds[size];
            passHasBounds = new bool[size];
            passPositions = new Vector3[size];
            passHeat = new float[size];
            passPoints = new Vector3[size];
        }

        for (int i = 0; i < passCount; i++)
        {
            passSurfaces[i] = Surfaces[i];
            passHasBounds[i] = false;
            passHeat[i] = 0f;
        }
    }

    /// <summary>Bounds.ClosestPoint's arithmetic, without a native call for each pair.</summary>
    private static Vector3 ClosestPoint(Bounds bounds, Vector3 point)
    {
        Vector3 center = bounds.center;
        Vector3 extents = bounds.extents;
        Vector3 local = point - center;
        local.x = Mathf.Clamp(local.x, -extents.x, extents.x);
        local.y = Mathf.Clamp(local.y, -extents.y, extents.y);
        local.z = Mathf.Clamp(local.z, -extents.z, extents.z);
        return local + center;
    }

    private static bool IsEligibleReceiver(Renderer targetRenderer)
    {
        if (targetRenderer == null || targetRenderer is ParticleSystemRenderer)
            return false;
        if (!targetRenderer.enabled || !targetRenderer.gameObject.activeInHierarchy)
            return false;
        if (targetRenderer.GetComponentInParent<Camera>() != null ||
            targetRenderer.GetComponentInParent<Canvas>() != null)
            return false;

        // A single temperature property would tint an entire building-sized wall
        // or floor. Keep those as occluders; only bounded nearby objects become
        // uniform-temperature receivers until authored thermal maps are available.
        if (targetRenderer.bounds.extents.magnitude > 3f)
            return false;

        Transform current = targetRenderer.transform;
        while (current != null)
        {
            if (current.CompareTag("Player"))
                return false;
            current = current.parent;
        }

        return true;
    }

    public static float CalculateTransferredHeat(float sourceHeat, float distance)
    {
        float falloff = 1f - Mathf.Clamp01(Mathf.Max(0f, distance) / RadiationRadius);
        return Mathf.Clamp01(sourceHeat) * MaximumTransferredHeat * falloff * falloff * falloff;
    }

    public static bool IsLineObstructed(
        HazardTemperature source,
        HazardTemperature receiver,
        Vector3 origin,
        Vector3 destination)
    {
        return IsObstructed(source, receiver, origin, destination);
    }

    private static bool IsActiveSource(HazardTemperature surface)
    {
        return surface != null && surface.isActiveAndEnabled &&
               surface.RadiantHeat > MinimumSourceHeat;
    }

    private static bool IsObstructed(
        HazardTemperature source,
        HazardTemperature receiver,
        Vector3 origin,
        Vector3 destination)
    {
        Vector3 delta = destination - origin;
        float distance = delta.magnitude;
        if (distance <= 0.02f)
            return false;

        int mask = PlayerBlocker.Exclude(Physics.AllLayers);
        RaycastHit[] hits = RayHits;
        int hitCount = Physics.RaycastNonAlloc(
            origin, delta / distance, hits, distance, mask, QueryTriggerInteraction.Ignore);
        if (hitCount >= hits.Length)
        {
            // More hits than the buffer holds: one of the missing ones may block.
            hits = Physics.RaycastAll(origin, delta / distance, distance, mask, QueryTriggerInteraction.Ignore);
            hitCount = hits.Length;
        }

        for (int i = 0; i < hitCount; i++)
        {
            Transform hit = hits[i].collider != null ? hits[i].collider.transform : null;
            if (hit == null || IsPartOf(hit, source.transform) || IsPartOf(hit, receiver.transform))
                continue;
            return true;
        }

        return false;
    }

    private static bool IsPartOf(Transform candidate, Transform root)
    {
        return candidate == root || candidate.IsChildOf(root) || root.IsChildOf(candidate);
    }

    private static void RemoveMissingSurfaces()
    {
        for (int i = Surfaces.Count - 1; i >= 0; i--)
        {
            if (Surfaces[i] == null)
                Surfaces.RemoveAt(i);
        }
    }
}
