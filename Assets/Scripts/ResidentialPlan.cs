using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Tiles = System.Collections.Generic.HashSet<UnityEngine.Vector2Int>;

// Both planners feed the same mesh, furnishing and fire passes.
internal sealed class FloorPlan
{
    internal readonly List<Tiles> rooms;
    internal readonly Dictionary<Tiles, string> types;
    internal readonly HashSet<string> doors, windows;
    internal Tiles stairs;

    internal FloorPlan(List<Tiles> rooms = null, Dictionary<Tiles, string> types = null,
        HashSet<string> doors = null, HashSet<string> windows = null, Tiles stairs = null)
    {
        this.rooms = rooms ?? new();
        this.types = types ?? new();
        this.doors = doors ?? new();
        this.windows = windows ?? new();
        this.stairs = stairs;
    }

    internal Tiles Add(string type)
    {
        var tiles = new Tiles();
        rooms.Add(tiles);
        types.Add(tiles, type);
        return tiles;
    }
}

// A hall or shared living space serves both wings. Bedrooms and bathrooms
// have independent access, and the stair landings connect only to common rooms.
internal sealed partial class ResidentialPlan
{
    internal readonly List<FloorPlan> floors = new();
    internal readonly Tiles outline = new();
    internal Vector2Int stairTop = new(-999, -999);
    internal Vector2Int entry;
    internal string facing;

    // In plan coordinates x runs across the wings and y runs along the shared space.
    // The stair mesh always climbs north, so only single-storey houses can swap axes.
    private bool mirror, transpose;
    private int width;

    private Vector2Int Tile(int x, int y)
    {
        if (mirror) x = width - 1 - x;
        return transpose ? new Vector2Int(y, x) : new Vector2Int(x, y);
    }

    private static bool Coin() => Random.value < 0.5f;

    internal static ResidentialPlan Create(RoomGeneration g, int stairLength)
    {
        // Keep specialty presets, intentional violations and unusual dimensions on the
        // general partitioner. Don't squeeze a residential program into an undersized lot.
        if (!g.residentialLayout || g.numberOfFloors < 1 || g.numberOfFloors > 2 ||
            g.numberOfRooms < 4 || g.numberOfRooms > 8 || g.heightenedNooks || g.spineHallways ||
            g.allowVoidSpaces || g.minViableLength != 3 || g.minViableWidth != 3 ||
            g.minRoomLength != 4 || g.minRoomWidth != 4 || g.breakMinimumUnitSize ||
            g.breakMinimumMainSpaceSize || g.breakMinimumBedroomSpaceSize || g.breakHallwayWidth) return null;

        bool hall = g.generateHallways && Random.value < g.hallwayChance;
        int span = hall ? Mathf.Max(1, g.hallwayWidth) : g.numberOfFloors == 1 && g.numberOfRooms == 6 ? 3 : 4;
        const int side = 4;
        int stairWidth = g.numberOfFloors == 2 ? 2 : 0;
        int minWidth = side * 2 + span + stairWidth;
        int minLength = Mathf.Max(stairWidth > 0 ? stairLength : 0,
            side * ((g.numberOfRooms + 1) / 2) - (g.numberOfRooms >= 7 ? 1 : 0));
        if (g.maxHouseWidth < minWidth || g.maxHouseLength < minLength ||
            g.maxRoomWidth < side || g.maxRoomLength < side) return null;

        var plan = new ResidentialPlan();
        int passage = hall ? span : 1;
        bool sixRooms = g.numberOfRooms == 6 && passage <= 3 && g.maxRoomWidth >= 6 && g.maxRoomLength >= 6;
        // Keep the stair flight off the dining-room window in deeper plans.
        if (stairWidth > 0 && g.numberOfRooms >= 7 && passage <= 3 &&
            g.maxHouseWidth >= stairWidth + 17 && g.maxRoomWidth >= 6 && g.maxRoomLength >= 6)
            plan.BuildFrontAndBack(g, hall, passage, stairLength);
        else if (sixRooms && g.maxHouseWidth >= stairWidth + 14 && g.maxHouseLength >= 14 && Random.value < 0.74f)
            plan.BuildCourt(g, hall, stairLength);
        else if (sixRooms && g.maxHouseWidth >= stairWidth + 13 && g.maxHouseLength >= 10 + passage &&
                 (stairWidth > 0 || Coin()))
            plan.BuildFrontAndBack(g, hall, passage, stairLength);
        else
            plan.BuildSideBySide(g, hall, span, side, minLength, stairLength);
        plan.facing ??= plan.transpose ? "W" : "S";
        foreach (var room in plan.floors[0].rooms) plan.outline.UnionWith(room);
        return plan;
    }

