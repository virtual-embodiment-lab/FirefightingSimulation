using System.Collections.Generic;
using Ignis;
using UnityEngine;

/// <summary>
/// Generated fires receive heat through baked paths between fuel sites. Authored
/// timelines retain their stage times and require the specified source to be live.
/// Only the owning NetworkedFireState can commit an ignition.
/// </summary>
public class FireSpreadTimeline : MonoBehaviour
{
    [System.Serializable]
    public class Stage
    {
        [Tooltip("Shown in the log as this stage's objects catch fire.")]
        public string name = "Stage";

        [Tooltip("Seconds after the origin fire starts when the first object in this stage catches.")]
        public float firstCatchesAt;

        [Tooltip("Seconds after the origin fire starts when the last object in this stage has caught.")]
        public float lastCatchesAt;

        [Tooltip("Seconds the flames take to spread across each object once it has caught.")]
        public float burnAcrossSeconds = 60f;

        [Tooltip("Optional origin or earlier target that leads into this stage. Use this at doorways so a closer fire behind a wall doesn't win. Leave empty to spread from any previous target.")]
        public FlammableObject enterFrom;

        // Generated stages enter at a real opening, including when crossing an empty hallway.
        [HideInInspector] public bool throughDoorway;
        [HideInInspector] public Vector3 localDoorway;

        [Tooltip("What this stage sets on fire. The order here does not matter: the nearest to the fire goes first.")]
        public List<FlammableObject> objects = new List<FlammableObject>();

        public Stage()
        {
        }

        public Stage(string name, float firstCatchesAt, float lastCatchesAt, float burnAcrossSeconds)
        {
            this.name = name;
            this.firstCatchesAt = firstCatchesAt;
            this.lastCatchesAt = lastCatchesAt;
            this.burnAcrossSeconds = burnAcrossSeconds;
        }
    }

    /// <summary>One object's place in the spread, worked out from the scene before anything burns.</summary>
    public struct ScheduledFire
    {
        public FlammableObject fire;
        public int stage;
        public float catchesAt;
        public FlammableObject spreadsFrom;
        public Vector3 ignitionPoint;   // World space, on the side facing spreadsFrom
        public int openings;
        public Vector3 lastDoor;
        public float spreadDistance;    // Metres from ignitionPoint to the far side of the object
    }

    [Tooltip("The fire the scenario starts with. The clock starts when it first burns.")]
    public FlammableObject origin;

    public List<Stage> stages = DefaultStages();
    [HideInInspector] public FireExposure exposure;
    public bool UsesExposure => exposure != null && exposure.targets.Count > 0;
    private FireExposure.Simulation simulation;
    private System.Func<FireExposure.Path, float, bool> igniteFromPath;
    private float skipped;

    public float TargetHeat(int index) => simulation?.Heat(index) ?? 0f;

    [Tooltip("Log each object as it catches, with the time since the origin fire started.")]
    public bool logSpread = true;

    /// <summary>Objects the setup button made flammable or created, so its Remove button takes back only those.</summary>
    [HideInInspector] public List<GameObject> addedBySetUp = new List<GameObject>();

    // An object waiting for its time can never build this much ignition progress from Ignis' own spread.
    private const float HeldIgnitionTime = 100000f;

    // How far into its room a wall fire starts, so Ignis shows the flames on the room's side of the wall.
    private const float WallIgnitionInset = 0.25f;

    // Objects this close count as touching, and then the fire comes from whichever is nearer centre to centre.
    private const float TouchingDistance = 0.1f;

    private class Pending
    {
        public ScheduledFire entry;
        public NetworkedFireState network;
        public float profileIgnitionTime;
        public bool caught;
        public FireProfileController profile;
    }

    private readonly List<Pending> pending = new List<Pending>();
    private NetworkedFireState originNetwork;
    private float elapsed;
    private bool started;
    private bool reportedStopped;

    /// <summary>Seconds the fire has been burning since the origin caught, not counting time when all of it was out.</summary>
    public float ElapsedSeconds => elapsed;

    public bool HasStarted => started;

    public static List<Stage> DefaultStages()
    {
        return new List<Stage>
        {
            new Stage("Beside the origin: counters and Fridge+Oven", 15f, 60f, 60f),
            new Stage("Rest of the kitchen, dining table and chairs", 180f, 240f, 45f),
            new Stage("Kitchen walls", 315f, 360f, 60f),
            new Stage("Rest of the house", 360f, 600f, 60f)
        };
    }

