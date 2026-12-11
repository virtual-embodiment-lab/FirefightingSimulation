using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.SceneManagement;

// The Editor self-test (Tools > Stickies > Run Self-Test) steps the component with its own clock.
[assembly: InternalsVisibleTo("Assembly-CSharp-Editor")]

namespace Firefighting.Haptics.Stickies
{
    public enum StickyTransportMode
    {
        [Tooltip("Android BLE on the headset, PC bridge everywhere else.")]
        Auto,
        AndroidBle,
        PcBridge,
        Simulated,
    }

    public enum StickyFeedbackStyle
    {
        [Tooltip("Vibrates for as long as a virtual wall is near, stronger the closer it is.")]
        ContinuousProximity,
        [Tooltip("A short buzz when a virtual wall comes within a zone, then silence until the hand moves away and back.")]
        AlertOnApproach,
    }

    public enum StickyHand { Left, Right }

    /// <summary>One physical feedback Sticky worn on the participant's hand.</summary>
    [Serializable]
    public class StickySlot
    {
        public string label = "Sticky";
        public bool enabled = true;

        [Tooltip("Part of the Sticky's BLE name or address (case-insensitive). Leave empty to take the next feedback Sticky that is switched on, in slot order.")]
        public string deviceFilter = "";

        [Tooltip("Hand the Sticky is taped to.")]
        public StickyHand hand = StickyHand.Left;
        [Tooltip("Where on the hand it is taped, in metres from the wrist with the palm facing down: x = to the right, y = out of the back of the hand, z = toward the fingertips. Wall distance is measured from this point.")]
        public Vector3 offset = new Vector3(0f, 0.03f, 0.07f);

        [Range(0, 254), Tooltip("Motor on the feedback Sticky. 0 for single-motor boards.")]
        public int motorId;
        [Range(0f, 1f), Tooltip("Per-participant comfort scaling for this Sticky.")]
        public float intensityScale = 1f;

        [Header("Live (read only)")]
        public string assignedDevice = "";
        public string connection = "";
        public float wallDistance = float.PositiveInfinity;
        public string zone = "";
    }

    /// <summary>
    /// A distance band and the vibration it plays. Bands are sorted nearest first; beyond the
    /// last band the Sticky is silent.
    /// </summary>
    [Serializable]
    public class ProximityZone
    {
        public string label = "Zone";
        [Min(0.02f), Tooltip("Applies when a virtual wall is closer than this (metres from the Sticky).")]
        public float maxDistance = 0.3f;
        [Range(1, 2000)] public int pulseMs = 120;
        [Range(0, 2000), Tooltip("Silence between pulses. 0 = unbroken vibration.")]
        public int gapMs = 80;
        [Range(1, 10), Tooltip("Alert On Approach only: pulses played once when this zone is entered.")]
        public int burstPulses = 1;
        [Range(0, 255), Tooltip("Vibration strength at this zone's outer edge (and all through it when Stronger When Closer is off).")]
        public int intensity = 180;
    }

