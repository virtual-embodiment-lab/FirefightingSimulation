using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Ignis;
using Normal.Realtime;
using Room = RoomGeneration.RoomData;

// In a disposable copy of the project, place this file under Assets/Editor and run
// Unity -batchmode -nographics -projectPath ... -executeMethod ResidentialSweep.Run -quit
// Writes audit.jsonl in the project root. Never saves the scene.
public static class ResidentialSweep
{
    [Serializable] class Layout
    {
        public int index, requested, seed, floors, entry = -1, targets, smokeBoxes, fronts;
        public bool hallways, identical, replay;
        public string direction, error, check, origin;
        public int[] entryTile;
        public List<string> messages = new();
        public List<Space> rooms = new();
        public List<Opening> doors = new();
        public List<Burn> fires = new(), cut = new();
        public int eligible, early, escaped = -1, afterKitchen = -1;
        public float partialFirst = -1;
    }
    [Serializable] class Space
    {
        public string type;
        public int level;
        public float height;
        public int[] tiles;
        public List<float> windows = new();
        public List<Item> items = new();
    }
    [Serializable] class Opening
    {
        public int a,b,x,y,u,v;
        public string obstruction;
    }
    [Serializable] class Item
    {
        public string name;
        public bool movable, blocker;
        public float x,z,w,d,bottom,top,rotation;
    }
    [Serializable] class Burn
    {
        public int room, from;
        public float seconds,x,z;
        public string name;
    }
    static readonly BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly MethodInfo Check = typeof(ProceduralHouseChecks).GetMethod("CheckHouse", BindingFlags.NonPublic | BindingFlags.Static);
    static readonly MethodInfo Residential = typeof(ProceduralHouseChecks).GetMethod("CheckResidential", BindingFlags.NonPublic | BindingFlags.Static);
    static string Label(GameObject item) => item.name.Replace("(Clone)", "");
    static Bounds Extent(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>().Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).ToArray();
        if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.zero);
        Bounds b = renderers[0].bounds;
        foreach (var r in renderers) b.Encapsulate(r.bounds);
        return b;
    }
    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Use batch mode in a test copy.");
        EditorSceneManager.OpenScene("Assets/Scenes/Scenarios/Base.unity");
        var g = GameObject.Find("RoomGenerator").GetComponent<RoomGeneration>();
        var decor = g.GetComponent<RoomDecoration>();
        if (Check == null) throw new InvalidOperationException("Existing CheckHouse method not found");
        using var writer = new StreamWriter("audit.jsonl");
        for (int i = 0; i < 100; i++)
        {
            var plan = new Layout { index = i+1, requested = 10007 + 7919 * i,
                floors = i < 50 ? 1 : 2, hallways = i % 2 == 0, identical = i >= 75 };
            void Capture(string message, string trace, LogType type)
            {
                if (type != LogType.Log && !plan.messages.Contains(message))
                    plan.messages.Add(message);
            }
            Application.logMessageReceived += Capture;
            try
            {
                g.numberOfFloors = plan.floors;
                g.generateHallways = plan.hallways;
                g.identicalFloors = plan.identical;
                g.currentSeed = plan.requested;
                g.GenerateAllRooms(false);
                plan.seed = g.currentSeed;
                Physics.SyncTransforms();
                Collect(plan, g);
                string signature = null;
                try
                {
                    signature = (string)Check.Invoke(null, new object[] {g, decor});
                    Residential.Invoke(null, new object[] {g});
                }
                catch (Exception e) { plan.check = e.GetBaseException().Message; }

                // Replay the accepted seed, including plans which initially needed a retry.
                if (signature != null)
                {
                    var replay = new Layout();
                    g.GenerateAllRooms(false);
                    Physics.SyncTransforms();
                    Collect(replay, g);
                    var again = (string)Check.Invoke(null, new object[] {g, decor});
                    plan.replay = g.currentSeed == plan.seed && signature == again &&
                        JsonUtility.ToJson(plan.rooms.ToArrayWrapper()) == JsonUtility.ToJson(replay.rooms.ToArrayWrapper()) &&
                        JsonUtility.ToJson(plan.doors.ToArrayWrapper()) == JsonUtility.ToJson(replay.doors.ToArrayWrapper()) &&
                        JsonUtility.ToJson(plan.fires.ToArrayWrapper()) == JsonUtility.ToJson(replay.fires.ToArrayWrapper()) &&
                        JsonUtility.ToJson(plan.cut.ToArrayWrapper()) == JsonUtility.ToJson(replay.cut.ToArrayWrapper()) &&
                        plan.early == replay.early && plan.partialFirst == replay.partialFirst &&
                        plan.escaped == replay.escaped && plan.afterKitchen == replay.afterKitchen &&
                        plan.direction == replay.direction && plan.entryTile.SequenceEqual(replay.entryTile);
                }
            }
            catch (Exception e) { plan.error = e.GetBaseException().ToString(); }
            finally { Application.logMessageReceived -= Capture; }
            writer.WriteLine(JsonUtility.ToJson(plan));
            writer.Flush();
            Debug.Log($"AUDIT {plan.index} {plan.requested} -> {plan.seed}, replay={plan.replay} {plan.error} {plan.check}");
            Undo.ClearAll();
            if (i % 10 == 9) EditorUtility.UnloadUnusedAssetsImmediate();
        }
    }
    [Serializable] class Rows<T> { public List<T> rows; }
    static Rows<T> ToArrayWrapper<T>(this List<T> list) => new Rows<T> { rows=list };

    static void Collect(Layout p, RoomGeneration g)
    {
        var house = g.houseParent;
        var rooms = g.allGeneratedRooms;
        var entry = (Vector2Int)typeof(RoomGeneration).GetField("mainDoorTile", Flags).GetValue(g);
        p.direction = (string)typeof(RoomGeneration).GetField("mainDoorDirection", Flags).GetValue(g);
        p.entryTile = new[] { entry.x, entry.y };
        p.fronts = house.GetComponentsInChildren<TouchDoor>().Length;
        p.smokeBoxes = house.GetComponentsInChildren<GeneratedSmokeFloor>().Sum(s => s.Boxes.Count);
        for (int i=0; i<rooms.Count; i++)
        {
            var r = rooms[i];
            var obj = r.RoomObject;
            var s = new Space { type=r.RoomType, level=int.Parse(obj.transform.parent.name.Split('_')[1]),
                height=obj.transform.position.y, tiles=r.Tiles.OrderBy(t=>t.y).ThenBy(t=>t.x).SelectMany(t=>new[]{t.x,t.y}).ToArray() };
            p.rooms.Add(s);
            if (s.level == 0 && r.Tiles.Contains(entry)) p.entry = i;
            foreach (Transform child in obj.transform)
            {
                if (!child.name.Contains("Window")) continue;
                var b = Extent(child.gameObject);
                s.windows.AddRange(new[]{ b.center.x,b.center.z,b.size.x,b.size.z });
            }
            foreach (var f in r.Furnishings)
            {
                if (f.GetComponent<FireWallFace>()) continue;
                var box=f.GetComponentsInChildren<BoxCollider>().FirstOrDefault(c=>c.gameObject.layer==PlayerBlocker.Layer || c.attachedRigidbody!=null);
                var b = box ? box.bounds : Extent(f);
                s.items.Add(new Item {name=Label(f), movable=f.GetComponent<RealtimeTransform>() != null, blocker=box != null,
                    x=b.center.x, z=b.center.z, w=b.size.x, d=b.size.z, bottom=b.min.y-s.height, top=b.max.y-s.height,
                    rotation=f.transform.eulerAngles.y});
            }
            foreach (var link in r.Connections)
            {
                int other=rooms.IndexOf(link.room);
                if (other <= i) continue;
                var door=new Opening {a=i,b=other,x=link.exit.x,y=link.exit.y,u=link.entry.x,v=link.entry.y};
                p.doors.Add(door);
                if (link.room.RoomObject.transform.parent != obj.transform.parent) continue;
                var center = new Vector3((door.x+door.u)/2f, s.height + 0.9f, (door.y+door.v)/2f);
                var half = new Vector3(door.x==door.u ? 0.31f : 0.20f, 0.85f, door.y==door.v ? 0.31f : 0.20f);
                var obstacles = Physics.OverlapBox(center,half,Quaternion.identity,~0,QueryTriggerInteraction.Ignore)
                    .Where(c => c.transform.IsChildOf(house.transform) && !Physics.GetIgnoreLayerCollision(2,c.gameObject.layer));
                door.obstruction = string.Join("/",obstacles.Select(c=>c.name));
            }
        }
        var tl=house.GetComponent<FireSpreadTimeline>();
        if (!tl || !tl.origin) return;
        p.origin = Label(tl.origin.gameObject);
        int Find(FlammableObject f) => rooms.FindIndex(r=>f.transform.IsChildOf(r.RoomObject.transform));
        var b0 = tl.origin.flammableColliders.Single().bounds;
        p.fires.Add(new Burn {name=p.origin,from=-1,room=Find(tl.origin),x=b0.center.x,z=b0.center.z});
        foreach(var e in tl.BuildSchedule())
            p.fires.Add(new Burn {name=Label(e.fire.gameObject),from=Find(e.spreadsFrom),room=Find(e.fire),
                seconds=e.catchesAt,x=e.ignitionPoint.x,z=e.ignitionPoint.z});
        p.targets = p.fires.Count - 1;
        if (!tl.UsesExposure || p.targets == 0) return;
        var graph = tl.exposure;
        p.eligible = graph.targets.Count - 1;
        int[] zone = graph.targets.Select(t => Find(t.fire)).ToArray();

        // Replay the same fuel graph under different interventions. Suppression
        // takes effect between ticks, after every ignition in that tick.
        void Scenario(float power, float stop, Action<FireExposure.Path,float> record)
        {
            var sim = new FireExposure.Simulation(graph);
            sim.Observe(0, true, power);
            Func<FireExposure.Path,float,bool> catchFire = (path,time) => { record(path,time); return true; };
            while (sim.Seconds + FireExposure.Step <= graph.horizon)
            {
                if (sim.Seconds >= stop) sim.Observe(0, true, 0f);
                sim.Advance(catchFire);
            }
        }
        Scenario(1, p.fires[1].seconds - 1, (path,time) => p.early++);
        Scenario(0.35f, float.PositiveInfinity, (path,time) => {
            if (p.partialFirst < 0) p.partialFirst = time;
        });
        p.cut.Add(p.fires[0]);
        Scenario(1, p.fires[1].seconds, (path,time) => {
            var pt = tl.transform.TransformPoint(path.localContact);
            p.cut.Add(new Burn { name=Label(graph.targets[path.to].fire.gameObject),
                from=zone[path.from], room=zone[path.to], seconds=time, x=pt.x, z=pt.z });
        });

        // Knock down all active kitchen sources once, as soon as fire has escaped.
        var outside = p.fires.FirstOrDefault(f => f.room != zone[0]);
        if (outside == null) return;
        var run = new FireExposure.Simulation(graph);
        run.Observe(0, true, 1f);
        p.escaped = p.afterKitchen = 0;
        bool Count(FireExposure.Path path, float time)
        {
            if (zone[path.to] != zone[0])
            {
                if (time <= outside.seconds) p.escaped++;
                else p.afterKitchen++;
            }
            return true;
        }
        Func<FireExposure.Path,float,bool> count = Count;
        while (run.Seconds + FireExposure.Step <= graph.horizon && run.AnyBurning())
        {
            run.Advance(count);
            if (run.Seconds != outside.seconds) continue;
            for (int i = 0; i < zone.Length; i++)
                if (zone[i] == zone[0] && run.HasCaught(i)) run.Observe(i, true, 0f);
        }
    }
}
