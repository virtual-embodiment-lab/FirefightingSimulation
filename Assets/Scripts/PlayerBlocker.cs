using UnityEngine;

/// <summary>
/// One static BoxCollider per piece of furniture so the VR player can't walk through it. A box is the
/// cheapest collider there is, and these sit on their own PlayerBlocker layer, which collides only with
/// the player rig's layer (Ignore Raycast), so nothing else pays for them.
///
/// The box lives on a child named PlayerBlocker because the furniture's own root BoxCollider belongs to
/// FireProfileController, which turns it into a trigger. Fire, smoke, spray, thermal and hazard code
/// leave this layer out (see Exclude and IsBlocker), so a blocker changes nothing but movement.
/// </summary>
public static class PlayerBlocker
{
    public const string LayerName = "PlayerBlocker";
    public const string ObjectName = "PlayerBlocker";

    private static int layer = int.MinValue;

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

    public static int Mask => Layer >= 0 ? 1 << Layer : 0;

    /// <summary>Removes the PlayerBlocker layer from a physics query mask.</summary>
    public static int Exclude(int mask) => mask & ~Mask;

    public static bool IsBlocker(Component component) =>
        component != null && Layer >= 0 && component.gameObject.layer == Layer;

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

    // Bounds of the piece's meshes in its own space, from each mesh's local box so rotated parts fit exactly
    private static bool TryGetLocalBounds(Transform root, out Bounds bounds)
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
