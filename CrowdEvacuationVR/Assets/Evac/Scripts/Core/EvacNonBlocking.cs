// Marker: this object (and its children) is visual only. The layout exporter (EvacSceneExporter) does not
// turn it into simulator walls, so floors, ceilings, chairs, overlays, signage and decor never block agents.
// Physical obstacles are the explicit BoxColliders under Building/Collision instead.
using UnityEngine;

namespace Evac
{
    [DisallowMultipleComponent]
    public class EvacNonBlocking : MonoBehaviour { }

    /// <summary>Something the desktop pointer or a VR controller ray can activate (exit doors, world-space buttons).</summary>
    public interface IEvacInteractable
    {
        void Interact();
        void SetHover(bool on);
        string InteractionLabel { get; }
        /// <summary>Maximum ray distance (m) from which this can be used in VR.</summary>
        float InteractionRange { get; }
    }
}
