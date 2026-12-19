using System.Collections.Generic;
using UnityEngine;
using System.Linq;
using Normal.Realtime;
using Piece = InteriorLayout.Piece;
using Kind = InteriorLayout.Kind;
using Fuel = InteriorLayout.Fuel;

public class RoomDecoration : MonoBehaviour
{
    #region Decor Settings
    [Header("Decoration Settings")]
    [Range(0f, 1f)]
    public float clutterAmount = 0.8f;
    public HazardTagging hazardTagging;

    [Header("Floor Materials")]
    public Material tileMaterial;
    public Material woodMaterial;
    public Material carpetMaterial;
    public Material concreteMaterial;

    [Header("Additional Furniture and Clutter")]
    public InteriorCatalog extras = new();
    [Min(0)] public int maxLooseItems = 10;

    [Header("Generated Fire Scenario")]
    [Tooltip("Bake heat paths through connected rooms. Disable to use the original Hazard Tagging workflow.")]
    public bool generateFireSpread = true;
    [Tooltip("Maximum number of potential fuel targets in addition to the origin.")]
    [Range(1, 60)] public int maxFireTargets = 25;
    [Tooltip("Earliest possible secondary ignition. Each target must also receive enough heat.")]
    [Min(1)] public float firstSpreadSeconds = 15;
    [Tooltip("Stop evaluating new ignitions after this many seconds. Existing fires keep burning.")]
    [Min(1)] public float lastSpreadSeconds = 600;

    [Header("Prefabs for Decor")]
    [Tooltip("Right-click this component and view options to restore all prefabs to their defaults in Resources.")]
    public GameObject bedPrefab;
    public GameObject nightstandPrefab;
    public GameObject sinkAndToiletPrefab;
    public GameObject tubPrefab;
    public GameObject couchPrefab;
    public GameObject tvPrefab;
    public GameObject tablePrefab;
    public GameObject ovenPrefab;
    public GameObject fridgePrefab;
    public GameObject counterPrefab;
    public GameObject diningTablePrefab;
    public GameObject chairPrefab;
    public GameObject sideTablePrefab;
    public GameObject shelfPrefab;
    public GameObject rug1Prefab;
    public GameObject rug2Prefab;
    public GameObject rug3Prefab;
    public GameObject longDresserPrefab;
    public GameObject tallDresserPrefab;

    [Header("Lighting & Small Decor")]
    public GameObject lampPrefab;
    public GameObject smallLampPrefab;
    public GameObject wallLampPrefab;
    public GameObject vasePrefab;

    [Header("Wall Art")]
    public GameObject painting1Prefab;
    public GameObject painting2Prefab;
    public GameObject painting3Prefab;

    [HideInInspector]
    public bool defaultsLoaded = false;

    private void Reset()
    {
        LoadDefaultPrefabs();
        defaultsLoaded = true;
    }

