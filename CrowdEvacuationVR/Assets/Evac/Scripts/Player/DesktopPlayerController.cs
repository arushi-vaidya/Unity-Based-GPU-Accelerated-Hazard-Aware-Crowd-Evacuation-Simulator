// Desktop (no headset) viewer for demonstrations.
//   Walk     first person with collisions (CharacterController), eye height 1.65 m.
//   Fly      free camera, Q / E down / up, no collisions.
//   Overview orbit camera above the building; ceilings hidden so the crowd, fire and heat-map are visible.
// Look around: hold the right mouse button, or press Tab to lock the mouse (crosshair; clicks act at the centre).
// Speed: WASD / arrows move; Shift faster, Ctrl slower (precise); mouse wheel changes the base speed.
// C cycles Walk -> Fly -> Overview. Clicks: an exit door toggles it, the floor starts a fire there (driver).
using UnityEngine;

namespace Evac
{
    [RequireComponent(typeof(CharacterController))]
    public class DesktopPlayerController : MonoBehaviour
    {
        public enum Mode { Walk, Fly, Overview }
        public Camera viewCamera;
        public EvacBuildingDriver driver;
        public Mode mode = Mode.Walk;
        [Header("Movement")]
        public float walkSpeed = 2.0f;
        public float minSpeed = 0.4f, maxSpeed = 10f;
        public float fastMultiplier = 2.2f, slowMultiplier = 0.35f;
        public float eyeHeight = 1.65f;
        [Header("Look")]
        public float lookSensitivity = 2.0f;
        public float lookSmoothing = 0.06f;
        [Header("Overview")]
        public Vector3 overviewPivot = new Vector3(24, 0, 15);
        public float overviewDistance = 52f;
        public float overviewPitch = 58f;
        public string ceilingLayer = "Ceiling";

        public bool MouseLocked { get; private set; }
        public float CurrentSpeed { get; private set; }
        public string HoverHint { get; private set; } = "";
        public event System.Action<Mode> ModeChanged;

        CharacterController cc;
        float yaw, pitch, yawV, pitchV, targetYaw, targetPitch, vy;
        float ovYaw = 0, ovPitch, ovDist;
        Vector3 walkPos; IEvacInteractable hovered;
        int ceilingMask;

        void Awake()
        {
            cc = GetComponent<CharacterController>();
            if (!viewCamera) viewCamera = GetComponentInChildren<Camera>();
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            int l = LayerMask.NameToLayer(ceilingLayer); ceilingMask = l >= 0 ? 1 << l : 0;
            var e = transform.eulerAngles; yaw = targetYaw = e.y; pitch = targetPitch = 0;
            ovPitch = overviewPitch; ovDist = overviewDistance;
            cc.height = 1.75f; cc.radius = 0.28f; cc.center = new Vector3(0, 0.875f, 0); cc.stepOffset = 0.35f; cc.slopeLimit = 50f;
            if (viewCamera) viewCamera.transform.localPosition = new Vector3(0, eyeHeight, 0);
        }

        void OnEnable() { if (driver) driver.pointerRay = PointerRay; ApplyMode(); }
        void OnDisable() { if (driver && driver.pointerRay == (System.Func<Ray>)PointerRay) driver.pointerRay = null; SetLocked(false); }