    // The kitchen and dining room share the front of the house. A cross hall
    // or the open end of an L-shaped living room serves the rooms at the back.
    private void BuildFrontAndBack(RoomGeneration g, bool hall, int passage, int stairLength)
    {
        bool upstairs = g.numberOfFloors == 2;
        int start = upstairs ? 2 : 0;
        bool extraBedroom = g.numberOfRooms >= 7;
        bool utility = g.numberOfRooms >= 8;
        int minWidth = start + (utility ? 17 : extraBedroom ? 16 : 13);
        width = Random.Range(minWidth, Mathf.Min(g.maxHouseWidth, minWidth + (extraBedroom ? 1 : 2)) + 1);
        int frontEnd = width - (utility ? 3 : 0);
        int backEnd = width - (extraBedroom ? 4 : 0);
        int depth = hall ? Random.Range(5, 7) : 5;
        int back = depth + passage;
        int length = Random.Range(back + 4, Mathf.Min(g.maxHouseLength, back + 5) + 1);
        mirror = Coin();
        transpose = !upstairs && width <= g.maxHouseLength && length <= g.maxHouseWidth && Coin();
        int stairStart = upstairs ? Random.Range(Mathf.Max(0, back - stairLength + 1),
            Mathf.Min(depth, length - stairLength + 1)) : 0;
        int first = start + (hall ? Random.Range(5, Mathf.Min(6, frontEnd - start - 8) + 1) : 5);
        int last = frontEnd - Mathf.Min(6, frontEnd - first - 4);
        int bath = start + (backEnd - start - 3) / 2;
        int steps = Random.Range(g.minComplexity, g.maxComplexity + 1) - 1;
        int bathEnd = upstairs ? length : steps > 0 ? back + 3 : length;
        int kitchenStart = steps > 1 && depth > 5 ? 1 : 0;
        int bedEnd = steps > 2 && length > back + 4 ? length - 1 : length;
        // The top door must still meet the loft when its rear wall is recessed.
        if (upstairs) stairStart = Mathf.Min(stairStart, bedEnd - stairLength);
        entry = Tile(first - 1, 0);

        for (int level = 0; level < g.numberOfFloors; level++)
        {
            bool upper = level == 1;
            var floor = new FloorPlan();
            floors.Add(floor);
            Tiles Rect(string name, int x1, int y1, int x2, int y2)
            {
                var room = floor.Add(name);
                for (int y = y1; y < y2; y++)
                    for (int x = x1; x < x2; x++) room.Add(Tile(x, y));
                return room;
            }
            // Preserve plumbing and the stair opening even when redistributing the upper floor.
            if (upper && !g.identicalFloors) first = hall ? last - 3 : start + 4;
            var lounge = Rect(!upper ? "Living Room" : !hall ? "Family Room" : Coin() ? "Bedroom" : "Study",
                              start, 0, first, depth);
            var center = Rect(upper ? "Laundry" : "Dining Room", first, 0, last, depth);
            var end = Rect(upper ? "Bedroom" : "Kitchen", last, kitchenStart, frontEnd, depth);
            var route = hall ? floor.Add("Hallway") : lounge;
            for (int y = depth; y < back; y++)
                for (int x = start; x < width; x++) route.Add(Tile(x, y));
            var far = Rect(upper ? "Loft" : upstairs && Coin() ? "Study" : "Bedroom",
                           start, back, bath, bedEnd);
            var wc = Rect("Bathroom", bath, back, bath + 3, bathEnd);
            var bed = Rect(upper || !upstairs ? "Master Bedroom" : "Bedroom", bath + 3, back, backEnd, length);
            if (extraBedroom)
                Open(floor, route, Rect(upper ? "Study" : "Bedroom", backEnd, back, width, length));
            if (utility)
                Open(floor, route, Rect(upper ? "Bathroom" : "Laundry", frontEnd, 0, width, depth));
            if (hall) Open(floor, route, lounge);
            Open(floor, route, far);
            Open(floor, route, wc);
            Open(floor, route, bed);
            Open(floor, route, center, wide: !upper && !hall);
            if (upper || Coin()) Open(floor, route, end);
            if (!upper)
            {
                Open(floor, center, end, wide: true);
                if (hall && Coin()) Open(floor, lounge, center);
            }
            if (upstairs) AddStairs(floor, level, stairStart, stairLength);
        }
    }