    [ContextMenu("Restore Default Resource Prefabs")]
    private void LoadDefaultPrefabs()
    {
        extras.LoadDefaults();
        bedPrefab = Resources.Load<GameObject>("Interior Prefabs/Bed");
        nightstandPrefab = Resources.Load<GameObject>("Interior Prefabs/Nightstand");
        sinkAndToiletPrefab = Resources.Load<GameObject>("Interior Prefabs/Sink and Toilet");
        tubPrefab = Resources.Load<GameObject>("Interior Prefabs/Tub");
        couchPrefab = Resources.Load<GameObject>("Interior Prefabs/Couch");
        tvPrefab = Resources.Load<GameObject>("Interior Prefabs/TV");
        tablePrefab = Resources.Load<GameObject>("Interior Prefabs/Table");
        ovenPrefab = Resources.Load<GameObject>("Interior Prefabs/Stove");
        fridgePrefab = Resources.Load<GameObject>("Interior Prefabs/Fridge+Oven");
        counterPrefab = Resources.Load<GameObject>("Interior Prefabs/Counter");
        diningTablePrefab = Resources.Load<GameObject>("Interior Prefabs/Dining Table");
        chairPrefab = Resources.Load<GameObject>("Interior Prefabs/Chair");
        sideTablePrefab = Resources.Load<GameObject>("Interior Prefabs/Small Table");
        shelfPrefab = Resources.Load<GameObject>("Interior Prefabs/Shelf");

        lampPrefab = Resources.Load<GameObject>("Interior Prefabs/Lamp");
        smallLampPrefab = Resources.Load<GameObject>("Interior Prefabs/Small Lamp");
        wallLampPrefab = Resources.Load<GameObject>("Interior Prefabs/Wall Lamp");
        vasePrefab = Resources.Load<GameObject>("Interior Prefabs/vase");

        rug1Prefab = Resources.Load<GameObject>("Interior Prefabs/Rug1");
        rug2Prefab = Resources.Load<GameObject>("Interior Prefabs/Rug2");
        rug3Prefab = Resources.Load<GameObject>("Interior Prefabs/Rug3");

        longDresserPrefab = Resources.Load<GameObject>("Interior Prefabs/Long Dresser");
        tallDresserPrefab = Resources.Load<GameObject>("Interior Prefabs/Tall Dresser");

        painting1Prefab = Resources.Load<GameObject>("Interior Prefabs/painting1");
        painting2Prefab = Resources.Load<GameObject>("Interior Prefabs/painting2");
        painting3Prefab = Resources.Load<GameObject>("Interior Prefabs/painting3");
    }
    #endregion

    public void DecorateRooms(List<RoomGeneration.RoomData> rooms, GameObject house)
    {
        if (house == null || rooms == null || rooms.Count == 0) return;
        var data = house.GetComponent<HouseLayoutData>();
        if (data != null)
        {
            if (data.generatedTimeline != null) DestroyImmediate(data.generatedTimeline);
            data.CaptureInterior(this);
        }
        if (hazardTagging != null && (hazardTagging.hazardRoom == house || hazardTagging.hazardRoom == null))
        {
            hazardTagging.activeHazards.Clear();
            hazardTagging.possibleHazards.Clear();
        }

        // Only remove what this pass placed. A room can also contain hand-placed clones, windows and doors.
        foreach (var room in rooms)
        {
            foreach (var item in room.Furnishings)
                if (item != null) DestroyImmediate(item);
            room.Furnishings.Clear();
        }
        // Empty decorators on the non-explorable neighbourhood houses are intentional.
        if (clutterAmount <= 0 || (!defaultsLoaded && bedPrefab == null && couchPrefab == null &&
                                  ovenPrefab == null && tablePrefab == null && hazardTagging == null)) return;
        if (!extras.initialized) extras.LoadDefaults();

        Random.State previous = Random.state;
        try
        {
            if (data != null) Random.InitState(data.seed ^ 0x37a1b);
            bool carpet = Random.value < 0.5f;
            var layouts = new List<InteriorLayout>();
            var measurements = new Dictionary<GameObject, Bounds>();
            var generator = GetComponent<RoomGeneration>();
            int looseLeft = Mathf.RoundToInt(maxLooseItems * clutterAmount);
            foreach (var room in rooms)
            {
                if (room.RoomObject == null || room.Tiles.Count == 0) continue;
                if (room.RoomType != "Stairwell") ApplyFloor(room, carpet);
                layouts.Add(PlanFurniture(room, generator != null ? generator.wallHeight : 3f, measurements, ref looseLeft));
            }

            foreach (var layout in layouts)
                foreach (var piece in layout.pieces)
                    Spawn(layout, piece);

            if (generateFireSpread)
            {
                var timeline = ProceduralFire.Build(house, layouts, this);
                if (data != null) data.generatedTimeline = timeline;
            }
            else if (hazardTagging != null)
            {
                hazardTagging.hazardRoom = house;
                hazardTagging.ProcessRoomHazards(house);
            }
        }
        finally
        {
            Random.state = previous;
        }
    }

    private bool Extra(float chance = 1f) => Random.value < chance * clutterAmount;