    /// <summary>
    /// Virtual-wall feedback through Sensorimotor Stickies (https://stickies.catherineyu.com), two
    /// taped to each hand by default.
    ///
    /// Every sensing tick, each Sticky looks for wall colliders around its own position on the
    /// tracked hand. The distance to the nearest one picks a proximity zone: gentle vibration when
    /// a wall is near, stronger the closer it gets, silence when none is in range. Only the hard
    /// parts of the virtual house count: walls, doors, windows, and furniture. Furniture is felt
    /// through its haptic shape when it has one (lamps, tables, chairs, the vase: mesh colliders
    /// that follow the real shape), otherwise through the PlayerBlocker box the house generator gives
    /// each piece. Stickies have no colliders and never sense each other, hands, other players,
    /// floors, or the real room.
    ///
    /// Vibration is sent as single short pulses that end before the next one starts, so each pulse
    /// carries the strength for the current distance, and a dropped link never leaves a motor
    /// buzzing for longer than one pulse.
    ///
    /// Put it on any GameObject in the scene (Tools > Stickies > Add Wall Proximity Haptics). It
    /// finds the local player's hands by itself (HandTrackingAvatarTarget, so it works with
    /// controllers and with hand tracking) and does nothing on monitor or commander clients.
    /// </summary>
    [AddComponentMenu("Firefighting/Stickies Wall Proximity Haptics")]
    [DefaultExecutionOrder(10050)] // after HandTrackingAvatarTarget, so hands are in this frame's pose
    public sealed class WallProximityHaptics : MonoBehaviour
    {
        private const float HandSearchInterval = 1f;
        private const float MissingHandsWarningDelay = 10f;
        private const float ReconnectDelay = 3f;
        private const float ScanToggleCooldown = 6f; // Android blocks more than 5 scan starts per 30 s
        private const float ContinuousLead = 0.06f;
        private const float RetryDelay = 0.1f;
        private const int DistanceSteps = 7; // halves the search range each step: 0.3 m -> 3 mm
        private const int IgnoreRaycastLayer = 2, NoCollisionLayer = 7;

        [Header("Connection")]
        [SerializeField] private StickyTransportMode transport = StickyTransportMode.Auto;
        [SerializeField, Tooltip("PC running Tools/StickiesBridge. 127.0.0.1 in the Editor; the PC's LAN IP from a standalone Quest.")]
        private string bridgeHost = "127.0.0.1";
        [SerializeField] private int bridgePort = 47800;
        [SerializeField, Tooltip("Keep Bluetooth links when scenes change. Only works on its own root GameObject.")]
        private bool keepAcrossScenes = true;
        [SerializeField, Tooltip("When a Sticky connects it pulses (slot number) times, so you can check it is in the right place.")]
        private bool identifyOnConnect = true;

        [Header("Stickies on the hands")]
        [SerializeField] private List<StickySlot> slots = DefaultSlots();
        [SerializeField, Tooltip("Optional. Use this transform as the left hand instead of finding the tracked one (desktop rigs, tests). +Z toward the fingertips, +Y out of the back of the hand.")]
        private Transform leftHandOverride;
        [SerializeField, Tooltip("Optional. Use this transform as the right hand instead of finding the tracked one.")]
        private Transform rightHandOverride;

        [Header("What counts as a virtual wall")]
        [SerializeField, Tooltip("A solid collider counts when it or a parent has one of these names. The house generator combines walls into objects named Walls.")]
        private string[] wallObjectNames = { "Walls" };
        [SerializeField, Tooltip("Doors with an enabled, solid collider count too.")]
        private bool doorsCountAsWalls = true;
        [SerializeField] private string[] doorObjectNames = { "Door", "Door(Clone)", "Door_Interior", "Door_Interior(Clone)" };
        [SerializeField, Tooltip("Windows with an enabled, solid collider count too.")]
        private bool windowsCountAsWalls = true;
        [SerializeField] private string[] windowObjectNames = { "Window", "Window(Clone)" };
        [SerializeField, Tooltip("Furniture counts too: through its haptic shape (HapticShape layer, mesh colliders that follow the real shape) when it has one, otherwise through the PlayerBlocker box that stops the player walking through it. Rugs and paintings have neither. The furniture's own colliders and fire volumes never count.")]
        private bool furnitureCountsAsWalls = true;
        [SerializeField, Tooltip("Anything solid on these layers also counts as a wall.")]
        private LayerMask extraWallLayers;
        [SerializeField, Tooltip("Never counts as a wall. NoCollision holds FireProfileController's fire hitboxes, which can be as big as the whole room.")]
        private LayerMask ignoredLayers = (1 << IgnoreRaycastLayer) | (1 << NoCollisionLayer);

        [Header("Sensing")]
        [SerializeField, Range(5f, 90f)] private float senseRateHz = 30f;

