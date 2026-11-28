// GPU-instanced crowd for the social-force simulation (EvacBuildingDriver with instancedCrowd set).
// Every agent position/velocity comes from the simulator's state frames (interpolated between the 30 Hz
// frames by the driver's InterpAlpha). Per frame this component writes one 64-byte record per visible
// agent into a single ComputeBuffer and issues one Graphics.RenderMeshPrimitives call per LOD:
//   LOD0 (near, ~1k tris, shadows)  LOD1 (medium, ~300 tris, shadows)  LOD2 (far silhouette, no shadows).
// The walk cycle is animated in the vertex shader (Evac/Crowd), so there are no GameObjects, Animators or
// per-agent draw calls. No managed allocations after the first frame.
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Evac
{
    [DefaultExecutionOrder(100)] // after EvacBuildingDriver.Update
    public class CrowdInstancedRenderer : MonoBehaviour
    {
        [StructLayout(LayoutKind.Sequential)]
        struct AgentInstance { public Vector4 posYaw, anim, colA, colB; }

        public EvacBuildingDriver driver;
        public Material crowdMaterial;
        [Tooltip("Distance (m) up to which the detailed mesh is drawn")] public float lod0Distance = 18f;
        [Tooltip("Distance (m) up to which the medium mesh is drawn; beyond it the far silhouette")] public float lod1Distance = 45f;
        public bool castShadows = true;
        [Tooltip("Agents within this distance (m) of a burning cell glow red")] public float dangerRadius = 1.5f;
        public float turnSpeedDeg = 540f;

        public int DrawnLod0 { get; private set; }
        public int DrawnLod1 { get; private set; }
        public int DrawnLod2 { get; private set; }
        public int DrawCalls { get; private set; }
        public int AliveAgents { get; private set; }

        Mesh[] lods;
        ComputeBuffer buffer;
        AgentInstance[] staging, sorted;
        float[] phase, yaw; Vector4[] colA, colB; float[] scale;
        byte[] lodOf;
        MaterialPropertyBlock[] mpb;
        static readonly int AgentsId = Shader.PropertyToID("_Agents"), OffsetId = Shader.PropertyToID("_AgentOffset");
        int capacity;

        static readonly Color[] Shirts =
        {
            new Color(0.92f,0.92f,0.9f), new Color(0.55f,0.68f,0.84f), new Color(0.13f,0.18f,0.33f), new Color(0.45f,0.46f,0.48f),
            new Color(0.48f,0.12f,0.15f), new Color(0.36f,0.42f,0.24f), new Color(0.09f,0.09f,0.1f), new Color(0.12f,0.42f,0.44f),
            new Color(0.78f,0.6f,0.2f), new Color(0.82f,0.55f,0.6f), new Color(0.3f,0.25f,0.45f), new Color(0.85f,0.4f,0.18f),
        };
        static readonly Color[] Pants =
        {
            new Color(0.1f,0.12f,0.2f), new Color(0.17f,0.17f,0.19f), new Color(0.06f,0.06f,0.07f), new Color(0.58f,0.5f,0.36f),
            new Color(0.2f,0.3f,0.48f), new Color(0.3f,0.21f,0.15f), new Color(0.35f,0.36f,0.38f),
        };

        void OnEnable()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!crowdMaterial) { var sh = Shader.Find("Evac/Crowd"); if (sh) crowdMaterial = new Material(sh); }
            lods = new[] { HumanMeshFactory.Create(0), HumanMeshFactory.Create(1), HumanMeshFactory.Create(2) };
            mpb = new[] { new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock() };
        }

        void OnDisable()
        {
            buffer?.Release(); buffer = null; capacity = 0;
            if (lods != null) foreach (var m in lods) if (m) Destroy(m);
        }

        void Ensure(int n)
        {
            if (n <= capacity) return;
            capacity = Mathf.NextPowerOfTwo(Mathf.Max(64, n));
            buffer?.Release();
            buffer = new ComputeBuffer(capacity, Marshal.SizeOf<AgentInstance>(), ComputeBufferType.Structured);
            staging = new AgentInstance[capacity]; sorted = new AgentInstance[capacity];
            int old = phase?.Length ?? 0;
            System.Array.Resize(ref phase, capacity); System.Array.Resize(ref yaw, capacity);
            System.Array.Resize(ref colA, capacity); System.Array.Resize(ref colB, capacity);
            System.Array.Resize(ref scale, capacity); System.Array.Resize(ref lodOf, capacity);
            for (int i = old; i < capacity; i++) InitAgent(i);
            foreach (var b in mpb) b.SetBuffer(AgentsId, buffer);
        }

        void InitAgent(int i)
        {
            uint h = (uint)(i * 2654435761u) ^ 0x9E3779B9u;
            float R() { h ^= h << 13; h ^= h >> 17; h ^= h << 5; return (h & 0xFFFFFF) / (float)0xFFFFFF; }
            var s = Shirts[(int)(R() * Shirts.Length) % Shirts.Length];
            var p = Pants[(int)(R() * Pants.Length) % Pants.Length];
            colA[i] = new Vector4(s.r, s.g, s.b, Mathf.Pow(R(), 1.4f));
            colB[i] = new Vector4(p.r, p.g, p.b, R());
            scale[i] = 0.92f + R() * 0.14f;
            phase[i] = R() * Mathf.PI * 2f;
            yaw[i] = float.NaN;
        }

        public void ResetAgents() { if (phase != null) for (int i = 0; i < phase.Length; i++) yaw[i] = float.NaN; }

        void LateUpdate()
        {
            DrawnLod0 = DrawnLod1 = DrawnLod2 = DrawCalls = AliveAgents = 0;
            if (!driver || !crowdMaterial || driver.Scene == null) return;
            var f = driver.Frame; if (f == null || f.n == 0) return;
            var p = driver.PrevFrame; if (p != null && p.n != f.n) p = null;
            int n = f.n; Ensure(n);
            float a = driver.InterpAlpha, dt = Time.deltaTime, simSpeed = driver.SimSpeed;
            bool running = f.running;
            var cam = Camera.main; Vector3 cp = cam ? cam.transform.position : Vector3.zero;
            float l0 = lod0Distance * lod0Distance, l1 = lod1Distance * lod1Distance;

            // hazard lookup for the danger glow
            var haz = driver.Hazard; var sc = driver.Scene;
            int hw = sc.hazardW, hh = sc.hazardH; float hc = sc.hazardCell; int dr = Mathf.CeilToInt(dangerRadius / Mathf.Max(0.1f, hc));

            int c0 = 0, c1 = 0, c2 = 0;
            for (int i = 0; i < n; i++)
            {
                if (f.status[i] != 1) { yaw[i] = float.NaN; lodOf[i] = 255; continue; }
                float x = f.agents[i * 4], y = f.agents[i * 4 + 1], vx = f.agents[i * 4 + 2], vy = f.agents[i * 4 + 3];
                if (p != null && p.status[i] == 1) { x = Mathf.Lerp(p.agents[i * 4], x, a); y = Mathf.Lerp(p.agents[i * 4 + 1], y, a); }
                Vector3 w = driver.PlanToWorld(x, y);
                float sp = Mathf.Sqrt(vx * vx + vy * vy);
                if (sp > 0.08f)
                {
                    float target = Mathf.Atan2(vx, vy) * Mathf.Rad2Deg;
                    yaw[i] = float.IsNaN(yaw[i]) ? target : Mathf.MoveTowardsAngle(yaw[i], target, turnSpeedDeg * dt);
                }
                else if (float.IsNaN(yaw[i])) yaw[i] = 0;
                float walk = running ? sp : 0f;
                phase[i] = Mathf.Repeat(phase[i] + 2f * Mathf.PI * walk * simSpeed / 1.45f * dt, Mathf.PI * 2f);

                float danger = 0;
                if (haz != null)
                {
                    int hx = (int)(x / hc), hy = (int)(y / hc);
                    for (int oy = -dr; oy <= dr && danger == 0; oy++)
                        for (int ox = -dr; ox <= dr; ox++)
                        {
                            int cx = hx + ox, cy = hy + oy;
                            if (cx < 0 || cy < 0 || cx >= hw || cy >= hh) continue;
                            if (haz[(cy * hw + cx) * 2] == 1) { danger = 1; break; }
                        }
                }

                staging[i] = new AgentInstance
                {
                    posYaw = new Vector4(w.x, w.y, w.z, yaw[i] * Mathf.Deg2Rad),
                    anim = new Vector4(phase[i], Mathf.Clamp01(walk / 1.2f), scale[i], danger),
                    colA = colA[i], colB = colB[i],
                };
                float d2 = (w - cp).sqrMagnitude;
                byte l = (byte)(d2 < l0 ? 0 : d2 < l1 ? 1 : 2);
                lodOf[i] = l;
                if (l == 0) c0++; else if (l == 1) c1++; else c2++;
            }
            AliveAgents = c0 + c1 + c2;
            if (AliveAgents == 0) return;

            // pack by LOD: [LOD0 | LOD1 | LOD2]
            int i0 = 0, i1 = c0, i2 = c0 + c1;
            for (int i = 0; i < n; i++)
            {
                byte l = lodOf[i];
                if (l == 0) sorted[i0++] = staging[i]; else if (l == 1) sorted[i1++] = staging[i]; else if (l == 2) sorted[i2++] = staging[i];
            }
            buffer.SetData(sorted, 0, 0, AliveAgents);

            var bounds = new Bounds(driver.PlanToWorld(sc.width / 2, sc.height / 2), new Vector3(sc.width + 10, 10, sc.height + 10));
            Draw(0, 0, c0, bounds, castShadows);
            Draw(1, c0, c1, bounds, castShadows);
            Draw(2, c0 + c1, c2, bounds, false);
            DrawnLod0 = c0; DrawnLod1 = c1; DrawnLod2 = c2;
        }

        void Draw(int lod, int offset, int count, Bounds bounds, bool shadows)
        {
            if (count <= 0) return;
            mpb[lod].SetInt(OffsetId, offset);
            var rp = new RenderParams(crowdMaterial)
            {
                worldBounds = bounds,
                matProps = mpb[lod],
                shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                receiveShadows = true,
                layer = gameObject.layer,
            };
            Graphics.RenderMeshPrimitives(rp, lods[lod], 0, count);
            DrawCalls++;
        }
    }
}