    private void BuildSideBySide(RoomGeneration g, bool hall, int span, int side, int minLength, int stairLength)
    {
        bool upstairs = g.numberOfFloors == 2;
        int stairWidth = upstairs ? 2 : 0;
        int maxLength = upstairs ? Mathf.Min(minLength + 1, stairLength + 6) : minLength + 2;
        if (!hall && span == 3) maxLength = Mathf.Min(maxLength, 13);
        int length = Random.Range(minLength, Mathf.Min(g.maxHouseLength, maxLength) + 1);
        int spare = g.maxHouseWidth - span - 2 * side - stairWidth;
        // Leave enough width for a dining group and a counter beside the door swing.
        int extra = Mathf.Min(spare, g.maxRoomWidth - side, hall ? 2 : 1);
        int publicWidth = side + Random.Range(hall ? Mathf.Min(1, extra) : 0, extra + 1);
        int privateWidth = side + Random.Range(0, Mathf.Min(spare - publicWidth + side, g.maxRoomWidth-side, 1) + 1);
        int left = stairWidth + publicWidth;
        int right = left + span;
        width = right + privateWidth;
        mirror = Coin();
        transpose = !upstairs && width <= g.maxHouseLength && length <= g.maxHouseWidth && Coin();
        // Both landings need to meet the outermost public rooms, each at least four tiles deep.
        int stairStart = upstairs ? Mathf.Clamp((length - stairLength) / 2, length - stairLength - 3, 3) : 0;

        int sideRooms = g.numberOfRooms - (hall ? 0 : 1);
        int publicCount = sideRooms / 2;
        int privateCount = sideRooms - publicCount;
        // A compact four-room plan without a hall has a living space, kitchen, bath and bedroom.
        var social = new List<string>();
        if (hall) social.Add("Living Room");
        if (publicCount > social.Count + 1) social.Add("Dining Room");
        social.Add("Kitchen");
        // Keep cooking and eating adjacent. On a repeated upper floor the
        // room at the far end must be deep enough for the loft landing.
        if (publicCount > social.Count) social.Insert(hall ? 1 : 0, "Laundry");
        if (!hall && (!upstairs || !social.Contains("Laundry")) && Coin()) social.Reverse();

        var quiet = new List<string> { "Bathroom", upstairs ? "Bedroom" : "Master Bedroom" };
        if (privateCount >= 3) quiet.Insert(0, upstairs && privateCount == 3 && Coin() ? "Study" : "Bedroom");
        if (privateCount >= 4) quiet.Insert(1, upstairs && !social.Contains("Laundry") ? "Laundry" : "Study");
        if (Coin()) quiet.Reverse();

        int[] a = Divide(social, length);
        int[] b = Divide(quiet, length);
        // Step back portions of the facade at actual partition lines. Both floors use
        // this same boundary, even if their internal walls differ.
        int[] west = new int[length], east = new int[length];
        int steps = Random.Range(g.minComplexity, g.maxComplexity + 1) - 1;
        for (int y = 0; y < length; y++)
        {
            west[y] = stairWidth;
            east[y] = width;
            if (steps > 0 && quiet[b[y]] == "Bathroom") east[y] -= privateWidth - 3;
            if (steps > 1 && !upstairs && a[y] == social.Count - 1) west[y] += publicWidth - 4;
            if (steps > 2 && b[y] == 0 && privateWidth > 4 && quiet[0] != "Bathroom") east[y]--;
        }

        // Sometimes the living room wraps across the entry, leaving a short hall
        // to the sleeping wing. Keep the first private doorway on the remaining hall.
        int foyer = hall && Coin() ? Mathf.Min(3, b.Count(i => i == 0) - 1) : 0;
        bool enterHall = hall && (foyer > 0 || Coin());
        for (int level = 0; level < g.numberOfFloors; level++)
        {
            if (level == 1)
            {
                // Keep the plumbing and exterior aligned. Redistribute only entire rooms.
                social = new List<string> { "Loft" };
                if (publicCount >= 2) social.Insert(0, "Bedroom");
                if (publicCount >= 3) social.Insert(1, "Laundry");
                if (publicCount >= 4) social.Insert(1, "Study");
                quiet = quiet.Select(t => t == "Study" ? "Bedroom" : t == "Laundry" ? "Study" : t).ToList();
                quiet[quiet.LastIndexOf("Bedroom")] = "Master Bedroom";
                if (!g.identicalFloors)
                {
                    if (g.roomAmountsDifferPerFloor && social.Count == 1)
                        social.Insert(0, "Bedroom");
                    else if (g.roomAmountsDifferPerFloor && length >= 11 && social.Count == 2)
                        social.Insert(1, "Laundry");
                    a = Divide(social, length);
                    foyer = 0;
                }
            }

            var floor = new FloorPlan();
            floors.Add(floor);
            var shared = floor.Add(hall ? "Hallway" : level == 0 ? "Living Room" : "Family Room");
            var publicRooms = social.Select(floor.Add).ToArray();
            var privateRooms = quiet.Select(floor.Add).ToArray();
            for (int y = 0; y < length; y++)
            {
                for (int x = west[y]; x < left; x++) publicRooms[a[y]].Add(Tile(x, y));
                for (int x = left; x < right; x++) (y < foyer ? publicRooms[0] : shared).Add(Tile(x, y));
                for (int x = right; x < east[y]; x++) privateRooms[b[y]].Add(Tile(x, y));
            }

            // Private rooms have a single door off the shared space. Connect cooking
            // and eating directly, leaving a wider cased opening when both rooms fit it.
            foreach (var room in privateRooms) Open(floor, shared, room);
            for (int i = 0; i < publicRooms.Length; i++)
            {
                bool kitchen = social[i] == "Kitchen";
                bool dining = social[i] == "Dining Room";
                if (!kitchen || !social.Contains("Dining Room") || (!hall && Coin()))
                    Open(floor, shared, publicRooms[i], wide: !hall && dining);
                if (i == 0 || level > 0) continue;
                bool foodPair = (kitchen && social[i - 1] == "Dining Room") ||
                                (dining && social[i - 1] == "Kitchen");
                if (foodPair || (social[i - 1] == "Living Room" && Coin()))
                    Open(floor, publicRooms[i - 1], publicRooms[i], wide: foodPair && publicWidth > 4);
            }

            if (upstairs) AddStairs(floor, level, stairStart, stairLength);
            if (level == 0) entry = Tile(hall && !enterHall ? left - 1 : left + (hall ? span / 2 : 0), 0);
        }
    }

