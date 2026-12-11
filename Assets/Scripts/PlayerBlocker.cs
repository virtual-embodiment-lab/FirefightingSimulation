using UnityEngine;

/// <summary>
/// Stand-in colliders for furniture, on two layers of their own:
///
/// * PlayerBlocker: one static BoxCollider per piece so the VR player can't walk through it. A box is the
///   cheapest collider there is, and this layer collides only with the player rig's layer (Ignore Raycast),
///   so nothing else pays for it.
/// * HapticShape: for intricate pieces (lamps, tables, chairs, the vase), mesh colliders that follow the
///   real shape, saved in the prefab on a child named HapticShape (Tools > Player Blockers > Add Haptic
///   Shape To Selection). This layer collides with nothing. Only the Stickies' wall haptics read it, so a
///   hand feels a lamp post rather than a box around the whole lamp, while walking still stops at the box.
///
/// Both live on children because the furniture's own root BoxCollider belongs to FireProfileController,
/// which turns it into a trigger. Fire, smoke, spray, thermal and hazard code leave both layers out (see
/// Exclude and IsBlocker), so these colliders change nothing but movement and haptics.
/// </summary>
public static class PlayerBlocker
{
    public const string LayerName = "PlayerBlocker";
    public const string ObjectName = "PlayerBlocker";
    public const string ShapeLayerName = "HapticShape";
    public const string ShapeObjectName = "HapticShape";

    private static int layer = int.MinValue;
    private static int shapeLayer = int.MinValue;

    /// <summary>The PlayerBlocker layer, or -1 if the project doesn't define it.</summary>
    public static int Layer
    {
        get
        {
            if (layer == int.MinValue)
                layer = LayerMask.NameToLayer(LayerName);
            return layer;
        }
    }

    /// <summary>The HapticShape layer, or -1 if the project doesn't define it.</summary>
    public static int ShapeLayer
    {
        get
        {
            if (shapeLayer == int.MinValue)
                shapeLayer = LayerMask.NameToLayer(ShapeLayerName);
            return shapeLayer;
        }
    }

    /// <summary>Both stand-in layers: the PlayerBlocker boxes and the haptic shapes.</summary>
    public static int Mask => (Layer >= 0 ? 1 << Layer : 0) | (ShapeLayer >= 0 ? 1 << ShapeLayer : 0);

    /// <summary>Removes the PlayerBlocker and HapticShape layers from a physics query mask.</summary>
    public static int Exclude(int mask) => mask & ~Mask;

    /// <summary>True for a furniture stand-in: a PlayerBlocker box or part of a haptic shape.</summary>
    public static bool IsBlocker(Component component) =>
        component != null && (Mask & (1 << component.gameObject.layer)) != 0;

    /// <summary>True for part of a haptic shape.</summary>
    public static bool IsShape(Component component) =>
        component != null && ShapeLayer >= 0 && component.gameObject.layer == ShapeLayer;

    /// <summary>True when a piece of furniture carries an active haptic shape with a collider in it.</summary>
    public static bool HasShape(Transform piece)
    {
        Transform shape = piece != null ? piece.Find(ShapeObjectName) : null;
        return shape != null && shape.gameObject.activeSelf && shape.GetComponentInChildren<Collider>() != null;
    }

    /// <summary>
    /// Gives a piece of furniture a blocker box fitted to its meshes, or refits the one it has.
    /// Returns null when the piece has no meshes to fit.
    /// </summary>
    public static BoxCollider AddTo(GameObject piece)
    {
        if (piece == null || Layer < 0)
            return null;

        if (!TryGetLocalBounds(piece.transform, out Bounds bounds))
            return null;

        Transform existing = piece.transform.Find(ObjectName);
        GameObject blocker = existing != null ? existing.gameObject : new GameObject(ObjectName);
        blocker.layer = Layer;
        blocker.transform.SetParent(piece.transform, false);
        blocker.transform.localPosition = Vector3.zero;
        blocker.transform.localRotation = Quaternion.identity;
        blocker.transform.localScale = Vector3.one;

        BoxCollider box = blocker.GetComponent<BoxCollider>();
        if (box == null)
            box = blocker.AddComponent<BoxCollider>();

        box.isTrigger = false;
        box.center = bounds.center;
        box.size = Vector3.Max(bounds.size, Vector3.one * 0.01f);
        return box;
    }

    /// <summary>Bounds of the piece's meshes in its own space, from each mesh's local box so rotated parts fit exactly.</summary>
    public static bool TryGetLocalBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        bool found = false;

        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                continue;

            Bounds local = renderer.localBounds;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 offset = new Vector3(
                    (corner & 1) == 0 ? -local.extents.x : local.extents.x,
                    (corner & 2) == 0 ? -local.extents.y : local.extents.y,
                    (corner & 4) == 0 ? -local.extents.z : local.extents.z);
                Vector3 point = root.InverseTransformPoint(renderer.transform.TransformPoint(local.center + offset));

                if (found)
                {
                    bounds.Encapsulate(point);
                }
                else
                {
                    bounds = new Bounds(point, Vector3.zero);
                    found = true;
                }
            }
        }

        return found;
    }
}
