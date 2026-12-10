using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Gives furniture that's already saved in a scene its PlayerBlocker box. RoomDecoration adds one to
/// everything it spawns, so this is for houses generated before that, and for hand-placed pieces.
/// </summary>
public static class PlayerBlockerMenu
{
    private const string FurnitureFolder = "Assets/Resources/Interior Prefabs";

    // You walk over rugs and paintings hang flat on walls; doors and windows keep their own colliders
    private static readonly string[] WalkThroughPrefixes = { "Rug", "painting", "Door", "Window", "Interactable" };

    [MenuItem("Tools/Player Blockers/Add To Furniture In Open Scenes")]
    private static void AddToFurnitureInOpenScenes()
    {
        HashSet<string> furnitureNames = GetFurnitureNames();
        var counts = new SortedDictionary<string, int>();
        int total = 0;

        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded)
                continue;

            int inScene = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                // Generated houses put each piece of furniture directly under its Room_ object
                foreach (Transform room in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!room.name.StartsWith("Room_"))
                        continue;

                    foreach (Transform piece in room)
                    {
                        string name = BaseName(piece.name);
                        if (!furnitureNames.Contains(name) || !AddWithUndo(piece.gameObject))
                            continue;

                        counts[name] = counts.TryGetValue(name, out int count) ? count + 1 : 1;
                        inScene++;
                    }
                }
            }

            if (inScene > 0)
                EditorSceneManager.MarkSceneDirty(scene);
            total += inScene;
        }

        string breakdown = string.Join(", ", counts.Select(pair => $"{pair.Key} x{pair.Value}"));
        Debug.Log($"Player Blockers: fitted {total} pieces of furniture. {breakdown}");
    }

    [MenuItem("Tools/Player Blockers/Add To Selected Objects")]
    private static void AddToSelectedObjects()
    {
        int added = Selection.gameObjects.Count(AddWithUndo);
        Debug.Log($"Player Blockers: fitted {added} selected objects.");
    }

    [MenuItem("Tools/Player Blockers/Add To Selected Objects", true)]
    private static bool CanAddToSelectedObjects() => Selection.gameObjects.Length > 0;

    private static bool AddWithUndo(GameObject piece)
    {
        Transform existing = piece.transform.Find(PlayerBlocker.ObjectName);
        if (existing != null)
            Undo.RecordObjects(existing.GetComponents<Component>(), "Fit Player Blocker");

        BoxCollider box = PlayerBlocker.AddTo(piece);
        if (box != null && existing == null)
            Undo.RegisterCreatedObjectUndo(box.gameObject, "Add Player Blocker");

        return box != null;
    }

    private static HashSet<string> GetFurnitureNames()
    {
        var names = new HashSet<string>();
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { FurnitureFolder }))
        {
            string name = Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid));
            if (!WalkThroughPrefixes.Any(prefix => name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)))
                names.Add(name);
        }
        return names;
    }

    // "Chair(Clone) (2)" -> "Chair"
    private static string BaseName(string name)
    {
        name = name.Replace("(Clone)", "").Trim();
        int copy = name.LastIndexOf(" (");
        if (copy > 0 && name.EndsWith(")") && int.TryParse(name.Substring(copy + 2, name.Length - copy - 3), out _))
            name = name.Substring(0, copy);
        return name;
    }
}
