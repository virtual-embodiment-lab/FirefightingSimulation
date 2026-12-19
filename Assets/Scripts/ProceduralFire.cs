using System.Collections.Generic;
using System.Linq;
using Ignis;
using Normal.Realtime;
using UnityEngine;
using Room = RoomGeneration.RoomData;
using Piece = InteriorLayout.Piece;
using Fuel = InteriorLayout.Fuel;

// Bake an ordinary FireSpreadTimeline into the house. No procedural search runs while the crew plays.
public static class ProceduralFire
{
    private sealed class Leg
    {
        public InteriorLayout layout;
        public Leg parent;
        public Vector3 doorway;
        public List<Piece> candidates;
        public readonly List<Piece> selected = new();
        public FlammableObject entryFire;

        public FlammableObject ClosestSource(Vector3 point)
        {
            var nearest = selected.OrderBy(p => p.bounds.SqrDistance(point)).FirstOrDefault();
            return nearest != null ? nearest.instance.GetComponent<FlammableObject>() : entryFire;
        }
    }

    internal static FireSpreadTimeline Build(GameObject house, List<InteriorLayout> layouts, RoomDecoration decor)
    {
        var tagging = decor.hazardTagging;
        if (tagging != null)
        {
            tagging.hazardRoom = house;
            tagging.activeHazards.Clear();
            tagging.possibleHazards.Clear();
        }

        // Prefer the range. A house without a stove can still start at an appliance or other fuel.
        var fuels = layouts.SelectMany(l => l.pieces).Where(p => p.fuel != Fuel.None).ToList();
        if (fuels.Count == 0) return null;
        var origin = fuels.OrderByDescending(p => p.fuel == Fuel.Range)
            .ThenByDescending(p => tagging != null && tagging.fireStarterKeywords.Any(keyword =>
                !string.IsNullOrEmpty(keyword) && p.prefab.name.IndexOf(keyword, System.StringComparison.OrdinalIgnoreCase) >= 0))
            .ThenByDescending(p => p.fuel).First();
        var originRoom = layouts.First(l => l.pieces.Contains(origin));
        var legs = Routes(layouts, originRoom, origin);

        // Share the budget across the reachable rooms before adding secondary fuels to each one.
        bool aboveRange = origin.fuel == Fuel.Range && decor.maxFireTargets > 3 &&
                          originRoom.ceiling - origin.bounds.max.y >= 0.5f;
        int count = aboveRange ? 1 : 0;
        for (int pass = 0; count < decor.maxFireTargets; pass++)
        {
            int before = count;
            foreach (var leg in legs)
            {
                if (pass >= leg.candidates.Count) continue;
                leg.selected.Add(leg.candidates[pass]);
                if (++count == decor.maxFireTargets) break;
            }
            if (before == count) break;
        }

        var timeline = house.AddComponent<FireSpreadTimeline>();
        timeline.stages.Clear();
        timeline.origin = MakeFire(origin.instance, origin.local, true);
        if (tagging != null) tagging.activeHazards.Add(origin.instance);

        int index = 0;
        float first = Mathf.Max(1f, decor.firstSpreadSeconds);
        float last = Mathf.Max(first, decor.lastSpreadSeconds);
        float TimeAt(int i) => Mathf.Lerp(first, last, i / (float)Mathf.Max(1, count - 1));
        foreach (var leg in legs)
        {
            leg.entryFire = leg.parent == null ? timeline.origin : leg.parent.ClosestSource(leg.doorway);
            if (leg.selected.Count > 0)
            {
                var room = leg.layout.room.RoomObject;
                var stage = new FireSpreadTimeline.Stage($"{room.transform.parent.name} / {room.name}",
                    TimeAt(index), TimeAt(index + leg.selected.Count - 1), 40f)
                {
                    enterFrom = leg.entryFire,
                    throughDoorway = leg.parent != null,
                    localDoorway = house.transform.InverseTransformPoint(leg.doorway)
                };
                foreach (var piece in leg.selected)
                {
                    stage.objects.Add(MakeFire(piece.instance, piece.local, false));
                    if (tagging != null) tagging.possibleHazards.Add(piece.instance);
                }
                timeline.stages.Add(stage);
                index += leg.selected.Count;
            }

            if (leg.parent == null && aboveRange)
            {
                var wall = RangeWall(originRoom, origin);
                var stage = new FireSpreadTimeline.Stage("Wall above the stove", TimeAt(index), TimeAt(index), 48f)
                {
                    enterFrom = timeline.origin
                };
                stage.objects.Add(wall);
                if (tagging != null) tagging.possibleHazards.Add(wall.gameObject);
                timeline.stages.Add(stage);
                index++;
            }
        }
        return timeline;
    }

