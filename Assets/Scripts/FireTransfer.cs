using System.Collections.Generic;
using System.Linq;
using Ignis;
using UnityEngine;
using Fuel = InteriorLayout.Fuel;
using Room = RoomGeneration.RoomData;
using Cell = System.ValueTuple<RoomGeneration.RoomData, UnityEngine.Vector2Int>;

// Bake heat paths while the generator still owns the tile and doorway graph.
// No scene searches or per-frame physics queries are needed in the headset.
internal static class FireTransfer
{
    private readonly struct FuelSite
    {
        public readonly Room room;
        public readonly Bounds bounds;
        public readonly Vector2Int tile;
        public readonly float heat, resistance, duration;

        public FuelSite(Room room, Bounds bounds, Fuel fuel, bool wall)
        {
            this.room = room;
            this.bounds = bounds;
            var center = new Vector2(bounds.center.x, bounds.center.z);
            tile = room.Tiles.OrderBy(t => (center - t).sqrMagnitude).First();
            // Gameplay tuning, not measured material constants. Small clutter
            // catches readily but cannot heat a whole room like a sofa or bed.
            float size = Mathf.Max(bounds.size.x, bounds.size.z);
            (heat, resistance, duration) = fuel switch
            {
                Fuel.Range => (1.15f, 1f, 9999f),
                Fuel.Counter => (1.15f, 1.1f, 205f),
                Fuel.Clutter => (0.24f, 0.72f, 28f),
                Fuel.Electrical => (0.72f, 1.2f, 95f),
                _ when wall => (0.55f, 1f, 75f),
                _ when size < 0.9f => (0.56f, 0.85f, 75f),
                _ => (1f, 0.95f, 185f)
            };
        }
    }

    private struct Route
    {
        public int steps, openings, stairSteps;
        public float rise;
        public Vector3 lastDoor;
        public Vector2Int previous;
    }

    internal static FireExposure Bake(FireSpreadTimeline timeline, List<InteriorLayout> layouts,
                                      float earliest, float horizon)
    {
        var graph = new FireExposure { earliest = Mathf.Max(1, earliest), horizon = Mathf.Max(1, earliest, horizon) };
        var sites = new List<FuelSite>();
        var byFire = new Dictionary<FlammableObject, FuelSite>();
        foreach (var layout in layouts)
        {
            foreach (var piece in layout.pieces)
                if (piece.instance.TryGetComponent(out FlammableObject fire))
                    byFire.Add(fire, new FuelSite(layout.room, piece.bounds, piece.fuel, false));
        }

        void Add(FlammableObject fire, int stage)
        {
            if (!byFire.TryGetValue(fire, out var site))
            {
                // The dedicated wall strip is the only hazard without a furniture piece.
                var layout = layouts.Single(l => l.room.Furnishings.Contains(fire.gameObject));
                site = new FuelSite(layout.room, FireSpreadTimeline.WorldBounds(fire.flammableColliders[0]), Fuel.None, true);
            }
            graph.targets.Add(new FireExposure.Target { fire = fire, stage = stage,
                duration = stage < 0 ? 9999f : site.duration });
            sites.Add(site);
        }

        Add(timeline.origin, -1);
        for (int i = 0; i < timeline.stages.Count; i++)
            foreach (var fire in timeline.stages[i].objects) Add(fire, i);

        var occupied = new HashSet<Room>(sites.Select(s => s.room));
        for (int i = 0; i < sites.Count; i++)
        {
            var source = sites[i];
            var routes = Trace(source, occupied);
            for (int j = 1; j < sites.Count; j++)
            {
                var target = sites[j];
                if (i == j || !routes.TryGetValue((target.room, target.tile), out var path)) continue;
                var a = source.bounds;
                var b = target.bounds;
                Vector3 gap = Vector3.Max(Vector3.zero, Abs(a.center - b.center) - a.extents - b.extents);
                // Follow the open tile route around corners; never use the straight
                // distance through a partition. The upward shaft carries heat more
                // readily than the same distance along a floor.
                float ends = Mathf.Min(2f, a.extents.magnitude + b.extents.magnitude);
                float distance = Mathf.Max(gap.magnitude, path.steps - ends + path.rise);
                float effective = Mathf.Max(0, distance - 0.9f * path.stairSteps - 0.85f * path.rise);
                float delay = 16f + effective * 4f + effective * effective * 0.72f + path.openings * 5f;
                float transfer = source.heat / (target.resistance * delay);
                var previous = path.steps <= 1 ? a.center : new Vector3(path.previous.x, a.center.y, path.previous.y);
                Vector3 contact = b.ClosestPoint(previous);
                if (graph.targets[j].fire.TryGetComponent<FireWallFace>(out var wall))
                    contact += wall.transform.forward * 0.25f;

                graph.paths.Add(new FireExposure.Path
                {
                    from = i, to = j, metres = distance, transfer = transfer,
                    openings = path.openings, upstairs = path.rise > 0,
                    localContact = timeline.transform.InverseTransformPoint(contact),
                    localDoorway = timeline.transform.InverseTransformPoint(path.lastDoor)
                });
            }
        }
        return graph;
    }

    private static readonly Vector2Int[] Directions =
        { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

    private static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

    private static Dictionary<Cell, Route> Trace(FuelSite start, HashSet<Room> occupied)
    {
        var queue = new Queue<Cell>();
        var routes = new Dictionary<Cell, Route>();
        void Visit(Cell point, Route route)
        {
            if (routes.TryAdd(point, route)) queue.Enqueue(point);
        }
        Visit((start.room, start.tile), default);
        while (queue.Count > 0)
        {
            var (room, tile) = queue.Dequeue();
            var next = routes[(room, tile)];
            next.previous = tile;
            next.steps++;
            if (room.RoomType == "Stairwell") next.stairSteps++;
            foreach (var direction in Directions)
                if (room.Tiles.Contains(tile + direction)) Visit((room, tile + direction), next);

            // A side table in a hallway should not seal off the stairs. Follow
            // open circulation space, but require local ignition to propagate
            // beyond a furnished room. Every doorway still costs heat.
            if (room != start.room && room.RoomType != "Hallway" && occupied.Contains(room)) continue;
            foreach (var door in room.Connections)
            {
                if (door.exit != tile) continue;
                float height = room.RoomObject.transform.position.y;
                float rise = door.room.RoomObject.transform.position.y - height;
                if (rise < -0.1f) continue;
                var route = next;
                if (rise > 0.1f) route.rise += rise;
                else
                {
                    route.openings++;
                    route.lastDoor = new Vector3((tile.x + door.entry.x) / 2f, height + 0.65f, (tile.y + door.entry.y) / 2f);
                }
                Visit((door.room, door.entry), route);
            }
        }
        return routes;
    }
}