    private void Start()
    {
        if (origin == null)
        {
            Debug.LogWarning("[FireSpread] No origin fire is set, so nothing will spread.", this);
            enabled = false;
            return;
        }

        originNetwork = origin.GetComponent<NetworkedFireState>();

        if (UsesExposure)
        {
            simulation = new FireExposure.Simulation(exposure);
            igniteFromPath = IgniteFromPath;
            foreach (var target in exposure.targets)
            {
                var fire = target.fire;
                var item = new Pending { entry = new ScheduledFire { fire = fire, stage = target.stage } };
                pending.Add(item);
                if (fire == null) continue;
                item.network = fire.GetComponent<NetworkedFireState>();
                item.profile = fire.GetComponent<FireProfileController>();
                item.profileIgnitionTime = fire.ignitionTime;
                if (fire == origin) continue;
                fire.burnOutStart_s = target.duration;
                fire.ignitionTime = HeldIgnitionTime;
            }
            return;
        }

        // FireProfileController applies its profile in Awake, so these overrides land after it on every client.
        foreach (ScheduledFire entry in BuildSchedule())
        {
            FlammableObject fire = entry.fire;
            float burnAcross = Mathf.Max(1f, stages[entry.stage].burnAcrossSeconds);

            pending.Add(new Pending
            {
                entry = entry,
                network = fire.GetComponent<NetworkedFireState>(),
                profileIgnitionTime = fire.ignitionTime
            });

            fire.ignitionTime = HeldIgnitionTime;
            fire.fireCrawlSpeed = entry.spreadDistance / burnAcross;
            fire.maxSpread = Mathf.Max(fire.maxSpread, entry.spreadDistance + 0.5f);
        }
    }

    private void Update()
    {
        if (simulation != null)
        {
            UpdateExposure();
            return;
        }

        if (!started)
        {
            if (!IsBurning(origin, originNetwork))
                return;

            started = true;
            elapsed = SecondsOriginHasBurned();
            Log($"{origin.name} is burning; the spread clock has started.");
        }

        if (!AnyBurning())
        {
            if (!reportedStopped)
                Log("Every fire is out, so the spread has stopped.");
            reportedStopped = true;
            return;
        }

        reportedStopped = false;
        elapsed += Time.deltaTime;

        foreach (Pending item in pending)
        {
            if (item.caught || elapsed < item.entry.catchesAt)
                continue;

            if (HasCaught(item))
            {
                MarkCaught(item, "caught");
                continue;
            }

            // The owner of this fire lights it and shares it; everyone else sees it through the network.
            if (!NetworkedFireState.LocalClientMayAffectFire(item.entry.fire))
                continue;

            var source = item.entry.spreadsFrom;
            if (source != null && IsBurning(source, source.GetComponent<NetworkedFireState>()))
                Ignite(item);
        }
    }

    // Suppression shrinks a source's output before it is fully out. Use the
    // same radius threshold as Ignis and the replicated profile temperature.
    private static float SourcePower(Pending item)
    {
        var fire = item.entry.fire;
        if (!IsBurning(fire, item.network)) return 0;
        float threshold = fire.GetObjectApproxSize() * fire.fullExtinguishToughness * 0.5f;
        float remaining = threshold > 0 ? 1f - Mathf.Clamp01(fire.GetPutOutRadius() / threshold) : 1f;
        if (item.profile != null && item.profile.maxTemperature > 0)
            remaining *= Mathf.Clamp01(item.profile.currentTemperature / item.profile.maxTemperature);
        return remaining;
    }

    private void UpdateExposure()
    {
        float advance = Time.deltaTime + skipped;
        skipped = 0;
        for (int i = 0; i < pending.Count; i++)
        {
            var item = pending[i];
            var fire = item.entry.fire;
            bool caught = fire != null && HasCaught(item);
            simulation.Observe(i, caught, caught ? SourcePower(item) : 0f, caught ? fire.onFireTimer : 0f);
        }
        if (!simulation.AnyBurning())
        {
            simulation.Cool(advance);
            return;
        }
        if (!started)
        {
            // Joining a running scenario must not replay an unsuppressed past.
            started = true;
            elapsed = SecondsOriginHasBurned();
            simulation.SynchronizeClock(elapsed);
        }
        elapsed += advance;
        while (simulation.Seconds + FireExposure.Step <= Mathf.Min(elapsed, exposure.horizon))
            simulation.Advance(igniteFromPath);
    }

