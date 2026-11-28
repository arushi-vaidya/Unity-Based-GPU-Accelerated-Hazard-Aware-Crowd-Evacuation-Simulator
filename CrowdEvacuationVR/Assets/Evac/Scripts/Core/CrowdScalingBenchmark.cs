// Crowd-size scaling benchmark against the running simulator. For every agent count in `counts` it asks the
// bridge for a fresh scene with that many agents, waits warmup seconds, then records measure seconds of
// real frame times (PerformanceMonitor) plus how many agents the instanced renderer actually drew.
// Results: experiments/results/unity_crowd_scaling.csv (appended; one row per count).
// Start from the dashboard ("Run scaling benchmark") or the command line: -evacBenchmark [-evacBenchCounts 250,500,1000]
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.XR;

namespace Evac
{
    public class CrowdScalingBenchmark : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public CrowdInstancedRenderer crowd;
        public int[] counts = { 250, 500, 1000, 2000, 3000 };
        public float warmup = 4f, measure = 8f;
        public bool quitWhenDone;

        public bool Running { get; private set; }
        public string Status { get; private set; } = "idle";

        void Start()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!crowd) crowd = FindFirstObjectByType<CrowdInstancedRenderer>();
            var a = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == "-evacBenchmark") { quitWhenDone = true; StartCoroutine(RunAfterConnect()); }
                if (a[i] == "-evacBenchCounts" && i + 1 < a.Length)
                    counts = System.Array.ConvertAll(a[i + 1].Split(','), s => int.Parse(s.Trim()));
            }
        }

        IEnumerator RunAfterConnect()
        {
            float t0 = Time.unscaledTime;
            while (driver && !driver.Bridged && !driver.FellBack && Time.unscaledTime - t0 < 20f) yield return null;
            yield return Run();
        }

        public void StartBenchmark() { if (!Running) StartCoroutine(Run()); }

        IEnumerator Run()
        {
            if (!driver || !driver.Bridged) { Status = "simulation bridge not connected"; yield break; }
            Running = true;
            var perf = PerformanceMonitor.Instance;
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "../../experiments/results/unity_crowd_scaling.csv"));
            if (!Application.isEditor && !Directory.Exists(Path.GetDirectoryName(path))) path = Path.Combine(Application.persistentDataPath, "unity_crowd_scaling.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!File.Exists(path)) File.WriteAllText(path, "recorded_at,mode,platform,gpu,resolution,xr,requested_agents,sim_agents,alive_drawn,lod0,lod1,lod2,crowd_draw_calls,fps,mean_ms,p95_ms,worst_ms,dropped_frac,target_ms,sim_step_ms\n");
            foreach (int n in counts)
            {
                Status = $"{n} agents: loading";
                driver.SetAgentCount(n);
                float t0 = Time.unscaledTime;
                while (Time.unscaledTime - t0 < 10f && (driver.Scene == null || driver.Scene.agents == 0 || driver.Frame == null || driver.Frame.n != driver.Scene.agents || Mathf.Abs(driver.Scene.agents - n) > n * 0.5f)) yield return null;
                driver.Run();
                Status = $"{n} agents: warm-up"; yield return new WaitForSecondsRealtime(warmup);
                perf?.ResetStats();
                Status = $"{n} agents: measuring"; yield return new WaitForSecondsRealtime(measure);
                var m = driver.Metrics; var c = crowd;
                string row = System.FormattableString.Invariant($"{System.DateTime.UtcNow:o},{(Application.isEditor ? "editor" : "player")},{Application.platform},\"{SystemInfo.graphicsDeviceName}\",{Screen.width}x{Screen.height},{(XRSettings.isDeviceActive ? 1 : 0)},{n},{driver.Scene?.agents ?? 0},{(c ? c.AliveAgents : 0)},{(c ? c.DrawnLod0 : 0)},{(c ? c.DrawnLod1 : 0)},{(c ? c.DrawnLod2 : 0)},{(c ? c.DrawCalls : 0)},{perf?.Fps:F1},{perf?.MeanMs:F2},{perf?.P95Ms:F2},{perf?.WorstMs:F2},{perf?.DroppedFraction:F4},{perf?.TargetMs:F2},{m?.stepMs:F3}\n");
                File.AppendAllText(path, row);
                Debug.Log("[EvacBenchmark] " + row.Trim());
            }
            Status = "done: " + path;
            Running = false;
            if (quitWhenDone) Application.Quit();
        }
    }
}
