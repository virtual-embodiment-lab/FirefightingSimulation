using System.Collections.Generic;
using System.Linq;
using Ignis;
using Normal.Realtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[CustomEditor(typeof(FireSpreadTimeline))]
public class FireSpreadTimelineEditor : Editor
{
    private bool showSchedule = true;

    public override bool RequiresConstantRepaint() => Application.isPlaying;

    public override void OnInspectorGUI()
    {
        FireSpreadTimeline timeline = (FireSpreadTimeline)target;
        if (timeline.UsesExposure)
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("origin"));
            DrawPropertiesExcluding(serializedObject, "m_Script", "origin", "stages");
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.HelpBox("Heat builds along open routes. Cooling or losing a source can delay or prevent ignition. Established fires keep burning independently.", MessageType.Info);
        }
        else DrawDefaultInspector();

        EditorGUILayout.Space();

        if (Application.isPlaying)
        {
            EditorGUILayout.LabelField("Fire burning for",
                timeline.HasStarted ? FireSpreadTimeline.FormatTime(timeline.ElapsedSeconds) : "Waiting for the origin to catch");

            using (new EditorGUI.DisabledScope(!timeline.HasStarted))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Skip 30 s")) timeline.SkipAhead(30f);
                if (GUILayout.Button("Skip 1 min")) timeline.SkipAhead(60f);
            }

            EditorGUILayout.HelpBox("Skipping moves only this player's clock. Objects owned by another player still wait for theirs.", MessageType.None);
        }
        else if (timeline.UsesExposure || timeline.TryGetComponent(out HouseLayoutData data) && data.generatedTimeline == timeline)
        {
            EditorGUILayout.HelpBox("Regenerate the interior to rebuild the fire paths through doors and stairs.", MessageType.Info);
        }
        else
        {
            EditorGUILayout.HelpBox(
                "Set Up finds the house around the origin fire and fills the stages: what sits beside the origin " +
                "(plus any Fridge or Oven), the rest of its room, the room's walls, then every other room's walls " +
                "and furniture. Windows, doors, lamps, rugs and bathroom fixtures are left out. Furniture that is not " +
                "flammable yet gets the origin's fire profile, and each wall gets a fire surface on its room's side.",
                MessageType.Info);

            if (GUILayout.Button("Set Up Spread Through This House", GUILayout.Height(30)) &&
                (!timeline.stages.Any(s => s.enterFrom != null) ||
                 EditorUtility.DisplayDialog("Replace the custom fire route?",
                     "This replaces the authored stages and doorway connections with the automatic house schedule.",
                     "Replace", "Cancel")))
                FireSpreadSetup.SetUp(timeline);

            using (new EditorGUI.DisabledScope(timeline.addedBySetUp.Count == 0))
            {
                if (GUILayout.Button("Remove What Set Up Added"))
                    FireSpreadSetup.Remove(timeline);
            }
        }

        EditorGUILayout.Space();
        showSchedule = EditorGUILayout.Foldout(showSchedule, timeline.UsesExposure ? "Forecast without intervention" : "Schedule (time after the origin catches)", true);
        if (!showSchedule)
            return;

        int stage = -1;
        var schedule = timeline.BuildSchedule();
        if (timeline.UsesExposure)
            EditorGUILayout.LabelField($"Expected ignitions     {schedule.Count} of {timeline.exposure.targets.Count - 1} potential targets");
        foreach (FireSpreadTimeline.ScheduledFire entry in schedule)
        {
            if (entry.stage != stage)
            {
                stage = entry.stage;
                EditorGUILayout.LabelField(timeline.stages[stage].name, EditorStyles.boldLabel);
            }

            EditorGUILayout.LabelField(
                FireSpreadTimeline.FormatTime(entry.catchesAt),
                $"{Describe(entry.fire)}   from {Describe(entry.spreadsFrom)}");
        }
    }

    private static string Describe(FlammableObject fire)
    {
        Transform parent = fire.transform.parent;
        if (parent != null && parent.name == FireSpreadSetup.WallFiresName && parent.parent != null)
            return $"{RoomLabel(parent.parent)} {fire.name}";
        if (parent != null && parent.name.StartsWith("Room_"))
            return $"{RoomLabel(parent)} {fire.name}";
        return fire.name;
    }

    // "Room_4 [Kitchen]" reads as "Kitchen"
    private static string RoomLabel(Transform room)
    {
        int open = room.name.IndexOf('[');
        int close = room.name.IndexOf(']');
        return open >= 0 && close > open ? room.name.Substring(open + 1, close - open - 1) : room.name;
    }
}