        [Header("Feedback")]
        [SerializeField] private bool hapticsEnabled = true;
        [SerializeField] private StickyFeedbackStyle feedbackStyle = StickyFeedbackStyle.ContinuousProximity;
        [SerializeField, Range(0f, 1f)] private float masterIntensity = 1f;
        [SerializeField] private List<ProximityZone> zones = DefaultZones();
        [SerializeField, Tooltip("Continuous Proximity: strength rises smoothly from each zone's edge to the next nearer zone's. Off = one fixed strength per zone.")]
        private bool strongerWhenCloser = true;
        [SerializeField, Min(0f), Tooltip("Extra distance needed to drop to a farther zone, to stop flicker at a boundary.")]
        private float hysteresis = 0.02f;
        [SerializeField, Min(0f), Tooltip("Alert On Approach: repeat the burst every this many seconds while the wall stays in the zone. 0 = only once per approach.")]
        private float remindEverySeconds;

        [Header("Debug")]
        [SerializeField] private bool logZoneChanges;
        [SerializeField] private bool logSimulatedWrites;
        [SerializeField] private bool drawInSceneView = true;
        [SerializeField, Tooltip("Live transport status (read only).")]
        private string transportStatus = "";

        /// <summary>Raised when a slot enters a new zone. Zone index is -1 when no wall is in range.</summary>
        public event Action<StickySlot, int, float> ZoneChanged;

        /// <summary>Raised for every Motor Command accepted by the transport (raw BLE payload).</summary>
        public event Action<StickySlot, byte[]> CommandSent;

        public static WallProximityHaptics Instance { get; private set; }
        public IReadOnlyList<StickySlot> Slots => slots;
        public IReadOnlyList<ProximityZone> Zones => zones;
        public string TransportStatus => transportStatus;

        public bool HapticsEnabled
        {
            get => hapticsEnabled;
            set
            {
                if (hapticsEnabled == value) return;
                hapticsEnabled = value;
                if (!value) StopAll();
            }
        }

        private sealed class SlotRuntime
        {
            public string address;
            public bool ready;
            public int zone = -1;
            public float nextPulseAt;
            public float nextReminderAt;
            public float identifyEndsAt;
            public float lastConnectAttempt = float.NegativeInfinity;
            public float distance = float.PositiveInfinity;
            public bool tracked;
            public Vector3 position;
        }

        private IStickyTransport link;
        private readonly List<SlotRuntime> runtime = new();
        private enum Surface : byte { None, Wall, Furniture }
        private readonly Dictionary<Collider, Surface> surfaceCache = new();
        private Collider[] overlaps = new Collider[64];

        private HandTrackingAvatarTarget leftHand, rightHand;
        private float now;
        private float nextHandSearch;
        private float handsMissingSince = float.NaN;
        private float nextSense;
        private bool scanning;
        private float lastScanToggle = float.NegativeInfinity;

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            if (keepAcrossScenes)
            {
                if (Instance != null && Instance != this)
                {
                    Debug.Log("[Stickies] A Wall Proximity Haptics instance already holds the Stickies; removing the scene copy.", this);
                    enabled = false; // never open a second Bluetooth link, even for one frame
                    Destroy(this);
                    return;
                }

                // Only carry a GameObject of our own across scenes, never a rig or manager it shares.
                bool dedicated = transform.parent == null && transform.childCount == 0 &&
                                 GetComponents<Component>().Length == 2;
                if (dedicated) DontDestroyOnLoad(gameObject);
                else Debug.LogWarning("[Stickies] Keep Across Scenes needs its own empty root GameObject (Tools > Stickies > Add Wall Proximity Haptics); links will drop on scene change.", this);
            }
            Instance = this;
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            SyncRuntime();
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Shutdown();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void OnApplicationPause(bool paused)
        {
            // Headset taken off or app backgrounded: never leave a participant buzzing.
            if (paused) StopAll();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            surfaceCache.Clear();
            leftHand = null;
            rightHand = null;
            nextHandSearch = 0f;
            handsMissingSince = float.NaN;
        }

