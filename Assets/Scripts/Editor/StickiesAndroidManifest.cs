using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Firefighting.Haptics.Stickies;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_ANDROID
using UnityEditor.Android;
#endif

/// <summary>
/// Decides whether an Android build needs the Bluetooth permissions the Stickies plugin
/// (Assets/Plugins/Android/StickiesBle.java) uses, and adds them to the generated manifest.
///
/// They are added only when the build uses Stickies: a scene in it has an enabled
/// Wall Proximity Haptics on an active GameObject, with Transport set to Auto or Android BLE.
/// Every other build keeps Unity's manifest as it is, so its headsets never show a Bluetooth
/// prompt. To force them in (for a component added or switched on at runtime), add the
/// STICKIES_BLUETOOTH scripting define in Player Settings > Android > Other Settings.
/// Even with the permissions in the manifest, nothing is asked at launch: the app only asks
/// when Wall Proximity Haptics starts the Android BLE transport.
/// </summary>
public static class StickiesBluetoothPermissions
{
    public const string ForceDefine = "STICKIES_BLUETOOTH";
    private const string AndroidNs = "http://schemas.android.com/apk/res/android";

    /// <summary>Scenes this build has processed so far: asset path to "uses Stickies".</summary>
    internal static readonly Dictionary<string, bool> ProcessedScenes = new();

    /// <summary>Each scene's last result, kept across builds because Unity can skip unchanged scenes.</summary>
    private const string RecordFile = "Library/StickiesBluetoothScenes.txt";

    /// <summary>Notes whether a scene being built uses Stickies, for this build and later ones.</summary>
    internal static void Record(string scenePath, bool usesStickies)
    {
        ProcessedScenes[scenePath] = usesStickies;
        if (string.IsNullOrEmpty(scenePath)) return;
        try
        {
            Dictionary<string, (string hash, bool uses)> records = LoadRecords();
            records[scenePath] = (AssetDatabase.GetAssetDependencyHash(scenePath).ToString(), usesStickies);
            File.WriteAllLines(RecordFile, records.Select(r => $"{r.Value.hash}\t{r.Value.uses}\t{r.Key}"));
        }
        catch (IOException e)
        {
            Debug.LogWarning("[Stickies] Could not save the Bluetooth scene check: " + e.Message);
        }
    }

    /// <summary>The recorded result for a scene that has not changed since it was recorded, or null.</summary>
    private static bool? Remembered(string scenePath)
    {
        if (!LoadRecords().TryGetValue(scenePath, out (string hash, bool uses) record)) return null;
        return record.hash == AssetDatabase.GetAssetDependencyHash(scenePath).ToString() ? (bool?)record.uses : null;
    }

    private static Dictionary<string, (string hash, bool uses)> LoadRecords()
    {
        var records = new Dictionary<string, (string, bool)>();
        if (!File.Exists(RecordFile)) return records;
        foreach (string line in File.ReadAllLines(RecordFile))
        {
            string[] parts = line.Split('\t');
            if (parts.Length == 3 && bool.TryParse(parts[1], out bool uses)) records[parts[2]] = (parts[0], uses);
        }
        return records;
    }

    /// <summary>True when this component will talk to Stickies over the headset's own Bluetooth.</summary>
    public static bool UsesAndroidBluetooth(WallProximityHaptics haptics)
    {
        if (haptics == null || !haptics.enabled || !haptics.gameObject.activeInHierarchy) return false;
        using var serialized = new SerializedObject(haptics);
        var mode = (StickyTransportMode)serialized.FindProperty("transport").intValue;
        return mode == StickyTransportMode.Auto || mode == StickyTransportMode.AndroidBle;
    }

    /// <summary>The first GameObject under these roots whose Stickies need Android Bluetooth, or null.</summary>
    public static GameObject FindUser(IEnumerable<GameObject> roots)
    {
        foreach (GameObject root in roots)
            foreach (WallProximityHaptics haptics in root.GetComponentsInChildren<WallProximityHaptics>(true))
                if (UsesAndroidBluetooth(haptics)) return haptics.gameObject;
        return null;
    }

    public static bool HasForceDefine(string defines) =>
        !string.IsNullOrEmpty(defines) &&
        defines.Split(';', ',', ' ').Any(define => define.Trim() == ForceDefine);

    /// <summary>
    /// Whether the build in progress needs the permissions, with the reason for the build log.
    /// Scenes Unity processed in this build are checked exactly. Unity skips scenes that have not
    /// changed since they were last built; those reuse that build's result. A skipped scene with no
    /// result on record counts if it contains the component at all, so a doubt always ends with
    /// the permissions in and Stickies working.
    /// </summary>
    public static bool NeededForBuild(out string reason)
    {
        if (HasForceDefine(PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android)))
        {
            reason = $"the {ForceDefine} scripting define is set";
            return true;
        }

        foreach (KeyValuePair<string, bool> scene in ProcessedScenes)
        {
            if (!scene.Value) continue;
            reason = $"scene {Path.GetFileNameWithoutExtension(scene.Key)} uses Wall Proximity Haptics";
            return true;
        }

