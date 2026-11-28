// Floor chevrons that show where the simulation is sending people.
//   Mode.RouteField: the simulator's navigation field (EVF1 frames from the bridge; rebuilt by the engine
//                    whenever an exit closes or the fire/smoke changes the route costs). Green = safe route,
//                    amber = route passes through smoke / the fire's danger zone, cells on fire are skipped.
//   Mode.CrowdFlow:  measured mean agent velocity per cell (from the state frames), for comparison.
// One instanced draw (Evac/FloorArrow) for all arrows; arrays are reused, no per-frame allocations.
using UnityEngine;
using UnityEngine.Rendering;

namespace Evac
{
    public class RouteFlowVisualizer : MonoBehaviour
    {
        public enum Mode { RouteField, CrowdFlow }
        public EvacBuildingDriver driver;
        public Material arrowMaterial;
        public Mode mode = Mode.RouteField;
        public bool show = true;
        [Tooltip("Arrow spacing in hazard cells (0.5 m each)")] public int stride = 3;
        [Tooltip("Only draw inside this world-space rectangle (the building footprint); zero size = everywhere")]
        public Rect worldFootprint;
        public float arrowScale = 0.55f;

        public int ArrowCount { get; private set; }
        public int UnsafeArrowCount { get; private set; }

        Mesh mesh; ComputeBuffer buffer; Vector4[] data; int cap;
        float[] flowX, flowY, flowN; float nextFlow;
        MaterialPropertyBlock mpb;
        FieldFrame lastField; bool dirty = true;

        void OnEnable()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            mesh = Chevron(); mpb = new MaterialPropertyBlock();
        }
        void OnDisable() { buffer?.Release(); buffer = null; cap = 0; if (mesh) Destroy(mesh); }

        static Mesh Chevron()
        {
            // a ">" chevron pointing +z, two strokes with soft edges (uv.y across the stroke)
            var m = new Mesh { name = "FloorChevron" };
            Vector3[] v = new Vector3[8]; Vector2[] uv = new Vector2[8];
            float t = 0.16f, len = 0.5f, half = 0.42f;
            Vector3 tip = new Vector3(0, 0, len * 0.5f);
            Vector3 l = new Vector3(-half, 0, -len * 0.5f), r = new Vector3(half, 0, -len * 0.5f);
            void Stroke(int o, Vector3 a, Vector3 b)
            {
                Vector3 d = (b - a).normalized; Vector3 nrm = new Vector3(-d.z, 0, d.x) * t * 0.5f;
                v[o] = a - nrm; v[o + 1] = a + nrm; v[o + 2] = b - nrm; v[o + 3] = b + nrm;
                uv[o] = new Vector2(0, 0); uv[o + 1] = new Vector2(0, 1); uv[o + 2] = new Vector2(1, 0); uv[o + 3] = new Vector2(1, 1);
            }
            Stroke(0, l, tip); Stroke(4, r, tip);
            m.vertices = v; m.uv = uv;
            m.triangles = new[] { 0, 1, 2, 2, 1, 3, 4, 6, 5, 6, 7, 5 };
            m.RecalculateBounds();
            return m;
        }

        void Ensure(int n)
        {
            if (n <= cap) return;
            cap = Mathf.NextPowerOfTwo(Mathf.Max(256, n));
            buffer?.Release(); buffer = new ComputeBuffer(cap, 16); data = new Vector4[cap];
            mpb.SetBuffer("_Arrows", buffer);
        }

        void LateUpdate()
        {
            if (!show || !driver || driver.Scene == null || !arrowMaterial) return;
            var s = driver.Scene; int w = s.hazardW, h = s.hazardH; float cell = s.hazardCell;
            if (mode == Mode.CrowdFlow) { if (Time.unscaledTime >= nextFlow) { nextFlow = Time.unscaledTime + 0.25f; BuildCrowdFlow(s); } }
            else if (driver.Field != lastField || dirty) { lastField = driver.Field; dirty = false; BuildRouteField(s); }
            if (ArrowCount == 0) return;
            buffer.SetData(data, 0, 0, ArrowCount);
            var rp = new RenderParams(arrowMaterial) { worldBounds = new Bounds(driver.PlanToWorld(s.width / 2, s.height / 2), new Vector3(s.width, 4, s.height)), matProps = mpb, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = gameObject.layer };
            Graphics.RenderMeshPrimitives(rp, mesh, 0, ArrowCount);
        }

        public void SetMode(Mode m) { mode = m; dirty = true; ArrowCount = 0; }

        bool Inside(Vector3 p) => worldFootprint.width <= 0 || worldFootprint.Contains(new Vector2(p.x, p.z));

        void BuildRouteField(SceneMsg s)
        {
            var f = driver.Field; if (f == null) { ArrowCount = 0; return; }
            int n = 0, unsafeN = 0; Ensure((f.w / stride + 1) * (f.h / stride + 1));
            for (int y = stride / 2; y < f.h; y += stride)
                for (int x = stride / 2; x < f.w; x += stride)
                {
                    int c = y * f.w + x;
                    if (!f.Reachable(c)) continue;
                    var d = f.Dir(c); if (d.sqrMagnitude < 0.25f) continue;
                    int cls = f.Cost(c); if (cls == 2) continue;
                    var p = driver.PlanToWorld((x + 0.5f) * f.cell, (y + 0.5f) * f.cell);
                    if (!Inside(p)) continue;
                    data[n++] = new Vector4(p.x, p.z, Mathf.Atan2(d.x, d.y), cls);
                    if (cls == 1) unsafeN++;
                }
            ArrowCount = n; UnsafeArrowCount = unsafeN;
        }

        void BuildCrowdFlow(SceneMsg s)
        {
            var fr = driver.Frame; if (fr == null) { ArrowCount = 0; return; }
            int w = s.hazardW, h = s.hazardH; float cell = s.hazardCell * stride;
            int gw = Mathf.CeilToInt(w / (float)stride), gh = Mathf.CeilToInt(h / (float)stride);
            if (flowX == null || flowX.Length != gw * gh) { flowX = new float[gw * gh]; flowY = new float[gw * gh]; flowN = new float[gw * gh]; }
            System.Array.Clear(flowX, 0, flowX.Length); System.Array.Clear(flowY, 0, flowY.Length); System.Array.Clear(flowN, 0, flowN.Length);
            for (int i = 0; i < fr.n; i++)
            {
                if (fr.status[i] != 1) continue;
                int gx = Mathf.Clamp((int)(fr.agents[i * 4] / cell), 0, gw - 1), gy = Mathf.Clamp((int)(fr.agents[i * 4 + 1] / cell), 0, gh - 1);
                int id = gy * gw + gx; flowX[id] += fr.agents[i * 4 + 2]; flowY[id] += fr.agents[i * 4 + 3]; flowN[id]++;
            }
            Ensure(gw * gh); int n = 0, slow = 0;
            for (int id = 0; id < gw * gh; id++)
            {
                if (flowN[id] < 1) continue;
                float vx = flowX[id] / flowN[id], vy = flowY[id] / flowN[id], sp = Mathf.Sqrt(vx * vx + vy * vy);
                if (sp < 0.05f) continue;
                var p = driver.PlanToWorld((id % gw + 0.5f) * cell, (id / gw + 0.5f) * cell);
                // class: 0 free flow (> 0.8 m/s), 1 slowed / congested
                int cls = sp > 0.8f ? 0 : 1; if (cls == 1) slow++;
                data[n++] = new Vector4(p.x, p.z, Mathf.Atan2(vx, vy), cls);
            }
            ArrowCount = n; UnsafeArrowCount = slow;
        }
    }
}
