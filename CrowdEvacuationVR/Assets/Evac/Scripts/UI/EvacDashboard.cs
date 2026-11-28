// Simulation dashboard (desktop screen-space canvas and the compact VR wrist canvas use the same script).
// Wiring is by name inside the canvas hierarchy, so the layout can be edited freely in the Editor:
//   TMP texts  "Val_<Key>"   (TotalAgents, Evacuated, Remaining, Casualties, ActiveExits, Hazard, EvacTime,
//                             SimTime, Status, Connection, Fps, FrameMs, P95, Dropped, Rendered, DrawCalls,
//                             Lods, StepMs, RouteMs, Peak, Bottleneck, Hint, Caption, Events, Speed, Agents,
//                             Exit<i>State, Exit<i>Count, Exit<i>Density, Benchmark)
//   Buttons    "Btn_<Action>" (Start, Pause, Reset, Heatmap, Hazard, Routes, Analysis, FirePlace, Extinguish,
//                             ScenarioFire, Demo, Benchmark, ApplyAgents, Exit<i>, ViewMode, Collapse, Menu)
//   Sliders    "Sld_Speed", "Sld_Agents";  Images "Bar_Evac" (filled), "Chip_Status"; GameObject "Legend"
// Every value shown comes from the simulator (driver), the visualisers or the PerformanceMonitor.
// Keys (desktop): F1 dashboard, R routes, X hazard overlay, V analysis view, [ ] speed, K extinguish, I fire placement.
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Evac
{
    public class EvacDashboard : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public DensityHeatmap heatmap;
        public HazardOverlay hazardOverlay;
        public FireVisualizer fire;
        public RouteFlowVisualizer routes;
        public CrowdInstancedRenderer crowd;
        public AlarmLighting alarm;
        public DesktopPlayerController desktop;
        public VRRigController vrRig;
        public CrowdScalingBenchmark benchmark;
        public DemoScenarioDirector demo;
        public HazardController scenarioHazard;
        public GameObject collapsible;
        public bool keyboard = true;
        public bool compact;
        public float refreshHz = 4f;

        readonly Dictionary<string, TMP_Text> vals = new Dictionary<string, TMP_Text>();
        readonly Dictionary<string, Button> btns = new Dictionary<string, Button>();
        readonly Dictionary<string, TMP_Text> btnLabels = new Dictionary<string, TMP_Text>();
        readonly Queue<string> events = new Queue<string>();
        Slider speedSlider, agentSlider; Image evacBar, statusChip; GameObject legend, crosshair;
        float next; bool analysis; bool visible = true;
        readonly System.Text.StringBuilder sb = new System.Text.StringBuilder(256);

        static readonly Color Safe = new Color(0.18f, 0.9f, 0.62f), Warn = new Color(1f, 0.69f, 0.13f), Danger = new Color(1f, 0.3f, 0.3f), Info = new Color(0.24f, 0.55f, 1f), Muted = new Color(0.55f, 0.62f, 0.7f);

        void Awake()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!heatmap) heatmap = FindFirstObjectByType<DensityHeatmap>();
            if (!hazardOverlay) hazardOverlay = FindFirstObjectByType<HazardOverlay>();
            if (!fire) fire = FindFirstObjectByType<FireVisualizer>();
            if (!routes) routes = FindFirstObjectByType<RouteFlowVisualizer>();
            if (!crowd) crowd = FindFirstObjectByType<CrowdInstancedRenderer>();
            if (!alarm) alarm = FindFirstObjectByType<AlarmLighting>();
            if (!desktop) desktop = FindFirstObjectByType<DesktopPlayerController>(FindObjectsInactive.Include);
            if (!vrRig) vrRig = FindFirstObjectByType<VRRigController>(FindObjectsInactive.Include);
            if (!benchmark) benchmark = FindFirstObjectByType<CrowdScalingBenchmark>();
            if (!demo) demo = FindFirstObjectByType<DemoScenarioDirector>();
            foreach (var t in GetComponentsInChildren<TMP_Text>(true)) if (t.name.StartsWith("Val_")) vals[t.name.Substring(4)] = t;
            foreach (var b in GetComponentsInChildren<Button>(true))
                if (b.name.StartsWith("Btn_")) { string k = b.name.Substring(4); btns[k] = b; btnLabels[k] = b.GetComponentInChildren<TMP_Text>(true); b.onClick.AddListener(() => OnButton(k)); }
            foreach (var s in GetComponentsInChildren<Slider>(true)) { if (s.name == "Sld_Speed") speedSlider = s; if (s.name == "Sld_Agents") agentSlider = s; }
            foreach (var im in GetComponentsInChildren<Image>(true)) { if (im.name == "Bar_Evac") evacBar = im; if (im.name == "Chip_Status") statusChip = im; }
            var lg = transform.Find("Legend") ?? FindDeep(transform, "Legend"); if (lg) legend = lg.gameObject;
            var ch = FindDeep(transform, "Crosshair"); if (ch) crosshair = ch.gameObject;
            if (speedSlider) { speedSlider.SetValueWithoutNotify(1f); speedSlider.onValueChanged.AddListener(v => { if (driver) driver.SetSpeed(SnapSpeed(v)); }); }
            if (agentSlider) agentSlider.onValueChanged.AddListener(v => Set("Agents", Mathf.RoundToInt(v).ToString()));
        }

        static Transform FindDeep(Transform t, string n) { foreach (Transform c in t) { if (c.name == n) return c; var r = FindDeep(c, n); if (r) return r; } return null; }

        void OnEnable() { if (driver) { driver.EventReceived += OnEvent; driver.SceneReady += OnSceneReady; } }
        void OnDisable() { if (driver) { driver.EventReceived -= OnEvent; driver.SceneReady -= OnSceneReady; } }
        void OnSceneReady(SceneMsg s)
        {
            events.Clear();
            events.Enqueue($"<color=#6F8296>  0.0s</color>  simulation ready: {s.agents:N0} agents, {s.exits.Length} exits");
            if (vals.TryGetValue("Events", out var e)) e.text = string.Join("\n", events);
        }

        void Start()
        {
            if (driver && agentSlider) { agentSlider.SetValueWithoutNotify(driver.TotalAgentsRequested); Set("Agents", driver.TotalAgentsRequested.ToString()); }
            if (driver && speedSlider) speedSlider.SetValueWithoutNotify(driver.SimSpeed);
        }

        static float SnapSpeed(float v) => Mathf.Round(v * 4f) / 4f;

        void OnEvent(string t)
        {
            float st = driver && driver.Frame != null ? driver.Frame.time : 0;
            events.Enqueue(string.Format("<color=#6F8296>{0,5:F1}s</color>  {1}", st, t));
            while (events.Count > (compact ? 3 : 5)) events.Dequeue();
            if (vals.TryGetValue("Events", out var e)) e.text = string.Join("\n", events);
        }

        public void OnButton(string k)
        {
            if (!driver) return;
            switch (k)
            {
                case "Start": driver.Run(); break;
                case "Pause": driver.TogglePause(); break;
                case "Reset": driver.ResetSimulation(); crowd?.ResetAgents(); break;
                case "Heatmap": driver.heatMap = !driver.heatMap; break;
                case "Hazard": ToggleHazardVisuals(); break;
                case "Routes": if (routes) routes.show = !routes.show; break;
                case "Flow": if (routes) routes.SetMode(routes.mode == RouteFlowVisualizer.Mode.RouteField ? RouteFlowVisualizer.Mode.CrowdFlow : RouteFlowVisualizer.Mode.RouteField); break;
                case "Analysis": SetAnalysis(!analysis); break;
                case "FirePlace": driver.clickToIgnite = !driver.clickToIgnite; break;
                case "Extinguish": driver.ExtinguishAll(); break;
                case "ScenarioFire": if (scenarioHazard) scenarioHazard.ActivateHazard(); break;
                case "Demo": if (demo) { if (demo.Running) demo.StopDemo(); else demo.StartDemo(); } break;
                case "Benchmark": if (benchmark) benchmark.StartBenchmark(); break;
                case "ApplyAgents": if (agentSlider) driver.SetAgentCount(Mathf.RoundToInt(agentSlider.value)); crowd?.ResetAgents(); break;
                case "ViewMode": if (desktop && desktop.isActiveAndEnabled) desktop.CycleMode(); break;
                case "Collapse": if (collapsible) collapsible.SetActive(!collapsible.activeSelf); break;
                case "Menu": UnityEngine.SceneManagement.SceneManager.LoadScene("MainMenu"); break;
                default:
                    if (k.StartsWith("Exit") && int.TryParse(k.Substring(4), out int i))
                    {
                        var door = FindDoor(i);
                        if (door) door.Interact(); else driver.ToggleExit(i);
                    }
                    break;
            }
            Refresh();
        }

        EmergencyExitDoor[] doors;
        EmergencyExitDoor FindDoor(int i)
        {
            doors ??= FindObjectsByType<EmergencyExitDoor>(FindObjectsSortMode.None);
            foreach (var d in doors) if (d && d.exitIndex == i) return d;
            return null;
        }

        public bool HazardVisible => !hazardOverlay || hazardOverlay.showOverlay;
        void ToggleHazardVisuals()
        {
            bool on = !HazardVisible;
            if (hazardOverlay) { hazardOverlay.showOverlay = on; hazardOverlay.showSmokeLayer = on; }
            if (fire) fire.gameObject.SetActive(on);
        }

        public void SetAnalysis(bool on)
        {
            analysis = on;
            if (on) { driver.heatMap = true; if (routes) routes.show = true; }
            heatmap?.SetAnalysisStyle(on);
            if (desktop && desktop.isActiveAndEnabled) { if (on) desktop.FrameTopDown(true); else desktop.SetMode(DesktopPlayerController.Mode.Walk); }
        }

        void Update()
        {
            if (keyboard && (!vrRig || !vrRig.isActiveAndEnabled))
            {
                if (Input.GetKeyDown(KeyCode.F1)) { visible = !visible; foreach (Transform c in transform) c.gameObject.SetActive(visible); }
                if (Input.GetKeyDown(KeyCode.R)) OnButton("Routes");
                if (Input.GetKeyDown(KeyCode.X)) OnButton("Hazard");
                if (Input.GetKeyDown(KeyCode.V)) OnButton("Analysis");
                if (Input.GetKeyDown(KeyCode.K)) OnButton("Extinguish");
                if (Input.GetKeyDown(KeyCode.I)) OnButton("FirePlace");
                if (Input.GetKeyDown(KeyCode.LeftBracket)) StepSpeed(-1);
                if (Input.GetKeyDown(KeyCode.RightBracket)) StepSpeed(1);
            }
            if (crosshair) { bool on = desktop && desktop.isActiveAndEnabled && desktop.MouseLocked; if (crosshair.activeSelf != on) crosshair.SetActive(on); }
            // hover hints are per frame (cheap) so the pointer feels responsive
            if (vals.TryGetValue("Hint", out var hint))
            {
                string h = vrRig && vrRig.isActiveAndEnabled ? vrRig.HoverHint : desktop && desktop.isActiveAndEnabled ? desktop.HoverHint : "";
                string want = string.IsNullOrEmpty(h) ? DefaultHint() : "<b>" + h + "</b>";
                if (hint.text != want) hint.text = want;
            }
            if (Time.unscaledTime >= next) { next = Time.unscaledTime + 1f / refreshHz; Refresh(); }
        }

        void StepSpeed(int dir)
        {
            float[] steps = { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f };
            int i = 0; float s = driver ? driver.SimSpeed : 1; while (i < steps.Length - 1 && steps[i] < s - 0.01f) i++;
            i = Mathf.Clamp(i + dir, 0, steps.Length - 1);
            driver?.SetSpeed(steps[i]); speedSlider?.SetValueWithoutNotify(steps[i]);
        }

        string DefaultHint()
        {
            if (compact) return "Trigger: use   Grip: start fire   Stick: move / turn / teleport   X: menu";
            string mode = desktop ? desktop.mode.ToString() : "";
            return $"<color=#8FA3B8>{mode} · {(desktop ? desktop.CurrentSpeed : 0):F1} m/s</color>   RMB / Tab look   WASD move   Shift fast · Ctrl slow · wheel speed   C view   " +
                   (driver && driver.clickToIgnite ? "Click floor: fire   " : "") + "Click door: open/close   F1 hide";
        }

        void Set(string k, string v) { if (vals.TryGetValue(k, out var t) && t.text != v) t.text = v; }
        void Set(string k, string v, Color c) { if (vals.TryGetValue(k, out var t)) { if (t.text != v) t.text = v; t.color = c; } }
        void Label(string k, string v) { if (btnLabels.TryGetValue(k, out var t) && t && t.text != v) t.text = v; }
        void Active(string k, bool on) { if (btns.TryGetValue(k, out var b) && b.targetGraphic) b.targetGraphic.color = on ? new Color(0.12f, 0.42f, 0.36f, 0.95f) : new Color(0.16f, 0.2f, 0.26f, 0.95f); }

        void Refresh()
        {
            if (!driver) return;
            var f = driver.Frame; var s = driver.Scene; var m = driver.Metrics;
            // connection / status
            if (driver.FellBack) { Set("Connection", "Simulator offline: NavMesh fallback", Warn); Set("Status", "FALLBACK", Warn); }
            else if (!driver.Bridged) { Set("Connection", "Connecting to simulator " + driver.bridgeUrl + " ...", Muted); Set("Status", "CONNECTING", Muted); }
            else
            {
                Set("Connection", $"Social-force engine · {m?.variant ?? "-"} grid · {s?.id}", Muted);
                string st = f == null ? "WAITING" : f.evacuationTime > 0 ? "COMPLETE" : f.noRoute ? "NO ROUTE" : f.running ? "RUNNING" : "PAUSED";
                Color sc = st == "RUNNING" ? Safe : st == "COMPLETE" ? Info : st == "NO ROUTE" ? Danger : Warn;
                Set("Status", st, sc);
                if (statusChip) statusChip.color = new Color(sc.r, sc.g, sc.b, 0.18f);
            }
            int total = s?.agents ?? 0, evac = f?.evacuated ?? 0, alive = f?.alive ?? total, cas = f?.casualties ?? 0;
            Set("TotalAgents", total.ToString("N0"));
            Set("Evacuated", evac.ToString("N0"), Safe);
            Set("Remaining", alive.ToString("N0"), alive > 0 && f != null && f.fireOn ? Warn : Color.white);
            Set("Casualties", cas.ToString("N0"), cas > 0 ? Danger : Muted);
            if (evacBar) evacBar.fillAmount = total > 0 ? evac / (float)total : 0;
            Set("SimTime", f != null ? $"T+ {f.time:F1} s" : "T+ 0.0 s");
            Set("Speed", $"x{driver.SimSpeed:0.##}");
            Set("EvacTime", f != null && f.evacuationTime > 0 ? $"{f.evacuationTime:F1} s" : f != null && f.running ? "in progress" : "-", f != null && f.evacuationTime > 0 ? Safe : Muted);

            // exits
            int open = 0, n = s?.exits?.Length ?? 0;
            for (int i = 0; i < n; i++)
            {
                bool o = driver.ExitOpen(i); if (o) open++;
                var door = FindDoor(i); bool pend = door && door.Pending;
                Set($"Exit{i}State", pend ? "UPDATING" : o ? "OPEN" : "CLOSED", pend ? Warn : o ? Safe : Danger);
                int cnt = m?.exitCounts != null && i < m.exitCounts.Length ? m.exitCounts[i] : 0;
                Set($"Exit{i}Count", cnt.ToString());
                if (heatmap && heatmap.ExitDensity != null && i < heatmap.ExitDensity.Length) { float d = heatmap.ExitDensity[i]; Set($"Exit{i}Density", $"{d:F1} p/m²", d > 2.5f ? Danger : d > 1.2f ? Warn : Muted); }
                Label($"Exit{i}", o ? "Close" : "Open");
            }
            Set("ActiveExits", n > 0 ? $"{open} / {n}" : "-", open == 0 && n > 0 ? Danger : open < n ? Warn : Safe);

            // hazard
            int burning = m?.burning ?? (hazardOverlay ? hazardOverlay.BurningCells : 0);
            if (f == null || !f.fireOn) Set("Hazard", "No fire", Safe);
            else Set("Hazard", $"FIRE · {burning * (s != null ? s.hazardCell * s.hazardCell : 0.25f):F0} m² burning", Danger);
            if (heatmap)
            {
                Set("Peak", $"{heatmap.PeakDensity:F1} p/m²", heatmap.PeakDensity > 3 ? Danger : heatmap.PeakDensity > 1.5f ? Warn : Safe);
                string bn = heatmap.BottleneckCells > 0 && heatmap.BusiestExit >= 0 && s != null ? $"{heatmap.BottleneckCells * heatmap.cellSize * heatmap.cellSize:F1} m² ≥ {heatmap.bottleneckDensity:F0} p/m² · near {s.exits[heatmap.BusiestExit].name}" : "none";
                Set("Bottleneck", bn, heatmap.BottleneckCells > 0 ? Warn : Muted);
            }

            // performance
            var p = PerformanceMonitor.Instance;
            if (p)
            {
                Set("Fps", $"{p.Fps:F0}", p.MeanMs <= p.TargetMs * 1.05f ? Safe : p.Fps >= 45 ? Warn : Danger);
                Set("FrameMs", $"{p.MeanMs:F1} ms");
                Set("P95", $"{p.P95Ms:F1} ms");
                Set("Dropped", $"{p.DroppedTotal:N0}  ({p.DroppedFraction * 100:F1}%)", p.DroppedFraction > 0.05f ? Warn : Muted);
            }
            if (crowd)
            {
                Set("Rendered", crowd.AliveAgents.ToString("N0"));
                Set("DrawCalls", crowd.DrawCalls.ToString());
                Set("Lods", $"{crowd.DrawnLod0} / {crowd.DrawnLod1} / {crowd.DrawnLod2}");
            }
            Set("StepMs", m != null ? $"{m.stepMs:F2} ms" : "-");
            Set("RouteMs", m != null ? $"{m.lastRouteMs:F1} ms · {m.routeUpdates} rebuilds" : "-");
            if (benchmark) Set("Benchmark", benchmark.Status);
            if (demo && vals.TryGetValue("Caption", out var cap)) { string c = demo.Caption ?? ""; if (cap.text != c) cap.text = c; cap.transform.parent.gameObject.SetActive(!string.IsNullOrEmpty(c)); }

            // button states
            Label("Pause", f != null && f.running ? "Pause" : "Resume");
            Active("Heatmap", driver.heatMap); Active("Routes", routes && routes.show); Active("Hazard", HazardVisible);
            Active("Analysis", analysis); Active("FirePlace", driver.clickToIgnite); Active("Demo", demo && demo.Running);
            Label("Demo", demo && demo.Running ? "Stop demo" : "Guided demo");
            Label("Flow", routes && routes.mode == RouteFlowVisualizer.Mode.CrowdFlow ? "Flow: crowd" : "Flow: routes");
            Label("ViewMode", desktop ? "View: " + desktop.mode : "View");
            if (legend) legend.SetActive(driver.heatMap);
        }
    }
}
