using System;
using System.Collections.Generic;
using System.Linq;
using Ignis;
using Normal.Realtime;
using UnityEditor.SceneManagement;
using UnityEngine;

// Unity -batchmode -nographics -projectPath ... -executeMethod ProceduralHouseChecks.Run -quit
// Only changes the in-memory scene. The saved Base house is never overwritten.
public static class ProceduralHouseChecks
{
    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Use a fresh batch-mode editor.");
        EditorSceneManager.OpenScene("Assets/Scenes/Scenarios/Base.unity");
        var generator = GameObject.Find("RoomGenerator").GetComponent<RoomGeneration>();
        var decor = generator.GetComponent<RoomDecoration>();
        var manager = generator.GetComponent<HouseLayoutManager>();
        generator.GenerateAllRooms(false);
        string first = CheckHouse(generator, decor);
        Require(generator.allGeneratedRooms.Sum(r => r.Furnishings.Count) >= 80, "Sparse Base interior");
        Require(generator.houseParent.GetComponent<FireSpreadTimeline>().origin.name.StartsWith("Stove"), "Missing stove origin");

        manager.houseToSave = generator.houseParent;
        manager.roomGenerator = generator;
        manager.SaveCurrentHouse();
        manager.selectedLayoutIndex = manager.savedLayouts.Count - 1;
        decor.maxFireTargets = 2;
        decor.clutterAmount = 0;
        manager.RegenerateLayout();
        Require(first == CheckHouse(generator, decor), "Saved seed failed to replay");

        decor.maxFireTargets = 3;
        decor.maxLooseItems = 1;
        var range = decor.ovenPrefab;
        decor.ovenPrefab = null;
        decor.DecorateRooms(generator.allGeneratedRooms, generator.houseParent);
        CheckHouse(generator, decor);
        Require(!generator.houseParent.GetComponent<FireSpreadTimeline>().origin.name.StartsWith("Stove"),
                "No alternative starter when stove is missing");
        decor.ovenPrefab = range;
        decor.clutterAmount = 0;
        decor.DecorateRooms(generator.allGeneratedRooms, generator.houseParent);
        Require(generator.houseParent.GetComponent<FireSpreadTimeline>() == null &&
                generator.houseParent.GetComponentsInChildren<FlammableObject>().Length == 0 &&
                !decor.hazardTagging.activeHazards.Any() && !decor.hazardTagging.possibleHazards.Any(),
                "Removing furniture left live fire state");