/// <summary>
/// Fills a FireSpreadTimeline from the generated house its origin fire sits in, making furniture and walls
/// flammable where they are not already, and takes those additions away again.
/// </summary>
public static class FireSpreadSetup
{
    public const string WallFiresName = "Wall Fires";

    private const int NoCollisionLayer = 7;
    private const float WallThickness = 0.2f;
    private const float BesideOriginGap = 0.75f;      // Metres between the origin and furniture that counts as beside it
    private const float SameFurniturePartGap = 0.25f; // Mesh pieces closer than this share one fire box

    private static readonly string[] SkippedNames =
        { "Window", "Door", "Lamp", "Rug", "Tub", "Toilet", "Sink", "Bathroom", "vase", "painting" };

    private static readonly string[] BesideOriginNames = { "Fridge", "Oven" };

    private static readonly string[] StructureNames = { "Floors", "Walls", "Ceilings", WallFiresName };

    public static void SetUp(FireSpreadTimeline timeline)
    {
        FlammableObject origin = timeline.origin;
        if (origin == null)
        {
            EditorUtility.DisplayDialog("Fire Spread", "Set the origin fire first.", "OK");
            return;
        }

        Transform originRoom = FindRoom(origin.transform);
        if (originRoom == null)
        {
            EditorUtility.DisplayDialog("Fire Spread",
                $"{origin.name} is not inside a generated room (an object named Room_...), so there is no house to spread through.", "OK");
            return;
        }

        Transform house = originRoom.parent != null && originRoom.parent.name.StartsWith("Floor_") && originRoom.parent.parent != null
            ? originRoom.parent.parent
            : originRoom.parent;

        List<Transform> rooms = house.GetComponentsInChildren<Transform>()
            .Where(t => t.name.StartsWith("Room_") && t.gameObject.activeInHierarchy)
            .ToList();

        Undo.RecordObject(timeline, "Set Up Fire Spread");

        if (timeline.stages.Count != 4 || timeline.stages.Any(s => s.enterFrom != null))
            timeline.stages = FireSpreadTimeline.DefaultStages();

        foreach (FireSpreadTimeline.Stage stage in timeline.stages)
            stage.objects.Clear();

        FireProfileController originProfile = origin.GetComponent<FireProfileController>();
        FireProfileController.FireProfile profile = originProfile != null
            ? originProfile.currentProfile
            : FireProfileController.FireProfile.SlowBurn;

        MoveOriginFireBoxOntoItsMesh(origin);
        Bounds originBounds = RendererBounds(origin.gameObject);

        // Flammable props placed by hand inside a room but outside the generated house, such as a dining set
        List<FlammableObject> placedByHand = Object
            .FindObjectsByType<FlammableObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.InstanceID)
            .Where(f => f != origin && !f.transform.IsChildOf(house) && f.GetComponent<FireWallFace>() == null)
            .ToList();

        foreach (Transform room in rooms)
        {
            bool isOriginRoom = room == originRoom;
            List<GameObject> furniture = RoomFurniture(room, origin);

            if (TryGetFootprint(room, out Bounds footprint))
            {
                foreach (FlammableObject prop in placedByHand)
                {
                    Vector3 centre = RendererBounds(prop.gameObject).center;
                    if (centre.x >= footprint.min.x && centre.x <= footprint.max.x &&
                        centre.z >= footprint.min.z && centre.z <= footprint.max.z &&
                        centre.y >= footprint.min.y && centre.y <= footprint.max.y)
                    {
                        furniture.Add(prop.gameObject);
                    }
                }
            }

            foreach (GameObject item in furniture)
            {
                FlammableObject fire = MakeFlammable(timeline, item, LocalRendererParts(item), profile);
                if (fire == null)
                    continue;

                int stage = 3;
                if (isOriginRoom)
                {
                    bool beside = Gap(RendererBounds(item), originBounds) <= BesideOriginGap ||
                                  BesideOriginNames.Any(n => item.name.IndexOf(n, System.StringComparison.OrdinalIgnoreCase) >= 0);
                    stage = beside ? 0 : 1;
                }

                timeline.stages[stage].objects.Add(fire);
            }

            foreach (FlammableObject wall in MakeWallFaces(timeline, room, profile))
                timeline.stages[isOriginRoom ? 2 : 3].objects.Add(wall);
        }

