// Drives the existing EvacuationBuilding scene from the social-force simulator (tools/unity_bridge.mjs).
//
// With the bridge running, this component:
//   - stops the scene's CrowdSpawners (no NavMesh crowd) and instead instantiates the same agent prefab
//     (X Bot) for every simulated agent, with NavMeshAgent / AgentEvacuation / HazardDetection disabled;
//   - places and turns those characters from the simulator's state frames (30 Hz, interpolated);
//   - maps ExitManager.exits[i] to simulator exit i: click an exit (or press 1-9) to close/open it;
//   - follows the scene's HazardControllers: when a fire effect starts (F key in HazardController),
//     the simulator ignites at that hazard's position; when all stop (G), fire is switched off;
//   - paints the simulated fire spread / smoke / crowd density on the floor;
//   - sends the camera (the participant) to the simulator as a static obstacle, and frame statistics.
// Without the bridge (not started within connectTimeout seconds) the scene falls back to its
// original NavMesh behaviour: the spawners are re-enabled and nothing else changes.
// Keys: P run/pause, Backspace reset, 1-9 toggle exits, H heat-map. Floor-plan (x, y) = world (x - originX, z - originZ).
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.XR;

namespace Evac
{
    public class EvacBuildingDriver : MonoBehaviour
    {
        [Header("Bridge")]
        public bool useBridge = true;
        public string bridgeUrl = "ws://localhost:8790";
        public string sceneId = "UNITY";
        public float connectTimeout = 3f;
        public bool autoRun = true;
        [Tooltip("0 = use the CrowdSpawners' total agentCount")]
        public int agentsOverride = 0;

        [Header("Mapping (filled by Evacuation > Add Bridge Driver)")]
        public float originX, originZ;
        public float floorY = 0f;
        public Shader overlayShader;

        [Header("Display")]
        public bool heatMap = true;
        public bool showHud = true;

        [Header("Presentation layer (EvacuationSimulation scene; defaults keep the original behaviour)")]
        [Tooltip("When set, agents are drawn by the GPU-instanced crowd renderer instead of one prefab GameObject per agent")]
        public CrowdInstancedRenderer instancedCrowd;
        [Tooltip("Paint the original combined fire/smoke/density floor overlay")]
        public bool legacyOverlay = true;
        [Tooltip("Tint every renderer of a closed exit red (original look). Off when exits have EmergencyExitDoor visuals")]
        public bool tintExitObjects = true;
        [Tooltip("Left click on the floor starts a fire there (exits still toggle when clicked)")]
        public bool clickToIgnite = false;
        [Tooltip("Read keyboard shortcuts (P, Backspace, 1-9, H). Mouse clicks are handled separately")]
        public bool keyboardShortcuts = true;
        /// <summary>Optional pointer ray for clicks (the desktop controller supplies a crosshair ray while mouse-look is locked).</summary>
        public System.Func<Ray> pointerRay;

        EvacBridgeClient client;
        CrowdSpawner[] spawners;
        ExitManager exitManager;
        HazardController[] hazards;
        bool[] hazardWasActive;
        GameObject prefab;
        readonly List<Transform> agents = new List<Transform>();
        readonly List<Animator> animators = new List<Animator>();
        SceneMsg scene;
        StateFrame frame, prev;
        float frameArrive, frameInterval = 1f / 30f;
        MetricsMsg metrics;
        bool bridged, fellBack, configured, simFireOn;
        float startTime, nextUser, nextStats = 10f;
        string lastEvent = ""; float eventUntil;
        Texture2D overlay; Color32[] pixels;
        readonly Queue<float> frameMs = new Queue<float>();
        // automation (headless checks): -evacQuitAfter seconds  -evacScreenshot path  -evacIgnite
        float quitAfter = -1, shotAt = -1; string screenshotPath; bool shotDone, autoIgnite;

        public bool Bridged => bridged;

