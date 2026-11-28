// Guided demonstration for project evaluations. It only performs the inputs a presenter would (run the
// simulation, ignite the scenario hazard, ask the user to close an exit, switch on the heat-map) and narrates;
// every number in the captions is read back from the simulator, nothing is scripted or faked.
//   1 crowd already evacuating          5 user closes the suggested exit (door / VR trigger); waits for it
//   2 fire starts in the scenario room  6 simulator rebuilds routes; agents redistribute to remaining exits
//   3 fire spreads, danger zones        7 heat-map shows congestion and bottlenecks
//   4 routes through smoke turn amber   8 summary when the simulator reports the evacuation complete
using System.Collections;
using UnityEngine;

namespace Evac
{
    public class DemoScenarioDirector : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public HazardController scenarioHazard;
        public DesktopPlayerController desktop;
        public RouteFlowVisualizer routes;
        public bool autoStart = false;
        [Tooltip("Seconds of simulated time before the fire starts")] public float fireDelay = 6f;
        [Tooltip("Seconds to wait for the user to close the exit before continuing (the exit is never closed for them)")]
        public float closeExitTimeout = 45f;
        [Tooltip("Move the desktop viewer next to the exit the user is asked to close")] public bool moveDesktopViewer = true;

        public string Caption { get; private set; } = "";
        public bool Running { get; private set; }
        public int Step { get; private set; }
        Coroutine co;

