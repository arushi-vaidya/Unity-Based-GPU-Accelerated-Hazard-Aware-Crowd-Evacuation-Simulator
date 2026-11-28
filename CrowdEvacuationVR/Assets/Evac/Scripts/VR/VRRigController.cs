// OpenXR first-person rig (Input System XR bindings; works with any OpenXR controller profile).
//   Head / hands: TrackedPoseDriver (centre eye, controller grip poses), configured here at runtime.
//   Left stick: smooth locomotion (head-relative, 1.6 m/s, with CharacterController collisions).
//   Right stick: left/right = 30 degree snap turn; push forward = teleport arc, release to teleport.
//   Right trigger: use what the controller ray points at (exit doors within 8 m, world-space UI buttons).
//   Right grip on the floor: start a fire there (if fire placement is enabled on the driver).
//   Left X / menu button: show / hide the wrist dashboard.
// The rig height follows the headset (seated or standing) and the camera never clips: near plane 0.05 m.
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

namespace Evac
{
    [RequireComponent(typeof(CharacterController))]
    public class VRRigController : MonoBehaviour
    {
        public Camera head;
        public Transform leftHand, rightHand;
        public LineRenderer pointerLine;
        public Transform reticle;
        public GameObject wristMenu;
        public EvacBuildingDriver driver;
        [Header("Locomotion")]
        public float moveSpeed = 1.6f;
        public float snapTurnDegrees = 30f;
        public float teleportRange = 12f;
        public LayerMask teleportMask = ~0;
        [Header("Pointer")]
        public float pointerLength = 10f;
        public Color pointerIdle = new Color(1, 1, 1, 0.35f), pointerActive = new Color(0.2f, 1f, 0.5f, 0.9f), pointerFire = new Color(1f, 0.45f, 0.1f, 0.9f);

        public string HoverHint { get; private set; } = "";
        CharacterController cc;
        InputAction move, turn, trigger, grip, menu;
        bool turnReady = true, teleporting; Vector3 teleportTarget; bool teleportValid;
        IEvacInteractable hovered; float vy;
        readonly Vector3[] arc = new Vector3[30];

        void Awake()
        {
            cc = GetComponent<CharacterController>();
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (head) { head.nearClipPlane = 0.05f; Pose(head.gameObject, "<XRHMD>/centerEyePosition", "<XRHMD>/centerEyeRotation"); }
            if (leftHand) Pose(leftHand.gameObject, "<XRController>{LeftHand}/devicePosition", "<XRController>{LeftHand}/deviceRotation");
            if (rightHand) Pose(rightHand.gameObject, "<XRController>{RightHand}/devicePosition", "<XRController>{RightHand}/deviceRotation");
            move = new InputAction("Move", InputActionType.Value, "<XRController>{LeftHand}/{Primary2DAxis}");
            turn = new InputAction("Turn", InputActionType.Value, "<XRController>{RightHand}/{Primary2DAxis}");
            trigger = new InputAction("Use", InputActionType.Button, "<XRController>{RightHand}/{TriggerButton}");
            grip = new InputAction("Ignite", InputActionType.Button, "<XRController>{RightHand}/{GripButton}");
            menu = new InputAction("Menu", InputActionType.Button, "<XRController>{LeftHand}/{PrimaryButton}");
            menu.AddBinding("<XRController>{LeftHand}/{MenuButton}");
            cc.radius = 0.25f; cc.stepOffset = 0.3f; cc.skinWidth = 0.02f;
        }

        static void Pose(GameObject go, string pos, string rot)
        {
            var t = go.GetComponent<TrackedPoseDriver>() ?? go.AddComponent<TrackedPoseDriver>();
            t.positionInput = new InputActionProperty(new InputAction(binding: pos, expectedControlType: "Vector3"));
            t.rotationInput = new InputActionProperty(new InputAction(binding: rot, expectedControlType: "Quaternion"));
            t.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            t.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
            t.positionInput.action.Enable(); t.rotationInput.action.Enable();
        }

        void OnEnable() { foreach (var a in new[] { move, turn, trigger, grip, menu }) a?.Enable(); if (wristMenu) wristMenu.SetActive(true); }
        void OnDisable() { foreach (var a in new[] { move, turn, trigger, grip, menu }) a?.Disable(); hovered?.SetHover(false); hovered = null; }

        void Update()
        {
            FitBodyToHead();
            Locomotion();
            Pointer();
            if (menu.WasPressedThisFrame() && wristMenu) wristMenu.SetActive(!wristMenu.activeSelf);
        }

        void FitBodyToHead()
        {
            if (!head) return;
            var local = transform.InverseTransformPoint(head.transform.position);
            float hgt = Mathf.Clamp(local.y, 1.0f, 2.1f);
            cc.height = hgt; cc.center = new Vector3(local.x, hgt / 2 + cc.skinWidth, local.z);
        }