    private bool IgniteFromPath(FireExposure.Path path, float time)
    {
        var item = pending[path.to];
        var fire = item.entry.fire;
        if (fire == null || !fire.isActiveAndEnabled || !NetworkedFireState.LocalClientMayAffectFire(fire))
            return false;
        if (HasCaught(item)) return false;
        item.entry = FromPath(path, time);
        fire.fireCrawlSpeed = item.entry.spreadDistance / Mathf.Max(1f, stages[item.entry.stage].burnAcrossSeconds);
        fire.maxSpread = Mathf.Max(fire.maxSpread, item.entry.spreadDistance + 0.5f);
        Ignite(item);
        return item.caught;
    }

    private ScheduledFire FromPath(FireExposure.Path path, float time)
    {
        var target = exposure.targets[path.to];
        var contact = transform.TransformPoint(path.localContact);
        return new ScheduledFire
        {
            fire = target.fire, stage = target.stage, catchesAt = time,
            spreadsFrom = exposure.targets[path.from].fire, ignitionPoint = contact,
            openings = path.openings, lastDoor = transform.TransformPoint(path.localDoorway),
            spreadDistance = FarthestCorner(FireParts(target.fire), contact)
        };
    }

    /// <summary>Fast-forward the same heat steps, including cooling and source burnout.</summary>
    public void SkipAhead(float seconds)
    {
        if (!started || seconds <= 0 || !float.IsFinite(seconds)) return;
        if (simulation != null) skipped += seconds;
        else elapsed += seconds;
    }

    /// <summary>The generated preview assumes no intervention. In play the actual
    /// source and time can change, and an eligible target may never catch.</summary>
    public List<ScheduledFire> BuildSchedule()
    {
        List<ScheduledFire> schedule = new List<ScheduledFire>();
        if (origin == null)
            return schedule;

        if (UsesExposure)
        {
            exposure.Forecast((path, time) =>
            {
                if (exposure.targets[path.to].fire != null && exposure.targets[path.from].fire != null)
                    schedule.Add(FromPath(path, time));
            });
            return schedule;
        }

        List<FlammableObject> reached = new List<FlammableObject> { origin };
        Dictionary<FlammableObject, List<Bounds>> parts = new Dictionary<FlammableObject, List<Bounds>>
        {
            { origin, FireParts(origin) }
        };

        for (int stageIndex = 0; stageIndex < stages.Count; stageIndex++)
        {
            Stage stage = stages[stageIndex];
            // Constrain just this leg of an authored route. Within it, the same
            // nearest-first rule applies to the entry and each newly reached object.
            var sources = stage.enterFrom != null && reached.Contains(stage.enterFrom)
                ? new List<FlammableObject> { stage.enterFrom }
                : reached;
            List<FlammableObject> waiting = new List<FlammableObject>();

            foreach (FlammableObject fire in stage.objects)
            {
                if (fire == null || parts.ContainsKey(fire))
                    continue;

                List<Bounds> fireParts = FireParts(fire);
                if (fireParts.Count == 0)
                    continue;

                parts.Add(fire, fireParts);
                waiting.Add(fire);
            }

            var doorway = stage.throughDoorway
                ? new List<Bounds> { new Bounds(transform.TransformPoint(stage.localDoorway), Vector3.zero) }
                : null;
            int count = waiting.Count;
            for (int i = 0; i < count; i++)
            {
                // The next to catch is whichever waiting object is closest to something already burning
                FlammableObject next = null;
                FlammableObject from = null;
                float bestGap = float.MaxValue;
                float bestCentreDistance = float.MaxValue;

                foreach (FlammableObject candidate in waiting)
                {
                    foreach (FlammableObject burning in sources)
                    {
                        float gap = Mathf.Max(TouchingDistance, Gap(parts[candidate], doorway ?? parts[burning], out float centreDistance));
                        if (gap < bestGap - 0.001f || (gap < bestGap + 0.001f && centreDistance < bestCentreDistance))
                        {
                            bestGap = gap;
                            bestCentreDistance = centreDistance;
                            next = candidate;
                            from = burning;
                        }
                    }
                }

                float fraction = count == 1 ? 0f : i / (count - 1f);
                Vector3 ignitionPoint = IgnitionPoint(next, parts[next], doorway ?? parts[from]);

                schedule.Add(new ScheduledFire
                {
                    fire = next,
                    stage = stageIndex,
                    catchesAt = Mathf.Lerp(stage.firstCatchesAt, stage.lastCatchesAt, fraction),
                    spreadsFrom = from,
                    ignitionPoint = ignitionPoint,
                    spreadDistance = FarthestCorner(parts[next], ignitionPoint)
                });

                if (doorway != null)
                {
                    // After entry, only fires inside this room can choose the next object.
                    sources = new List<FlammableObject>();
                    doorway = null;
                }
                waiting.Remove(next);
                reached.Add(next);
                if (sources != reached)
                    sources.Add(next);
            }
        }

        return schedule;
    }