        decor.maxFireTargets = 25;
        decor.maxLooseItems = 10;
        for (int i = 0; i < 12; i++)
        {
            generator.currentSeed = (i + 1) * 179;
            generator.numberOfFloors = i < 6 ? 1 : 2;
            generator.identicalFloors = i >= 9;
            generator.generateHallways = i % 2 == 0;
            decor.clutterAmount = i % 3 == 0 ? 0.35f : 1f;
            generator.GenerateAllRooms(false);
            CheckHouse(generator, decor);
        }
        Debug.Log("[ProceduralHouseChecks] Passed.");
    }

    private static string CheckHouse(RoomGeneration generator, RoomDecoration decor)
    {
        var house = generator.houseParent;
        Require(house != null, $"Failed to generate seed {generator.currentSeed}");
        var timeline = house.GetComponent<FireSpreadTimeline>();
        Require(timeline != null && timeline.origin != null, "No ignition source");
        var schedule = timeline.BuildSchedule();
        var fires = house.GetComponentsInChildren<FlammableObject>();
        Require(fires.Count(f => f.setThisOnFireOnStart) == 1 && timeline.origin.setThisOnFireOnStart, "Extra starter");
        Require(schedule.Count > 0 && schedule.Count <= decor.maxFireTargets && fires.Length == schedule.Count + 1,
                "Unscheduled fire or target limit exceeded");
        Require(decor.hazardTagging.activeHazards.Single() == timeline.origin.gameObject &&
                decor.hazardTagging.possibleHazards.Count == schedule.Count, "Stale hazard lists");
        Require(Mathf.Approximately(schedule[0].catchesAt, decor.firstSpreadSeconds) &&
                Mathf.Approximately(schedule.Last().catchesAt, decor.lastSpreadSeconds), "Unexpected time range");
        var reached = new HashSet<FlammableObject> { timeline.origin };
        float last = 0;
        foreach (var entry in schedule)
        {
            Require(entry.catchesAt > last && reached.Contains(entry.spreadsFrom) && reached.Add(entry.fire),
                    "Repeated, out-of-order or unreachable fire");
            if (entry.spreadsFrom.transform.parent != entry.fire.transform.parent)
                Require(timeline.stages[entry.stage].throughDoorway, "Room transition bypasses door");
            last = entry.catchesAt;
        }
        foreach (var fire in fires)
        {
            var box = fire.flammableColliders.Single();
            var hit = fire.transform.Find("Hitbox").GetComponent<BoxCollider>();
            Require(box.isTrigger && hit.size == box.size && hit.center == box.center, "Fire and water volumes disagree");
            Require(fire.spreadLayerMask == 0 && fire.GetComponent<NetworkedFireState>() && fire.GetComponent<RealtimeView>(),
                    "Uncontrolled ignition or missing network state");
        }
        var loose = house.GetComponentsInChildren<RealtimeTransform>();
        Require(loose.Length <= decor.maxLooseItems && loose.All(t => t.GetComponent<Rigidbody>() &&
            t.GetComponent<BoxCollider>() && !t.GetComponent<FlammableObject>()), "Incorrect movable item setup");
        if (generator.numberOfFloors > 1)
            Require(fires.Any(f => f.transform.parent.parent.name == "Floor_1"), "No fire route upstairs");

        var items = generator.allGeneratedRooms.SelectMany(r => r.Furnishings)
            .Where(item => !item.TryGetComponent<FireWallFace>(out _)).ToList();
        foreach (var room in generator.allGeneratedRooms)
        {
            CheckSmokeCoverage(room);
            var boxes = room.Furnishings.SelectMany(p => p.GetComponentsInChildren<BoxCollider>())
                .Where(b => b.gameObject.layer == PlayerBlocker.Layer || b.attachedRigidbody != null).Select(b => b.bounds).ToList();
            CheckPassage(room, boxes);
            for (int i = 0; i < boxes.Count; i++)
            {
                Bounds box = boxes[i];
                Require(box.min.y >= room.RoomObject.transform.position.y - 0.01f, "Piece below floor");
                Require(!boxes.Skip(i + 1).Any(b => b.Intersects(box)), $"Overlap in {room.RoomObject.name}");
                foreach (var tile in room.DoorTiles)
                    Require(!box.Intersects(new Bounds(new Vector3(tile.x, box.center.y, tile.y), Vector3.one)),
                        "Blocked doorway");
            }
        }
        Debug.Log($"[ProceduralHouseChecks] Seed {generator.currentSeed}, {generator.numberOfFloors} floors, " +
                  $"{items.Count} items, {loose.Length} movable, {schedule.Count} targets");
        return string.Join("|", items.Select(p => $"{p.name} {p.transform.position:F3} {p.transform.rotation:F3}")) +
               string.Join("|", schedule.Select(e => $"{e.fire.name} {e.catchesAt} {e.ignitionPoint:F3}"));
    }

    private static void CheckSmokeCoverage(RoomGeneration.RoomData room)
    {
        var floor = room.RoomObject.GetComponentInParent<GeneratedSmokeFloor>();
        Require(floor != null, "Missing shared smoke boundaries");
        foreach (var tile in room.Tiles)
        {
            var point = new Vector3(tile.x, room.RoomObject.transform.position.y + 1, tile.y);
            Require(floor.Boxes.Count(b => new Bounds(b.center, b.halfSize * 2).Contains(point)) == 1,
                    $"Missing or overlapping smoke volume for {room.RoomObject.name} at {tile}");
        }
    }

    private static void CheckPassage(RoomGeneration.RoomData room, List<Bounds> boxes)
    {
        if (room.DoorTiles.Count < 2) return;
        var start = room.DoorTiles.First();
        var seen = new HashSet<Vector2Int> { start };
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(start);
        var directions = new[] { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right };
        while (queue.Count > 0)
        {
            var tile = queue.Dequeue();
            foreach (var dir in directions)
            {
                var next = tile + dir;
                if (!room.Tiles.Contains(next) || seen.Contains(next)) continue;
                var center = new Vector3(tile.x + dir.x * 0.5f, room.RoomObject.transform.position.y + 0.85f,
                                         tile.y + dir.y * 0.5f);
                var size = new Vector3(Mathf.Abs(dir.x) + 0.62f, 1.7f, Mathf.Abs(dir.y) + 0.62f);
                if (boxes.Any(box => box.Intersects(new Bounds(center, size)))) continue;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        Require(room.DoorTiles.IsSubsetOf(seen), $"No clear path between doors in {room.RoomObject.name}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