        // ------------------------------------------------------------------ read-only state for the presentation layer
        public bool FellBack => fellBack;
        public bool Connecting => !bridged && !fellBack;
        public EvacBridgeClient Client => client;
        public SceneMsg Scene => scene;
        public StateFrame Frame => frame;
        public StateFrame PrevFrame => prev;
        public MetricsMsg Metrics => metrics;
        public FieldFrame Field => field;
        /// <summary>Latest hazard grid (state, smoke byte pairs per hazard cell), or null before the first fire.</summary>
        public byte[] Hazard => lastHazard;
        public int HazardVersion { get; private set; }
        public float SimSpeed { get; private set; } = 1f;
        public string LastEvent => lastEvent;
        public float LastEventTime { get; private set; } = -100f;
        /// <summary>0..1 interpolation factor between PrevFrame and Frame for this render frame.</summary>
        public float InterpAlpha => prev == null ? 1f : Mathf.Clamp01((Time.unscaledTime - frameArrive) / frameInterval);
        public int TotalAgentsRequested => TotalAgents();
        public event System.Action<SceneMsg> SceneReady;
        public event System.Action<string> EventReceived;
        FieldFrame field;

        public Vector3 PlanToWorld(float x, float y) => World(x, y);
        public Vector2 WorldToPlan(Vector3 w) => new Vector2(w.x - originX, w.z - originZ);
        public bool ExitOpen(int i) => frame == null ? (scene != null && i < scene.exits.Length ? scene.exits[i].open : true) : (frame.exitMask & (1u << i)) != 0;
        public bool Running => frame != null && frame.running;

        // ------------------------------------------------------------------ commands for the dashboard, VR controllers and desktop input
        public void Run() { if (client) client.Run(); }
        public void Pause() { if (client) client.Pause(); }
        public void TogglePause() { if (Running) Pause(); else Run(); }
        public void ResetSimulation() { if (client) client.ResetSim(); ResetHazardControllers(); }
        public void ToggleExit(int i) { if (client && scene != null && i >= 0 && i < scene.exits.Length) client.ToggleExit(i); }
        public void SetExit(int i, bool open) { if (client && scene != null && i >= 0 && i < scene.exits.Length) client.SetExit(i, open); }
        public void SetSpeed(float s) { SimSpeed = Mathf.Clamp(s, 0.1f, 4f); if (client) client.SetSpeed(SimSpeed); }
        public void SetAgentCount(int n) { agentsOverride = Mathf.Max(1, n); if (client && client.Connected) client.Configure(sceneId, agentsOverride); }
        /// <summary>Start a fire at a world position (sent to the simulator, which spreads it).</summary>
        public void IgniteWorld(Vector3 w) { if (!client || scene == null) return; var p = WorldToPlan(w); if (p.x > 0 && p.y > 0 && p.x < scene.width && p.y < scene.height) client.Ignite(p.x, p.y); }
        /// <summary>Put out every fire (simulator and the scene's HazardController effects).</summary>
        public void ExtinguishAll() { ResetHazardControllers(); if (client) client.SetFire(false); }
        void ResetHazardControllers()
        {
            if (hazards == null) return;
            for (int i = 0; i < hazards.Length; i++) { if (hazards[i] && HazardActive(hazards[i])) hazards[i].DeactivateHazard(); hazardWasActive[i] = false; }
            hazardWasActiveAny = false;
        }

        void Awake()
        {
            ParseArgs();
            if (!useBridge) { enabled = false; return; }
            Application.runInBackground = true;
            spawners = FindObjectsByType<CrowdSpawner>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            exitManager = FindFirstObjectByType<ExitManager>();
            hazards = FindObjectsByType<HazardController>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            hazardWasActive = new bool[hazards.Length];
            prefab = spawners.Select(s => s.agentPrefab).FirstOrDefault(p => p);
            foreach (var s in spawners) s.enabled = false; // hold the NavMesh crowd until we know whether the bridge is up
            client = gameObject.AddComponent<EvacBridgeClient>();
            client.url = bridgeUrl;
            client.OnScene += OnScene;
            client.OnState += OnState;
            client.OnMetrics += m => metrics = m;
            client.OnField += f => field = f;
            client.OnEvent += t => { lastEvent = t; eventUntil = Time.unscaledTime + 4f; LastEventTime = Time.unscaledTime; EventReceived?.Invoke(t); Debug.Log("[EvacDriver] " + t); };
            startTime = Time.unscaledTime;
        }

