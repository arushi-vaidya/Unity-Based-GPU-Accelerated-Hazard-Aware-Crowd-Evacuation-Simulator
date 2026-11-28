// Slow cinematic orbit around the building for the main-menu backdrop.
using UnityEngine;

namespace Evac
{
    public class MenuCameraOrbit : MonoBehaviour
    {
        public Vector3 pivot = new Vector3(24, 0, 15);
        public float radius = 46f, height = 24f, degreesPerSecond = 3f, lookHeight = 0f;
        float angle = 200f;
        void LateUpdate()
        {
            angle += degreesPerSecond * Time.deltaTime;
            var off = Quaternion.Euler(0, angle, 0) * new Vector3(0, 0, -radius);
            transform.position = pivot + off + Vector3.up * height;
            transform.LookAt(pivot + Vector3.up * lookHeight);
        }
    }
}