    public static string FormatTime(float seconds)
    {
        int whole = Mathf.Max(0, Mathf.RoundToInt(seconds));
        return $"{whole / 60}:{whole % 60:00}";
    }

    private void Ignite(Pending item)
    {
        FlammableObject fire = item.entry.fire;

        // Give back the profile's ignition time, then add exactly enough progress to light it
        fire.ignitionTime = item.profileIgnitionTime;
        float needed = Mathf.Max(0f, fire.ignitionTime - fire.GetCurrentIgnitionProgress()) + 0.01f;
        fire.TryToSetOnFireIgniteProgressIncrease(item.entry.ignitionPoint, needed);

        if (fire.onFire)
        {
            MarkCaught(item, $"caught from {item.entry.spreadsFrom.name}");
        }
        else
        {
            // Ignis refused, for example at its flame limit. Hold it again and retry next frame.
            fire.ignitionTime = HeldIgnitionTime;
        }
    }

    private void MarkCaught(Pending item, string how)
    {
        item.caught = true;
        item.entry.fire.ignitionTime = item.profileIgnitionTime;
        Log($"{item.entry.fire.name} {how} ({stages[item.entry.stage].name}).", simulation != null ? item.entry.catchesAt : elapsed);
    }

    private static bool HasCaught(Pending item)
    {
        if (item.network != null && !item.network.IsAuthority && item.network.TryGetLifecycleSnapshot(out NetworkedFireState.FireLifecycleSnapshot snapshot))
            return snapshot.IsBurning || snapshot.IsExtinguished || snapshot.IsBurnedOut;

        FlammableObject fire = item.entry.fire;
        return fire.onFire || fire.IsExtinguished() || fire.hasBurnedOut();
    }

    private bool AnyBurning()
    {
        if (IsBurning(origin, originNetwork))
            return true;

        foreach (Pending item in pending)
        {
            if (item.caught && IsBurning(item.entry.fire, item.network))
                return true;
        }

        return false;
    }

    // Ignis keeps a put-out fire marked onFire while its flames fade, so a put-out fire is checked for separately.
    private static bool IsBurning(FlammableObject fire, NetworkedFireState network)
    {
        if (fire == null || !fire.isActiveAndEnabled)
            return false;

        if (network != null && !network.IsAuthority && network.TryGetLifecycleSnapshot(out NetworkedFireState.FireLifecycleSnapshot snapshot))
            return snapshot.IsBurning && !snapshot.IsExtinguished && !snapshot.IsBurnedOut;

        return fire.onFire && !fire.IsExtinguished() && !fire.hasBurnedOut();
    }

    // A player who joins after the fire started picks up the clock from the shared ignition time
    private float SecondsOriginHasBurned()
    {
        if (originNetwork != null &&
            originNetwork.TryGetLifecycleSnapshot(out NetworkedFireState.FireLifecycleSnapshot snapshot) &&
            snapshot.IgnitionStartTime > 0.0 &&
            snapshot.CurrentTime > snapshot.IgnitionStartTime)
        {
            return (float)(snapshot.CurrentTime - snapshot.IgnitionStartTime);
        }

        return 0f;
    }

    private void Log(string message, float? time = null)
    {
        if (logSpread)
            Debug.Log($"[FireSpread] {FormatTime(time ?? elapsed)} {message}", this);
    }

