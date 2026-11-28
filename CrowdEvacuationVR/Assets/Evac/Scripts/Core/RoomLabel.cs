// Room identity: name, number and floor-plan bounds (world XZ). Used for door plaques, captions
// ("FIRE in the Open-Plan Office") and the dashboard. Placed by the building generator.
using UnityEngine;

namespace Evac
{
    public class RoomLabel : MonoBehaviour
    {
        public string roomName = "Room";
        public string roomNumber = "";
        public Rect bounds; // world x / z

        public bool Contains(Vector3 p) => bounds.Contains(new Vector2(p.x, p.z));

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.2f, 0.8f, 1f, 0.6f);
            Gizmos.DrawWireCube(new Vector3(bounds.center.x, 1.5f, bounds.center.y), new Vector3(bounds.width, 3f, bounds.height));
        }
    }
}