        void Locomotion()
        {
            Vector2 m = move.ReadValue<Vector2>();
            var fwd = head ? Vector3.ProjectOnPlane(head.transform.forward, Vector3.up).normalized : transform.forward;
            var right = Vector3.Cross(Vector3.up, fwd);
            var v = (fwd * m.y + right * m.x) * moveSpeed * (m.sqrMagnitude > 0.02f ? 1 : 0);
            vy = cc.isGrounded ? -1f : vy - 9.81f * Time.deltaTime;
            v.y = vy;
            cc.Move(v * Time.deltaTime);

            Vector2 t = turn.ReadValue<Vector2>();
            if (Mathf.Abs(t.x) > 0.75f && turnReady && !teleporting)
            {
                turnReady = false;
                var pivot = head ? head.transform.position : transform.position;
                transform.RotateAround(pivot, Vector3.up, Mathf.Sign(t.x) * snapTurnDegrees);
            }
            if (Mathf.Abs(t.x) < 0.3f) turnReady = true;

            if (t.y > 0.7f) { teleporting = true; TeleportArc(); }
            else if (teleporting)
            {
                teleporting = false;
                if (teleportValid)
                {
                    var headOffset = head ? Vector3.ProjectOnPlane(head.transform.position - transform.position, Vector3.up) : Vector3.zero;
                    cc.enabled = false; transform.position = teleportTarget - headOffset; cc.enabled = true;
                    Haptic(0.3f, 0.05f);
                }
            }
        }

        void TeleportArc()
        {
            teleportValid = false;
            if (!rightHand || !pointerLine) return;
            Vector3 p = rightHand.position, vel = rightHand.forward * 7f; int count = 0;
            for (int i = 0; i < arc.Length; i++)
            {
                arc[count++] = p;
                var next = p + vel * 0.05f; vel += Physics.gravity * 0.05f;
                if (Physics.Linecast(p, next, out var hit, teleportMask, QueryTriggerInteraction.Ignore))
                {
                    arc[count++] = hit.point;
                    teleportValid = hit.normal.y > 0.8f && Vector3.Distance(transform.position, hit.point) < teleportRange;
                    teleportTarget = hit.point;
                    break;
                }
                p = next;
            }
            pointerLine.positionCount = count; pointerLine.SetPositions(arc);
            SetLineColor(teleportValid ? pointerActive : new Color(1, 0.2f, 0.2f, 0.6f));
            if (reticle) { reticle.gameObject.SetActive(teleportValid); reticle.position = teleportTarget + Vector3.up * 0.01f; reticle.rotation = Quaternion.identity; }
        }

        void Pointer()
        {
            if (teleporting || !rightHand || !pointerLine) return;
            var ray = new Ray(rightHand.position, rightHand.forward);
            IEvacInteractable hit = null; float len = pointerLength; bool floor = false; Vector3 point = ray.GetPoint(len);
            HoverHint = "";
            if (Physics.Raycast(ray, out var h, 40f, ~0, QueryTriggerInteraction.Collide))
            {
                var it = h.transform.GetComponentInParent<IEvacInteractable>();
                if (it != null && h.distance <= it.InteractionRange) { hit = it; HoverHint = "Trigger: " + it.InteractionLabel; }
                else if (driver && driver.clickToIgnite && h.normal.y > 0.6f && h.point.y - driver.floorY < 1.2f && h.distance < 15f) { floor = true; HoverHint = "Grip: start a fire here"; }
                len = Mathf.Min(h.distance, 40f); point = h.point;
            }
            if (hit != hovered) { hovered?.SetHover(false); hovered = hit; hovered?.SetHover(true); if (hit != null) Haptic(0.12f, 0.02f); }
            pointerLine.positionCount = 2; pointerLine.SetPosition(0, ray.origin); pointerLine.SetPosition(1, ray.GetPoint(len));
            SetLineColor(hit != null ? pointerActive : floor ? pointerFire : pointerIdle);
            if (reticle) { reticle.gameObject.SetActive(hit != null || floor); reticle.position = point + Vector3.up * 0.01f; }
            if (trigger.WasPressedThisFrame() && hit != null) { hit.Interact(); Haptic(0.6f, 0.12f); }
            if (grip.WasPressedThisFrame() && floor && hit == null) { driver.IgniteWorld(point); Haptic(0.8f, 0.2f); }
        }

        void SetLineColor(Color c) { pointerLine.startColor = c; pointerLine.endColor = new Color(c.r, c.g, c.b, 0); }

        static void Haptic(float amp, float dur)
        {
            var dev = InputSystem.GetDevice<XRControllerWithRumble>(UnityEngine.InputSystem.CommonUsages.RightHand);
            dev?.SendImpulse(amp, dur);
        }
    }
}