        public Ray PointerRay() => MouseLocked ? viewCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f)) : viewCamera.ScreenPointToRay(Input.mousePosition);

        public void SetMode(Mode m) { if (m == mode) return; if (mode == Mode.Walk) walkPos = transform.position; mode = m; ApplyMode(); ModeChanged?.Invoke(mode); }
        public void CycleMode() => SetMode(mode == Mode.Walk ? Mode.Fly : mode == Mode.Fly ? Mode.Overview : Mode.Walk);

        void ApplyMode()
        {
            if (!viewCamera) return;
            cc.enabled = mode == Mode.Walk;
            if (mode == Mode.Overview) { viewCamera.cullingMask &= ~ceilingMask; SetLocked(false); }
            else viewCamera.cullingMask |= ceilingMask;
            if (mode == Mode.Walk && walkPos != Vector3.zero) { cc.enabled = false; transform.position = walkPos; cc.enabled = true; }
            if (mode != Mode.Overview) viewCamera.transform.localPosition = new Vector3(0, eyeHeight, 0);
        }

        void SetLocked(bool on)
        {
            MouseLocked = on;
            Cursor.lockState = on ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !on;
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.Tab) && mode != Mode.Overview) SetLocked(!MouseLocked);
            if (Input.GetKeyDown(KeyCode.Escape)) SetLocked(false);
            if (Input.GetKeyDown(KeyCode.C)) CycleMode();
            float wheel = Input.mouseScrollDelta.y;
            if (mode == Mode.Overview) UpdateOverview(wheel); else UpdateFirstPerson(wheel);
            UpdateHover();
        }

        void UpdateFirstPerson(float wheel)
        {
            if (Mathf.Abs(wheel) > 0.01f) walkSpeed = Mathf.Clamp(walkSpeed * (wheel > 0 ? 1.15f : 1 / 1.15f), minSpeed, maxSpeed);
            bool look = MouseLocked || Input.GetMouseButton(1);
            if (look)
            {
                targetYaw += Input.GetAxisRaw("Mouse X") * lookSensitivity;
                targetPitch = Mathf.Clamp(targetPitch - Input.GetAxisRaw("Mouse Y") * lookSensitivity, -85f, 85f);
            }
            yaw = Mathf.SmoothDampAngle(yaw, targetYaw, ref yawV, lookSmoothing);
            pitch = Mathf.SmoothDampAngle(pitch, targetPitch, ref pitchV, lookSmoothing);
            transform.rotation = Quaternion.Euler(0, yaw, 0);
            viewCamera.transform.localRotation = Quaternion.Euler(pitch, 0, 0);

            float speed = walkSpeed * (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? fastMultiplier : 1f)
                                    * (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.LeftAlt) ? slowMultiplier : 1f);
            CurrentSpeed = speed;
            var inp = new Vector3(Axis(KeyCode.D, KeyCode.A, KeyCode.RightArrow, KeyCode.LeftArrow), 0, Axis(KeyCode.W, KeyCode.S, KeyCode.UpArrow, KeyCode.DownArrow));
            inp = Vector3.ClampMagnitude(inp, 1f);
            if (mode == Mode.Walk)
            {
                var move = transform.TransformDirection(inp) * speed;
                vy = cc.isGrounded ? -1f : vy - 9.81f * Time.deltaTime;
                move.y = vy;
                cc.Move(move * Time.deltaTime);
            }
            else
            {
                var dir = viewCamera.transform.TransformDirection(inp);
                dir.y += Axis(KeyCode.E, KeyCode.Q, KeyCode.PageUp, KeyCode.PageDown);
                transform.position += dir * speed * Time.deltaTime;
            }
        }

        void UpdateOverview(float wheel)
        {
            if (Input.GetMouseButton(1)) { ovYaw += Input.GetAxisRaw("Mouse X") * lookSensitivity * 1.5f; ovPitch = Mathf.Clamp(ovPitch - Input.GetAxisRaw("Mouse Y") * lookSensitivity, 20f, 89.9f); }
            if (Mathf.Abs(wheel) > 0.01f) ovDist = Mathf.Clamp(ovDist * (wheel > 0 ? 0.9f : 1.1f), 8f, 140f);
            var rot = Quaternion.Euler(0, ovYaw, 0);
            var pan = new Vector3(Axis(KeyCode.D, KeyCode.A, KeyCode.RightArrow, KeyCode.LeftArrow), 0, Axis(KeyCode.W, KeyCode.S, KeyCode.UpArrow, KeyCode.DownArrow));
            float ps = ovDist * 0.6f * (Input.GetKey(KeyCode.LeftShift) ? 2f : 1f) * (Input.GetKey(KeyCode.LeftControl) ? 0.35f : 1f);
            overviewPivot += rot * pan * ps * Time.deltaTime;
            if (Input.GetMouseButton(2)) overviewPivot -= rot * new Vector3(Input.GetAxisRaw("Mouse X"), 0, Input.GetAxisRaw("Mouse Y")) * ovDist * 0.02f;
            CurrentSpeed = ps;
            var camRot = Quaternion.Euler(ovPitch, ovYaw, 0);
            var target = overviewPivot - camRot * Vector3.forward * ovDist;
            viewCamera.transform.SetPositionAndRotation(Vector3.Lerp(viewCamera.transform.position, target, 1 - Mathf.Exp(-10 * Time.deltaTime)), Quaternion.Slerp(viewCamera.transform.rotation, camRot, 1 - Mathf.Exp(-10 * Time.deltaTime)));
        }

        /// <summary>Re-synchronise the look angles after the rig was moved or rotated by script.</summary>
        public void ResetLook() { yaw = targetYaw = transform.eulerAngles.y; pitch = targetPitch = 0; yawV = pitchV = 0; }

        /// <summary>Top-down analysis framing (used by the analysis view toggle).</summary>
        public void FrameTopDown(bool topDown) { SetMode(Mode.Overview); ovPitch = topDown ? 89.9f : overviewPitch; ovYaw = topDown ? 0 : ovYaw; ovDist = topDown ? overviewDistance * 1.05f : overviewDistance; }

        void UpdateHover()
        {
            HoverHint = "";
            if (!viewCamera || (!MouseLocked && (Input.GetMouseButton(1)))) return;
            IEvacInteractable hit = null;
            if (Physics.Raycast(PointerRay(), out var h, 200f, ~0, QueryTriggerInteraction.Ignore))
            {
                hit = h.transform.GetComponentInParent<IEvacInteractable>();
                if (hit != null) HoverHint = "Click: " + hit.InteractionLabel;
                else if (driver && driver.clickToIgnite && h.normal.y > 0.6f && h.point.y - driver.floorY < 1.2f) HoverHint = "Click: start a fire here";
            }
            if (hit != hovered) { hovered?.SetHover(false); hovered = hit; hovered?.SetHover(true); }
        }

        static float Axis(KeyCode pos, KeyCode neg, KeyCode pos2, KeyCode neg2) => (Input.GetKey(pos) || Input.GetKey(pos2) ? 1 : 0) - (Input.GetKey(neg) || Input.GetKey(neg2) ? 1 : 0);
    }
}
