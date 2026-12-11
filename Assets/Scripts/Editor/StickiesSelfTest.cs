using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml;
using Firefighting.Haptics.Stickies;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Runs <see cref="WallProximityHaptics"/> end to end without hardware: simulated Stickies, real
/// Unity physics, and a simulated clock. A throwaway pair of hands and a room are built 5 km above
/// the open scene (so its geometry cannot interfere), the hands are moved through a series of
/// situations, and every Motor Command the component sends is checked. The room is put together
/// like the house generator's: one non-convex wall mesh, with a room-sized fire trigger on it.
/// Furniture comes both ways it is felt: through a PlayerBlocker box, and through a haptic shape.
/// Nothing is saved to the scene.
///
/// From the Editor: Tools > Stickies > Run Self-Test (no hardware).
/// Headless (Unity closed on this project):
///   Unity.exe -batchmode -nographics -projectPath &lt;project&gt; -executeMethod StickiesSelfTest.RunBatch -logFile &lt;log&gt;
/// The process exits with code 0 when every check passes, 1 otherwise.
/// </summary>
public static class StickiesSelfTest
{
    [MenuItem("Tools/Stickies/Run Self-Test (no hardware)")]
    private static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[Stickies] Leave Play mode before running the self-test.");
            return;
        }
        bool passed = Run(out string report);
        if (passed) Debug.Log(report);
        else Debug.LogError(report);
        EditorUtility.DisplayDialog("Stickies self-test",
            passed ? "All checks passed. Details are in the Console." : "Some checks failed. Details are in the Console.", "OK");
    }

    public static void RunBatch()
    {
        bool passed = false;
        try
        {
            passed = Run(out string report);
            Debug.Log(report);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
        EditorApplication.Exit(passed ? 0 : 1);
    }

    public static bool Run(out string report)
    {
        var harness = new Harness();
        try
        {
            harness.RunAll();
            harness.RunPermissionChecks();
        }
        catch (Exception e)
        {
            harness.Fail("Self-test crashed", e.ToString());
        }
        finally
        {
            harness.Dispose();
        }
        report = harness.Report;
        return harness.Failures == 0;
    }

    private sealed class Harness : IDisposable
    {
        private const int LeftPalm = 0, LeftBack = 1, RightPalm = 2, RightBack = 3;
        private const float Step = 1f / 60f;
        private const float Thickness = 0.1f; // interior walls in the generated houses
        private const float WallAhead = 2f, WallLeft = -2f; // inner wall faces, in room coordinates
        private static readonly Vector3 Origin = new Vector3(0f, 5000f, 0f);
        private static readonly Vector3 RightRest = new Vector3(0.25f, 1.2f, 0f);
        private static readonly Vector3 LeftRest = new Vector3(-0.25f, 1.2f, 0f);

        private readonly StringBuilder lines = new();
        private readonly List<(float time, int slot, byte[] payload)> sent = new();
        private readonly GameObject root;
        private readonly WallProximityHaptics haptics;
        private readonly Transform left, right, wardrobe, person, door, window, lamp;
        private const float LampWidth = 0.84f, LampHeight = 1.87f, PostRadius = 0.02f; // like Interior Prefabs/Lamp
        private Mesh wallMesh;
        private float clock;
        private int checks;
        private int zoneChanges;

        public int Failures { get; private set; }
        public string Report => $"[Stickies] Self-test: {checks - Failures}/{checks} checks passed\n{lines}";

        public Harness()
        {
            root = new GameObject("[Stickies Self-Test]");
            root.transform.position = Origin;

            left = Child(root.transform, "Left hand", LeftRest);
            right = Child(root.transform, "Right hand", RightRest);
            // Hands carry colliders in the real rig; they must never set off a Sticky.
            AddSphere(left, 0.08f);
            AddSphere(right, 0.08f);

            BuildRoom();
            // Furniture as the house generator leaves it: its own solid collider, plus the PlayerBlocker box
            wardrobe = Box(root.transform, "Wardrobe", new Vector3(1f, 2f, 0.2f));
            Transform blocker = Child(wardrobe, PlayerBlocker.ObjectName, Vector3.zero);
            blocker.gameObject.layer = Mathf.Max(PlayerBlocker.Layer, 0);
            blocker.gameObject.AddComponent<BoxCollider>();
            lamp = BuildLamp();
            person = Box(root.transform, "Other player", new Vector3(0.4f, 1.8f, 0.3f));
            door = Box(root.transform, "Door(Clone)", new Vector3(0.9f, 2f, 0.05f));
            window = Box(root.transform, "Window(Clone)", new Vector3(1f, 1.6f, 0.21f));

            var host = new GameObject("Haptics");
            host.transform.SetParent(root.transform, false);
            haptics = host.AddComponent<WallProximityHaptics>();
            Configure(so =>
            {
                so.FindProperty("transport").enumValueIndex = (int)StickyTransportMode.Simulated;
                so.FindProperty("identifyOnConnect").boolValue = false;
                so.FindProperty("keepAcrossScenes").boolValue = false;
                so.FindProperty("logZoneChanges").boolValue = false;
                so.FindProperty("leftHandOverride").objectReferenceValue = left;
                so.FindProperty("rightHandOverride").objectReferenceValue = right;
            });
            haptics.CommandSent += (slot, payload) => sent.Add((clock, IndexOf(slot), payload));
            haptics.ZoneChanged += (slot, zone, distance) => zoneChanges++;

            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                t.gameObject.hideFlags = HideFlags.HideAndDontSave;
            Rest();
        }

        public void RunAll()
        {
            ProximityZone close = haptics.Zones[0];
            ProximityZone near = haptics.Zones[1];

            // Setup
            Check("Two Stickies on each hand",
                haptics.Slots.Count(s => s.hand == StickyHand.Left) == 2 && haptics.Slots.Count(s => s.hand == StickyHand.Right) == 2,
                string.Join(", ", haptics.Slots.Select(s => $"{s.label}={s.hand}")));
            Advance(1f);
            Check("All four slots pair with simulated Stickies",
                haptics.Slots.All(s => s.connection == "Ready"),
                string.Join(", ", haptics.Slots.Select(s => s.connection)));

            // Silent away from walls
            Settle();
            Advance(3f);
            Check("Silent in the middle of the room, inside its fire trigger and hitbox", sent.Count == 0, Describe());

            right.localPosition = AheadOf(0.5f);
            Advance(2f);
            Check("Silent 0.5 m from a wall", sent.Count == 0, Describe());

            // Near, then closer
            right.localPosition = AheadOf(0.28f);
            Advance(1f);
            int gentle = LastStrength(RightPalm);
            Check("Gentle vibration when a wall is near (0.28 m)",
                Plays(RightPalm) > 0 && gentle >= near.intensity && gentle < near.intensity + 30, Describe());
            Check("Both Stickies on that hand vibrate, the other hand stays silent",
                Plays(RightBack) > 0 && Plays(LeftPalm) == 0 && Plays(LeftBack) == 0, Describe());

            var strengths = new List<int>();
            foreach (float gap in new[] { 0.28f, 0.24f, 0.20f, 0.16f, 0.12f, 0.09f })
            {
                right.localPosition = AheadOf(gap);
                Advance(0.6f);
                strengths.Add(LastStrength(RightPalm));
            }
            bool rising = true;
            for (int k = 1; k < strengths.Count; k++) rising &= strengths[k] > strengths[k - 1];
            Check("Stronger at every step closer (0.28 m to 0.09 m)", rising, string.Join(" < ", strengths));
            Check("Full strength close to the wall", strengths[strengths.Count - 1] == close.intensity, string.Join(" < ", strengths));

            right.localPosition = AheadOf(0.02f);
            Advance(0.6f);
            Check("Full strength touching the wall", LastStrength(RightPalm) == close.intensity, Describe());

            // Keeps going, one pulse at a time
            Settle();
            right.localPosition = AheadOf(0.2f);
            Advance(5f);
            Check("Keeps vibrating while the wall stays near (5 s)", Plays(RightPalm) >= 20, $"{Plays(RightPalm)} pulses");
            Check("A pulse always ends before the next one is sent", !PulsesOverlap(RightPalm), Describe());

            right.localPosition = RightRest;
            Advance(0.1f);
            int afterLeaving = sent.Count;
            Check("Stops as soon as the hand moves away", Stops(RightPalm) == 1 && Stops(RightBack) == 1, Describe());
            Advance(3f);
            Check("Stays silent afterwards", sent.Count == afterLeaving, Describe());

            // Each Sticky measures from its own place
            Settle();
            right.localRotation = Quaternion.Euler(-90f, 0f, 0f); // fingers up, palm to the wall ahead
            right.localPosition = new Vector3(0.25f, 1.2f, WallAhead - 0.2f);
            Advance(1f);
            Check("The Sticky facing the wall is the stronger one",
                LastStrength(RightPalm) > LastStrength(RightBack) && Plays(RightBack) > 0, Describe());
            right.localRotation = Quaternion.identity;

            Settle();
            left.localPosition = new Vector3(WallLeft + 0.15f, 1.2f, 0f);
            Advance(1f);
            Check("Walls to the side are felt too, on the left hand only",
                Plays(LeftPalm) > 0 && Plays(LeftBack) > 0 && Plays(RightPalm) == 0 && Plays(RightBack) == 0, Describe());

            Settle();
            right.localPosition = AheadOf(-Thickness - 0.05f); // 5 cm beyond the wall's far face
            Advance(1f);
            Check("A wall is felt from its other side (hand reached through it)", LastStrength(RightPalm) == close.intensity, Describe());

            // What must not set them off
            Settle();
            left.localPosition = new Vector3(-0.01f, 1.2f, 0f);
            right.localPosition = new Vector3(0.01f, 1.2f, 0f);
            Advance(2f);
            Check("Stickies close to each other (hands together) stay silent", sent.Count == 0, Describe());

            Settle();
            Show(person, right.localPosition + new Vector3(0f, 0f, 0.25f));
            Advance(2f);
            Check("Other people do not set them off", sent.Count == 0, Describe());

            // Furniture
            Settle();
            Show(wardrobe, right.localPosition + new Vector3(0f, 0f, 0.2f));
            Advance(2f);
            Check("Furniture is felt through its PlayerBlocker box", Plays(RightPalm) > 0,
                PlayerBlocker.Layer < 0 ? "the project has no PlayerBlocker layer" : Describe());

            Settle();
            Configure(so => so.FindProperty("furnitureCountsAsWalls").boolValue = false);
            Show(wardrobe, right.localPosition + new Vector3(0f, 0f, 0.2f));
            Advance(2f);
            Check("Furniture Counts As Walls off: furniture and its own collider stay silent", sent.Count == 0, Describe());

            Settle();
            right.localPosition = AheadOf(0.25f);
            Show(wardrobe, right.localPosition + new Vector3(0f, 0f, 0.2f));
            Advance(1f);
            Check("A wall behind furniture is still felt", Plays(RightPalm) > 0, Describe());
            Configure(so => so.FindProperty("furnitureCountsAsWalls").boolValue = true);

            // Furniture with a haptic shape is felt by its real shape, not by the box around it
            Vector3 lampHand = new Vector3(0.25f, 0.9f, 0f); // below the shade, level with the post
            Vector3 palm = lampHand + haptics.Slots[RightPalm].offset;
            Vector3 PostAhead(float gap) => new Vector3(palm.x, 0f, palm.z + gap + PostRadius);

            Settle();
            right.localPosition = lampHand;
            Show(lamp, PostAhead(0.2f));
            Advance(1f);
            float measured = haptics.Slots[RightPalm].wallDistance;
            Check("A lamp is felt by its haptic shape: its post 0.20 m away measures 0.20 m",
                Plays(RightPalm) > 0 && Mathf.Abs(measured - 0.2f) < 0.01f,
                PlayerBlocker.ShapeLayer < 0 ? "the project has no HapticShape layer" : $"measured {measured:0.000} m | {Describe()}");

            Settle();
            right.localPosition = lampHand;
            Show(lamp, PostAhead(0.36f)); // the hand is inside the lamp's PlayerBlocker box
            Advance(2f);
            Check("Beside the post, inside the lamp's PlayerBlocker box, it stays silent", sent.Count == 0, Describe());

            Settle();
            Configure(so => so.FindProperty("furnitureCountsAsWalls").boolValue = false);
            right.localPosition = lampHand;
            Show(lamp, PostAhead(0.2f));
            Advance(2f);
            Check("Furniture Counts As Walls off: haptic shapes stay silent too", sent.Count == 0, Describe());
            Configure(so => so.FindProperty("furnitureCountsAsWalls").boolValue = true);

            // Doors
            Settle();
            Show(door, right.localPosition + new Vector3(0f, 0f, 0.2f));
            Advance(1f);
            Check("A closed door counts as a wall", Plays(RightPalm) > 0, Describe());
            Settle();
            Show(door, right.localPosition + new Vector3(0f, 0f, 0.2f));
            door.GetComponent<Collider>().enabled = false;
            Advance(1f);
            Check("A door with its collider switched off does not", sent.Count == 0, Describe());
            door.GetComponent<Collider>().enabled = true;

            Settle();
            Show(window, right.localPosition + new Vector3(0f, 0f, 0.2f));
            Advance(1f);
            Check("A window counts as a wall", Plays(RightPalm) > 0, Describe());

            // Steady at a zone edge
            Settle();
            right.localPosition = AheadOf(0.29f);
            Advance(0.5f);
            zoneChanges = 0;
            for (int k = 0; k < 10; k++)
            {
                right.localPosition = AheadOf(k % 2 == 0 ? 0.31f : 0.29f);
                Advance(0.2f);
            }
            Check("Swaying across the edge does not switch on and off", zoneChanges == 0, $"{zoneChanges} zone changes");

            // Lost tracking
            Settle();
            right.localPosition = AheadOf(0.1f);
            Advance(1f);
            right.gameObject.SetActive(false);
            Advance(0.1f);
            int afterLost = sent.Count;
            Check("Stops when the hand is no longer tracked", Stops(RightPalm) == 1, Describe());
            Advance(2f);
            Check("Stays silent until it is tracked again", sent.Count == afterLost, Describe());
            right.gameObject.SetActive(true);

            // Options
            Settle();
            Configure(so => so.FindProperty("strongerWhenCloser").boolValue = false);
            right.localPosition = AheadOf(0.28f);
            Advance(0.5f);
            int far = LastStrength(RightPalm);
            right.localPosition = AheadOf(0.12f);
            Advance(0.5f);
            int mid = LastStrength(RightPalm);
            right.localPosition = AheadOf(0.08f);
            Advance(0.5f);
            Check("Stronger When Closer off: one fixed strength per zone",
                far == near.intensity && mid == near.intensity && LastStrength(RightPalm) == close.intensity,
                $"{far}, {mid}, {LastStrength(RightPalm)}");
            Configure(so => so.FindProperty("strongerWhenCloser").boolValue = true);

            Settle();
            Configure(so => so.FindProperty("feedbackStyle").enumValueIndex = (int)StickyFeedbackStyle.AlertOnApproach);
            right.localPosition = AheadOf(0.2f);
            Advance(3f);
            int alertNear = Plays(RightPalm);
            right.localPosition = AheadOf(0.05f);
            Advance(3f);
            byte[] closeBurst = StickyProtocol.Play(0, close.pulseMs, close.burstPulses, close.gapMs, close.intensity);
            Check("Alert On Approach: one buzz near, one stronger burst close, silent in between",
                alertNear == 1 && Plays(RightPalm) == 2 && SameBytes(LastPlay(RightPalm), closeBurst), Describe());
            Configure(so => so.FindProperty("feedbackStyle").enumValueIndex = (int)StickyFeedbackStyle.ContinuousProximity);

            Settle();
            haptics.HapticsEnabled = false;
            right.localPosition = AheadOf(0.05f);
            Advance(1f);
            Check("Haptics Enabled = false keeps every Sticky silent", Plays(RightPalm) == 0, Describe());
            haptics.HapticsEnabled = true;
        }

        /// <summary>Android builds only declare Bluetooth when a scene in them uses Stickies.</summary>
        public void RunPermissionChecks()
        {
            var made = new List<GameObject>();
            GameObject Make(string name, StickyTransportMode mode, bool componentOn = true, bool active = true, bool onChild = false)
            {
                var top = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
                made.Add(top);
                GameObject host = top;
                if (onChild)
                {
                    host = new GameObject("Child") { hideFlags = HideFlags.HideAndDontSave };
                    host.transform.SetParent(top.transform, false);
                }
                var component = host.AddComponent<WallProximityHaptics>();
                using (var so = new SerializedObject(component))
                {
                    so.FindProperty("transport").intValue = (int)mode;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                component.enabled = componentOn;
                top.SetActive(active);
                return top;
            }
            bool Needs(params GameObject[] roots) => StickiesBluetoothPermissions.FindUser(roots) != null;

            try
            {
                var plain = new GameObject("Scene without Stickies") { hideFlags = HideFlags.HideAndDontSave };
                made.Add(plain);
                bool none = Needs(plain), simulated = Needs(root);
                Check("Bluetooth: not needed by a scene without Stickies, or with simulated ones",
                    !none && !simulated, $"plain={none}, simulated={simulated}");

                bool auto = Needs(Make("Auto", StickyTransportMode.Auto));
                bool ble = Needs(Make("Android BLE", StickyTransportMode.AndroidBle));
                bool child = Needs(plain, Make("On a child", StickyTransportMode.Auto, onChild: true));
                Check("Bluetooth: needed by Stickies on Auto or Android BLE, also on a child object",
                    auto && ble && child, $"auto={auto}, androidBle={ble}, child={child}");

                bool off = Needs(Make("Component off", StickyTransportMode.Auto, componentOn: false));
                bool inactive = Needs(Make("Object inactive", StickyTransportMode.Auto, active: false));
                bool bridge = Needs(Make("PC bridge", StickyTransportMode.PcBridge));
                Check("Bluetooth: not needed when the component is off, its object is inactive, or it uses the PC bridge",
                    !off && !inactive && !bridge, $"off={off}, inactive={inactive}, bridge={bridge}");

                bool forced = StickiesBluetoothPermissions.HasForceDefine("FOO;STICKIES_BLUETOOTH;BAR") &&
                              StickiesBluetoothPermissions.HasForceDefine("STICKIES_BLUETOOTH");
                bool lookalike = StickiesBluetoothPermissions.HasForceDefine("STICKIES_BLUETOOTH_OFF;FOO") ||
                                 StickiesBluetoothPermissions.HasForceDefine("");
                Check("Bluetooth: the STICKIES_BLUETOOTH scripting define forces it in", forced && !lookalike,
                    $"forced={forced}, lookalike={lookalike}");
            }
            finally
            {
                foreach (GameObject go in made)
                    if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }

            const string androidNs = "http://schemas.android.com/apk/res/android";
            var doc = new XmlDocument();
            doc.LoadXml("<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                        "<manifest xmlns:android=\"" + androidNs + "\" xmlns:tools=\"http://schemas.android.com/tools\">" +
                        "<uses-permission android:name=\"android.permission.INTERNET\" />" +
                        "<application><activity android:name=\"com.unity3d.player.UnityPlayerGameActivity\" /></application>" +
                        "</manifest>");
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("android", androidNs);
            string Attr(string element, string name, string attribute) =>
                (doc.SelectSingleNode($"/manifest/{element}[@android:name='{name}']", ns) as XmlElement)?
                .GetAttribute(attribute, androidNs);

            int added = StickiesBluetoothPermissions.Patch(doc);
            bool patched =
                added == 6 &&
                Attr("uses-permission", "android.permission.BLUETOOTH_SCAN", "usesPermissionFlags") == "neverForLocation" &&
                Attr("uses-permission", "android.permission.BLUETOOTH_CONNECT", "name") != null &&
                Attr("uses-permission", "android.permission.BLUETOOTH_CONNECT", "maxSdkVersion") == "" &&
                Attr("uses-permission", "android.permission.BLUETOOTH", "maxSdkVersion") == "30" &&
                Attr("uses-permission", "android.permission.BLUETOOTH_ADMIN", "maxSdkVersion") == "30" &&
                Attr("uses-permission", "android.permission.ACCESS_FINE_LOCATION", "maxSdkVersion") == "30" &&
                Attr("uses-feature", "android.hardware.bluetooth_le", "required") == "false" &&
                Attr("uses-permission", "android.permission.INTERNET", "name") != null &&
                doc.SelectSingleNode("/manifest/application/activity") != null &&
                doc.OuterXml.Contains("android:usesPermissionFlags=");
            Check("Manifest patch adds the Bluetooth permissions and keeps Unity's entries", patched,
                $"added {added}: {doc.OuterXml}");

            int permissions = doc.SelectNodes("/manifest/uses-permission").Count;
            int again = StickiesBluetoothPermissions.Patch(doc);
            Check("Manifest patch run twice adds nothing more",
                again == 0 && doc.SelectNodes("/manifest/uses-permission").Count == permissions,
                $"second run added {again}");
        }

        public void Fail(string name, string detail)
        {
            checks++;
            Failures++;
            lines.AppendLine($"FAIL  {name}\n      -> {detail}");
        }

        public void Dispose()
        {
            if (haptics != null) haptics.Shutdown();
            if (root != null) UnityEngine.Object.DestroyImmediate(root);
            if (wallMesh != null) UnityEngine.Object.DestroyImmediate(wallMesh);
        }

        // -------------------------------------------------------------- helpers

        private void Check(string name, bool ok, string detail)
        {
            checks++;
            if (ok)
            {
                lines.AppendLine($"PASS  {name}");
                return;
            }
            Failures++;
            lines.AppendLine($"FAIL  {name}\n      -> {detail}");
        }

        private void Advance(float seconds)
        {
            float end = clock + seconds;
            while (clock < end)
            {
                Physics.SyncTransforms();
                haptics.Tick(clock);
                clock += Step;
            }
        }

        /// <summary>Hands back to the middle of the room, waits for silence, forgets commands.</summary>
        private void Settle()
        {
            Rest();
            Advance(1.5f);
            sent.Clear();
        }

        private void Rest()
        {
            left.localPosition = LeftRest;
            right.localPosition = RightRest;
            left.localRotation = right.localRotation = Quaternion.identity;
            wardrobe.gameObject.SetActive(false);
            lamp.gameObject.SetActive(false);
            person.gameObject.SetActive(false);
            door.gameObject.SetActive(false);
            window.gameObject.SetActive(false);
        }

        /// <summary>Right hand position that puts its Stickies <paramref name="gap"/> metres short of
        /// the wall ahead (fingers pointing at it, palm down).</summary>
        private Vector3 AheadOf(float gap) =>
            new Vector3(0.25f, 1.2f, WallAhead - gap - haptics.Slots[RightPalm].offset.z);

        private static void Show(Transform item, Vector3 localPosition)
        {
            item.gameObject.SetActive(true);
            item.localPosition = localPosition;
        }

        /// <summary>Same parts as RoomGeneration.CombineChildrenMeshes plus FireProfileController: a
        /// combined non-convex wall mesh, a trigger box and a solid NoCollision box over the room.</summary>
        private void BuildRoom()
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(cube);

            var parts = new List<CombineInstance>();
            for (int tile = -2; tile < 2; tile++) // 1 m tiles, like the generator
            {
                parts.Add(WallTile(cubeMesh, new Vector3(tile + 0.5f, 1.5f, WallAhead + Thickness / 2f), new Vector3(1f, 3f, Thickness)));
                parts.Add(WallTile(cubeMesh, new Vector3(WallLeft - Thickness / 2f, 1.5f, tile + 0.5f), new Vector3(Thickness, 3f, 1f)));
            }
            wallMesh = new Mesh { name = "Stickies self-test walls", hideFlags = HideFlags.HideAndDontSave };
            wallMesh.CombineMeshes(parts.ToArray());

            Transform walls = Child(root.transform, "Walls", Vector3.zero);
            walls.gameObject.AddComponent<MeshCollider>().sharedMesh = wallMesh;
            BoxCollider fireTrigger = walls.gameObject.AddComponent<BoxCollider>();
            fireTrigger.isTrigger = true;
            fireTrigger.center = new Vector3(0f, 1.5f, 0f);
            fireTrigger.size = new Vector3(4.2f, 3f, 4.2f);

            Transform hitbox = Child(walls, "Hitbox", Vector3.zero);
            hitbox.gameObject.layer = 7; // NoCollision
            BoxCollider solid = hitbox.gameObject.AddComponent<BoxCollider>();
            solid.center = fireTrigger.center;
            solid.size = fireTrigger.size;
        }

        /// <summary>A floor lamp as Interior Prefabs/Lamp is set up: its own solid box (the fire
        /// volume), the PlayerBlocker box around the whole lamp, and a haptic shape made of a 4 cm
        /// post and a shade, both non-convex mesh colliders.</summary>
        private Transform BuildLamp()
        {
            var piece = new GameObject("Lamp(Clone)").transform;
            piece.SetParent(root.transform, false);
            var center = new Vector3(0f, LampHeight / 2f, 0f);
            var size = new Vector3(LampWidth, LampHeight, LampWidth);
            BoxCollider own = piece.gameObject.AddComponent<BoxCollider>();
            own.center = center;
            own.size = size;

            Transform blocker = Child(piece, PlayerBlocker.ObjectName, Vector3.zero);
            blocker.gameObject.layer = Mathf.Max(PlayerBlocker.Layer, 0);
            BoxCollider box = blocker.gameObject.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;

            GameObject cylinder = GameObject.CreatePrimitive(PrimitiveType.Cylinder); // 2 m tall, 1 m across
            Mesh cylinderMesh = cylinder.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(cylinder);

            Transform shape = Child(piece, PlayerBlocker.ShapeObjectName, Vector3.zero);
            ShapePart(shape, "pole_1", cylinderMesh, new Vector3(0f, 0.75f, 0f), new Vector3(PostRadius * 2f, 0.75f, PostRadius * 2f));
            ShapePart(shape, "lamp_1", cylinderMesh, new Vector3(0f, 1.67f, 0f), new Vector3(0.8f, 0.19f, 0.8f));
            return piece;
        }

        private static void ShapePart(Transform shape, string name, Mesh mesh, Vector3 position, Vector3 scale)
        {
            int layer = Mathf.Max(PlayerBlocker.ShapeLayer, 0);
            shape.gameObject.layer = layer;
            Transform part = Child(shape, name, position);
            part.localScale = scale;
            part.gameObject.layer = layer;
            part.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        private static CombineInstance WallTile(Mesh mesh, Vector3 center, Vector3 size) =>
            new CombineInstance { mesh = mesh, transform = Matrix4x4.TRS(center, Quaternion.identity, size) };

        private bool PulsesOverlap(int slot)
        {
            float busyUntil = float.NegativeInfinity;
            foreach (var command in sent.Where(c => c.slot == slot && c.payload[0] == 0x01))
            {
                if (command.time < busyUntil) return true;
                byte[] p = command.payload;
                int duration = p[2] | p[3] << 8, count = p[4], gap = p[5] | p[6] << 8;
                busyUntil = command.time + (count * duration + (count - 1) * gap) / 1000f;
            }
            return false;
        }

        private int IndexOf(StickySlot slot)
        {
            int index = 0;
            while (index < haptics.Slots.Count && haptics.Slots[index] != slot) index++;
            return index;
        }

        private void Configure(Action<SerializedObject> edit)
        {
            var so = new SerializedObject(haptics);
            edit(so);
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private int Plays(int slot) => sent.Count(s => s.slot == slot && s.payload[0] == 0x01);
        private int Stops(int slot) => sent.Count(s => s.slot == slot && s.payload[0] == 0x00);
        private int LastStrength(int slot) => LastPlay(slot) is { } payload ? payload[7] : 0;
        private byte[] LastPlay(int slot) => sent.LastOrDefault(s => s.slot == slot && s.payload[0] == 0x01).payload;

        private static bool SameBytes(byte[] a, byte[] b) => a != null && b != null && a.SequenceEqual(b);

        private string Describe()
        {
            string commands = sent.Count == 0
                ? "no commands"
                : string.Join(", ", sent.Skip(Mathf.Max(0, sent.Count - 12)).Select(s => $"t={s.time:0.00} {haptics.Slots[s.slot].label} {StickyProtocol.ToHex(s.payload)}"));
            string distances = string.Join(", ", haptics.Slots.Select(s =>
                $"{s.label}={(float.IsInfinity(s.wallDistance) ? "-" : s.wallDistance.ToString("0.00"))}/{s.zone}"));
            return $"{commands} | {distances}";
        }

        private static Transform Child(Transform parent, string name, Vector3 localPosition)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            return go.transform;
        }

        private static void AddSphere(Transform hand, float radius) =>
            hand.gameObject.AddComponent<SphereCollider>().radius = radius;

        private static Transform Box(Transform parent, string name, Vector3 size)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localScale = size;
            UnityEngine.Object.DestroyImmediate(go.GetComponent<MeshRenderer>());
            return go.transform;
        }
    }
}
