// Makes a uGUI Button on a world-space canvas usable by the VR controller ray: adds a thin BoxCollider that
// matches the button's rect, and Interact() invokes the button's onClick (same handlers as the desktop UI).
using UnityEngine;
using UnityEngine.UI;

namespace Evac
{
    [RequireComponent(typeof(Button))]
    public class WorldButton : MonoBehaviour, IEvacInteractable
    {
        public float range = 3f;
        Button button; Graphic target; Color baseColor;
        public string InteractionLabel { get { var t = GetComponentInChildren<TMPro.TMP_Text>(); return t ? t.text : name; } }
        public float InteractionRange => range;

        void Awake()
        {
            button = GetComponent<Button>(); target = button.targetGraphic; if (target) baseColor = target.color;
            var rt = (RectTransform)transform;
            var bc = GetComponent<BoxCollider>() ?? gameObject.AddComponent<BoxCollider>();
            bc.size = new Vector3(rt.rect.width, rt.rect.height, 8f); bc.center = new Vector3((0.5f - rt.pivot.x) * rt.rect.width, (0.5f - rt.pivot.y) * rt.rect.height, 0);
            bc.isTrigger = true;
        }

        public void Interact() { if (button && button.interactable) button.onClick.Invoke(); }
        public void SetHover(bool on) { if (target) target.color = on ? Color.Lerp(baseColor, Color.white, 0.25f) : baseColor; }
    }
}