        private void OnValidate()
        {
            zones.Sort((a, b) => a.maxDistance.CompareTo(b.maxDistance));
        }

        private void LateUpdate() => Tick(Time.unscaledTime);

        /// <summary>One update at clock time <paramref name="time"/> (seconds). LateUpdate passes
        /// the real clock; the Editor self-test passes simulated time.</summary>
        internal void Tick(float time)
        {
            now = time;

            // Observer clients (desktop monitor, commander) have no hands to put Stickies on.
            if (MonitorMode.IsActive) return;

            if (link == null) StartTransport();
            link.Tick();
            transportStatus = link.Status;

            SyncRuntime();
            ManageConnections();

            if (now >= nextHandSearch && HandsMissing)
            {
                nextHandSearch = now + HandSearchInterval;
                FindHands();
            }

            if (now >= nextSense)
            {
                nextSense = now + 1f / senseRateHz;
                Sense();
            }

            for (int i = 0; i < slots.Count; i++)
                Drive(i);
        }

        /// <summary>Silences every Sticky and closes the Bluetooth link.</summary>
        internal void Shutdown()
        {
            StopAll();
            link?.Dispose();
            link = null;
            scanning = false;
            foreach (SlotRuntime state in runtime)
            {
                state.ready = false;
                state.zone = -1;
            }
        }

        // ------------------------------------------------------------------ transport and pairing

        private void StartTransport()
        {
            StickyTransportMode mode = transport;
            if (mode == StickyTransportMode.Auto)
                mode = Application.platform == RuntimePlatform.Android && !Application.isEditor
                    ? StickyTransportMode.AndroidBle
                    : StickyTransportMode.PcBridge;

            link = mode switch
            {
                StickyTransportMode.AndroidBle => new AndroidStickyTransport(),
                StickyTransportMode.PcBridge => new UdpBridgeStickyTransport(bridgeHost, bridgePort),
                _ => new SimulatedStickyTransport(slots.Count, logSimulatedWrites),
            };
            link.Start();
            Debug.Log($"[Stickies] Wall proximity haptics using {link.Name}: {link.Status}", this);
        }

        private void SyncRuntime()
        {
            while (runtime.Count < slots.Count) runtime.Add(new SlotRuntime());
            while (runtime.Count > slots.Count) runtime.RemoveAt(runtime.Count - 1);
        }

        private void ManageConnections()
        {
            IReadOnlyList<StickyDeviceInfo> devices = link.Devices;

            // Slots with a filter claim their Sticky first; then empty slots take the rest in
            // the order the Stickies were found (switch them on one at a time, in slot order).
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    StickySlot slot = slots[i];
                    bool filtered = !string.IsNullOrWhiteSpace(slot.deviceFilter);
                    if (!slot.enabled || runtime[i].address != null || filtered != (pass == 0)) continue;

                    foreach (StickyDeviceInfo device in devices)
                    {
                        if (IsAssigned(device.Address)) continue;
                        if (filtered ? !Matches(slot.deviceFilter, device) : IsReservedByFilter(device, i)) continue;
                        runtime[i].address = device.Address;
                        Debug.Log($"[Stickies] '{slot.label}' -> {device.Name} ({device.Address})", this);
                        break;
                    }
                }
            }

            bool anyConnecting = false;
            foreach (StickyDeviceInfo device in devices)
                anyConnecting |= device.State == StickyConnectionState.Connecting;

