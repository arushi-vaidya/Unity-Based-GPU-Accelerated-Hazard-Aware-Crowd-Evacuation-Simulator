// Visualises the simulator's hazard grid (EvacBuildingDriver.Hazard: state + smoke per 0.5 m cell):
//   - floor overlay: burning cells glow, burnt cells are charred, a 2 m danger band gets red hazard stripes;
//   - ceiling smoke layer: smoke concentration from the simulator, accumulating under the ceiling.
// The texture is rebuilt only when the driver reports a new hazard grid (HazardVersion), not every frame.
using UnityEngine;

namespace Evac
{
    public class HazardOverlay : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public Material overlayMaterial;   // Evac/HazardOverlay
        public Material smokeMaterial;     // Evac/SmokeLayer
        public float ceilingHeight = 2.95f;
        [Tooltip("Width (m) of the red danger band drawn around burning cells")] public float dangerBand = 2f;
        public bool showOverlay = true;
        public bool showSmokeLayer = true;

        public int BurningCells { get; private set; }
        public int BurntCells { get; private set; }
        public float MaxSmoke { get; private set; }

        Texture2D tex; Color32[] px; byte[] danger;
        MeshRenderer floorR, ceilR;
        int seenVersion = -1;
        static readonly int HazardTexId = Shader.PropertyToID("_HazardTex");

        void Start() { if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>(); if (driver) driver.SceneReady += Build; if (driver && driver.Scene != null) Build(driver.Scene); }
        void OnDestroy() { if (driver) driver.SceneReady -= Build; }

        void Build(SceneMsg s)
        {
            if (floorR) Destroy(floorR.gameObject);
            if (ceilR) Destroy(ceilR.gameObject);
            tex = new Texture2D(s.hazardW, s.hazardH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "HazardGrid" };
            px = new Color32[s.hazardW * s.hazardH]; danger = new byte[px.Length];
            tex.SetPixels32(px); tex.Apply(false);
            float w = s.hazardW * s.hazardCell, h = s.hazardH * s.hazardCell;
            var centre = driver.PlanToWorld(w / 2, h / 2);
            floorR = MakeQuad("HazardFloorOverlay", centre + Vector3.up * 0.02f, w, h, false, overlayMaterial);
            ceilR = MakeQuad("CeilingSmokeLayer", new Vector3(centre.x, driver.floorY + ceilingHeight, centre.z), w, h, true, smokeMaterial);
            seenVersion = -1;
        }

        MeshRenderer MakeQuad(string name, Vector3 pos, float w, float h, bool down, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(go.GetComponent<Collider>());
            go.name = name; go.transform.SetParent(transform, false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(down ? -90 : 90, 0, 0);
            go.transform.localScale = new Vector3(w, h, 1);
            var r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
            if (mat) { r.sharedMaterial = new Material(mat); r.sharedMaterial.SetTexture(HazardTexId, tex); }
            // the down-facing quad's UVs are mirrored in z: flip so smoke lines up with the floor grid
            if (down) r.sharedMaterial.SetTextureScale(HazardTexId, new Vector2(1, -1));
            if (down) r.sharedMaterial.SetTextureOffset(HazardTexId, new Vector2(0, 1));
            go.AddComponent<EvacNonBlocking>();
            return r;
        }

        void Update()
        {
            if (!driver || driver.Scene == null || tex == null) return;
            if (floorR) floorR.enabled = showOverlay;
            if (ceilR) ceilR.enabled = showSmokeLayer && MaxSmoke > 0.01f;
            if (driver.HazardVersion == seenVersion) return;
            seenVersion = driver.HazardVersion;
            var hz = driver.Hazard; var s = driver.Scene;
            int w = s.hazardW, h = s.hazardH;
            if (hz == null || hz.Length < w * h * 2) { System.Array.Clear(px, 0, px.Length); tex.SetPixels32(px); tex.Apply(false); BurningCells = BurntCells = 0; MaxSmoke = 0; return; }
            System.Array.Clear(danger, 0, danger.Length);
            int band = Mathf.CeilToInt(dangerBand / s.hazardCell), burning = 0, burnt = 0, maxS = 0;
            for (int c = 0; c < w * h; c++)
            {
                if (hz[c * 2] != 1) continue;
                burning++;
                int cx = c % w, cy = c / w;
                for (int oy = -band; oy <= band; oy++)
                {
                    int y = cy + oy; if (y < 0 || y >= h) continue;
                    for (int ox = -band; ox <= band; ox++)
                    {
                        int x = cx + ox; if (x < 0 || x >= w) continue;
                        float d = Mathf.Sqrt(ox * ox + oy * oy) / band; if (d > 1) continue;
                        byte v = (byte)(255 * (1 - d * d * 0.6f));
                        int id = y * w + x; if (v > danger[id]) danger[id] = v;
                    }
                }
            }
            for (int c = 0; c < w * h; c++)
            {
                byte st = hz[c * 2], sm = hz[c * 2 + 1];
                if (st == 2) burnt++;
                if (sm > maxS) maxS = sm;
                px[c] = new Color32(st == 1 ? (byte)255 : (byte)0, st == 2 ? (byte)255 : (byte)0, sm, danger[c]);
            }
            tex.SetPixels32(px); tex.Apply(false);
            BurningCells = burning; BurntCells = burnt; MaxSmoke = maxS / 255f;
        }

        /// <summary>Smoke concentration 0..1 at a world position (used for in-smoke fog when the viewer walks into smoke).</summary>
        public float SmokeAt(Vector3 world)
        {
            if (!driver || driver.Scene == null || driver.Hazard == null) return 0;
            var s = driver.Scene; var p = driver.WorldToPlan(world);
            int x = (int)(p.x / s.hazardCell), y = (int)(p.y / s.hazardCell);
            if (x < 0 || y < 0 || x >= s.hazardW || y >= s.hazardH) return 0;
            return driver.Hazard[(y * s.hazardW + x) * 2 + 1] / 255f;
        }

        public bool BurningAt(int cell) => driver && driver.Hazard != null && driver.Hazard[cell * 2] == 1;
    }
}
