using System.Collections.Generic;
using UnityEngine;
using UnityEngine.VFX;

/// <summary>
/// Keeps Visual Effect Graph effects (the Ignis smoke and flames, the window
/// vents, steam) out of occlusion culling in scenes with baked occlusion data.
/// Their bounds are set by hand in each graph, so a wall could hide an
/// effect's bounds while smoke that drifted through a doorway is still in
/// view. Particle systems compute their bounds from their particles and stay
/// culled as usual. Installs itself in every scene, on every platform.
/// </summary>
public sealed class OcclusionSafeEffects : MonoBehaviour
{
    const float ScanSeconds = 0.5f;

    readonly HashSet<int> seen = new HashSet<int>();
    float nextScan;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (FindAnyObjectByType<OcclusionSafeEffects>() != null)
            return;

        var host = new GameObject(nameof(OcclusionSafeEffects));
        DontDestroyOnLoad(host);
        host.AddComponent<OcclusionSafeEffects>();
    }

    void Update()
    {
        if (Time.unscaledTime < nextScan)
            return;
        nextScan = Time.unscaledTime + ScanSeconds;

        foreach (VisualEffect effect in FindObjectsByType<VisualEffect>(FindObjectsSortMode.None))
        {
            if (!seen.Add(effect.GetInstanceID()))
                continue;

            Renderer renderer = effect.GetComponent<Renderer>();
            if (renderer != null)
                renderer.allowOcclusionWhenDynamic = false;
        }
    }
}