        timeline.addedBySetUp.RemoveAll(o => o == null);
        EditorUtility.SetDirty(timeline);
        EditorSceneManager.MarkSceneDirty(timeline.gameObject.scene);

        Debug.Log("[FireSpread] Set up " + string.Join(", ",
            timeline.stages.Select(s => $"{s.name}: {s.objects.Count}")) + ".", timeline);
    }

    public static void Remove(FireSpreadTimeline timeline)
    {
        Undo.RecordObject(timeline, "Remove Fire Spread Set Up");
        HashSet<Transform> wallContainers = new HashSet<Transform>();

        foreach (GameObject added in timeline.addedBySetUp)
        {
            if (added == null)
                continue;

            if (added.GetComponent<FireWallFace>() != null)
            {
                if (added.transform.parent != null)
                    wallContainers.Add(added.transform.parent);
                Object.DestroyImmediate(added);
                continue;
            }

            StripFire(added);
        }

        foreach (Transform container in wallContainers)
        {
            if (container != null && container.childCount == 0)
                Object.DestroyImmediate(container.gameObject);
        }

        timeline.addedBySetUp.Clear();
        foreach (FireSpreadTimeline.Stage stage in timeline.stages)
            stage.objects.RemoveAll(f => f == null || f == timeline.origin);

        EditorUtility.SetDirty(timeline);
        EditorSceneManager.MarkSceneDirty(timeline.gameObject.scene);
        Debug.Log("[FireSpread] Removed the fire surfaces and fire components Set Up had added.", timeline);
    }

    private static Transform FindRoom(Transform t)
    {
        for (; t != null; t = t.parent)
        {
            if (t.name.StartsWith("Room_"))
                return t;
        }

        return null;
    }

    private static List<GameObject> RoomFurniture(Transform room, FlammableObject origin)
    {
        List<GameObject> furniture = new List<GameObject>();

        foreach (Transform child in room)
        {
            GameObject item = child.gameObject;
            if (!item.activeInHierarchy || item == origin.gameObject || StructureNames.Contains(item.name) ||
                item.TryGetComponent(out Rigidbody body) && !body.isKinematic)
                continue;
            if (SkippedNames.Any(n => item.name.IndexOf(n, System.StringComparison.OrdinalIgnoreCase) >= 0))
                continue;
            if (item.GetComponentInChildren<Renderer>() == null)
                continue;

            furniture.Add(item);
        }

        return furniture;
    }

    private static bool TryGetFootprint(Transform room, out Bounds footprint)
    {
        footprint = default;
        Renderer floor = room.Find("Floors")?.GetComponent<Renderer>();
        Renderer walls = room.Find("Walls")?.GetComponent<Renderer>();
        if (floor == null || walls == null)
            return false;

        Vector3 min = new Vector3(floor.bounds.min.x, floor.bounds.max.y - 0.5f, floor.bounds.min.z);
        Vector3 max = new Vector3(floor.bounds.max.x, walls.bounds.max.y, floor.bounds.max.z);
        footprint = new Bounds((min + max) * 0.5f, max - min);
        return true;
    }

    /// <summary>
    /// Gives an object a fire profile, one trigger fire box per separate piece of its mesh, and matching solid
    /// boxes on its Hitbox child for water to hit. Objects that already have a fire profile are left as they are.
    /// </summary>
    private static FlammableObject MakeFlammable(FireSpreadTimeline timeline, GameObject item, List<Bounds> localParts,
        FireProfileController.FireProfile profile)
    {
        FlammableObject existing = item.GetComponent<FlammableObject>();
        bool ours = timeline.addedBySetUp.Contains(item);
        if (existing != null && !ours)
            return existing;
        if (localParts.Count == 0)
            return null;

        if (item.GetComponent<RealtimeView>() == null)
            item.AddComponent<RealtimeView>();

        FireProfileController controller = item.GetComponent<FireProfileController>();
        if (controller == null)
            controller = FireProfileController.AddTo(item);

        List<BoxCollider> fireBoxes = FitBoxes(item, localParts);
        FlammableObject fire = item.GetComponent<FlammableObject>();

        controller.flammableObject = fire;
        controller.collider = fireBoxes[0];
        controller.currentProfile = profile;
        controller.ApplyProfile();

        fire.setThisOnFireOnStart = false;
        fire.flammableColliders = fireBoxes;
        ProceduralFire.RefreshNetworkView(item);

        EditorUtility.SetDirty(controller);
        EditorUtility.SetDirty(fire);
        foreach (BoxCollider box in fireBoxes)
            EditorUtility.SetDirty(box);

        if (!ours)
            timeline.addedBySetUp.Add(item);

        return fire;
    }

    private static List<BoxCollider> FitBoxes(GameObject item, List<Bounds> localParts)
    {
        List<BoxCollider> fireBoxes = item.GetComponents<BoxCollider>().ToList();
        while (fireBoxes.Count < localParts.Count)
            fireBoxes.Add(item.AddComponent<BoxCollider>());

        Transform hitbox = item.transform.Find("Hitbox");
        if (hitbox == null)
        {
            hitbox = new GameObject("Hitbox").transform;
            hitbox.SetParent(item.transform, false);
            hitbox.gameObject.layer = NoCollisionLayer;
        }

        List<BoxCollider> hitBoxes = hitbox.GetComponents<BoxCollider>().ToList();
        while (hitBoxes.Count < localParts.Count)
            hitBoxes.Add(hitbox.gameObject.AddComponent<BoxCollider>());

        for (int i = 0; i < localParts.Count; i++)
        {
            fireBoxes[i].center = localParts[i].center;
            fireBoxes[i].size = localParts[i].size;
            fireBoxes[i].isTrigger = true;

            hitBoxes[i].center = localParts[i].center;
            hitBoxes[i].size = localParts[i].size;
            hitBoxes[i].isTrigger = false;
            EditorUtility.SetDirty(hitBoxes[i]);
        }

        return fireBoxes.Take(localParts.Count).ToList();
    }

    /// <summary>
    /// Ignis draws flames where the fire box meets the mesh, so a box that misses its mesh puts the fire
    /// somewhere else. Moves the origin's box, and its Hitbox, back over the mesh if it has drifted off.
    /// </summary>
    private static void MoveOriginFireBoxOntoItsMesh(FlammableObject origin)
    {
        BoxCollider box = origin.GetComponent<BoxCollider>();
        if (box == null)
            return;

        Bounds mesh = RendererBounds(origin.gameObject);
        if (mesh.size == Vector3.zero || mesh.Contains(box.bounds.center))
            return;

        List<Bounds> parts = LocalRendererParts(origin.gameObject);
        if (parts.Count != 1)
            return;

        Vector3 before = box.bounds.center;
        box.center = parts[0].center;
        box.size = parts[0].size;
        EditorUtility.SetDirty(box);

        Transform hitbox = origin.transform.Find("Hitbox");
        if (hitbox != null && hitbox.TryGetComponent(out BoxCollider hit))
        {
            hit.center = hitbox.InverseTransformPoint(origin.transform.TransformPoint(parts[0].center));
            hit.size = parts[0].size;
            EditorUtility.SetDirty(hit);
        }

        Debug.Log($"[FireSpread] {origin.name}'s fire box was at {before:F2}, off its mesh; moved it to {box.bounds.center:F2} so its flames and water hits are on it.", origin);
    }

    /// <summary>One room-side fire surface per wall, each its own networked fire so the crew can put out walls one at a time.</summary>
    private static List<FlammableObject> MakeWallFaces(FireSpreadTimeline timeline, Transform room,
        FireProfileController.FireProfile profile)
    {
        List<FlammableObject> faces = new List<FlammableObject>();
        Renderer floor = room.Find("Floors")?.GetComponent<Renderer>();
        Renderer walls = room.Find("Walls")?.GetComponent<Renderer>();
        if (floor == null || walls == null)
            return faces;

        Bounds f = floor.bounds;
        float bottom = f.max.y;
        float height = walls.bounds.max.y - bottom;
        float midY = bottom + height * 0.5f;

        Transform container = room.Find(WallFiresName);
        if (container == null)
        {
            container = new GameObject(WallFiresName).transform;
            container.SetParent(room, false);
        }

        // Each face's local +Z points into the room
        var sides = new (string name, Vector3 position, float yaw, float length)[]
        {
            ("North", new Vector3(f.center.x, midY, f.max.z), 180f, f.size.x),
            ("South", new Vector3(f.center.x, midY, f.min.z), 0f, f.size.x),
            ("East", new Vector3(f.max.x, midY, f.center.z), 270f, f.size.z),
            ("West", new Vector3(f.min.x, midY, f.center.z), 90f, f.size.z)
        };

        foreach (var side in sides)
        {
            string name = $"Wall Fire ({side.name})";
            Transform face = container.Find(name);
            if (face == null)
            {
                face = new GameObject(name).transform;
                face.SetParent(container, false);
                face.gameObject.AddComponent<FireWallFace>();
                timeline.addedBySetUp.Add(face.gameObject);
            }

            face.SetPositionAndRotation(side.position, Quaternion.Euler(0f, side.yaw, 0f));
            face.localScale = Vector3.one;

            Bounds part = new Bounds(Vector3.zero, new Vector3(side.length, height, WallThickness));
            FlammableObject fire = MakeFlammable(timeline, face.gameObject, new List<Bounds> { part }, profile);
            if (fire != null)
                faces.Add(fire);
        }

        return faces;
    }

    private static void StripFire(GameObject item)
    {
        FireProfileController controller = item.GetComponent<FireProfileController>();
        FireProfileController.OriginalBoxCollider original = default;
        if (controller != null)
        {
            original = controller.OriginalCollider;
            Object.DestroyImmediate(controller);
        }

        NetworkedFireState network = item.GetComponent<NetworkedFireState>();
        if (network != null)
            Object.DestroyImmediate(network);

        FlammableObject fire = item.GetComponent<FlammableObject>();
        if (fire != null)
            Object.DestroyImmediate(fire);

        Transform hitbox = item.transform.Find("Hitbox");
        if (hitbox != null)
            Object.DestroyImmediate(hitbox.gameObject);

        // The object's own first BoxCollider goes back the way it was; boxes added for the fire go
        BoxCollider[] boxes = item.GetComponents<BoxCollider>();
        for (int i = boxes.Length - 1; i >= 0; i--)
        {
            if (i == 0 && original.recorded && !original.addedForFire)
            {
                boxes[0].isTrigger = original.isTrigger;
                boxes[0].center = original.center;
                boxes[0].size = original.size;
            }
            else
            {
                Object.DestroyImmediate(boxes[i]);
            }
        }

        ProceduralFire.RefreshNetworkView(item);
        EditorUtility.SetDirty(item);
    }

    /// <summary>The object's mesh pieces as boxes in its own local space, merging pieces that touch.</summary>
    private static List<Bounds> LocalRendererParts(GameObject item)
    {
        List<Bounds> parts = new List<Bounds>();
        Transform root = item.transform;

        foreach (Renderer renderer in item.GetComponentsInChildren<Renderer>())
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer is ParticleSystemRenderer)
                continue;

            Bounds local = renderer.localBounds;
            bool first = true;
            Bounds part = default;

            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
            {
                Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3(x, y, z));
                Vector3 inRoot = root.InverseTransformPoint(renderer.transform.TransformPoint(corner));
                if (first)
                {
                    part = new Bounds(inRoot, Vector3.zero);
                    first = false;
                }
                else
                {
                    part.Encapsulate(inRoot);
                }
            }

            parts.Add(part);
        }

        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < parts.Count && !merged; i++)
            {
                for (int j = i + 1; j < parts.Count && !merged; j++)
                {
                    Bounds grown = parts[i];
                    grown.Expand(SameFurniturePartGap * 2f);
                    if (!grown.Intersects(parts[j]))
                        continue;

                    Bounds joined = parts[i];
                    joined.Encapsulate(parts[j]);
                    parts[i] = joined;
                    parts.RemoveAt(j);
                    merged = true;
                }
            }
        }

        return parts;
    }

    private static Bounds RendererBounds(GameObject item)
    {
        Renderer[] renderers = item.GetComponentsInChildren<Renderer>()
            .Where(r => r.enabled && !(r is ParticleSystemRenderer))
            .ToArray();
        if (renderers.Length == 0)
            return new Bounds(item.transform.position, Vector3.zero);

        Bounds bounds = renderers[0].bounds;
        foreach (Renderer renderer in renderers)
            bounds.Encapsulate(renderer.bounds);
        return bounds;
    }

    private static float Gap(Bounds a, Bounds b)
    {
        Vector3 apart = a.center - b.center;
        apart = new Vector3(Mathf.Abs(apart.x), Mathf.Abs(apart.y), Mathf.Abs(apart.z)) - (a.extents + b.extents);
        return Vector3.Max(Vector3.zero, apart).magnitude;
    }
}
