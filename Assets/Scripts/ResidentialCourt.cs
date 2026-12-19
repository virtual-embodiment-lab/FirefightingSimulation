using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Tiles = System.Collections.Generic.HashSet<UnityEngine.Vector2Int>;

internal sealed partial class ResidentialPlan
{
    // A common room branches out to the facade between the corner rooms.
    // The four possible branches (1,3,5,7) can instead hold a hall or a
    // full room. Omitting a corner makes a recessed entrance or side court.
    //
    //     6 7 8     An upstairs stair arrives in 6. The bottom landing is
    //     3 4 5     beside 3. Keep both of those places in the common area.
    //     0 1 2
    private static readonly int[] Arms = { 1, 3, 5, 7 };
    private static readonly int[] Corners = { 0, 2, 6, 8 };

    private static bool Beside(int a, int b) =>
        Mathf.Abs(a % 3 - b % 3) + Mathf.Abs(a / 3 - b / 3) == 1;

    private static int Pick(IEnumerable<int> choices)
    {
        var values = choices.ToArray();
        return values[Random.Range(0, values.Length)];
    }

    private void BuildCourt(RoomGeneration g, bool hall, int stairLength)
    {
        bool upper = g.numberOfFloors == 2;
        int start = upper ? 2 : 0;
        int front = Random.Range(4, 6);
        int left = start + (upper ? 4 : Random.Range(4, 6));
        int right = left + 4;
        int rear = front + 4;
        width = right + Random.Range(4, 6);
        int length = upper ? front + stairLength : rear + Random.Range(4, 6);
        mirror = Coin();
        transpose = !upper && width <= g.maxHouseLength && length <= g.maxHouseWidth && Coin();

        int foodArm = Pick(Arms.Where(i => !upper || i != 3));
        int foodCorner = Pick(Corners.Where(i => Beside(i, foodArm) && (!upper || i != 6)));
        int kitchen = Coin() ? foodCorner : foodArm;
        int dining = kitchen == foodCorner ? foodArm : foodCorner;
        // On two levels the kitchen serves twice the floor area. Give its bay
        // extra depth at the facade while keeping the stair-side strip fixed.
        if (upper && kitchen % 3 == 2 && right + 6 <= g.maxHouseWidth) width = right + 6;
        if (upper && kitchen < 3 && front + stairLength < g.maxHouseLength)
        {
            front++;
            rear++;
            length++;
        }
        var branches = Arms.Where(a => a != foodArm).ToList();
        int notch = -1, moved = -1;
        if (g.maxComplexity > 1 && Coin())
        {
            // Move a corner room into an unused branch. Every remaining corner
            // must still touch at least one branch, including on the upper floor.
            var options = (from c in Corners where c != foodCorner && (!upper || c != 6)
                           from a in branches where Beside(c, a) && (!upper || a != 3)
                           where Corners.All(i => i == c || branches.Any(b => b != a && Beside(i, b)))
                           select (c, a)).ToList();
            if (options.Count > 0)
            {
                (notch, moved) = options[Random.Range(0, options.Count)];
                branches.Remove(moved);
            }
        }

        // The stairs block the left exterior. Keep another exposed end
        // for a living-room window even when only two branches remain.
        int corridor = !hall ? -1 : upper && branches.Count == 2 ? 3 : Pick(branches);
        int entrance = Pick(branches.Where(i => !upper || i != 3));
        var depths = new Dictionary<int, int>();
        foreach (int arm in branches)
        {
            int reach = arm switch { 1 => front, 3 => left - start, 5 => width - right, _ => length - rear };
            depths[arm] = upper && arm == 3 ? reach : arm == corridor ? Mathf.Max(1, g.hallwayWidth) : Random.Range(1, 3);
        }
        // Keep a clear run of three tiles beside the door for a real window.
        (entry, facing) = entrance switch
        {
            1 => (Tile(left, front - depths[1]), transpose ? "W" : "S"),
            7 => (Tile(right - 1, rear + depths[7] - 1), transpose ? "E" : "N"),
            3 => (Tile(left - depths[3], front), transpose ? (mirror ? "N" : "S") : (mirror ? "E" : "W")),
            _ => (Tile(right + depths[5] - 1, rear - 1), transpose ? (mirror ? "S" : "N") : (mirror ? "W" : "E"))
        };

        // A second arrangement gives the living room its own corner and
        // places the dining space between it and the kitchen. Enter through
        // the lounge rather than arriving at the dining table.
        bool centralDining = kitchen == foodArm && Coin();
        if (centralDining)
        {
            int x = foodCorner % 3 == 0 ? left - 1 : right;
            entry = Tile(x, foodCorner < 3 ? 0 : length - 1);
            facing = foodCorner < 3 ? (transpose ? "W" : "S") : (transpose ? "E" : "N");
        }

        var outer = Corners.Where(i => i != notch).ToList();
        outer.Add(foodArm);
        if (moved >= 0) outer.Add(moved);
        var privateSlots = outer.Where(i => i != kitchen && i != dining).ToList();
        int bath = Pick(privateSlots.Where(i => !upper || i != 6));
        int bed = Pick(privateSlots.Where(i => i != bath && (!upper || i != 6)));
        bool narrowLanding = upper && corridor != 3;
        // Recess the wet room at the outside wall. Leave its inner edge
        // intact so the door still meets the shared area on both floors.
        int bathDepth = upper && Coin() ? 4 : 3;

        // Build the outline once. Unused ends of branches are outdoor space.
        var blocks = Enumerable.Range(0, 9).Select(_ => new Tiles()).ToArray();
        for (int y = 0; y < length; y++)
        for (int x = start; x < width; x++)
        {
            int id = (x < left ? 0 : x < right ? 1 : 2) + (y < front ? 0 : y < rear ? 3 : 6);
            if (id == notch) continue;
            if (id == bath && (id < 3 && y < front - bathDepth || id > 5 && y >= rear + bathDepth))
                continue;
            if (depths.TryGetValue(id, out int reach))
            {
                int offset = id switch { 1 => front - y, 3 => left - x, 5 => x - right + 1, _ => y - rear + 1 };
                if (offset > reach) continue;
            }
            // Let the rear room absorb the excess beside the lower landing.
            if (id == 3 && narrowLanding && y >= rear - 2) id = 6;
            blocks[id].Add(Tile(x, y));
        }

        for (int level = 0; level < g.numberOfFloors; level++)
        {
            bool above = level > 0;
            var floor = new FloorPlan();
            floors.Add(floor);
            var hub = floor.Add(above ? "Family Room" : centralDining ? "Dining Room" : "Living Room");
            hub.UnionWith(blocks[4]);
            var passage = hall ? floor.Add("Hallway") : hub;
            foreach (int arm in branches)
                (arm == corridor ? passage : hub).UnionWith(blocks[arm]);
            if (hall) Open(floor, hub, passage, wide: Coin());

            var rooms = new Dictionary<int, Tiles>();
            foreach (var id in outer)
            {
                string use;
                if (id == bath) use = "Bathroom";
                else if (above && id == 6) use = "Loft";
                else if (id == bed) use = upper && !above ? "Bedroom" : "Master Bedroom";
                else if (!above && id == kitchen) use = "Kitchen";
                else if (!above && id == dining) use = centralDining ? "Living Room" : "Dining Room";
                else if (above && id == foodArm) use = Coin() ? "Laundry" : "Bathroom";
                else if (above) use = "Bedroom";
                else use = Random.value < (upper ? 0.65f : 0.2f) ? "Study" : "Bedroom";
                rooms[id] = floor.Add(use);
                rooms[id].UnionWith(blocks[id]);
            }

            // Upstairs, a bath or laundry needs less space than the kitchen
            // below. Give the bedroom one strip, preserving both door contacts
            // and at least three tiles across the service room.
            if (above && !g.identicalFloors)
            {
                var utility = rooms[foodArm];
                var adjacent = rooms[foodCorner];
                var strip = utility.Where(t => Directions.Any(d => adjacent.Contains(t + d))).ToArray();
                if (strip.Length > 0 && utility.Count >= strip.Length * 4 && adjacent.Count <= strip.Length * 5)
                {
                    bool Touches(Tiles common) => utility.Any(t => Directions.Any(d => common.Contains(t + d)));
                    bool atHub = Touches(hub), atHall = Touches(passage);
                    utility.ExceptWith(strip);
                    if ((atHub && !Touches(hub)) || (atHall && !Touches(passage)))
                        utility.UnionWith(strip);
                    else
                        adjacent.UnionWith(strip);
                }
            }

            // Two entrances and a window can leave a 4 x 4 kitchen without
            // enough continuous wall for both the refrigerator and the range.
            bool kitchenDoor = Coin() && rooms[kitchen].Count > 16;
            foreach (var id in outer)
            {
                if (!above && !centralDining && id == kitchen && !kitchenDoor) continue;
                bool toHall = hall && Beside(id, corridor);
                bool toHub = Arms.Contains(id) || branches.Any(a => a != corridor && Beside(id, a));
                var access = toHall && (!toHub || Coin()) ? passage : hub;
                Open(floor, access, rooms[id], wide: !above && id == dining && Coin());
            }
            if (!above && (!centralDining || kitchenDoor))
                Open(floor, rooms[dining], rooms[kitchen], wide: Coin() && rooms[kitchen].Count > 16);
            if (upper) AddStairs(floor, level, front, stairLength);
        }
    }
}