            bool needScan = false;
            for (int i = 0; i < slots.Count; i++)
            {
                StickySlot slot = slots[i];
                SlotRuntime state = runtime[i];
                if (!slot.enabled)
                {
                    slot.connection = "Disabled";
                    continue;
                }
                if (state.address == null)
                {
                    slot.assignedDevice = "";
                    slot.connection = "Waiting for a feedback Sticky";
                    needScan = true;
                    continue;
                }

                StickyDeviceInfo info = default;
                bool known = false;
                foreach (StickyDeviceInfo device in devices)
                {
                    if (device.Address != state.address) continue;
                    info = device;
                    known = true;
                    break;
                }

                StickyConnectionState connection = known ? info.State : StickyConnectionState.Disconnected;
                slot.assignedDevice = known ? $"{info.Name} ({info.Address})" : state.address;
                slot.connection = connection.ToString();

                if (connection == StickyConnectionState.Ready)
                {
                    if (!state.ready)
                    {
                        state.ready = true;
                        state.zone = -1;
                        if (identifyOnConnect) Identify(i);
                    }
                    continue;
                }

                if (state.ready)
                {
                    state.ready = false;
                    state.zone = -1;
                    slot.zone = "";
                    Debug.LogWarning($"[Stickies] '{slot.label}' lost its Sticky; reconnecting.", this);
                }

                needScan = true;
                if (connection != StickyConnectionState.Connecting && !anyConnecting &&
                    now - state.lastConnectAttempt > ReconnectDelay)
                {
                    // One connection attempt at a time, as the Stickies docs recommend.
                    state.lastConnectAttempt = now;
                    anyConnecting = true;
                    link.Connect(state.address);
                }
            }

