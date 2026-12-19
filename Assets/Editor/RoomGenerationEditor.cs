using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

[CustomEditor(typeof(RoomGeneration))]
public class RoomGeneratorEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        RoomGeneration generator = (RoomGeneration)target;
        GUILayout.Space(10);

        serializedObject.Update();
        EditorGUILayout.PropertyField(serializedObject.FindProperty("currentSeed"), new GUIContent("Layout seed"));
        serializedObject.ApplyModifiedProperties();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Generate Rooms", GUILayout.Height(32)))
                Generate(generator, true);
            if (GUILayout.Button("Rebuild From Seed", GUILayout.Height(32)))
                Generate(generator, false);
        }

        if (generator.houseParent != null && generator.houseParent.TryGetComponent(out FireSpreadTimeline timeline))
        {
            int count = 0;
            foreach (var stage in timeline.stages) count += stage.objects.Count;
            EditorGUILayout.LabelField("Fire origin", timeline.origin != null ? timeline.origin.name : "Missing");
            if (GUILayout.Button($"View Fire Schedule ({count} targets)"))
                Selection.activeGameObject = timeline.gameObject;
        }

        // Generating a house detaches any old occlusion bake, so bake again once the layout is final (Quest relies on it)
        GUILayout.Space(5);
        using (new EditorGUI.DisabledScope(StaticOcclusionCulling.isRunning || EditorApplication.isPlaying))
        {
            if (GUILayout.Button(StaticOcclusionCulling.isRunning ? "Baking Occlusion Culling..." : "Bake Occlusion Culling", GUILayout.Height(25)))
            {
                if (string.IsNullOrEmpty(generator.gameObject.scene.path))
                    EditorUtility.DisplayDialog("Save the scene first", "Occlusion data is saved next to the scene, so save the scene before baking.", "OK");
                else
                    StaticOcclusionCulling.GenerateInBackground();
            }
        }

        if (!StaticOcclusionCulling.isRunning && StaticOcclusionCulling.umbraDataSize == 0)
            EditorGUILayout.HelpBox("No occlusion culling is baked for this scene. Bake once the house layout is final so standalone Quest builds can skip hidden geometry.", MessageType.Info);
    }

    private static void Generate(RoomGeneration generator, bool random)
    {
        generator.GenerateAllRooms(random);
        if (!Application.isPlaying)
            EditorSceneManager.MarkSceneDirty(generator.gameObject.scene);
    }
}

[CustomEditor(typeof(RoomDecoration))]
public class RoomDecorationEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var decor = (RoomDecoration)target;
        var generator = decor.GetComponent<RoomGeneration>();
        if (generator == null) return;

        if (generator.houseParent == null || generator.allGeneratedRooms.Count == 0)
        {
            EditorGUILayout.HelpBox("Use Generate Rooms or Rebuild From Seed on Room Generation to apply these settings.", MessageType.Info);
            return;
        }

        // Changing workflow also changes how the structural colliders are built.
        var data = generator.houseParent.GetComponent<HouseLayoutData>();
        if (data != null && data.settings.generateFireSpread != decor.generateFireSpread)
        {
            EditorGUILayout.HelpBox("Rebuild From Seed to switch fire workflows.", MessageType.Info);
            return;
        }
        if (!Application.isPlaying && GUILayout.Button("Rebuild Furniture and Fire"))
        {
            decor.DecorateRooms(generator.allGeneratedRooms, generator.houseParent);
            EditorSceneManager.MarkSceneDirty(generator.gameObject.scene);
        }
    }
}
