using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// On standalone Quest, renders the headset camera's post-processing only
/// while PlayerHeatCue's red vignette is showing. QuestPerformanceSettings
/// adds it in Android builds.
/// </summary>
/// <remarks>
/// Post-processing costs the Quest 3 about 1.6 ms of its 13.9 ms frame, for
/// its own copy of the frame and a final full-screen pass. What else it draws
/// there barely shows: with HDR off nothing passes the scene's bloom threshold,
/// headset screenshots with and without it differ by 2% in color or less, and
/// MSAA already smooths the edges FXAA would (measured 2026-12-11).
/// </remarks>
[DisallowMultipleComponent]
public sealed class QuestPostProcessing : MonoBehaviour
{
    /// <summary>Set while one is managing the headset camera, so PlayerHeatCue does not report post-processing as missing.</summary>
    public static bool Active { get; private set; }

    private UniversalAdditionalCameraData managed;
    private bool authored;

    private void OnEnable()
    {
        Active = true;
    }

    private void LateUpdate()
    {
        Camera camera = Camera.main;
        UniversalAdditionalCameraData data = camera != null ? camera.GetUniversalAdditionalCameraData() : null;
        if (data != managed)
        {
            Release();
            managed = data;
            authored = data != null && data.renderPostProcessing;
        }

        // Leaves a camera set up without post-processing alone.
        if (managed != null && authored)
            managed.renderPostProcessing = PlayerHeatCue.IsShowing;
    }

    private void OnDisable()
    {
        Release();
        Active = false;
    }

    private void Release()
    {
        if (managed != null)
            managed.renderPostProcessing = authored;
        managed = null;
    }
}
