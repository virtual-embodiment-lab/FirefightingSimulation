using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// All fires on this floor share the same room boundaries. The airflow simulation still probes
// for obstacles, but doesn't need to reconstruct walls from a different grid for every ignition.
public sealed class GeneratedSmokeFloor : MonoBehaviour
{
    [System.Serializable]
    private struct Section
    {
        public Bounds local;
        public int group;
    }

    [SerializeField, HideInInspector] private List<Section> sections = new();
    private List<SmokeRoomClipVolumes.Room> boxes;

    public void AddRoom(RoomGeneration.RoomData room, int group, float height)
    {
        // Decompose irregular tile sets into non-overlapping rectangles, retaining the room ID.
        var remaining = new HashSet<Vector2Int>(room.Tiles);
        foreach (var tile in room.Tiles.OrderBy(t => t.y).ThenBy(t => t.x))
        {
            if (!remaining.Contains(tile)) continue;
            int right = tile.x;
            while (remaining.Contains(new Vector2Int(right + 1, tile.y))) right++;
            int end = tile.y;
            while (true)
            {
                int x = tile.x;
                while (x <= right && remaining.Contains(new Vector2Int(x, end))) x++;
                if (x <= right) break;
                for (x = tile.x; x <= right; x++) remaining.Remove(new Vector2Int(x, end));
                end++;
            }

            var center = new Vector3((tile.x + right) * 0.5f, room.RoomObject.transform.position.y + height * 0.5f,
                                     (tile.y + end - 1) * 0.5f);
            var size = new Vector3(right - tile.x + 1, height, end - tile.y);
            sections.Add(new Section { group = group, local = new Bounds(transform.InverseTransformPoint(center), size) });
        }
        boxes = null;
    }

    public List<SmokeRoomClipVolumes.Room> Boxes
    {
        get
        {
            if (boxes != null) return boxes;
            boxes = new List<SmokeRoomClipVolumes.Room>(sections.Count);
            foreach (var section in sections)
            {
                boxes.Add(new SmokeRoomClipVolumes.Room
                {
                    center = transform.TransformPoint(section.local.center),
                    halfSize = Vector3.Scale(section.local.extents, transform.lossyScale) +
                               Vector3.one * SmokeRoomClipVolumes.EdgeFade,
                    right = transform.right,
                    group = section.group
                });
            }
            return boxes;
        }
    }
}
