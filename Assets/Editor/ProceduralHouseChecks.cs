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
        CheckExposure();
        EditorSceneManager.OpenScene("Assets/Scenes/Scenarios/Base.unity");
        var generator = GameObject.Find("RoomGenerator").GetComponent<RoomGeneration>();
        var decor = generator.GetComponent<RoomDecoration>();
        var manager = generator.GetComponent<HouseLayoutManager>();
        generator.GenerateAllRooms(false);
        string first = CheckHouse(generator, decor);
        CheckResidential(generator);
        Require(generator.allGeneratedRooms.Sum(r => r.Furnishings.Count) >= 80, "Sparse Base interior");
        Require(generator.houseParent.GetComponent<FireSpreadTimeline>().origin.name.StartsWith("Stove"), "Missing stove origin");

        manager.houseToSave = generator.houseParent;
        manager.roomGenerator = generator;
        manager.SaveCurrentHouse();
        manager.selectedLayoutIndex = manager.savedLayouts.Count - 1;
        decor.maxFireTargets = 2;
        decor.clutterAmount = 0;
        generator.residentialLayout = false;
        manager.RegenerateLayout();
        Require(generator.residentialLayout, "Saved layout lost the residential planner setting");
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
            CheckResidential(generator);
        }

        // A recessed facade used to put the top landing one tile past the loft.
        generator.generateHallways = true;
        foreach (int seed in new[] { 421795, 754393 })
        {
            generator.identicalFloors = seed == 754393;
            generator.currentSeed = seed;
            generator.GenerateAllRooms(false);
            Require(generator.currentSeed == seed, $"Stair landing required a retry on {seed}");
            CheckHouse(generator, decor);
            CheckResidential(generator);
        }
        Debug.Log("[ProceduralHouseChecks] Passed.");
    }

    // Separate from the quick check. Cross room counts with halls, different upper
    // floors, repeated partitions and reduced clutter on a second set of inputs.
    public static void RunResidentialMatrix()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Use a fresh batch-mode editor.");
        EditorSceneManager.OpenScene("Assets/Scenes/Scenarios/Base.unity");
        var generator = GameObject.Find("RoomGenerator").GetComponent<RoomGeneration>();
        var decor = generator.GetComponent<RoomDecoration>();
        for (int i = 0; i < 100; i++)
        {
            int seed = 2000003 + 7907 * i;
            generator.currentSeed = seed;
            generator.numberOfRooms = 4 + i % 5;
            generator.numberOfFloors = 1 + i / 5 % 2;
            generator.generateHallways = i / 10 % 2 == 0;
            generator.hallwayChance = 1f;
            generator.identicalFloors = i / 20 % 2 == 1;
            generator.roomAmountsDifferPerFloor = !generator.identicalFloors;
            decor.clutterAmount = i % 3 == 0 ? 0.35f : 1f;
            generator.GenerateAllRooms(false);
            Physics.SyncTransforms();
            Require(generator.currentSeed == seed, $"Unexpected layout retry on {seed}");
            CheckHouse(generator, decor);
            CheckResidential(generator);
            UnityEditor.Undo.ClearAll();
            if (i % 10 == 9) UnityEditor.EditorUtility.UnloadUnusedAssetsImmediate();
        }
        Debug.Log("[ProceduralHouseChecks] Residential matrix passed.");
    }

    private static void CheckExposure()
    {
        // 0 feeds two branches. 3 is reachable only via 1, 4 only via 2,
        // 5 can be heated by either, and 6 is beyond 3.
        var graph = new FireExposure { earliest = 1f, horizon = 180f };
        for (int i = 0; i < 7; i++)
            graph.targets.Add(new FireExposure.Target { duration = 150f });
        void Link(int from, int to, float transfer) =>
            graph.paths.Add(new FireExposure.Path { from = from, to = to, transfer = transfer });
        Link(0, 1, 0.16f);
        Link(0, 2, 0.16f);
        Link(1, 3, 0.05f);
        Link(2, 4, 0.05f);
        Link(1, 5, 0.05f);
        Link(2, 5, 0.05f);
        Link(3, 6, 0.05f);

        FireExposure.Simulation Start(float strength)
        {
            var run = new FireExposure.Simulation(graph);
            run.Observe(0, true, strength);
            return run;
        }
        void Until(FireExposure.Simulation run, float time)
        {
            while (run.Seconds < time) run.Advance((path, seconds) => true);
        }

        var cut = Start(1);
        Until(cut, 18);
        Require(cut.HasCaught(1) && cut.HasCaught(2) && cut.Heat(3) > 0 && !cut.HasCaught(3),
            "Did not preheat both branches independently");
        cut.Observe(1, true, 0);
        Until(cut, 90);
        Require(!cut.HasCaught(3) && !cut.HasCaught(6) && cut.Heat(3) == 0,
            "A severed branch lit or retained heat indefinitely");
        Require(cut.HasCaught(4) && cut.HasCaught(5), "Suppression stopped an independent or alternate path");

        var late = Start(1);
        Until(late, 40);
        Require(late.HasCaught(3) && !late.HasCaught(6), "Expected a burning downstream source");
        late.Observe(0, true, 0);
        late.Observe(1, true, 0);
        Until(late, 90);
        Require(late.HasCaught(6), "Suppressing an ancestor cancelled a downstream fire");

        var weak = Start(0.25f);
        Until(weak, 18);
        Require(!weak.HasCaught(1) && weak.Heat(1) > 0, "Partial suppression did not delay spread");
        weak.Observe(0, true, 0);
        Until(weak, 150);
        Require(!weak.HasCaught(1) && !weak.AnyBurning(), "Elapsed time alone ignited a cold target");

        graph.targets[0] = new FireExposure.Target { duration = 4f };
        var exhausted = Start(1);
        Until(exhausted, 150);
        Require(!exhausted.HasCaught(1), "A burned-out source kept supplying heat");
    }

    private static string CheckHouse(RoomGeneration generator, RoomDecoration decor)
    {
        var house = generator.houseParent;
        Require(house != null, $"Failed to generate seed {generator.currentSeed}");
        Require(house.GetComponentsInChildren<TouchDoor>().Length == 1, $"Missing or duplicate entrance on {generator.currentSeed}");
        var timeline = house.GetComponent<FireSpreadTimeline>();
        Require(timeline != null && timeline.origin != null, "No ignition source");
        var schedule = timeline.BuildSchedule();
        var fires = house.GetComponentsInChildren<FlammableObject>();
        Require(fires.Count(f => f.setThisOnFireOnStart) == 1 && timeline.origin.setThisOnFireOnStart, "Extra starter");
        Require(timeline.UsesExposure && timeline.exposure.targets.Count == fires.Length &&
                fires.Length - 1 <= decor.maxFireTargets && schedule.Count <= fires.Length - 1,
                "Unregistered fire or target limit exceeded");
        Require(decor.hazardTagging.activeHazards.Single() == timeline.origin.gameObject &&
                decor.hazardTagging.possibleHazards.Count == fires.Length - 1, "Stale hazard lists");
        Require(schedule.Count > 0 && schedule[0].catchesAt >= decor.firstSpreadSeconds &&
                schedule.Last().catchesAt <= decor.lastSpreadSeconds, "Unexpected ignition window");
        var reached = new HashSet<FlammableObject> { timeline.origin };
        float last = 0;
        foreach (var entry in schedule)
        {
            Require(entry.catchesAt >= last && reached.Contains(entry.spreadsFrom) && reached.Add(entry.fire),
                    "Repeated, out-of-order or unreachable fire");
            if (entry.spreadsFrom.transform.parent != entry.fire.transform.parent)
                Require(entry.openings > 0, "Room transition bypasses door");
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

    // Test the finished rooms, including the actual window prefabs and furniture.
    private static void CheckResidential(RoomGeneration generator)
    {
        var rooms = generator.allGeneratedRooms;
        var common = rooms.Single(r => r.RoomType == "Living Room");
        Require(rooms.Where(r => r.RoomType is "Living Room" or "Dining Room" or "Family Room")
                .All(r => r.RoomObject.transform.Cast<Transform>().Any(t => t.name.Contains("Window"))),
                $"Shared room missing a window on {generator.currentSeed}");
        var kitchen = rooms.Single(r => r.RoomType == "Kitchen");
        Require(rooms.Count(r => r.RoomType == "Master Bedroom") == 1, "Expected one primary bedroom");
        Require(rooms.Where(r => r.RoomType == "Bathroom").Select(r => r.RoomObject.transform.parent)
            .Distinct().Count() == generator.numberOfFloors, "Missing a bathroom on one floor");

        var seen = new HashSet<RoomGeneration.RoomData> { common };
        var queue = new Queue<RoomGeneration.RoomData>();
        queue.Enqueue(common);
        while (queue.Count > 0)
        {
            var room = queue.Dequeue();
            if (room.RoomType is "Bedroom" or "Master Bedroom" or "Bathroom") continue;
            foreach (var link in room.Connections)
                if (seen.Add(link.room)) queue.Enqueue(link.room);
        }
        Require(seen.Count == rooms.Count, "A private room is the only passage to another room");

        foreach (var room in rooms)
        {
            int Count(string name) => room.Furnishings.Count(f => f.name == name || f.name == name + "(Clone)");
            switch (room.RoomType)
            {
                case "Bedroom":
                case "Master Bedroom":
                    Require(Count("Bed") == 1 && room.RoomObject.transform.Cast<Transform>().Any(t => t.name.Contains("Window")),
                        "Bedroom missing bed or window");
                    break;
                case "Bathroom":
                    Require(Count("Sink and Toilet") > 0 || Count("Toilet") > 0 && Count("Sink") > 0,
                        "Bathroom missing a toilet or sink");
                    break;
                case "Kitchen":
                    Require(Count("Stove") > 0 && Count("Fridge+Oven") > 0 && Count("Counter") + Count("Long Table") > 0,
                        "Incomplete kitchen");
                    break;
                case "Dining Room":
                    Require(room.Connections.Any(link => link.room == kitchen), "Dining room separated from kitchen");
                    Require(Count("Dining Table") + Count("Long Table") > 0 && Count("Chair") >= 2,
                        "Dining table needs usable seating");
                    break;
                case "Living Room":
                    Require(Count("Couch") + Count("sofa_1") > 0, "Missing living room seating");
                    break;
            }
        }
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
