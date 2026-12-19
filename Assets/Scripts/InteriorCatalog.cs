using UnityEngine;

// Serialized with the generator so a saved layout also has its prefab references in a player build.
// All the models stay in their original packs. No copies under Resources are needed.
[System.Serializable]
public sealed class InteriorCatalog
{
    public GameObject loveseat, armchair, accentChair, sideboard, bookcase, narrowDresser;
    public GameObject desk, deskChair, monitor, keyboard, mouse, phone, speaker, router;
    public GameObject cabinet, washer, toilet, sink, brush, roll;
    public GameObject stool, plates, bowl, plate, mug, dishRack, toaster, fruit;
    public GameObject skateboard, scooter, drawer, towel, container, bottle;
    public GameObject[] pictures;

    [HideInInspector] public bool initialized;

    public void LoadDefaults()
    {
        desk = Resources.Load<GameObject>("Interior Prefabs/Long Table");
        cabinet = Resources.Load<GameObject>("Interior Prefabs/Cabinets");
        toilet = Resources.Load<GameObject>("Interior Prefabs/Toilet");
        sink = Resources.Load<GameObject>("Interior Prefabs/Sink");
#if UNITY_EDITOR
        const string interior = "Assets/Prefabs For Decor/Interior Designs/";
        const string nextGen = interior + "NextGen Furniture Pack/Prefabs/";
        const string wood = interior + "Classic Wood - Bookcase, Bed, Nightstand, shelves/Prefabs/";
        const string lowPoly = "Assets/Low Poly Bedroom Asset Pack/Kyle Fuji/Prefabs/";
        const string devices = interior + "Сomputer devices/Prefabs/";
        const string bathroom = interior + "Bathroom_Set/";
        const string kitchen = interior + "Kitchen_Set/";
        const string props = kitchen + "kitchen props/";
        const string sports = interior + "Bike, Scooter, Skateboard/Prefabs/";

        GameObject Load(string path)
        {
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) Debug.LogWarning($"Missing interior model at {path}");
            return asset;
        }

        GameObject Part(GameObject prefab, string name)
        {
            if (prefab == null) return null;
            foreach (Transform t in prefab.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
            Debug.LogWarning($"Missing {name} in {prefab.name}");
            return null;
        }

        loveseat = Load(nextGen + "sofa_1.prefab");
        armchair = Load(nextGen + "chair_5.prefab");
        accentChair = Load(nextGen + "chair_3.prefab");
        sideboard = Load(nextGen + "commode_2.prefab");
        bookcase = Load(wood + "bookcase_2.prefab");
        narrowDresser = Load(lowPoly + "dresser_1.prefab");
        deskChair = Load(nextGen + "chair_1.prefab");
        monitor = Load(devices + "Monitor.prefab");
        keyboard = Load(devices + "Keyboard.prefab");
        mouse = Load(devices + "Mouse.prefab");
        phone = Load(devices + "Phone.prefab");
        speaker = Load(devices + "Speakers.prefab");
        router = Load(devices + "Router.prefab");
        washer = Load(bathroom + "Prefab/Bathroom_props_set/Washing_Machine.prefab");
        brush = Load(bathroom + "BathroomPack/Prefabs/ToiletBrush.prefab");
        roll = Load(bathroom + "BathroomPack/Prefabs/ToiletRoll.prefab");
        stool = Load(props + "models/stool.fbx");
        plates = Load(props + "prefabs/plate-stack-small.prefab");
        bowl = Load(props + "models/bowl.fbx");
        plate = Load(props + "models/plate.fbx");
        mug = Load(props + "models/mug.fbx");
        dishRack = Load(props + "prefabs/dish-rack-full.prefab");
        toaster = Load(props + "models/toaster.fbx");
        fruit = Load(interior + "Food Props/Watermelon.fbx");
        skateboard = Load(sports + "Skateboard.prefab");
        scooter = Load(sports + "Scooter.prefab");
        drawer = Load(lowPoly + "small_drawer.prefab");
        pictures = new GameObject[6];
        for (int i = 0; i < pictures.Length; i++)
            pictures[i] = Load(interior + $"Frames with pictures/Prefabs/Paint_{i + 1:00}.prefab");
        const string sets = kitchen + "Prefab/Kitchen_Dining_Set/";
        towel = Part(Load(sets + "Dining_Table_Set.prefab"), "Cloth");
        var containers = Load(sets + "Kitchen_Set_props.prefab");
        container = Part(containers, "box02");
        bottle = Part(containers, "water_can");
#endif
        initialized = true;
    }
}
