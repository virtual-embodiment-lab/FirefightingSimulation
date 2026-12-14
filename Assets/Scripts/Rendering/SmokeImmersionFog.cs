using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Hides the room in thick smoke while the viewer's head is in the smoke layer.
///
/// The smoke is drawn as large cards that face the eyes. The cards nearest
/// the head slip past the camera and drop out of view, so inside the smoke
/// layer the viewer saw a clear space around them, and the walls and
/// furniture a few meters away stayed in plain view (Quest 3, 2026-12-13).
/// Stacking more cards to fill that space would cost far more GPU time than
/// the headset has.
///
/// While the head is in the smoke, this turns on Unity's exponential squared
/// fog, in the smoke's color, for the viewer's camera only: walls and
/// furniture fade into the smoke within Visibility meters, and the viewer's
/// own hands stay faintly visible. The fog does not reach the sky, so a
/// triangle on the far plane covers what shows of it through the windows.
/// How deep the head is in the smoke comes
/// from IgnisSmokeDiffusion.ImmersionAtPoint, which follows the layer as it
/// banks down, so crouching under the layer clears the view, as it does in a
/// real fire. It is thickest in the room with the fire and thins gradually
/// through the rooms beyond (Far Smoke Thickness), so the burning room blinds
/// and the rest of the house is hazy. The fog costs a few instructions per pixel, and nothing while
/// the head is out of the smoke. Other cameras, such as the thermal camera,
/// see no fog.
///
/// The fog's shader variants must be in the build: Graphics settings keep
/// Exponential Squared fog (Fog Modes: Custom), as no scene uses fog.
/// IgnisSmokeDiffusion adds this component when the scene has none.
/// </summary>
[DisallowMultipleComponent]
public class SmokeImmersionFog : MonoBehaviour
{
    [Tooltip("How far the viewer sees with the head fully in the smoke: at this distance 90% of the view is smoke, and a little farther, all of it.")]
    [Min(0.2f)] public float visibility = 1.5f;

    [Tooltip("Color the room fades into. The lingering smoke reads as about this grey on the Quest 3 (2026-12-13); near the fire it looks redder in the firelight.")]
    public Color smokeColor = new Color(0.32f, 0.32f, 0.32f, 1f);

    [Tooltip("Seconds for the fog to follow the head fully into or out of the smoke.")]
    [Min(0.01f)] public float response = 0.5f;

    /// <summary>How deep the viewer's head is in the smoke now, 0 to 1, as the fog shows it.</summary>
    public static float Immersion { get; private set; }

    /// <summary>Set while the viewer's camera renders with the fog on.</summary>
    public static bool Applied { get; private set; }

    // Exponential squared fog leaves exp(-(density * distance)^2) of the scene:
    // 10% at Visibility for this density times 1 / Visibility.
    static readonly float TenPercentAtOne = Mathf.Sqrt(Mathf.Log(10f));

    // The fog does not reach the sky, so through a window it stayed bright.
    // A full-screen triangle on the far plane covers it, as much as the fog
    // covers what is this far away.
    const string SkyShaderName = "Hidden/LowResSmoke/Composite";
    const float SkyDistance = 10f;
    const int SkyQueue = 2501;
    static readonly int SkyColorId = Shader.PropertyToID("_SkyColor");

    Camera viewer;
    bool savedFog;
    FogMode savedMode;
    float savedDensity;
    Color savedColor;
    Mesh skyTriangle;
    Material skyMaterial;
    MeshRenderer skyRenderer;

    void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
        CreateSkyCover();
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
        RenderPipelineManager.endCameraRendering -= EndCamera;
        Restore();
        DestroySkyCover();
        Immersion = 0f;
    }

    void LateUpdate()
    {
        viewer = Camera.main;
        float target = viewer != null ? IgnisSmokeDiffusion.ImmersionAtPoint(viewer.transform.position) : 0f;
        Immersion = Mathf.MoveTowards(Immersion, target, Time.deltaTime / response);
    }

    void BeginCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera != viewer || Immersion <= 0.001f)
            return;

        savedFog = RenderSettings.fog;
        savedMode = RenderSettings.fogMode;
        savedDensity = RenderSettings.fogDensity;
        savedColor = RenderSettings.fogColor;
        Applied = true;

        float density = Immersion * TenPercentAtOne / visibility;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = density;
        RenderSettings.fogColor = smokeColor;

        if (skyRenderer != null)
        {
            float cover = 1f - Mathf.Exp(-(density * SkyDistance) * (density * SkyDistance));
            Color color = QualitySettings.activeColorSpace == ColorSpace.Linear ? smokeColor.linear : smokeColor;
            skyMaterial.SetVector(SkyColorId, new Vector4(color.r * cover, color.g * cover, color.b * cover, cover));
            skyRenderer.enabled = true;
        }
    }

    void EndCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera == viewer)
            Restore();
    }

    void Restore()
    {
        if (!Applied)
            return;

        RenderSettings.fog = savedFog;
        RenderSettings.fogMode = savedMode;
        RenderSettings.fogDensity = savedDensity;
        RenderSettings.fogColor = savedColor;
        if (skyRenderer != null)
            skyRenderer.enabled = false;
        Applied = false;
    }

    /// <summary>
    /// The triangle that covers the sky, drawn with the low-resolution smoke's
    /// composite shader in URP's transparent pass, before anything else there.
    /// Without that shader in the build, the sky stays uncovered.
    /// </summary>
    void CreateSkyCover()
    {
        Shader shader = Shader.Find(SkyShaderName);
        if (shader == null)
            return;

        // Its vertices are in clip space already. Huge bounds, so culling never drops it.
        skyTriangle = new Mesh { name = "SmokeImmersionSky" };
        skyTriangle.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(3f, -1f, 0f), new Vector3(-1f, 3f, 0f) };
        skyTriangle.triangles = new[] { 0, 1, 2 };
        skyTriangle.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);

        skyMaterial = new Material(shader) { name = "SmokeImmersionSky", renderQueue = SkyQueue };
        skyMaterial.SetFloat("_Source", 2f);
        skyMaterial.SetFloat("_AtFar", 1f);
        skyMaterial.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
        skyMaterial.SetFloat("_SrcBlend", (float)BlendMode.One);
        skyMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        skyMaterial.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        skyMaterial.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);

        var host = new GameObject("Smoke Immersion Sky");
        host.transform.SetParent(transform, false);
        host.AddComponent<MeshFilter>().sharedMesh = skyTriangle;
        skyRenderer = host.AddComponent<MeshRenderer>();
        skyRenderer.sharedMaterial = skyMaterial;
        skyRenderer.shadowCastingMode = ShadowCastingMode.Off;
        skyRenderer.receiveShadows = false;
        skyRenderer.lightProbeUsage = LightProbeUsage.Off;
        skyRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        skyRenderer.allowOcclusionWhenDynamic = false;
        skyRenderer.enabled = false;
    }

    void DestroySkyCover()
    {
        if (skyRenderer != null)
            Destroy(skyRenderer.gameObject);
        if (skyMaterial != null)
            Destroy(skyMaterial);
        if (skyTriangle != null)
            Destroy(skyTriangle);
        skyRenderer = null;
        skyMaterial = null;
        skyTriangle = null;
    }
}
