// Minimal stand-ins for the project code the Stickies use, so they compile in an empty project.
// Only the members WallProximityHaptics touches are present.
using UnityEngine;

public static class MonitorMode { public static bool IsActive => false; }

public class HandTrackingAvatarTarget : MonoBehaviour
{
    public bool IsTracked => true;
    public bool IsLeftHand => false;
    public Quaternion HandRotation => transform.rotation;
}