        void ParseArgs()
        {
            var a = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length; i++)
            {
                string next = i + 1 < a.Length ? a[i + 1] : null;
                if (a[i] == "-evacUrl" && next != null) bridgeUrl = next;
                if (a[i] == "-evacQuitAfter") float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out quitAfter);
                if (a[i] == "-evacScreenshot") screenshotPath = next;
                if (a[i] == "-evacShotAt") float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out shotAt);
                if (a[i] == "-evacIgnite") autoIgnite = true;
                if (a[i] == "-evacNoBridge") useBridge = false;
            }
        }

        void FallBack()
        {
            fellBack = true;
            foreach (var s in spawners) s.enabled = true; // their Start() runs now and spawns the NavMesh crowd
            if (client) client.enabled = false;
            Debug.Log("[EvacDriver] bridge not reachable at " + bridgeUrl + "; using the scene's NavMesh crowd");
        }

        int TotalAgents() => agentsOverride > 0 ? agentsOverride : Mathf.Max(1, spawners.Sum(s => s.agentCount));

        void OnScene(SceneMsg s)
        {
            if (s.id != sceneId)
            {
                if (!configured) { configured = true; client.Send("{\"type\":\"config\",\"scene\":\"" + sceneId + "\",\"agents\":" + TotalAgents() + "}"); }
                return;
            }
            scene = s; bridged = true;
            client.HazardCells = s.hazardW * s.hazardH; // state frames carry the hazard grid only when the client knows its size
            // agents placed directly in the scene (not by a spawner) would keep walking on the NavMesh: hide them
            foreach (var nav in FindObjectsByType<NavMeshAgent>(FindObjectsSortMode.None))
                if (!nav.transform.IsChildOf(transform) && nav.gameObject.name.IndexOf("SimAgent_", System.StringComparison.Ordinal) < 0) { nav.gameObject.SetActive(false); hiddenNavAgents.Add(nav.gameObject); }
            foreach (var t in agents) if (t) Destroy(t.gameObject);
            agents.Clear(); animators.Clear();
            var parent = instancedCrowd ? null : new GameObject("Simulated Crowd").transform;
            for (int i = 0; i < (instancedCrowd ? 0 : s.agents); i++)
            {
                GameObject go = prefab ? Instantiate(prefab, parent) : GameObject.CreatePrimitive(PrimitiveType.Capsule);
                go.name = "SimAgent_" + i;
                go.transform.SetParent(parent, true);
                if (go.TryGetComponent<NavMeshAgent>(out var nav)) nav.enabled = false;
                foreach (var b in go.GetComponents<MonoBehaviour>()) if (b is AgentEvacuation || b is HazardDetection) b.enabled = false;
                agents.Add(go.transform);
                animators.Add(go.GetComponentInChildren<Animator>());
                go.SetActive(false);
            }
            if (legacyOverlay) BuildOverlay(s);
            simFireOn = false; lastHazard = null; field = null; HazardVersion++;
            if (!Mathf.Approximately(SimSpeed, 1f)) client.SetSpeed(SimSpeed);
            for (int i = 0; i < hazards.Length; i++) hazardWasActive[i] = false;
            if (autoRun) client.Run();
            SceneReady?.Invoke(s);
            Debug.Log($"[EvacDriver] bridged to {bridgeUrl}: scene {s.id}, {s.agents} simulated agents using prefab '{(prefab ? prefab.name : "capsule")}', {s.exits.Length} exits");
        }

        void OnState(StateFrame f)
        {
            if (scene == null || (instancedCrowd ? f.n != scene.agents : f.n != agents.Count)) return;
            prev = frame != null && frame.n == f.n ? frame : null;
            if (prev != null) frameInterval = Mathf.Clamp(Time.unscaledTime - frameArrive, 0.01f, 0.2f);
            frame = f; frameArrive = Time.unscaledTime;
            if (f.hazard != null) { lastHazard = f.hazard; HazardVersion++; }
            if (legacyOverlay) PaintOverlay(f);
            simFireOn = f.fireOn;
        }

        Vector3 World(float x, float y) => new Vector3(x + originX, floorY, y + originZ);

        void Update()
        {
            frameMs.Enqueue(Time.unscaledDeltaTime * 1000f); while (frameMs.Count > 900) frameMs.Dequeue();
            if (!bridged && !fellBack && Time.unscaledTime - startTime > connectTimeout && !client.Connected) FallBack();
            if (client && client.Connected && !configured && scene == null) { configured = true; client.Send("{\"type\":\"config\",\"scene\":\"" + sceneId + "\",\"agents\":" + TotalAgents() + "}"); }
            Automation();
            if (!bridged) return;

            // characters from the simulator, interpolated between 30 Hz frames (the instanced renderer reads Frame itself)
            if (frame != null && !instancedCrowd)
            {
                float a = prev == null ? 1f : Mathf.Clamp01((Time.unscaledTime - frameArrive) / frameInterval);
                for (int i = 0; i < agents.Count; i++)
                {
                    var t = agents[i]; bool alive = frame.status[i] == 1;
                    if (t.gameObject.activeSelf != alive) t.gameObject.SetActive(alive);
                    if (!alive) continue;
                    float x = frame.agents[i * 4], y = frame.agents[i * 4 + 1], vx = frame.agents[i * 4 + 2], vy = frame.agents[i * 4 + 3];
                    if (prev != null && prev.status[i] == 1) { x = Mathf.Lerp(prev.agents[i * 4], x, a); y = Mathf.Lerp(prev.agents[i * 4 + 1], y, a); }
                    t.position = World(x, y);
                    if (vx * vx + vy * vy > 0.01f) t.rotation = Quaternion.Slerp(t.rotation, Quaternion.LookRotation(new Vector3(vx, 0, vy)), 10f * Time.deltaTime);
                    var an = animators[i];
                    if (an) an.speed = Mathf.Clamp(Mathf.Sqrt(vx * vx + vy * vy) / 1.3f, 0.2f, 2f);
                }
            }

            // exits: keys 1-9 and clicks on the exit objects
            int exitCount = scene.exits.Length;
            if (keyboardShortcuts) for (int k = 0; k < Mathf.Min(9, exitCount); k++) if (Input.GetKeyDown(KeyCode.Alpha1 + k)) client.ToggleExit(k);
            if (Input.GetMouseButtonDown(0) && Camera.main && !PointerOverUI())
            {
                var ray = pointerRay != null ? pointerRay() : Camera.main.ScreenPointToRay(Input.mousePosition);
                if (Physics.Raycast(ray, out var hit, 500f, ~0, QueryTriggerInteraction.Ignore))
                {
                    var interactable = hit.transform.GetComponentInParent<IEvacInteractable>();
                    int id = ExitIndexOf(hit.transform);
                    if (interactable != null) interactable.Interact();
                    else if (id >= 0) client.ToggleExit(id);
                    else if (clickToIgnite && hit.normal.y > 0.6f && hit.point.y - floorY < 1.2f) IgniteWorld(hit.point);
                }
            }
            if (tintExitObjects) TintExits();
            if (keyboardShortcuts)
            {
                if (Input.GetKeyDown(KeyCode.P)) { if (frame != null && frame.running) client.Pause(); else client.Run(); }
                if (Input.GetKeyDown(KeyCode.Backspace)) ResetSimulation();
                if (Input.GetKeyDown(KeyCode.H)) heatMap = !heatMap;
            }

            // hazards: the scene's HazardControllers drive the simulator's fire
            bool anyActive = false;
            for (int i = 0; i < hazards.Length; i++)
            {
                bool on = HazardActive(hazards[i]);
                anyActive |= on;
                if (on && !hazardWasActive[i]) { var p = hazards[i].transform.position; client.Ignite(p.x - originX, p.z - originZ); }
                hazardWasActive[i] = on;
            }
            if (!anyActive && simFireOn && hazards.Length > 0 && hazardWasActiveAny) client.SetFire(false);
            hazardWasActiveAny = anyActive;

            // participant as a static obstacle
            var cam = Camera.main;
            if (cam && Time.unscaledTime > nextUser)
            {
                nextUser = Time.unscaledTime + 0.1f;
                var c = cam.transform.position;
                float px = c.x - originX, py = c.z - originZ;
                if (px > 0 && py > 0 && px < scene.width && py < scene.height && c.y - floorY < 2.5f) client.SetUser(px, py); else client.ClearUser();
            }
            if (Time.unscaledTime > nextStats) { nextStats = Time.unscaledTime + 10f; SendFrameStats(); }
        }
        bool hazardWasActiveAny;
        readonly List<GameObject> hiddenNavAgents = new List<GameObject>();

        static bool PointerOverUI() => UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();

        /// <summary>Index of the exit (ExitManager.exits) that owns this transform, or -1.</summary>
        public int ExitIndexOf(Transform hitT)
        {
            if (exitManager == null || exitManager.exits == null) return -1;
            for (int i = 0; i < exitManager.exits.Length; i++)
            {
                var e = exitManager.exits[i]; if (!e) continue;
                var group = e.parent ? e.parent : e;
                for (var t = hitT; t; t = t.parent) if (t == e || t == group) return i;
            }
            return -1;
        }

        MaterialPropertyBlock mpb;
        uint lastMask = uint.MaxValue;
        void TintExits()
        {
            if (frame == null || exitManager == null || frame.exitMask == lastMask) return;
            lastMask = frame.exitMask;
            mpb ??= new MaterialPropertyBlock();
            for (int i = 0; i < exitManager.exits.Length; i++)
            {
                var e = exitManager.exits[i]; if (!e) continue;
                bool open = (frame.exitMask & (1u << i)) != 0;
                var group = e.parent ? e.parent : e;
                foreach (var r in group.GetComponentsInChildren<Renderer>())
                {
                    r.GetPropertyBlock(mpb);
                    if (open) mpb.Clear(); else { mpb.SetColor("_BaseColor", new Color(0.9f, 0.2f, 0.15f)); mpb.SetColor("_Color", new Color(0.9f, 0.2f, 0.15f)); }
                    r.SetPropertyBlock(mpb);
                }
            }
        }

        static bool HazardActive(HazardController h)
        {
            if (!h || !h.fireEffect || !h.fireEffect.activeInHierarchy) return false;
            foreach (var ps in h.fireEffect.GetComponentsInChildren<ParticleSystem>(true)) if (ps.isPlaying) return true;
            return false;
        }

        // ------------------------------------------------------------------ floor overlay (fire spread, smoke, density)
        void BuildOverlay(SceneMsg s)
        {
            var old = transform.Find("SimOverlay"); if (old) Destroy(old.gameObject);
            overlay = new Texture2D(s.hazardW, s.hazardH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            pixels = new Color32[s.hazardW * s.hazardH];
            overlay.SetPixels32(pixels); overlay.Apply();
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad); Destroy(q.GetComponent<Collider>());
            q.name = "SimOverlay"; q.transform.SetParent(transform, false);
            float w = s.hazardW * s.hazardCell, h = s.hazardH * s.hazardCell;
            q.transform.position = new Vector3(originX + w / 2, floorY + 0.03f, originZ + h / 2);
            q.transform.rotation = Quaternion.Euler(90, 0, 0);
            q.transform.localScale = new Vector3(w, h, 1);
            var sh = overlayShader ? overlayShader : Shader.Find("Sprites/Default");
            q.GetComponent<Renderer>().sharedMaterial = new Material(sh) { mainTexture = overlay };
        }

        byte[] lastHazard;
        void PaintOverlay(StateFrame f)
        {
            if (overlay == null) return;
            if (f.hazard != null) lastHazard = f.hazard;
            int w = scene.hazardW, h = scene.hazardH; float cell = scene.hazardCell;
            var density = new float[w * h];
            if (heatMap) for (int i = 0; i < f.n; i++) if (f.status[i] == 1) { int cx = Mathf.Clamp((int)(f.agents[i * 4] / cell), 0, w - 1), cy = Mathf.Clamp((int)(f.agents[i * 4 + 1] / cell), 0, h - 1); density[cy * w + cx] += 1f / (cell * cell); }
            float flicker = 0.75f + 0.25f * Mathf.Sin(Time.time * 11f);
            for (int c = 0; c < w * h; c++)
            {
                var p = new Color32(0, 0, 0, 0);
                if (density[c] > 0.5f) { float t = Mathf.Clamp01(density[c] / 5f); p = new Color32(255, (byte)(220 - 170 * t), 60, (byte)(40 + 120 * t)); }
                if (lastHazard != null)
                {
                    byte st = lastHazard[c * 2], sm = lastHazard[c * 2 + 1];
                    if (sm > 6) { float t = sm / 255f; p = Color32.Lerp(p, new Color32(70, 70, 76, 200), t); p.a = (byte)Mathf.Max(p.a, 180 * t); }
                    if (st == 1) p = new Color32(255, (byte)(60 + 80 * flicker), 20, 220);
                    else if (st == 2) p = new Color32(40, 30, 28, 200);
                }
                pixels[c] = p;
            }
            overlay.SetPixels32(pixels); overlay.Apply(false);
        }

        // ------------------------------------------------------------------ HUD, statistics, automation
        void OnGUI()
        {
            if (!showHud || XRSettings.isDeviceActive) return;
            string t;
            if (fellBack) t = "Simulation bridge not running: NavMesh crowd (original behaviour).\nStart it with:  npm run unity-bridge";
            else if (!bridged) t = "Connecting to simulation bridge " + bridgeUrl + " ... (" + client.Status + ")";
            else
            {
                t = $"Social-force simulation ({metrics?.variant})   {(frame != null && frame.running ? "RUNNING" : "PAUSED")}   t = {(frame?.time ?? 0):F1} s\n" +
                    $"Evacuated {(frame?.evacuated ?? 0)} / {scene.agents}   Casualty flags {(frame?.casualties ?? 0)}   Burning cells {(metrics?.burning ?? 0)}\n" +
                    string.Join("   ", scene.exits.Select(e => $"[{e.id + 1}] {e.name} {(((frame?.exitMask ?? ~0u) & (1u << e.id)) != 0 ? "open" : "CLOSED")} {(metrics?.exitCounts != null && e.id < metrics.exitCounts.Length ? metrics.exitCounts[e.id] : 0)}")) + "\n" +
                    (frame != null && frame.evacuationTime > 0 ? $"Evacuation complete at {frame.evacuationTime:F1} s\n" : "") +
                    (frame != null && frame.noRoute ? "NO ROUTE: every exit is closed\n" : "") +
                    (Time.unscaledTime < eventUntil ? lastEvent + "\n" : "") +
                    "P run/pause   Backspace reset   1-9 or click exit = toggle   F / G fire on / off   H heat-map";
            }
            GUI.Box(new Rect(10, 10, 620, 118), "");
            GUI.Label(new Rect(18, 14, 610, 112), t);
        }

        void SendFrameStats()
        {
            if (frameMs.Count == 0 || !client.Connected) return;
            var a = frameMs.ToArray(); System.Array.Sort(a);
            float target = 1000f / Mathf.Max(30f, (float)Screen.currentResolution.refreshRateRatio.value);
            client.Send(System.FormattableString.Invariant($"{{\"type\":\"frameStats\",\"xr\":{(XRSettings.isDeviceActive ? "true" : "false")},\"xr_device\":\"{XRSettings.loadedDeviceName}\",\"mean_frame_ms\":{a.Average():F3},\"p95_ms\":{a[(int)(a.Length * 0.95f)]:F3},\"p99_ms\":{a[(int)(a.Length * 0.99f)]:F3},\"dropped_frac\":{a.Count(v => v > target * 1.5f) / (float)a.Length:F4},\"target_ms\":{target:F2},\"frames\":{a.Length},\"gpu\":\"{SystemInfo.graphicsDeviceName.Replace("\"", "")}\",\"resolution\":\"{Screen.width}x{Screen.height}\"}}"));
        }

        void Automation()
        {
            if (quitAfter <= 0) return;
            float el = Time.unscaledTime - startTime;
            if (autoIgnite && bridged && el > 3f && hazards.Length > 0 && !hazardWasActive[0]) { hazards[0].ActivateHazard(); autoIgnite = false; }
            if (screenshotPath != null && !shotDone && el > (shotAt > 0 ? shotAt : quitAfter * 0.7f)) { ScreenCapture.CaptureScreenshot(screenshotPath); shotDone = true; }
            if (el > quitAfter)
            {
                SendFrameStats();
                int active = agents.Count(t => t && t.gameObject.activeSelf);
                Debug.Log($"[EvacDriver] quit: bridged={bridged} fellBack={fellBack} framesReceived={client?.FramesReceived} simTime={(frame?.time ?? 0):F1} evacuated={(frame?.evacuated ?? 0)} activeCharacters={active} fire={(frame?.fireOn ?? false)} navAgentsInScene={FindObjectsByType<NavMeshAgent>(FindObjectsSortMode.None).Count(n => n.enabled)}");
                Application.Quit();
            }
        }
    }
}