            if (needScan != scanning && now - lastScanToggle > ScanToggleCooldown)
            {
                scanning = needScan;
                lastScanToggle = now;
                link.SetScanning(needScan);
            }
        }

        private bool IsAssigned(string address)
        {
            foreach (SlotRuntime state in runtime)
                if (state.address == address) return true;
            return false;
        }

        private bool IsReservedByFilter(StickyDeviceInfo device, int exceptSlot)
        {
            for (int i = 0; i < slots.Count; i++)
                if (i != exceptSlot && slots[i].enabled && !string.IsNullOrWhiteSpace(slots[i].deviceFilter) &&
                    Matches(slots[i].deviceFilter, device))
                    return true;
            return false;
        }

        private static bool Matches(string filter, StickyDeviceInfo device)
        {
            filter = filter.Trim();
            return (device.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (device.Address ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------------ hands and virtual walls

        private bool HandsMissing =>
            (leftHandOverride == null && leftHand == null) || (rightHandOverride == null && rightHand == null);

        /// <summary>Finds the local player's hand targets. Only the scene's own XR rig has them;
        /// other players' avatars do not.</summary>
        private void FindHands()
        {
            foreach (HandTrackingAvatarTarget target in FindObjectsByType<HandTrackingAvatarTarget>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (target.IsLeftHand) leftHand = target;
                else rightHand = target;
            }

            if (!HandsMissing)
            {
                handsMissingSince = float.NaN;
            }
            else if (float.IsNaN(handsMissingSince))
            {
                handsMissingSince = now;
            }
            else if (now - handsMissingSince > MissingHandsWarningDelay)
            {
                handsMissingSince = float.PositiveInfinity; // warn once
                Debug.LogWarning("[Stickies] No tracked hands (HandTrackingAvatarTarget) in this scene, so some Stickies stay silent.", this);
            }
        }

        /// <summary>Pose of the participant's hand: +Z toward the fingertips, +Y out of the back of
        /// the hand. False while the hand is not tracked.</summary>
        private bool TryGetHand(StickyHand hand, out Vector3 position, out Quaternion rotation)
        {
            Transform fixedHand = hand == StickyHand.Left ? leftHandOverride : rightHandOverride;
            if (fixedHand != null)
            {
                fixedHand.GetPositionAndRotation(out position, out rotation);
                return fixedHand.gameObject.activeInHierarchy;
            }

            HandTrackingAvatarTarget target = hand == StickyHand.Left ? leftHand : rightHand;
            if (target == null || !target.isActiveAndEnabled || !target.IsTracked)
            {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                return false;
            }

            position = target.transform.position;
            rotation = target.HandRotation;
            return true;
        }

        private void Sense()
        {
            for (int i = 0; i < slots.Count; i++)
            {
                StickySlot slot = slots[i];
                SlotRuntime state = runtime[i];
                state.distance = float.PositiveInfinity;
                state.tracked = false;
                if (slot.enabled && TryGetHand(slot.hand, out Vector3 hand, out Quaternion rotation))
                {
                    state.tracked = true;
                    state.position = hand + rotation * slot.offset;
                    state.distance = WallDistance(state.position);
                }
                slot.wallDistance = state.distance;
            }
        }

        /// <summary>Distance from a point to the nearest virtual wall collider, or infinity when
        /// none is within the outermost zone.</summary>
        private float WallDistance(Vector3 point)
        {
            if (zones.Count == 0) return float.PositiveInfinity;

            // House walls are non-convex meshes, which Collider.ClosestPoint does not support, so
            // shrink a sphere until it only just touches a wall. Unlike a raycast this also sees
            // back faces and walls in every direction.
            float far = zones[zones.Count - 1].maxDistance + hysteresis;
            if (!WallWithin(point, far)) return float.PositiveInfinity;

            float near = 0f;
            for (int step = 0; step < DistanceSteps; step++)
            {
                float middle = 0.5f * (near + far);
                if (WallWithin(point, middle)) far = middle;
                else near = middle;
            }
            return far;
        }

        private bool WallWithin(Vector3 point, float radius)
        {
            int mask = ~ignoredLayers.value | extraWallLayers.value;
            int count;
            while (true)
            {
                // Triggers are ignored: every Walls object also has a room-sized fire trigger.
                count = Physics.OverlapSphereNonAlloc(point, radius, overlaps, mask, QueryTriggerInteraction.Ignore);
                if (count < overlaps.Length) break;
                overlaps = new Collider[overlaps.Length * 2]; // a full buffer may have left the wall out
            }

            for (int i = 0; i < count; i++)
                if (IsWall(overlaps[i])) return true;
            return false;
        }

        private bool IsWall(Collider collider)
        {
            if ((extraWallLayers.value & (1 << collider.gameObject.layer)) != 0) return true;

            if (!surfaceCache.TryGetValue(collider, out Surface surface))
            {
                surface = Classify(collider);
                surfaceCache[collider] = surface;
            }
            return surface == Surface.Wall || (surface == Surface.Furniture && furnitureCountsAsWalls);
        }

        private Surface Classify(Collider collider)
        {
            // A piece with a haptic shape is felt by its real shape, so its PlayerBlocker box (which
            // sits on a child of the piece) is left out.
            if (PlayerBlocker.IsShape(collider)) return Surface.Furniture;
            if (PlayerBlocker.IsBlocker(collider))
                return PlayerBlocker.HasShape(collider.transform.parent) ? Surface.None : Surface.Furniture;
            return HasWallName(collider.transform) ? Surface.Wall : Surface.None;
        }

        private bool HasWallName(Transform t)
        {
            for (Transform current = t; current != null; current = current.parent)
            {
                string name = current.name;
                if (Array.IndexOf(wallObjectNames, name) >= 0) return true;
                if (doorsCountAsWalls && Array.IndexOf(doorObjectNames, name) >= 0) return true;
                if (windowsCountAsWalls && Array.IndexOf(windowObjectNames, name) >= 0) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ haptics

        private void Drive(int i)
        {
            StickySlot slot = slots[i];
            SlotRuntime state = runtime[i];
            if (!slot.enabled || !state.ready || now < state.identifyEndsAt) return;

            int zone = hapticsEnabled ? Classify(state.distance, state.zone) : -1;
            bool alert = feedbackStyle == StickyFeedbackStyle.AlertOnApproach;

            if (zone != state.zone)
            {
                // Lower index = nearer zone; -1 = no wall in range.
                bool nearer = zone >= 0 && (state.zone < 0 || zone < state.zone);
                state.zone = zone;
                slot.zone = zone >= 0 ? zones[zone].label : "None";

                if (alert)
                {
                    // Buzz only on the way in. Moving away (or staying put) is silent.
                    if (nearer)
                    {
                        PlayBurst(i, zones[zone]);
                        state.nextReminderAt = now + remindEverySeconds;
                    }
                }
                else if (zone < 0)
                {
                    Send(i, StickyProtocol.Stop((byte)slot.motorId));
                    state.nextPulseAt = 0f;
                }

                if (logZoneChanges)
                    Debug.Log($"[Stickies] {slot.label}: {slot.zone} ({(float.IsInfinity(state.distance) ? "no wall" : state.distance.ToString("0.00") + " m")})", this);
                ZoneChanged?.Invoke(slot, zone, state.distance);
            }

            if (zone < 0) return;

            if (!alert)
            {
                if (now >= state.nextPulseAt) SendPulse(i, zone);
            }
            else if (remindEverySeconds > 0f && now >= state.nextReminderAt)
            {
                PlayBurst(i, zones[zone]);
                state.nextReminderAt = now + remindEverySeconds;
            }
        }

        /// <summary>Nearest zone containing the distance, holding the current zone until the wall is
        /// <see cref="hysteresis"/> past its edge.</summary>
        private int Classify(float distance, int current)
        {
            int raw = -1;
            for (int z = 0; z < zones.Count; z++)
            {
                if (distance > zones[z].maxDistance) continue;
                raw = z;
                break;
            }

            bool movingAway = current >= 0 && current < zones.Count && (raw < 0 || raw > current);
            if (movingAway && distance <= zones[current].maxDistance + hysteresis)
                return current;
            return raw;
        }

        /// <summary>Vibration strength for a slot: its zone's, rising to the next nearer zone's on the
        /// way in when Stronger When Closer is on.</summary>
        private int Strength(int i, int zone)
        {
            float strength = zones[zone].intensity;
            if (strongerWhenCloser && zone > 0)
            {
                ProximityZone nearer = zones[zone - 1];
                float outward = Mathf.InverseLerp(nearer.maxDistance, zones[zone].maxDistance, runtime[i].distance);
                strength = Mathf.Lerp(nearer.intensity, strength, outward);
            }
            return Scaled(i, strength);
        }

        private int Scaled(int i, float strength) =>
            Mathf.RoundToInt(strength * masterIntensity * slots[i].intensityScale);

        /// <summary>Alert On Approach: one short pulse train, played once.</summary>
        private void PlayBurst(int i, ProximityZone zone)
        {
            Send(i, StickyProtocol.Play((byte)slots[i].motorId, zone.pulseMs, zone.burstPulses, zone.gapMs, Scaled(i, zone.intensity)));
        }

        /// <summary>Continuous Proximity: one pulse at the strength for the current distance. The
        /// docs do not say what a Play does to one still running, so pulses never overlap (except
        /// with a gap of 0, where each is renewed just before it ends).</summary>
        private void SendPulse(int i, int zone)
        {
            ProximityZone band = zones[zone];
            byte[] command = StickyProtocol.Play((byte)slots[i].motorId, band.pulseMs, 1, band.gapMs, Strength(i, zone));
            float period = (band.pulseMs + band.gapMs) / 1000f;
            if (band.gapMs == 0) period = Mathf.Max(period - ContinuousLead, 0.5f * period);
            runtime[i].nextPulseAt = now + (Send(i, command) ? period : RetryDelay);
        }

        private bool Send(int i, byte[] payload)
        {
            if (link == null || !link.Write(runtime[i].address, payload)) return false;
            CommandSent?.Invoke(slots[i], payload);
            return true;
        }

        private void Identify(int i)
        {
            StickySlot slot = slots[i];
            SlotRuntime state = runtime[i];
            int pulses = Mathf.Clamp(i + 1, 1, 10);
            const int pulseMs = 150, gapMs = 200;
            int intensity = Mathf.RoundToInt(200 * slot.intensityScale);
            if (Send(i, StickyProtocol.Play((byte)slot.motorId, pulseMs, pulses, gapMs, intensity)))
            {
                state.identifyEndsAt = now + pulses * (pulseMs + gapMs) / 1000f + 0.3f;
                state.zone = -1;
                Debug.Log($"[Stickies] '{slot.label}' connected; it should pulse {pulses} time(s).", this);
            }
        }

        private void StopAll()
        {
            if (link == null) return;
            for (int i = 0; i < slots.Count && i < runtime.Count; i++)
            {
                SlotRuntime state = runtime[i];
                if (!state.ready) continue;
                Send(i, StickyProtocol.Stop((byte)slots[i].motorId));
                state.zone = -1;
                state.nextPulseAt = 0f;
                slots[i].zone = "None";
            }
        }

        // ------------------------------------------------------------------ inspector tools

        [ContextMenu("Stickies/Pulse every connected Sticky (identify)")]
        private void IdentifyAll()
        {
            if (link == null) return;
            for (int i = 0; i < slots.Count && i < runtime.Count; i++)
                if (runtime[i].ready) Identify(i);
        }

        [ContextMenu("Stickies/Forget assignments (re-pair)")]
        private void ForgetAssignments()
        {
            StopAll();
            foreach (SlotRuntime state in runtime)
            {
                if (state.address != null) link?.Disconnect(state.address);
                state.address = null;
                state.ready = false;
                state.zone = -1;
            }
            Debug.Log("[Stickies] Assignments cleared. Switch Stickies on one at a time, in slot order.", this);
        }

        /// <summary>Two Stickies on each hand: one on the palm, one on the back.</summary>
        private static List<StickySlot> DefaultSlots() => new()
        {
            new StickySlot { label = "Left palm", hand = StickyHand.Left, offset = new Vector3(0f, -0.03f, 0.07f) },
            new StickySlot { label = "Left back of hand", hand = StickyHand.Left, offset = new Vector3(0f, 0.03f, 0.07f) },
            new StickySlot { label = "Right palm", hand = StickyHand.Right, offset = new Vector3(0f, -0.03f, 0.07f) },
            new StickySlot { label = "Right back of hand", hand = StickyHand.Right, offset = new Vector3(0f, 0.03f, 0.07f) },
        };

        /// <summary>Gentle vibration from 30 cm, full strength from 10 cm.</summary>
        private static List<ProximityZone> DefaultZones() => new()
        {
            new ProximityZone { label = "Close", maxDistance = 0.1f, pulseMs = 120, gapMs = 80, burstPulses = 3, intensity = 255 },
            new ProximityZone { label = "Near", maxDistance = 0.3f, pulseMs = 120, gapMs = 80, burstPulses = 1, intensity = 110 },
        };

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            if (!drawInSceneView || !Application.isPlaying || zones.Count == 0) return;
            for (int i = 0; i < slots.Count && i < runtime.Count; i++)
            {
                SlotRuntime state = runtime[i];
                if (!state.tracked) continue;
                Gizmos.color = state.zone switch
                {
                    0 => Color.red,
                    1 => new Color(1f, 0.6f, 0f),
                    -1 => new Color(0.3f, 0.9f, 0.4f),
                    _ => Color.yellow,
                };
                Gizmos.DrawSphere(state.position, 0.015f);
                Gizmos.DrawWireSphere(state.position, Mathf.Min(state.distance, zones[zones.Count - 1].maxDistance));
                UnityEditor.Handles.Label(state.position + Vector3.up * 0.05f,
                    $"{slots[i].label}\n{(float.IsInfinity(state.distance) ? "-" : state.distance.ToString("0.00") + " m")} {slots[i].zone}");
            }
        }
#endif
    }
}