    // Try alternatives in memory only when a functional group did not fit.
    // The winning plan alone consumes the house's allowance of movable props.
    private InteriorLayout PlanFurniture(RoomGeneration.RoomData room, float height,
        Dictionary<GameObject, Bounds> measurements, ref int looseLeft)
    {
        InteriorLayout best = null;
        int missing = int.MaxValue, remaining = looseLeft;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var layout = new InteriorLayout(room, height, measurements);
            if (room.RoomType == "Stairwell") return layout;
            int allowance = looseLeft;
            Furnish(layout, ref allowance, attempt);
            int score = MissingEssentials(layout);
            if (score >= missing) continue;
            best = layout;
            missing = score;
            remaining = allowance;
            if (missing == 0) break;
        }
        looseLeft = remaining;
        return best;
    }

    private int MissingEssentials(InteriorLayout layout)
    {
        bool Has(GameObject prefab) => layout.pieces.Any(p => p.prefab == prefab);
        return layout.room.RoomType switch
        {
            "Kitchen" => (Has(ovenPrefab) ? 0 : 4) + (Has(fridgePrefab) ? 0 : 2) +
                         (layout.pieces.Any(p => p.fuel == Fuel.Counter) ? 0 : 1),
            "Bathroom" => (Has(sinkAndToiletPrefab) || Has(extras.toilet) && Has(extras.sink) ? 0 : 2) +
                          (Has(tubPrefab) ? 0 : 1),
            "Living Room" or "Family Room" => (Has(couchPrefab) || Has(extras.loveseat) ? 0 : 2) +
                                               (Has(tvPrefab) ? 0 : 1),
            "Dining Room" => (Has(diningTablePrefab) || Has(extras.desk) ? 0 : 4) +
                             Mathf.Max(0, 4 - layout.pieces.Count(p => p.prefab == chairPrefab)),
            "Master Bedroom" or "Bedroom" => Has(bedPrefab) ? 0 : 1,
            _ => 0
        };
    }

    private void Furnish(InteriorLayout layout, ref int looseLeft, int attempt)
    {
        switch (layout.room.RoomType)
        {
            case "Master Bedroom":
            case "Bedroom": Bedroom(layout); break;
            case "Kitchen": Kitchen(layout, attempt); break;
            case "Family Room":
            case "Living Room": LivingRoom(layout); break;
            case "Study":
                Desk(layout);
                layout.Wall(extras.bookcase, yaw: 90);
                if (Extra()) layout.Wall(extras.accentChair);
                if (Extra()) layout.Wall(lampPrefab, Fuel.Electrical);
                break;
            case "Loft":
                var seat = layout.Wall(extras.loveseat) ?? layout.Wall(extras.armchair);
                var endTable = layout.Wall(sideTablePrefab, near: seat);
                layout.On(endTable, smallLampPrefab, scale: 0.45f, fuel: Fuel.Electrical);
                layout.Wall(extras.bookcase, yaw: 90);
                if (Extra()) Desk(layout);
                layout.Center(rug2Prefab, Fuel.None, Kind.Rug);
                break;
            case "Laundry":
                var washer = layout.Wall(extras.washer, Fuel.Electrical, 0.85f, yaw: 180);
                layout.On(washer, extras.towel, fuel: Fuel.Clutter);
                layout.Wall(extras.cabinet);
                var storage = layout.Wall(extras.narrowDresser);
                layout.On(storage, extras.container, fuel: Fuel.Clutter);
                break;
            case "Dining Room": DiningRoom(layout, attempt); break;
            case "Bathroom": Bathroom(layout); break;
            case "Closet":
                layout.Wall(extras.narrowDresser);
                if (Extra()) layout.Wall(extras.drawer, Fuel.Clutter);
                return;
            case "Hallway":
                var entry = layout.Wall(sideTablePrefab);
                layout.On(entry, extras.phone, 0.25f);
                if (Extra()) layout.On(entry, smallLampPrefab, -0.15f, scale: 0.4f, fuel: Fuel.Electrical);
                if (Extra(0.35f)) layout.Wall(extras.scooter, Fuel.None, yaw: 90);
                if (Extra()) layout.Wall(wallLampPrefab, Fuel.Electrical, 0.6f, mountHeight: 1.7f);
                break;
            default:
                Desk(layout);
                layout.Wall(shelfPrefab);
                break;
        }

        // Larger rooms get a second use, e.g. a study area or a reading corner.
        if (layout.tiles.Count >= 16 && layout.room.RoomType is "Living Room" or "Family Room" or "Bedroom" or "Master Bedroom")
        {
            if (Extra(layout.tiles.Count >= 32 ? 0.85f : 0.35f)) Desk(layout);
            if (Extra(0.65f)) layout.Wall(extras.bookcase, yaw: 90);
            if (Extra(0.8f)) layout.Wall(extras.accentChair);
        }

        int frames = Mathf.Min(3, Mathf.CeilToInt(layout.tiles.Count / 20f * clutterAmount));
        var art = new List<GameObject> { painting1Prefab, painting2Prefab, painting3Prefab };
        if (extras.pictures != null) art.AddRange(extras.pictures);
        for (int i = 0; i < frames && Extra(); i++)
        {
            int pick = Random.Range(0, art.Count);
            bool square = extras.pictures != null && extras.pictures.Contains(art[pick]);
            layout.Wall(art[pick], Fuel.None, square ? 1.5f : 1, mountHeight: square ? 1.32f : 1.15f);
            art[pick] = art[art.Count - 1];
            art.RemoveAt(art.Count - 1);
        }

        AddFloorClutter(layout, ref looseLeft);
    }

    private void Bedroom(InteriorLayout layout)
    {
        var bed = layout.Wall(bedPrefab) ?? layout.Wall(bedPrefab, scale: 0.85f);
        if (bed != null)
        {
            foreach (int side in new[] { -1, 1 })
            {
                var stand = layout.At(nightstandPrefab, bed.Offset(side * (bed.Width / 2 + 0.32f),
                    0.32f - bed.Depth / 2), bed.forward);
                if (stand == null) continue;
                if (side < 0) layout.On(stand, smallLampPrefab, scale: 0.45f, fuel: Fuel.Electrical);
                else layout.On(stand, extras.phone, yaw: 12f);
                if (!Extra()) break;
            }
        }
        var dresser = layout.Wall(Random.value < 0.5f ? tallDresserPrefab : longDresserPrefab)
                      ?? layout.Wall(extras.narrowDresser);
        if (Extra()) layout.On(dresser, extras.towel, scale: 0.9f, fuel: Fuel.Clutter);
        if (Extra()) layout.Wall(lampPrefab, Fuel.Electrical, 0.8f);
        if (Extra()) layout.Wall(extras.sideboard);
        layout.Center(Random.value < 0.5f ? rug1Prefab : rug2Prefab, Fuel.None, Kind.Rug);
    }

    private void Desk(InteriorLayout layout)
    {
        var desk = layout.Wall(extras.desk);
        if (desk == null) return;
        layout.At(extras.deskChair, desk.Offset(0, desk.Depth / 2 + 0.34f), -desk.forward);
        layout.On(desk, extras.monitor, 0, -0.26f, fuel: Fuel.Electrical);
        layout.On(desk, extras.keyboard, 0, 0.12f);
        layout.On(desk, extras.mouse, 0.22f, 0.15f);
        if (Extra()) layout.On(desk, extras.mug, -0.34f, 0.22f, yaw: 23f);
        if (Extra()) layout.On(desk, extras.speaker, -0.34f, -0.24f);
        if (Extra()) layout.On(desk, extras.speaker, 0.34f, -0.24f);
    }

    private void LivingRoom(InteriorLayout layout)
    {
        var stand = layout.Wall(longDresserPrefab, faceSeating: true) ?? layout.Wall(shelfPrefab, faceSeating: true);
        layout.On(stand, tvPrefab, scale: 0.98f, fuel: Fuel.Electrical);
        if (Extra()) layout.On(stand, extras.router, -0.42f);
        if (Extra()) layout.On(stand, extras.speaker, 0.42f);

        Piece sofa = null;
        if (stand != null)
        {
            foreach (float distance in new[] { 3.1f, 2.65f, 2.25f })
            {
                sofa = layout.At(couchPrefab, stand.Offset(0, distance), -stand.forward)
                       ?? layout.At(extras.loveseat, stand.Offset(0, distance), -stand.forward);
                if (sofa != null) break;
            }
        }
        sofa ??= layout.Wall(couchPrefab) ?? layout.Wall(extras.loveseat)
                 ?? layout.Center(extras.loveseat, Fuel.Furniture);
        if (sofa != null)
        {
            var coffee = layout.At(tablePrefab, sofa.Offset(0, 1.25f), sofa.forward);
            if (Extra()) layout.On(coffee, extras.bowl, -0.18f, 0.16f);
            if (Extra()) layout.On(coffee, extras.mug, 0.23f, 0.18f, yaw: 14);
            if (Extra()) layout.On(coffee, extras.phone, 0, -0.26f, yaw: -21);
            if (Extra()) layout.At(sideTablePrefab, sofa.Offset(sofa.Width / 2 + 0.37f, 0), sofa.forward);
        }
        if (Extra())
        {
            Piece chair = null;
            if (sofa != null)
                chair = layout.At(extras.armchair, sofa.Offset(-sofa.Width / 2 - 0.6f, 1.25f), sofa.Right);
            if (chair == null) layout.Wall(extras.armchair, near: sofa);
        }
        if (Extra()) layout.Wall(shelfPrefab);
        if (Extra()) layout.Wall(lampPrefab, Fuel.Electrical);
        if (sofa == null || layout.At(rug2Prefab, sofa.Offset(0, 1.25f), sofa.forward, Fuel.None, kind: Kind.Rug) == null)
            layout.Center(rug2Prefab, Fuel.None, Kind.Rug);
    }

    private void Kitchen(InteriorLayout layout, int attempt)
    {
        bool fridgeFirst = attempt % 2 == 1;
        if (fridgeFirst) layout.Wall(fridgePrefab, Fuel.Electrical, 0.8f);
        var range = layout.Wall(ovenPrefab, Fuel.Range) ?? layout.Wall(ovenPrefab, Fuel.Range, 0.85f);
        if (!fridgeFirst) layout.Wall(fridgePrefab, Fuel.Electrical, 0.8f);
        // Low worktops can sit under a window. Keep the range and tall units clear.
        var prep = layout.Wall(counterPrefab, Fuel.Counter, near: range)
                   ?? layout.Wall(counterPrefab, Fuel.Counter, 0.84f, near: range)
                   ?? layout.Wall(extras.desk, Fuel.Counter, near: range)
                   ?? layout.Wall(extras.desk, Fuel.Counter, 0.85f, near: range)
                   ?? layout.Center(extras.desk, Fuel.Counter, scale: 0.85f);
        layout.On(prep, extras.toaster, -0.31f, -0.17f, fuel: Fuel.Electrical);
        layout.On(prep, extras.container, 0, 0.16f, 1.5f, Fuel.Clutter, -12);
        if (Extra()) layout.On(prep, extras.towel, 0.3f, 0.1f, fuel: Fuel.Clutter);
        if (Extra()) layout.On(prep, extras.mug, -0.24f, 0.24f);
        if (Extra()) layout.On(prep, extras.bottle, 0.23f, -0.26f);

        int runs = Mathf.Min(3, Mathf.CeilToInt(layout.tiles.Count / 16f * clutterAmount));
        for (int i = 0; i < runs; i++)
        {
            var counter = layout.Wall(counterPrefab, Fuel.Counter, near: prep);
            if (counter == null) break;
            layout.On(counter, i == 0 ? extras.dishRack : extras.plates, -0.24f, -0.12f);
            if (Extra()) layout.On(counter, extras.bowl, 0.07f, 0.17f);
            if (Extra()) layout.On(counter, extras.mug, 0.32f, 0, yaw: 36);
            if (Extra()) layout.At(extras.stool, counter.Offset(0.65f, counter.Depth / 2 + 0.3f), -counter.forward);
        }
        if (Extra()) layout.Wall(extras.cabinet);
        if (Extra() && layout.tiles.Count >= 42)
        {
            var island = layout.Center(counterPrefab, Fuel.Counter);
            if (island == null) return;
            for (int i = -1; i <= 1; i++)
            {
                layout.At(extras.stool, island.Offset(i * 0.8f, island.Depth / 2 + 0.32f), -island.forward);
                layout.On(island, extras.plate, 0.28f * i, 0.22f);
                layout.On(island, extras.mug, 0.28f * i + 0.09f, 0.12f);
            }
            layout.On(island, extras.bowl, -0.21f, -0.22f);
            layout.On(island, extras.towel, 0.14f, -0.2f, fuel: Fuel.Clutter, yaw: 12);
        }
        else if (layout.tiles.Count >= 20 && Extra(0.45f)) TableAndChairs(layout, extras.desk, 2);
    }

    private void DiningRoom(InteriorLayout layout, int attempt)
    {
        bool turn = attempt % 2 == 1;
        if (attempt % 4 >= 2 || !TableAndChairs(layout, diningTablePrefab, 6, turn))
            TableAndChairs(layout, extras.desk, 4, turn);
        var buffet = layout.Wall(shelfPrefab) ?? layout.Wall(extras.sideboard);
        layout.On(buffet, extras.plates, -0.22f);
        if (Extra()) layout.On(buffet, extras.bowl, 0.09f);
        if (Extra()) layout.On(buffet, extras.bottle, 0.32f);
        if (Extra()) layout.Wall(extras.cabinet);
    }

    private bool TableAndChairs(InteriorLayout layout, GameObject prefab, int seats, bool turn = false)
    {
        var table = layout.Center(prefab, Fuel.Furniture, turn: turn);
        if (table == null) return false;
        foreach (int side in new[] { -1, 1 })
        {
            for (int i = 0; i < seats / 2; i++)
            {
                float slot = (i + 0.5f) / (seats / 2) - 0.5f;
                float pull = Extra(0.3f) ? 0.56f : 0.3f;
                if (layout.At(chairPrefab, table.Offset(slot * table.Width, side * (table.Depth / 2 + pull)),
                              -side * table.forward) == null && pull > 0.3f)
                    layout.At(chairPrefab, table.Offset(slot * table.Width, side * (table.Depth / 2 + 0.3f)),
                              -side * table.forward);
                if (!Extra(0.85f)) continue;
                var plate = layout.On(table, extras.plate, slot, side * 0.27f);
                if (Extra(0.4f)) layout.On(plate, extras.fruit, scale: 0.3f);
                layout.On(table, extras.mug, slot + 0.09f, side * 0.09f, yaw: side * 38);
            }
        }
        return true;
    }

    private void Bathroom(InteriorLayout layout)
    {
        var vanity = layout.Wall(sinkAndToiletPrefab, Fuel.None) ?? layout.Wall(sinkAndToiletPrefab, Fuel.None, 0.88f);
        if (vanity == null)
        {
            layout.Wall(extras.toilet, Fuel.None);
            layout.Wall(extras.sink, Fuel.None, 0.72f);
        }
        if (layout.Wall(tubPrefab, Fuel.None) == null) layout.Wall(tubPrefab, Fuel.None, 0.88f);
        if (Extra()) layout.Wall(extras.brush, Fuel.None, 0.28f, near: vanity);
        var laundry = layout.Wall(extras.washer, Fuel.Electrical, 0.85f, yaw: 180) ?? layout.Wall(extras.narrowDresser);
        layout.On(laundry, extras.towel, 0, 0, 1, Fuel.Clutter);
        if (Extra()) layout.On(laundry, extras.roll, 0, -0.32f, 0.45f);
        layout.Center(rug3Prefab, Fuel.None, Kind.Rug);
    }

    private void AddFloorClutter(InteriorLayout layout, ref int looseLeft)
    {
        bool hall = layout.room.RoomType == "Hallway";
        bool kitchen = layout.room.RoomType is "Kitchen" or "Dining Room";
        if (Extra(0.45f) && layout.tiles.Count >= 8)
        {
            var bin = layout.Wall(extras.drawer, Fuel.Clutter, 1.32f);
            if (bin != null && !kitchen) layout.On(bin, extras.towel, scale: 1.1f, fuel: Fuel.Clutter);
        }
        int count = Mathf.Min(looseLeft, layout.tiles.Count >= 22 || hall ? 2 : 1);
        if (count == 0 || !Extra()) return;
        var options = kitchen ? new[] { extras.stool, extras.container, extras.bottle }
                    : hall || layout.room.RoomType == "Living Room" ? new[] { extras.skateboard, extras.drawer, extras.stool }
                    : new[] { extras.drawer, extras.container, extras.towel };
        // Favour the traffic just inside an entrance, without occupying the threshold itself.
        int first = Random.Range(0, options.Length);
        var spots = layout.tiles.OrderBy(t => layout.room.DoorTiles.Any(d => (t - d).sqrMagnitude <= 4) ? 0 : 1);
        for (int i = 0; i < count; i++)
        {
            GameObject item = options[(first + i) % options.Length];
            if (item == null) continue;
            float scale = item == extras.container ? 1.65f : 1;
            float angle = Random.Range(-35f, 35f);
            foreach (var tile in spots)
            {
                if (layout.At(item, layout.Point(tile), Vector3.forward, Fuel.None, scale, Kind.Loose, angle) == null)
                    continue;
                looseLeft--;
                break;
            }
        }
    }

    private void ApplyFloor(RoomGeneration.RoomData room, bool carpet)
    {
        var floor = room.RoomObject.transform.Find("Floors");
        if (floor == null || !floor.TryGetComponent(out MeshRenderer renderer)) return;
        var material = room.RoomType is "Kitchen" or "Bathroom"
            ? (Random.value > 0.5f ? tileMaterial : woodMaterial)
            : (carpet ? carpetMaterial : woodMaterial);
        if (material != null) renderer.sharedMaterial = material;
    }

    private static void Spawn(InteriorLayout layout, Piece piece)
    {
        var parent = layout.room.RoomObject.transform;
        var go = Instantiate(piece.prefab, parent);
        layout.room.Furnishings.Add(go);
        piece.instance = go;
        go.transform.localScale = piece.scale;
        go.transform.rotation = piece.rotation;
        go.transform.position = piece.bounds.center - go.transform.TransformVector(piece.local.center);

        // Keep authored haptic shapes. Replace imported physics (including oversized rug colliders)
        // with one fitted box for each job instead of rigidbodies on the individual model parts.
        foreach (var collider in go.GetComponentsInChildren<Collider>(true))
            if (!PlayerBlocker.IsShape(collider)) DestroyImmediate(collider);
        foreach (var renderer in go.GetComponentsInChildren<Renderer>())
        {
            renderer.gameObject.layer = LayerMask.NameToLayer("Furniture");
            if (piece.kind != Kind.Furniture)
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        // A shadowed point light consumes six shadow maps. Keep the lamp light without the
        // per-lamp shadow pass on the standalone headset.
        foreach (var light in go.GetComponentsInChildren<Light>()) light.shadows = LightShadows.None;
        go.layer = LayerMask.NameToLayer("Furniture");
        if (piece.kind == Kind.Furniture)
            PlayerBlocker.AddTo(go);
        else if (piece.kind != Kind.Rug)
        {
            var box = go.AddComponent<BoxCollider>();
            box.center = piece.local.center;
            box.size = piece.local.size;
        }

        if (piece.kind != Kind.Loose) return;
        go.layer = LayerMask.NameToLayer("Ignore Raycast");
        var body = go.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.linearDamping = 4.5f;
        body.angularDamping = 7f;
        body.constraints = RigidbodyConstraints.FreezePositionY | RigidbodyConstraints.FreezeRotationX |
                           RigidbodyConstraints.FreezeRotationZ;
        go.AddComponent<RealtimeView>();
        var sync = go.AddComponent<RealtimeTransform>();
        sync.maintainOwnershipWhileSleeping = false;
        sync.syncScale = false;
        ProceduralFire.RefreshNetworkView(go);
    }
}