        void Start()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!desktop) desktop = FindFirstObjectByType<DesktopPlayerController>(FindObjectsInactive.Include);
            if (!routes) routes = FindFirstObjectByType<RouteFlowVisualizer>();
            if (ScenarioSettings.FromMenu) autoStart = ScenarioSettings.GuidedDemo;
            if (autoStart) StartDemo();
        }

        public void StartDemo() { StopDemo(); co = StartCoroutine(Run()); }
        public void StopDemo() { if (co != null) StopCoroutine(co); co = null; Running = false; Caption = ""; }

        float SimTime => driver && driver.Frame != null ? driver.Frame.time : 0;
        IEnumerator WaitSim(float seconds) { float t0 = SimTime; float r0 = Time.unscaledTime; while (SimTime - t0 < seconds && Time.unscaledTime - r0 < seconds * 6 + 5) yield return null; }

        IEnumerator Run()
        {
            Running = true; Step = 0;
            Caption = "Connecting to the simulator ...";
            while (driver && !driver.Bridged) { if (driver.FellBack) { Caption = "The guided demo needs the simulation bridge (npm run unity-bridge)."; Running = false; yield break; } yield return null; }
            // fresh run so the scenario starts from the initial state
            driver.ExtinguishAll(); driver.ResetSimulation();
            float tw = Time.unscaledTime; while (Time.unscaledTime - tw < 0.5f) yield return null;
            while (driver.Frame == null) yield return null;
            driver.Run();
            int total = driver.Scene.agents;
            Step = 1; Caption = $"<b>1</b>  {total:N0} occupants are evacuating to the nearest exits. Every position comes from the GPU social-force simulation.";
            if (routes) routes.show = true;
            yield return WaitSim(fireDelay);

            Step = 2;
            Vector3 firePos = scenarioHazard ? scenarioHazard.transform.position : Vector3.zero;
            if (scenarioHazard) scenarioHazard.ActivateHazard(); else driver.IgniteWorld(firePos);
            Caption = $"<b>2</b>  FIRE in the {RoomName(firePos)}. The fire alarm sounds; the simulator starts spreading the fire.";
            while (driver.Frame != null && !driver.Frame.fireOn) yield return null;
            yield return WaitSim(6f);

            Step = 3; Caption = $"<b>3</b>  The fire is spreading ({Burning():F0} m² burning). Red stripes mark danger zones; smoke collects under the ceiling.";
            yield return WaitSim(7f);

            Step = 4; Caption = "<b>4</b>  Routes are re-planned from the fire's cost field: amber arrows run through smoke or danger, agents turn away from blocked corridors.";
            yield return WaitSim(7f);

            // suggest the open exit that currently takes the most people (the user decides; we only ask)
            int target = BusiestOpenExit();
            if (target >= 0)
            {
                Step = 5;
                string en = driver.Scene.exits[target].name;
                if (moveDesktopViewer && desktop && desktop.isActiveAndEnabled) MoveViewerNear(target);
                Caption = $"<b>5</b>  Now close <b>{en}</b>: click its door (VR: point and pull the trigger). The simulator receives the change immediately.";
                float t0 = Time.unscaledTime;
                while (driver.ExitOpen(target) && Time.unscaledTime - t0 < closeExitTimeout) yield return null;
                if (!driver.ExitOpen(target))
                {
                    Step = 6;
                    var m = driver.Metrics;
                    Caption = $"<b>6</b>  {en} is closed. Routes rebuilt in {(m != null ? m.lastRouteMs : 0):F0} ms; agents that were heading there now reroute to the remaining exits.";
                    yield return WaitSim(9f);
                }
                else Caption = $"<b>5</b>  {en} was left open; continuing.";
            }

            Step = 7; driver.heatMap = true;
            Caption = "<b>7</b>  Density heat-map on: yellow to red shows congestion. Watch the queues form at the busiest exits.";
            yield return WaitSim(10f);

            Step = 8;
            float r = Time.unscaledTime;
            while (driver.Frame != null && driver.Frame.evacuationTime <= 0 && Time.unscaledTime - r < 120f)
            {
                var f = driver.Frame;
                Caption = $"<b>8</b>  Evacuated {f.evacuated:N0} / {total:N0} · remaining {f.alive:N0} · casualty flags {f.casualties} · T+{f.time:F0} s";
                yield return null;
            }
            var fin = driver.Frame;
            if (fin != null && fin.evacuationTime > 0) Caption = $"<b>Done</b>  Evacuation complete in {fin.evacuationTime:F1} s: {fin.evacuated:N0} evacuated, {fin.casualties} casualty flags. Dashboard: per-exit counts and timings.";
            Running = false;
            yield return new WaitForSecondsRealtime(20f);
            if (!Running) Caption = "";
        }

        float Burning() { var m = driver.Metrics; var s = driver.Scene; return m != null && s != null ? m.burning * s.hazardCell * s.hazardCell : 0; }

        int BusiestOpenExit()
        {
            var m = driver.Metrics; var s = driver.Scene; if (s == null) return -1;
            // pick the open exit with the most agents currently nearest to it (from the live frame)
            var f = driver.Frame; int best = -1; int bestN = -1;
            var counts = new int[s.exits.Length];
            if (f != null)
                for (int i = 0; i < f.n; i++)
                {
                    if (f.status[i] != 1) continue;
                    float x = f.agents[i * 4], y = f.agents[i * 4 + 1]; int k = -1; float bd = float.MaxValue;
                    for (int e = 0; e < s.exits.Length; e++) { if (!driver.ExitOpen(e)) continue; var d = s.exits[e].door; float dx = (d[0] + d[2]) / 2 - x, dy = (d[1] + d[3]) / 2 - y, dd = dx * dx + dy * dy; if (dd < bd) { bd = dd; k = e; } }
                    if (k >= 0) counts[k]++;
                }
            int openCount = 0; for (int e = 0; e < s.exits.Length; e++) if (driver.ExitOpen(e)) openCount++;
            if (openCount < 2) return -1; // never ask to close the last exit
            for (int e = 0; e < s.exits.Length; e++) if (driver.ExitOpen(e) && counts[e] > bestN) { bestN = counts[e]; best = e; }
            return best;
        }

        void MoveViewerNear(int exit)
        {
            var d = driver.Scene.exits[exit].door;
            var door = driver.PlanToWorld((d[0] + d[2]) / 2, (d[1] + d[3]) / 2);
            var centre = driver.PlanToWorld(driver.Scene.width / 2, driver.Scene.height / 2);
            var inward = Vector3.ProjectOnPlane(centre - door, Vector3.up).normalized;
            // stand 5 m inside the building, looking at the door
            var pos = door + inward * 5f; pos.y = driver.floorY + 0.05f;
            desktop.SetMode(DesktopPlayerController.Mode.Walk);
            var cc = desktop.GetComponent<CharacterController>(); if (cc) cc.enabled = false;
            desktop.transform.position = pos; desktop.transform.rotation = Quaternion.LookRotation(-inward);
            if (cc) cc.enabled = true;
            desktop.SendMessage("ResetLook", SendMessageOptions.DontRequireReceiver);
        }

        string RoomName(Vector3 p)
        {
            foreach (var r in FindObjectsByType<RoomLabel>(FindObjectsSortMode.None)) if (r.Contains(p)) return r.roomName;
            return "building";
        }
    }
}
