// Emergency exit door for one simulator exit (index into ExitManager.exits = simulator exit id).
// Interact() (desktop click on the door, VR trigger on the controller ray, dashboard button) sends a toggle
// to the simulator via the driver. The door does NOT animate on the request alone: it follows the exit state
// the simulator reports in every state frame (exitMask), so what you see is what the simulation is using.
// While a request is in flight the status shows "UPDATING ROUTES". Open: leaves swing out, sign and status
// light green, green floor arrow. Closed: leaves shut, sign and light red, red X on the floor.
using UnityEngine;

namespace Evac
{
    public class EmergencyExitDoor : MonoBehaviour, IEvacInteractable
    {
        public EvacBuildingDriver driver;
        public int exitIndex;
        public string exitName = "Exit";
        [Header("Animated parts")]
        public Transform leftLeafHinge, rightLeafHinge;
        [Tooltip("Degrees the leaves swing outwards when open")] public float openAngle = 95f;
        public float swingSpeed = 2.4f;
        [Header("State visuals")]
        public Renderer[] signPanels;        // emissive EXIT sign faces
        public Renderer statusLamp;
        public Light statusLight;
        public Renderer openMarker, closedMarker;
        public TMPro.TMP_Text statusText;
        public Renderer[] hoverHighlight;     // push bars
        [Header("Colours")]
        public Color openColor = new Color(0.1f, 1f, 0.35f);
        public Color closedColor = new Color(1f, 0.12f, 0.08f);
        public Color pendingColor = new Color(1f, 0.7f, 0.1f);

        public bool IsOpen { get; private set; } = true;
        public bool Pending => Time.unscaledTime < pendingUntil;
        public string InteractionLabel => (IsOpen ? "Close " : "Open ") + exitName;
        public float InteractionRange => 8f;

        float swing = 1f; // 0 shut .. 1 open
        float pendingUntil; bool hover; bool lastShown = true; bool first = true;
        MaterialPropertyBlock mpb;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor"), BaseId = Shader.PropertyToID("_BaseColor");

        void Start() { if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>(); mpb = new MaterialPropertyBlock(); Apply(true, true); }

        public void Interact()
        {
            if (!driver || driver.Scene == null) return;
            pendingUntil = Time.unscaledTime + 1.5f;
            driver.SetExit(exitIndex, !IsOpen);
        }

        public void SetHover(bool on) { hover = on; ApplyHover(); }

        void Update()
        {
            bool open = driver && driver.Scene != null ? driver.ExitOpen(exitIndex) : true;
            if (open != IsOpen) { IsOpen = open; pendingUntil = 0; }
            float target = IsOpen ? 1f : 0f;
            swing = Mathf.MoveTowards(swing, target, swingSpeed * Time.deltaTime);
            float e = Mathf.SmoothStep(0, 1, swing) * openAngle;
            if (leftLeafHinge) leftLeafHinge.localRotation = Quaternion.Euler(0, -e, 0);
            if (rightLeafHinge) rightLeafHinge.localRotation = Quaternion.Euler(0, e, 0);
            if (first || lastShown != IsOpen || Pending) { Apply(IsOpen, false); lastShown = IsOpen; first = false; }
            if (statusLight) statusLight.intensity = (IsOpen ? 1.2f : 2.2f) * (IsOpen ? 1f : 0.65f + 0.35f * Mathf.Sin(Time.time * 6f));
        }

        void Apply(bool open, bool instant)
        {
            if (mpb == null) mpb = new MaterialPropertyBlock();
            if (instant) swing = open ? 1 : 0;
            Color c = Pending ? pendingColor : open ? openColor : closedColor;
            if (signPanels != null) foreach (var r in signPanels) if (r) SetEmission(r, c * 2.2f, c);
            if (statusLamp) SetEmission(statusLamp, c * 4f, c);
            if (statusLight) statusLight.color = c;
            if (openMarker) openMarker.enabled = open;
            if (closedMarker) closedMarker.enabled = !open;
            if (statusText) { statusText.text = Pending ? "UPDATING ROUTES" : open ? "EXIT OPEN" : "EXIT CLOSED"; statusText.color = c; }
        }

        void SetEmission(Renderer r, Color emission, Color baseColor)
        {
            r.GetPropertyBlock(mpb);
            mpb.SetColor(EmissionId, emission);
            mpb.SetColor(BaseId, baseColor * 0.6f);
            r.SetPropertyBlock(mpb);
        }

        void ApplyHover()
        {
            if (hoverHighlight == null) return;
            foreach (var r in hoverHighlight)
            {
                if (!r) continue; r.GetPropertyBlock(mpb);
                mpb.SetColor(EmissionId, hover ? new Color(0.9f, 0.8f, 0.3f) * 1.5f : Color.black);
                r.SetPropertyBlock(mpb);
            }
        }
    }
}
