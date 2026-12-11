using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Fits furniture's stand-in colliders (see <see cref="PlayerBlocker"/>).
///
/// * Add Haptic Shape To Selection: gives the selected prefabs (Project window) or scene objects a
///   HapticShape, one MeshCollider per visible mesh, for the Stickies to feel instead of the blocker box.
/// * Add To Furniture In Open Scenes / Add To Selected Objects: gives furniture that's already saved in a
///   scene its PlayerBlocker box and, when its prefab has a haptic shape, a copy of that shape. RoomDecoration
///   adds the box to everything it spawns and the shape comes with the prefab, so this is for houses
///   generated before that, and for hand-placed pieces.
/// </summary>
public static class PlayerBlockerMenu
{
    private const string FurnitureFolder = "Assets/Resources/Interior Prefabs";

    // You walk over rugs and paintings hang flat on walls; doors and windows keep their own colliders
    private static readonly string[] WalkThroughPrefixes = { "Rug", "painting", "Door", "Window", "Interactable" };

    [MenuItem("Tools/Player Blockers/Add To Furniture In Open Scenes")]
    private static void AddToFurnitureInOpenScenes()
    {
        Dictionary<string, GameObject> prefabs = GetFurniturePrefabs();
        var counts = new SortedDictionary<string, int>();
        int total = 0, copied = 0, rebuilt = 0;

        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded)
                continue;