    /// <summary>World-space boxes of the colliders Ignis burns on this object.</summary>
    private static List<Bounds> FireParts(FlammableObject fire)
    {
        List<Bounds> result = new List<Bounds>();
        List<BoxCollider> boxes = new List<BoxCollider>();

        foreach (BoxCollider box in fire.flammableColliders)
        {
            if (box != null && box.gameObject.name != "Hitbox")
                boxes.Add(box);
        }

        if (boxes.Count == 0)
            boxes.AddRange(fire.GetComponents<BoxCollider>());

        foreach (BoxCollider box in boxes)
            result.Add(WorldBounds(box));

        return result;
    }

    internal static Bounds WorldBounds(BoxCollider box)
    {
        Transform t = box.transform;
        Vector3 half = box.size * 0.5f;
        Bounds bounds = new Bounds(t.TransformPoint(box.center), Vector3.zero);

        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
            bounds.Encapsulate(t.TransformPoint(box.center + Vector3.Scale(half, new Vector3(x, y, z))));

        return bounds;
    }

    private static float Gap(List<Bounds> a, List<Bounds> b, out float centreDistance)
    {
        float best = float.MaxValue;
        centreDistance = float.MaxValue;

        foreach (Bounds pa in a)
        {
            foreach (Bounds pb in b)
            {
                Vector3 apart = Vector3.Max(Vector3.zero, Abs(pa.center - pb.center) - (pa.extents + pb.extents));
                float gap = apart.magnitude;
                float centres = Vector3.Distance(pa.center, pb.center);
                if (gap < best || (Mathf.Approximately(gap, best) && centres < centreDistance))
                {
                    best = gap;
                    centreDistance = centres;
                }
            }
        }

        return best;
    }

    private static Vector3 IgnitionPoint(FlammableObject fire, List<Bounds> fireParts, List<Bounds> fromParts)
    {
        // The point on this object nearest to the fire it catches from
        Vector3 point = fireParts[0].center;
        float best = float.MaxValue;

        foreach (Bounds part in fireParts)
        {
            foreach (Bounds from in fromParts)
            {
                Vector3 onPart = part.ClosestPoint(from.ClosestPoint(part.center));
                float distance = Vector3.Distance(onPart, from.ClosestPoint(onPart));
                if (distance < best)
                {
                    best = distance;
                    point = onPart;
                }
            }
        }

        // A wall catches on its room's side, wherever the fire came from
        if (fire.GetComponent<FireWallFace>() != null && fire.TryGetComponent(out BoxCollider wallBox))
        {
            Vector3 local = fire.transform.InverseTransformPoint(point);
            local.z = wallBox.center.z + wallBox.size.z * 0.5f + WallIgnitionInset;
            point = fire.transform.TransformPoint(local);
        }

        return point;
    }

    private static float FarthestCorner(List<Bounds> parts, Vector3 point)
    {
        float farthest = 0f;

        foreach (Bounds part in parts)
        {
            for (int x = 0; x <= 1; x++)
            for (int y = 0; y <= 1; y++)
            for (int z = 0; z <= 1; z++)
            {
                Vector3 corner = new Vector3(
                    x == 0 ? part.min.x : part.max.x,
                    y == 0 ? part.min.y : part.max.y,
                    z == 0 ? part.min.z : part.max.z);
                farthest = Mathf.Max(farthest, Vector3.Distance(point, corner));
            }
        }

        return farthest;
    }

    private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        // Lines show where the fire travels: from each object to the next one it sets alight
        int previousStage = -1;
        foreach (ScheduledFire entry in BuildSchedule())
        {
            if (entry.spreadsFrom == null)
                continue;

            List<Bounds> fromParts = FireParts(entry.spreadsFrom);
            Vector3 from = fromParts.Count > 0 ? fromParts[0].center : entry.spreadsFrom.transform.position;

            Gizmos.color = Color.Lerp(Color.yellow, Color.red, entry.stage / Mathf.Max(1f, stages.Count - 1f));
            if (UsesExposure ? entry.openings > 0 : entry.stage != previousStage && stages[entry.stage].throughDoorway)
            {
                Vector3 door = UsesExposure ? entry.lastDoor : transform.TransformPoint(stages[entry.stage].localDoorway);
                Gizmos.DrawLine(from, door);
                from = door;
            }
            previousStage = entry.stage;
            Gizmos.DrawLine(from, entry.ignitionPoint);
            Gizmos.DrawWireSphere(entry.ignitionPoint, 0.15f);
        }
    }
#endif
}
