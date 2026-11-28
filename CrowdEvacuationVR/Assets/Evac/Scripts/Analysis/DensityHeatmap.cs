// Crowd density heat-map from the simulator's agent positions (EvacBuildingDriver.Frame).
// Agents are splatted bilinearly onto a 0.25 m grid, Gaussian-blurred (sigma ~0.5 m) and normalised to
// persons per square metre / maxDensity. Updated at updateHz (not every frame) into an R8 texture shown by
// Evac/Heatmap on the floor. Also reports the peak, bottleneck cells (>= bottleneckDensity) and the mean
// density in front of every exit, for the dashboard. On/off follows driver.heatMap (H key / dashboard).
using UnityEngine;

namespace Evac
{
    public class DensityHeatmap : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public Material heatmapMaterial; // Evac/Heatmap
        public float cellSize = 0.25f;
        [Tooltip("persons / m^2 mapped to the top (red) of the gradient")] public float maxDensity = 3.5f;
        public float bottleneckDensity = 3f;
        public float updateHz = 10f;
        public float blurSigma = 0.6f;
        [Tooltip("Radius (m) around each exit used for the exit congestion figure")] public float exitRadius = 3f;

        public float PeakDensity { get; private set; }
        public Vector3 PeakWorld { get; private set; }
        public int BottleneckCells { get; private set; }
        public float[] ExitDensity { get; private set; } = new float[0];
        public int BusiestExit { get; private set; } = -1;
        public bool Visible => driver && driver.heatMap;

        int w, h; float[] acc, tmp; byte[] bytes; float[] kernel; int kr;
        Texture2D tex; MeshRenderer quad; float nextUpdate;

        void Start() { if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>(); if (driver) driver.SceneReady += Build; if (driver && driver.Scene != null) Build(driver.Scene); }
        void OnDestroy() { if (driver) driver.SceneReady -= Build; }

        void Build(SceneMsg s)
        {
            w = Mathf.CeilToInt(s.width / cellSize); h = Mathf.CeilToInt(s.height / cellSize);
            acc = new float[w * h]; tmp = new float[w * h]; bytes = new byte[w * h];
            float sig = blurSigma / cellSize; kr = Mathf.CeilToInt(sig * 2.5f); kernel = new float[kr * 2 + 1];
            float sum = 0; for (int i = -kr; i <= kr; i++) { kernel[i + kr] = Mathf.Exp(-i * i / (2 * sig * sig)); sum += kernel[i + kr]; }
            for (int i = 0; i < kernel.Length; i++) kernel[i] /= sum;
            if (tex) Destroy(tex);
            tex = new Texture2D(w, h, TextureFormat.R8, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "DensityGrid" };
            if (quad) Destroy(quad.gameObject);
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad); Destroy(go.GetComponent<Collider>());
            go.name = "DensityHeatmapOverlay"; go.transform.SetParent(transform, false);
            float ww = w * cellSize, hh = h * cellSize;
            go.transform.position = driver.PlanToWorld(ww / 2, hh / 2) + Vector3.up * 0.03f;
            go.transform.rotation = Quaternion.Euler(90, 0, 0); go.transform.localScale = new Vector3(ww, hh, 1);
            go.AddComponent<EvacNonBlocking>();
            quad = go.GetComponent<MeshRenderer>();
            quad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; quad.receiveShadows = false;
            if (heatmapMaterial) { quad.sharedMaterial = new Material(heatmapMaterial); quad.sharedMaterial.SetTexture("_DensityTex", tex); }
            ExitDensity = new float[s.exits.Length];
        }

        void Update()
        {
            if (!driver || driver.Scene == null || acc == null) return;
            if (quad) quad.enabled = driver.heatMap;
            if (Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + 1f / Mathf.Max(1f, updateHz);
            var f = driver.Frame; if (f == null) return;
            System.Array.Clear(acc, 0, acc.Length);
            float inv = 1f / cellSize, area = 1f / (cellSize * cellSize);
            for (int i = 0; i < f.n; i++)
            {
                if (f.status[i] != 1) continue;
                float gx = f.agents[i * 4] * inv - 0.5f, gy = f.agents[i * 4 + 1] * inv - 0.5f;
                int x0 = Mathf.FloorToInt(gx), y0 = Mathf.FloorToInt(gy); float fx = gx - x0, fy = gy - y0;
                Splat(x0, y0, (1 - fx) * (1 - fy) * area); Splat(x0 + 1, y0, fx * (1 - fy) * area);
                Splat(x0, y0 + 1, (1 - fx) * fy * area); Splat(x0 + 1, y0 + 1, fx * fy * area);
            }
            // separable Gaussian blur: acc -> tmp (x) -> acc (y)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float s = 0; for (int k = -kr; k <= kr; k++) { int xx = x + k; if (xx >= 0 && xx < w) s += acc[y * w + xx] * kernel[k + kr]; }
                    tmp[y * w + x] = s;
                }
            float peak = 0; int peakId = 0, bottle = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float s = 0; for (int k = -kr; k <= kr; k++) { int yy = y + k; if (yy >= 0 && yy < h) s += tmp[yy * w + x] * kernel[k + kr]; }
                    int id = y * w + x; acc[id] = s;
                    if (s > peak) { peak = s; peakId = id; }
                    if (s >= bottleneckDensity) bottle++;
                    bytes[id] = (byte)Mathf.Clamp(s / maxDensity * 255f, 0, 255);
                }
            tex.SetPixelData(bytes, 0); tex.Apply(false);
            PeakDensity = peak; BottleneckCells = bottle;
            PeakWorld = driver.PlanToWorld((peakId % w + 0.5f) * cellSize, (peakId / w + 0.5f) * cellSize);

            // congestion in front of each exit
            var exits = driver.Scene.exits; float best = 0; BusiestExit = -1;
            if (ExitDensity.Length != exits.Length) ExitDensity = new float[exits.Length];
            int r = Mathf.CeilToInt(exitRadius * inv);
            for (int e = 0; e < exits.Length; e++)
            {
                var d = exits[e].door; float ex = (d[0] + d[2]) * 0.5f * inv, ey = (d[1] + d[3]) * 0.5f * inv;
                float sum = 0; int cnt = 0;
                for (int oy = -r; oy <= r; oy++) for (int ox = -r; ox <= r; ox++)
                {
                    if (ox * ox + oy * oy > r * r) continue;
                    int x = (int)ex + ox, y = (int)ey + oy; if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    sum += acc[y * w + x]; cnt++;
                }
                ExitDensity[e] = cnt > 0 ? sum / cnt : 0;
                if (ExitDensity[e] > best) { best = ExitDensity[e]; BusiestExit = e; }
            }
        }

        void Splat(int x, int y, float v) { if (x >= 0 && y >= 0 && x < w && y < h) acc[y * w + x] += v; }

        public void SetAnalysisStyle(bool analysis)
        {
            if (!quad || !quad.sharedMaterial) return;
            quad.sharedMaterial.SetFloat("_Opacity", analysis ? 0.95f : 0.8f);
            quad.sharedMaterial.SetFloat("_Contours", analysis ? 0.5f : 0.2f);
        }
    }
}
