using System.Linq;
using Normal.Realtime;
using UnityEngine;

public class PushPhysics : MonoBehaviour
{
    [Tooltip("Only push these loose items. Leave empty for the original demo behaviour.")]
    [SerializeField] Rigidbody[] looseItems = System.Array.Empty<Rigidbody>();
    [SerializeField, Min(0f)] float pushPower = 2f;
    [SerializeField] Realtime room;

    public void IncludeGeneratedItems(Rigidbody[] items, Realtime session)
    {
        if (isActiveAndEnabled) OnDisable();
        looseItems = looseItems.Concat(items).Where(body => body != null).Distinct().ToArray();
        if (room == null) room = session;
        if (isActiveAndEnabled) OnEnable();
    }

    void OnEnable()
    {
        if (room == null)
        {
            UpdateSync(null);
            return;
        }

        room.didConnectToRoom += UpdateSync;
        room.didDisconnectFromRoom += UpdateSync;
        UpdateSync(room);
    }

    void OnDisable()
    {
        if (room == null)
            return;

        room.didConnectToRoom -= UpdateSync;
        room.didDisconnectFromRoom -= UpdateSync;
    }

    // An unowned RealtimeTransform would otherwise pull a kicked item back
    // to its last shared position during offline play.
    void UpdateSync(Realtime session)
    {
        foreach (var item in looseItems)
            if (item != null && item.TryGetComponent(out RealtimeTransform sync))
                sync.enabled = session != null && session.connected;
    }

    void OnControllerColliderHit(ControllerColliderHit hit)
    {
        var body = hit.collider.attachedRigidbody;
        if (body == null || body.isKinematic || hit.moveDirection.y < -0.3f)
            return;

        if (looseItems.Length > 0 && System.Array.IndexOf(looseItems, body) < 0)
            return;

        // A sleeping prop is unowned. Let the first player to bump it drive
        // the slide until it settles, without taking it from another player.
        if (room != null && room.connected && body.TryGetComponent(out RealtimeTransform sync))
        {
            if (sync.isOwnedRemotelyInHierarchy)
                return;
            if (sync.isUnownedSelf)
                sync.RequestOwnership();
        }

        // Set a speed rather than stacking impulses on every controller step.
        Vector3 push = hit.moveDirection;
        push.y = 0f;
        body.linearVelocity = push * pushPower;
    }
}