        string script = ComponentScriptPath();
        foreach (string scenePath in EditorBuildSettingsScene.GetActiveSceneList(EditorBuildSettings.scenes))
        {
            if (ProcessedScenes.ContainsKey(scenePath)) continue;
            string name = Path.GetFileNameWithoutExtension(scenePath);
            bool? remembered = Remembered(scenePath);
            if (remembered == true)
            {
                reason = $"scene {name} uses Wall Proximity Haptics (unchanged since its last build)";
                return true;
            }
            if (remembered == null && script != null && AssetDatabase.GetDependencies(scenePath, true).Contains(script))
            {
                reason = $"scene {name} contains Wall Proximity Haptics";
                return true;
            }
        }

        reason = "no scene in this build uses Wall Proximity Haptics with the Auto or Android BLE transport";
        return false;
    }

    /// <summary>Adds the permissions to the manifest file. Returns how many entries were added.</summary>
    public static int Patch(string manifestPath)
    {
        var doc = new XmlDocument();
        doc.Load(manifestPath);
        int added = Patch(doc);
        if (added > 0) doc.Save(manifestPath);
        return added;
    }

    /// <summary>Adds the permissions to a loaded manifest; running it twice adds nothing more.</summary>
    public static int Patch(XmlDocument doc)
    {
        XmlElement manifest = doc.DocumentElement;
        if (manifest == null) return 0;

        int added = 0;
        // Android 12+ (API 31+). Stickies are not used to derive location.
        added += AddPermission(doc, manifest, "android.permission.BLUETOOTH_SCAN", null, "neverForLocation");
        added += AddPermission(doc, manifest, "android.permission.BLUETOOTH_CONNECT", null, null);
        // Android 11 and older.
        added += AddPermission(doc, manifest, "android.permission.BLUETOOTH", "30", null);
        added += AddPermission(doc, manifest, "android.permission.BLUETOOTH_ADMIN", "30", null);
        added += AddPermission(doc, manifest, "android.permission.ACCESS_FINE_LOCATION", "30", null);
        added += AddFeature(doc, manifest, "android.hardware.bluetooth_le");
        return added;
    }

    private static string ComponentScriptPath()
    {
        foreach (string guid in AssetDatabase.FindAssets("WallProximityHaptics t:MonoScript"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (AssetDatabase.LoadAssetAtPath<MonoScript>(path)?.GetClass() == typeof(WallProximityHaptics))
                return path;
        }
        return null;
    }

    private static int AddPermission(XmlDocument doc, XmlElement manifest, string name, string maxSdk, string flags)
    {
        foreach (XmlElement existing in manifest.GetElementsByTagName("uses-permission"))
            if (existing.GetAttribute("name", AndroidNs) == name) return 0;

        XmlElement element = doc.CreateElement("uses-permission");
        SetAndroid(doc, element, "name", name);
        if (maxSdk != null) SetAndroid(doc, element, "maxSdkVersion", maxSdk);
        if (flags != null) SetAndroid(doc, element, "usesPermissionFlags", flags);
        manifest.PrependChild(element);
        return 1;
    }

    private static int AddFeature(XmlDocument doc, XmlElement manifest, string name)
    {
        foreach (XmlElement existing in manifest.GetElementsByTagName("uses-feature"))
            if (existing.GetAttribute("name", AndroidNs) == name) return 0;

        XmlElement element = doc.CreateElement("uses-feature");
        SetAndroid(doc, element, "name", name);
        SetAndroid(doc, element, "required", "false"); // the app still installs without BLE
        manifest.PrependChild(element);
        return 1;
    }

    /// <summary>Writes android:attr with the explicit prefix so the saved XML stays readable by aapt.</summary>
    private static void SetAndroid(XmlDocument doc, XmlElement element, string localName, string value)
    {
        XmlAttribute attribute = doc.CreateAttribute("android", localName, AndroidNs);
        attribute.Value = value;
        element.Attributes.Append(attribute);
    }
}

/// <summary>Notes which scenes of the build in progress use Stickies.</summary>
public sealed class StickiesBuildSceneScan : IPreprocessBuildWithReport, IProcessSceneWithReport
{
    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report) => StickiesBluetoothPermissions.ProcessedScenes.Clear();

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null) return; // entering Play mode, not a build
        StickiesBluetoothPermissions.Record(scene.path,
            StickiesBluetoothPermissions.FindUser(scene.GetRootGameObjects()) != null);
    }
}

#if UNITY_ANDROID
/// <summary>Adds the permissions to the generated Android manifest when the build uses Stickies.</summary>
public sealed class StickiesAndroidManifest : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 100;

    public void OnPostGenerateGradleAndroidProject(string unityLibraryPath)
    {
        if (!StickiesBluetoothPermissions.NeededForBuild(out string reason))
        {
            Debug.Log($"[Stickies] Bluetooth permissions left out of the Android manifest: {reason}. " +
                      $"Add the {StickiesBluetoothPermissions.ForceDefine} scripting define to force them in.");
            return;
        }

        string manifestPath = Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml");
        if (!File.Exists(manifestPath))
        {
            Debug.LogWarning($"[Stickies] Android manifest not found at {manifestPath}; Bluetooth permissions not added.");
            return;
        }

        StickiesBluetoothPermissions.Patch(manifestPath);
        Debug.Log($"[Stickies] Bluetooth permissions added to the Android manifest: {reason}.");
    }
}
#endif