            int inScene = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                // Generated houses put each piece of furniture directly under its Room_ object. Rooms are
                // listed first: replacing a haptic shape destroys objects a full descendant list would hold.
                List<Transform> rooms = root.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("Room_")).ToList();
                foreach (Transform room in rooms)
                {
                    foreach (Transform piece in room)
                    {
                        string name = BaseName(piece.name);
                        if (!prefabs.TryGetValue(name, out GameObject prefab) || !AddWithUndo(piece.gameObject))
                            continue;

                        switch (CopyShapeWithUndo(piece.gameObject, prefab))
                        {
                            case ShapeResult.Copied: copied++; break;
                            case ShapeResult.Rebuilt: rebuilt++; break;
                        }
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
        Debug.Log($"Player Blockers: fitted {total} pieces of furniture, {ShapeSummary(copied, rebuilt)}. {breakdown}");
    }

    [MenuItem("Tools/Player Blockers/Add To Selected Objects")]
    private static void AddToSelectedObjects()
    {
        Dictionary<string, GameObject> prefabs = GetFurniturePrefabs();
        int added = 0, copied = 0, rebuilt = 0;
        foreach (GameObject piece in Selection.gameObjects.Where(go => !EditorUtility.IsPersistent(go)))
        {
            if (!AddWithUndo(piece))
                continue;
            added++;
            if (!prefabs.TryGetValue(BaseName(piece.name), out GameObject prefab))
                continue;
            switch (CopyShapeWithUndo(piece, prefab))
            {
                case ShapeResult.Copied: copied++; break;
                case ShapeResult.Rebuilt: rebuilt++; break;
            }
        }
        Debug.Log($"Player Blockers: fitted {added} selected objects, {ShapeSummary(copied, rebuilt)}.");
    }

    [MenuItem("Tools/Player Blockers/Add To Selected Objects", true)]
    private static bool CanAddToSelectedObjects() => Selection.gameObjects.Any(go => !EditorUtility.IsPersistent(go));

    [MenuItem("Tools/Player Blockers/Add Haptic Shape To Selection")]
    private static void AddShapeToSelection() => EditSelection((piece, undo) => BuildShape(piece, undo) != null, "Add Haptic Shape");

    [MenuItem("Tools/Player Blockers/Remove Haptic Shape From Selection")]
    private static void RemoveShapeFromSelection() => EditSelection(RemoveShape, "Remove Haptic Shape");

    [MenuItem("Tools/Player Blockers/Add Haptic Shape To Selection", true)]
    [MenuItem("Tools/Player Blockers/Remove Haptic Shape From Selection", true)]
    private static bool HasSelection() => Selection.gameObjects.Length > 0;

    /// <summary>
    /// Gives a piece a HapticShape: one non-convex MeshCollider per visible mesh, posed like it, on the HapticShape
    /// layer. Replaces the shape it had. Returns null when the piece has no meshes or the layer is missing.
    /// </summary>
    public static GameObject BuildShape(GameObject piece, bool undo = true)
    {
        if (PlayerBlocker.ShapeLayer < 0)
        {
            Debug.LogError($"Player Blockers: the project has no {PlayerBlocker.ShapeLayerName} layer.");
            return null;
        }

        Transform root = piece.transform;
        List<MeshFilter> parts = ShapeParts(root);
        if (parts.Count == 0)
            return null;

        RemoveShape(piece, undo);
        var shape = new GameObject(PlayerBlocker.ShapeObjectName) { layer = PlayerBlocker.ShapeLayer };
        shape.transform.SetParent(root, false);

        foreach (MeshFilter filter in parts)
        {
            // Named after the mesh, never the piece itself (old saved copies keep their mesh on the root)
            var part = new GameObject(filter.sharedMesh.name) { layer = PlayerBlocker.ShapeLayer };
            part.transform.SetParent(shape.transform, false);
            Matrix4x4 pose = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            part.transform.localPosition = pose.GetPosition();
            part.transform.localRotation = pose.rotation;
            part.transform.localScale = pose.lossyScale;

            // Non-convex: the exact surface. A convex hull would fill the space under a table and stops at
            // 255 faces, which leaves parts of a detailed mesh like the vase out.
            part.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
        }

        if (undo)
            Undo.RegisterCreatedObjectUndo(shape, "Add Haptic Shape");
        return shape;
    }

    private static bool RemoveShape(GameObject piece, bool undo)
    {
        Transform shape = piece.transform.Find(PlayerBlocker.ShapeObjectName);
        if (shape == null)
            return false;
        if (undo)
            Undo.DestroyObjectImmediate(shape.gameObject);
        else
            Object.DestroyImmediate(shape.gameObject);
        return true;
    }

    private enum ShapeResult { None, Copied, Rebuilt }

    /// <summary>Gives a saved piece a copy of its prefab's haptic shape. Houses saved from an older
    /// version of the prefab (meshes placed differently) get one built from their own meshes instead.</summary>
    private static ShapeResult CopyShapeWithUndo(GameObject piece, GameObject prefab)
    {
        Transform template = prefab.transform.Find(PlayerBlocker.ShapeObjectName);
        if (template == null)
            return ShapeResult.None;

        if (!SameMeshes(piece.transform, prefab.transform))
            return BuildShape(piece) != null ? ShapeResult.Rebuilt : ShapeResult.None;

        RemoveShape(piece, undo: true);
        GameObject copy = Object.Instantiate(template.gameObject, piece.transform, false);
        copy.name = PlayerBlocker.ShapeObjectName;
        Undo.RegisterCreatedObjectUndo(copy, "Copy Haptic Shape");
        return ShapeResult.Copied;
    }

    private static string ShapeSummary(int copied, int rebuilt) =>
        rebuilt == 0
            ? $"{copied} with a haptic shape"
            : $"{copied + rebuilt} with a haptic shape ({rebuilt} built from their own meshes, as they were saved from an older version of their prefab)";

    // Selected prefab assets are edited and saved as prefabs; selected scene objects are edited with Undo
    private static void EditSelection(System.Func<GameObject, bool, bool> edit, string action)
    {
        int prefabs = 0, objects = 0;
        foreach (GameObject selected in Selection.gameObjects)
        {
            if (!EditorUtility.IsPersistent(selected))
            {
                if (edit(selected, true))
                    objects++;
                continue;
            }

            string path = AssetDatabase.GetAssetPath(selected);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                if (edit(contents, false))
                {
                    PrefabUtility.SaveAsPrefabAsset(contents, path);
                    prefabs++;
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }
        Debug.Log($"Player Blockers: {action} on {prefabs} prefabs and {objects} scene objects.");
    }

    // Visible meshes, leaving out the stand-ins themselves and lower levels of detail
    private static List<MeshFilter> ShapeParts(Transform root)
    {
        var lowerDetail = new HashSet<Renderer>();
        foreach (LODGroup group in root.GetComponentsInChildren<LODGroup>(true))
        {
            LOD[] lods = group.GetLODs();
            for (int level = 1; level < lods.Length; level++)
                lowerDetail.UnionWith(lods[level].renderers.Where(r => r != null && !lods[0].renderers.Contains(r)));
        }

        var parts = new List<MeshFilter>();
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null || !filter.TryGetComponent(out MeshRenderer renderer) ||
                !renderer.enabled || lowerDetail.Contains(renderer) || IsStandIn(filter.transform, root))
                continue;
            parts.Add(filter);
        }
        return parts;
    }

    private static bool IsStandIn(Transform t, Transform root)
    {
        for (; t != null && t != root; t = t.parent)
            if (t.name == PlayerBlocker.ObjectName || t.name == PlayerBlocker.ShapeObjectName)
                return true;
        return false;
    }

    private static bool SameMeshes(Transform piece, Transform prefab)
    {
        if (!PlayerBlocker.TryGetLocalBounds(piece, out Bounds a) || !PlayerBlocker.TryGetLocalBounds(prefab, out Bounds b))
            return false;
        const float tolerance = 0.005f;
        return (a.center - b.center).sqrMagnitude < tolerance * tolerance && (a.size - b.size).sqrMagnitude < tolerance * tolerance;
    }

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

    private static Dictionary<string, GameObject> GetFurniturePrefabs()
    {
        var prefabs = new Dictionary<string, GameObject>(System.StringComparer.OrdinalIgnoreCase);
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { FurnitureFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string name = Path.GetFileNameWithoutExtension(path);
            if (!WalkThroughPrefixes.Any(prefix => name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)))
                prefabs[name] = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
        return prefabs;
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