    private void AddStairs(FloorPlan floor, int level, int start, int length)
    {
        floor.stairs = floor.Add("Stairwell");
        for (int y = start; y < start + length; y++)
            for (int x = 0; x < 2; x++) floor.stairs.Add(Tile(x, y));
        int top = start + length - 1;
        stairTop = new Vector2Int(floor.stairs.Min(t => t.x), top);
        // The ramp is only walkable from its end landings, never from mid-flight.
        int landing = level == 0 ? start : top;
        floor.doors.Add(RoomGeneration.GetEdgeKey(Tile(1, landing), Tile(2, landing)));
    }

    // Allocate whole strips. Bathrooms and utility rooms stay compact. Remaining
    // depth goes to habitable rooms, with a preference for the living space.
    private static int[] Divide(List<string> uses, int length)
    {
        var sizes = uses.Select(t => t is "Bathroom" or "Laundry" ? 3 : 4).ToArray();
        for (int remaining = length - sizes.Sum(); remaining > 0; remaining--)
        {
            int best = 0;
            float bestScore = float.MinValue;
            for (int i = 0; i < sizes.Length; i++)
            {
                float weight = uses[i] switch
                {
                    "Bathroom" or "Laundry" => 0,
                    "Living Room" or "Master Bedroom" => 6,
                    "Kitchen" or "Bedroom" => 5,
                    _ => 4
                };
                float score = weight - sizes[i] + Random.value * 2.5f;
                if (score > bestScore) { best = i; bestScore = score; }
            }
            sizes[best]++;
        }
        return sizes.SelectMany((size, id) => Enumerable.Repeat(id, size)).ToArray();
    }

    private static void Open(FloorPlan floor, Tiles a, Tiles b, bool wide = false)
    {
        var edges = new List<(Vector2Int x, Vector2Int y)>();
        foreach (var t in a)
        foreach (var dir in Directions)
            if (b.Contains(t + dir)) edges.Add((t, t + dir));
        if (edges.Count == 0) throw new System.InvalidOperationException("Residential rooms do not share a wall.");
        // Align the bath door with the aisle between the tub and vanity. For a
        // wide opening keep both tiles on the same straight run of wall.
        int count = wide && edges.Count >= 4 ? 2 : 1;
        int start = floor.types[b] == "Bathroom" ? edges.Count / 2 : Random.Range(0, edges.Count - count + 1);
        if (count > 1 && ((edges[start].x - edges[start + 1].x).sqrMagnitude != 1 ||
            edges[start].y - edges[start].x != edges[start + 1].y - edges[start + 1].x)) count = 1;
        for (int j = start; j < start + count; j++)
            floor.doors.Add(RoomGeneration.GetEdgeKey(edges[j].x, edges[j].y));
    }

    private static readonly Vector2Int[] Directions =
        { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };
}
