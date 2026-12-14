using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Draws the far scenery into the sky once, at startup, and stops drawing it
/// as geometry.
///
/// Around Base the city skyline (Silhouettes) is 1.34M triangles in 252
/// renderers, 317 m and more from the house. Drawn every frame for both eyes,
/// it was most of the GPU time looking west from the front yard: 20-24 ms, and
/// 40 FPS, on a Quest 3 walk (2026-12-13), against 10-12 ms facing east. Its
/// triangles are smaller than a pixel at that distance, so it also shimmered
/// and crawled, the more so at the edge of the view, where foveation lowers the
/// resolution, and the camera's 0.01 m near plane leaves little depth
/// precision out there.
///
/// From that far away it barely moves as a trainee walks around the house, so
/// a picture of it serves as well: this renders the far scenery, over the
/// scene's sky, into a mipmapped cubemap from where the viewer starts, makes
/// that the skybox and turns the far scenery's renderers off. Only renderers
/// at least Min Distance from the viewer are baked; nearer ones stay as they
/// are. QuestPerformanceSettings adds this on the headset, with the renderers
/// of its Far Scenery Roots.
/// </summary>
[DisallowMultipleComponent]
public sealed class FarSceneryBackdrop : MonoBehaviour
{
    [Tooltip("Width and height of each cubemap face. 2048 is about the Quest 3's eye buffer resolution per degree; the cubemap takes about 134 MB at 2048, 75 MB at 1536.")]
    [SerializeField] private int faceSize = 2048;

    [Tooltip("Renderers nearer than this to the viewer are left as geometry: they would shift against the picture as the viewer moves.")]
    [SerializeField, Min(10f)] private float minDistance = 150f;

    /// <summary>The last FarSceneryBackdrop enabled, for the perf probe.</summary>
    public static FarSceneryBackdrop Active { get; private set; }

    /// <summary>Whether the far scenery is drawn as geometry right now instead of the baked sky.</summary>
    public bool Live { get; private set; } = true;

    private readonly List<Renderer> candidates = new List<Renderer>();
    private readonly List<Renderer> others = new List<Renderer>();
    private readonly List<Renderer> baked = new List<Renderer>();
    private int layer = -1;
    private RenderTexture cubemap;
    private Material bakedSky;
    private Material originalSky;

    /// <summary>
    /// Bakes the given renderers, all on Layer, into the sky at the end of the
    /// next frame. Others on Layer that should stay as geometry are hidden
    /// while it renders.
    /// </summary>
    public void Bake(IEnumerable<Renderer> renderers, int farLayer, IEnumerable<Renderer> othersOnLayer = null)
    {
        candidates.Clear();
        candidates.AddRange(renderers);
        others.Clear();
        if (othersOnLayer != null)
            others.AddRange(othersOnLayer);
        layer = farLayer;
        StopAllCoroutines();
        StartCoroutine(BakeWhenPlaced());
    }

    private void OnEnable()
    {
        Active = this;
    }

    private void OnDisable()
    {
        SetLive(true);
        if (Active == this)
            Active = null;
    }

    private void OnDestroy()
    {
        if (cubemap != null)
            cubemap.Release();
        Destroy(cubemap);
        Destroy(bakedSky);
    }

    // The XR rig places the viewer a frame or two after the scene loads.
    private IEnumerator BakeWhenPlaced()
    {
        yield return null;
        yield return new WaitForEndOfFrame();

        Camera viewer = Camera.main;
        Material sky = RenderSettings.skybox;
        if (viewer == null || layer < 0 || sky == null || !sky.HasProperty("_Tex") || sky.shader.name != "Skybox/Cubemap")
        {
            Debug.Log("[FarSceneryBackdrop] not baked: needs a main camera, the far scenery layer and a Skybox/Cubemap sky");
            yield break;
        }

        Vector3 eye = viewer.transform.position;
        float farthest = 0f;
        baked.Clear();
        var hidden = new List<Renderer>();
        foreach (Renderer renderer in candidates)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.gameObject.layer != layer)
                continue;

            Bounds bounds = renderer.bounds;
            if (Vector3.Distance(bounds.ClosestPoint(eye), eye) < minDistance)
            {
                hidden.Add(renderer);
                continue;
            }

            baked.Add(renderer);
            farthest = Mathf.Max(farthest, Vector3.Distance(bounds.center, eye) + bounds.extents.magnitude);
        }

        foreach (Renderer renderer in others)
        {
            if (renderer != null && renderer.enabled)
                hidden.Add(renderer);
        }

        if (baked.Count == 0)
            yield break;

        float started = Time.realtimeSinceStartup;
        cubemap = new RenderTexture(faceSize, faceSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        {
            name = "Far Scenery Backdrop",
            dimension = TextureDimension.Cube,
            useMipMap = true,
            autoGenerateMips = true,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 2,
        };
        cubemap.Create();

        var host = new GameObject("Far Scenery Backdrop Camera");
        host.transform.position = eye;
        Camera camera = host.AddComponent<Camera>();
        camera.enabled = false;
        camera.stereoTargetEye = StereoTargetEyeMask.None;
        camera.cullingMask = 1 << layer;
        camera.clearFlags = CameraClearFlags.Skybox;
        camera.nearClipPlane = Mathf.Max(1f, minDistance * 0.5f);
        camera.farClipPlane = Mathf.Max(farthest * 1.1f, camera.nearClipPlane + 1f);
        camera.allowHDR = false;
        camera.allowMSAA = false;
        UniversalAdditionalCameraData data = host.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = false;
        data.renderShadows = false;
        data.requiresDepthTexture = false;
        data.requiresColorTexture = false;

        foreach (Renderer renderer in hidden)
            renderer.enabled = false;
        bool rendered = camera.RenderToCubemap(cubemap, 63);
        foreach (Renderer renderer in hidden)
        {
            if (renderer != null)
                renderer.enabled = true;
        }
        Destroy(host);
        if (!rendered)
        {
            Debug.Log("[FarSceneryBackdrop] RenderToCubemap failed; the far scenery stays as geometry");
            cubemap.Release();
            Destroy(cubemap);
            cubemap = null;
            yield break;
        }

        originalSky = sky;
        bakedSky = new Material(sky) { name = sky.name + " (far scenery baked)" };
        bakedSky.SetTexture("_Tex", cubemap);
        bakedSky.SetColor("_Tint", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        bakedSky.SetFloat("_Exposure", 1f);
        bakedSky.SetFloat("_Rotation", 0f);
        SetLive(false);
        Debug.Log("[FarSceneryBackdrop] baked " + baked.Count + " renderers out to " + farthest.ToString("F0") + " m into a "
            + faceSize + " cubemap from " + eye.ToString("F1") + " in " + ((Time.realtimeSinceStartup - started) * 1000f).ToString("F0") + " ms");
    }

    /// <summary>True draws the far scenery as geometry under the scene's own sky; false shows the baked sky instead.</summary>
    public void SetLive(bool live)
    {
        if (bakedSky == null || live == Live)
            return;

        foreach (Renderer renderer in baked)
        {
            if (renderer != null)
                renderer.enabled = live;
        }

        RenderSettings.skybox = live ? originalSky : bakedSky;
        Live = live;
    }
}
