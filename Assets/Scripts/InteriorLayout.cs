using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Room = RoomGeneration.RoomData;

// Plan in world metres first. A rejected spot costs a bounds check, never a prefab, a RealtimeView
// or a set of fire components. Only accepted placements are materialized.
internal sealed class InteriorLayout
{
    internal enum Kind { Furniture, Surface, Wall, Rug, Loose }
    internal enum Fuel { None, Clutter, Furniture, Electrical, Counter, Range }

    internal sealed class Piece
    {
        public GameObject prefab;
        public Bounds local;
        public Bounds bounds;
        public Vector3 scale, forward;
        public Quaternion rotation;
        public Kind kind;
        public Fuel fuel;
        public GameObject instance;

        public Vector3 Right => Vector3.Cross(Vector3.up, forward);
        public float Width => Project(bounds.size, Right);
        public float Depth => Project(bounds.size, forward);
        public Vector3 Offset(float side, float front) => bounds.center + Right * side + forward * front;
    }

    public readonly Room room;
    public readonly List<Piece> pieces = new();
    public readonly List<Vector2Int> tiles;
    public readonly float floor;
    public readonly float ceiling;
    private readonly Vector3 center;
    private readonly Dictionary<GameObject, Bounds> measurements;
    private readonly List<(Vector3 center, Vector3 forward, float wallInset)> walls = new();
    private readonly List<Bounds> windows = new();
    private readonly HashSet<Vector2Int> blocked = new();
    private readonly HashSet<Vector2Int> seen = new();
    private readonly Queue<Vector2Int> queue = new();
    private static readonly Vector2Int[] Directions =
        { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

    public InteriorLayout(Room room, float height, Dictionary<GameObject, Bounds> measurements)
    {
        this.room = room;
        this.measurements = measurements;
        floor = room.RoomObject.transform.position.y;
        ceiling = floor + height - 0.5f;

        foreach (Transform child in room.RoomObject.transform)
        {
            if (!child.name.Contains("Window")) continue;
            foreach (var renderer in child.GetComponentsInChildren<Renderer>())
            {
                Bounds window = renderer.bounds;
                window.Expand(new Vector3(0.8f, 0, 0.8f));
                windows.Add(window);
            }
        }

        // Include both faces of corners. Half-tile centres let even-width pieces fit a short wall.
        var centroid = new Vector2((float)room.Tiles.Average(t => t.x), (float)room.Tiles.Average(t => t.y));
        center = new Vector3(centroid.x, floor, centroid.y);
        tiles = room.Tiles.OrderBy(t => ((Vector2)t - centroid).sqrMagnitude).ToList();
        foreach (var tile in tiles)
        foreach (var dir in Directions)
        {
            if (room.Tiles.Contains(tile + dir) || room.DoorTiles.Contains(tile)) continue;
            var inward = new Vector3(-dir.x, 0, -dir.y);
            Vector3 edge = Point(tile) - inward * 0.5f;
            float inset = room.FloorTiles != null && room.FloorTiles.Contains(tile + dir) ? 0.05f : 0.1f;
            walls.Add((edge, inward, inset));
            var next = tile + new Vector2Int(-dir.y, dir.x);
            if (room.Tiles.Contains(next) && !room.Tiles.Contains(next + dir) && !room.DoorTiles.Contains(next))
                walls.Add((edge + Vector3.Cross(Vector3.up, inward) * 0.5f, inward, inset));
        }
        for (int i = walls.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (walls[i], walls[j]) = (walls[j], walls[i]);
        }
    }

    public Vector3 Point(Vector2Int tile) => new Vector3(tile.x, floor, tile.y);
    private static float Project(Vector3 size, Vector3 axis) =>
        Mathf.Abs(axis.x) * size.x + Mathf.Abs(axis.y) * size.y + Mathf.Abs(axis.z) * size.z;

    private Piece Measure(GameObject prefab, Vector3 forward, Kind kind, Fuel fuel, float scale, float yaw = 0)
    {
        if (prefab == null) return null;
        if (!measurements.TryGetValue(prefab, out Bounds local))
        {
            if (!PlayerBlocker.TryGetLocalBounds(prefab.transform, out local)) return null;
            measurements.Add(prefab, local);
        }

        // Some models have a baked rotation, a scaled parent or a pivot far outside the mesh.
        var rotation = Quaternion.LookRotation(forward) * Quaternion.Euler(0, yaw, 0) * prefab.transform.rotation;
        var factors = prefab.transform.lossyScale * scale;
        // Rugs are visual overlays. Their original volumes can be taller than a dropped towel.
        if (kind == Kind.Rug && local.size.y > 0) factors.y = 0.006f / local.size.y;
        var size = Vector3.Scale(local.size, factors);
        var inverse = Quaternion.Inverse(rotation);
        var worldSize = new Vector3(Project(size, inverse * Vector3.right), Project(size, inverse * Vector3.up),
                                    Project(size, inverse * Vector3.forward));
        if (worldSize.y < 0.001f || worldSize.x < 0.001f || worldSize.z < 0.001f) return null;
        return new Piece { prefab = prefab, local = local, scale = factors, rotation = rotation, forward = forward,
                           bounds = new Bounds(Vector3.zero, worldSize), kind = kind, fuel = fuel };
    }

    public Piece Wall(GameObject prefab, Fuel fuel = Fuel.Furniture, float scale = 1f, float yaw = 0,
                      Piece near = null, float mountHeight = 0, bool faceSeating = false)
    {
        var kind = mountHeight > 0 ? Kind.Wall : Kind.Furniture;
        IEnumerable<(Vector3 center, Vector3 forward, float wallInset)> spots = walls;
        if (near != null) spots = walls.OrderBy(w => near.bounds.SqrDistance(w.center));
        // Prefer an uninterrupted stretch of floor for a sofa opposite the television.
        if (faceSeating)
            spots = walls.OrderByDescending(w => InsideRoom(new Bounds(w.center + w.forward * 2.2f,
                Vector3.one * 2.5f + Vector3.Scale(w.forward, w.forward))));
        foreach (var spot in spots)
        {
            var piece = Measure(prefab, spot.forward, kind, fuel, scale, yaw);
            if (piece == null) return null;
            float gap = kind == Kind.Wall ? spot.wallInset + 0.002f : 0.11f;
            var pos = spot.center + spot.forward * (gap + piece.Depth / 2);
            if (Reserve(piece, pos, floor + mountHeight, faceSeating)) return piece;
        }
        return null;
    }

    public Piece Center(GameObject prefab, Fuel fuel, Kind kind = Kind.Furniture, float scale = 1f, bool turn = false)
    {
        var along = Measure(prefab, turn ? Vector3.right : Vector3.forward, kind, fuel, scale);
        var across = Measure(prefab, turn ? Vector3.forward : Vector3.right, kind, fuel, scale);
        if (along == null || across == null) return null;
        if (Reserve(along, center, floor)) return along;
        if (Reserve(across, center, floor)) return across;
        foreach (var tile in tiles)
        {
            if (Reserve(along, Point(tile), floor)) return along;
            if (Reserve(across, Point(tile), floor)) return across;
        }
        return null;
    }

    public Piece At(GameObject prefab, Vector3 point, Vector3 forward, Fuel fuel = Fuel.Furniture,
                    float scale = 1f, Kind kind = Kind.Furniture, float yaw = 0)
    {
        var piece = Measure(prefab, forward, kind, fuel, scale, yaw);
        return piece != null && Reserve(piece, point, floor) ? piece : null;
    }

    // Offsets are fractions of the supporting surface, with the origin in its centre.
    public Piece On(Piece support, GameObject prefab, float x = 0, float z = 0, float scale = 1f,
                    Fuel fuel = Fuel.None, float yaw = 0)
    {
        if (support == null) return null;
        var piece = Measure(prefab, support.forward, Kind.Surface, fuel, scale, yaw);
        if (piece == null) return null;
        var pos = support.Offset(support.Width * x, support.Depth * z);
        if (Mathf.Abs(x) * support.Width + piece.Width / 2 > support.Width / 2 + 0.005f ||
            Mathf.Abs(z) * support.Depth + piece.Depth / 2 > support.Depth / 2 + 0.005f) return null;
        return Reserve(piece, pos, support.bounds.max.y + 0.002f) ? piece : null;
    }

    private bool Reserve(Piece piece, Vector3 pos, float bottom, bool needsClearWall = false)
    {
        pos.y = bottom + piece.bounds.extents.y;
        piece.bounds.center = pos;
        Bounds box = piece.bounds;
        if (box.max.y > ceiling || !InsideRoom(box, piece.kind == Kind.Wall ? 0.05f : 0.1f)) return false;
        bool rug = piece.kind == Kind.Rug;
        if (!rug)
        {
            foreach (Bounds window in windows)
            {
                var zone = window;
                if (needsClearWall || room.RoomType == "Kitchen" && piece.fuel != Fuel.Counter)
                    zone.Encapsulate(new Vector3(zone.center.x, floor, zone.center.z));
                if (zone.Intersects(box)) return false;
            }
            // Keep the area over the range free and avoid hanging art behind a screen.
            if (piece.kind == Kind.Wall) box.Expand(new Vector3(0.3f, 0, 0.3f));
            foreach (Piece other in pieces)
            {
                if (other.kind == Kind.Rug) continue;
                var occupied = other.bounds;
                if (piece.kind == Kind.Wall && other.fuel == Fuel.Range)
                    occupied.Encapsulate(other.bounds.center + Vector3.up * (ceiling - floor));
                if (box.Intersects(occupied)) return false;
            }
        }

        if (!rug && piece.kind != Kind.Surface && bottom < floor + 1.8f && !KeepsRoute(box)) return false;
        pieces.Add(piece);
        return true;
    }

    private bool InsideRoom(Bounds box, float margin = 0.1f)
    {
        // Every touched square, including the gap for wall thickness, must belong to this room.
        for (int x = Mathf.FloorToInt(box.min.x + 0.5f - margin); x <= Mathf.FloorToInt(box.max.x + 0.5f + margin); x++)
        for (int z = Mathf.FloorToInt(box.min.z + 0.5f - margin); z <= Mathf.FloorToInt(box.max.z + 0.5f + margin); z++)
        {
            var tile = new Vector2Int(x, z);
            if (!room.Tiles.Contains(tile) || room.DoorTiles.Contains(tile)) return false;
        }
        return true;
    }

    private bool KeepsRoute(Bounds box)
    {
        if (room.DoorTiles.Count == 0) return true;
        // Use half-metre keys for both centres and the midpoint of every step. Even a thin
        // obstacle between two open tiles must leave room to walk around it before it moves.
        const float radius = 0.33f;
        bool Covers(Vector2Int key) => key.x * 0.5f >= box.min.x - radius && key.x * 0.5f <= box.max.x + radius &&
                                       key.y * 0.5f >= box.min.z - radius && key.y * 0.5f <= box.max.z + radius;
        bool Open(Vector2Int key) => !blocked.Contains(key) && !Covers(key);
        seen.Clear();
        queue.Clear();
        var start = room.DoorTiles.First();
        seen.Add(start);
        queue.Enqueue(start);
        int required = Mathf.Min(4, Mathf.CeilToInt(tiles.Count * 0.3f));
        int reached = 0;
        while (queue.Count > 0)
        {
            var tile = queue.Dequeue();
            if (room.DoorTiles.Contains(tile)) reached++;
            if (reached == room.DoorTiles.Count && seen.Count >= required) break;
            foreach (var dir in Directions)
            {
                var next = tile + dir;
                if (room.Tiles.Contains(next) && Open(tile + next) && Open(next * 2) && seen.Add(next))
                    queue.Enqueue(next);
            }
        }
        if (reached != room.DoorTiles.Count || seen.Count < required) return false;
        void Mark(Vector2Int key) { if (Covers(key)) blocked.Add(key); }
        foreach (var tile in tiles)
        {
            Mark(tile * 2);
            Mark(tile * 2 + Vector2Int.right);
            Mark(tile * 2 + Vector2Int.up);
        }
        return true;
    }
}