    private static List<Leg> Routes(List<InteriorLayout> layouts, InteriorLayout first, Piece origin)
    {
        var byRoom = layouts.ToDictionary(layout => layout.room);
        var visited = new HashSet<Room> { first.room };
        var legs = new List<Leg> { new Leg { layout = first, doorway = origin.bounds.center } };
        for (int i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            leg.candidates = leg.layout.pieces.Where(p => p != origin && p.fuel != Fuel.None)
                .OrderBy(p => p.bounds.SqrDistance(leg.doorway)).ToList();

            // Keep the nearest fuel at the entrance, then reserve a slot for the largest piece.
            // Otherwise small objects beside the door can use up a bedroom's whole budget.
            if (leg.parent != null && leg.candidates.Count > 2)
            {
                var largest = leg.candidates.OrderByDescending(p => p.Width * p.Depth).First();
                if (leg.candidates[0] != largest)
                {
                    leg.candidates.Remove(largest);
                    leg.candidates.Insert(1, largest);
                }
            }

            // Empty rooms and stairwells still carry the route. A close neighbour behind a solid
            // wall has no edge here, and disconnected buildings never enter the queue.
            foreach (var link in leg.layout.room.Connections)
            {
                if (!byRoom.TryGetValue(link.room, out var next) || !visited.Add(link.room)) continue;
                var doorway = (next.Point(link.exit) + next.Point(link.entry)) / 2 + Vector3.up * 0.65f;
                legs.Add(new Leg { layout = next, parent = leg, doorway = doorway });
            }
        }
        return legs;
    }

    // Kitchens never put the stove under a window. Use only the strip directly above it,
    // not the bounding box of the room's combined walls.
    private static FlammableObject RangeWall(InteriorLayout layout, Piece range)
    {
        var face = new GameObject("Wall fire above stove");
        face.AddComponent<FireWallFace>();
        face.transform.SetParent(layout.room.RoomObject.transform, false);
        float height = layout.ceiling - range.bounds.max.y;
        var center = range.Offset(0, -range.Depth / 2);
        center.y = range.bounds.max.y + height / 2;
        face.transform.SetPositionAndRotation(center, Quaternion.LookRotation(range.forward));
        layout.room.Furnishings.Add(face);
        return MakeFire(face, new Bounds(Vector3.zero, new Vector3(range.Width, height, 0.1f)), false);
    }

    private static FlammableObject MakeFire(GameObject item, Bounds local, bool origin)
    {
        // Set all initial state before Awake reads it, including for generation during play.
        item.SetActive(false);
        if (!item.TryGetComponent(out BoxCollider box)) box = item.AddComponent<BoxCollider>();
        box.center = local.center;
        box.size = local.size;
        item.AddComponent<RealtimeView>();
        var profile = FireProfileController.AddTo(item);
        var fire = item.GetComponent<FlammableObject>();
        profile.flammableObject = fire;
        profile.collider = box;
        profile.currentProfile = origin ? FireProfileController.FireProfile.SlowBurn : FireProfileController.FireProfile.ClassA;
        profile.ApplyProfile();
        profile.SetupHitbox();
        fire.setThisOnFireOnStart = origin;
        fire.flammableColliders = new List<BoxCollider> { box };
        fire.spreadLayerMask = 0; // The timeline, not the flame overlap triggers, owns these ignitions.
        fire.burnOutLength_s = 10;
        item.tag = origin ? "Active Hazard" : "Possible Hazard";
        item.SetActive(true);
        RefreshNetworkView(item);
        return fire;
    }

    /// <summary>
    /// Normcore lists the components a RealtimeView syncs when it validates the view, which happens on scene
    /// load or an inspector edit, not when a component is added from a script. Rebuild the list now so a new
    /// NetworkedFireState syncs without reopening the scene.
    /// </summary>
    public static void RefreshNetworkView(GameObject item)
    {
#if UNITY_EDITOR
        if (Application.isPlaying) return;
        RealtimeView view = item.GetComponent<RealtimeView>();
        if (view == null)
            return;

        System.Reflection.MethodInfo rebuild = typeof(RealtimeView).GetMethod("RebuildRealtimeGraph",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        if (rebuild == null)
        {
            Debug.LogWarning($"[FireSpread] Could not refresh {item.name}'s RealtimeView (Normcore changed). Reopen the scene before saving so its NetworkedFireState is synced.", item);
            return;
        }

        rebuild.Invoke(view, null);
        UnityEditor.EditorUtility.SetDirty(view);
#endif
    }
}
