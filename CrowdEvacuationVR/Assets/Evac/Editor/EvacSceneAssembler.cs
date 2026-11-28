// Builds the polished scenes: MainMenu, EvacuationSimulation, SimulationAnalysis.
//   Evacuation > Build Polished Scenes        (everything, then exports the floor plan for the simulator)
//   Unity -batchmode -executeMethod Evac.EditorTools.EvacSceneAssembler.BuildAllCli
// The original EvacuationBuilding scene and its bridge setup are untouched.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Evac.EditorTools
{
    public static class EvacSceneAssembler
    {
        public const string SimScene = "Assets/Scenes/EvacuationSimulation.unity";
        public const string AnalysisScene = "Assets/Scenes/SimulationAnalysis.unity";
        public const string MenuScene = "Assets/Scenes/MainMenu.unity";
        public const string SceneId = "UNITY_OFFICE";
        const string AgentPrefab = "Assets/Prefab/X Bot@Reloading.prefab";

        [MenuItem("Evacuation/Build Polished Scenes (Menu, Simulation, Analysis)", priority = 0)]
        public static void BuildAll()
        {
            EnsureLayer("Ceiling");
            NavAgentRadius();
            var mats = EvacAssetFactory.CreateAll();
            var prof = EvacAssetFactory.Profiles();
            BuildSimulation(SimScene, false, mats, prof);
            BakeNavMeshAndExport(SimScene);
            BuildSimulation(AnalysisScene, true, mats, prof);
            ApplyOrigin(AnalysisScene);
            BuildMenu(mats, prof);
            EvacXRSetup.Configure();
            SetBuildScenes();
            EditorSceneManager.OpenScene(SimScene);
            Debug.Log("[EvacBuild] polished scenes built: " + string.Join(", ", MenuScene, SimScene, AnalysisScene));
        }

        public static void BuildAllCli() { BuildAll(); AssetDatabase.SaveAssets(); }

        [MenuItem("Evacuation/Re-export Office Floor Plan", priority = 1)]
        public static void ReExport() { BakeNavMeshAndExport(SimScene); ApplyOrigin(AnalysisScene); EditorSceneManager.OpenScene(SimScene); }

        /// <summary>Default NavMesh agent radius 0.3 m (a person), so 1.0 m office doors stay passable for the fallback crowd.</summary>
        static void NavAgentRadius()
        {
            var so = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset")[0]);
            var set = so.FindProperty("m_Settings"); if (set == null || set.arraySize == 0) return;
            var r = set.GetArrayElementAtIndex(0).FindPropertyRelative("agentRadius"); if (r != null && r.floatValue > 0.3f) { r.floatValue = 0.3f; so.ApplyModifiedProperties(); }
        }

        public static int EnsureLayer(string name)
        {
            int existing = LayerMask.NameToLayer(name); if (existing >= 0) return existing;
            var tm = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tm.FindProperty("layers");
            for (int i = 8; i < 32; i++) { var p = layers.GetArrayElementAtIndex(i); if (string.IsNullOrEmpty(p.stringValue)) { p.stringValue = name; tm.ApplyModifiedProperties(); return i; } }
            return 0;
        }

        static Transform Group(string n, Transform parent = null) { var g = new GameObject(n); if (parent) g.transform.SetParent(parent, false); return g.transform; }

        // ================================================================== simulation scenes
        static void BuildSimulation(string path, bool analysis, EvacAssetFactory.Set M, (VolumeProfile main, VolumeProfile alarm) prof)
        {
            EvacMeshBuilder.BeginSession();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            int ceilingLayer = LayerMask.NameToLayer("Ceiling");

            var env = Group("Environment"); env.gameObject.AddComponent<EvacNonBlocking>();
            var lighting = Group("Lighting");
            var sun = Environment(env, lighting, M, prof);
            var building = EvacBuildingGenerator.Build(null, M, ceilingLayer);
            building.root.name = "Building";
            building.lightsRoot.SetParent(lighting, true);
            ReflectionProbes(lighting);

            // ---------------- emergency exits
            var exitsRoot = Group("Emergency Exits");
            var em = exitsRoot.gameObject.AddComponent<ExitManager>();
            var destinations = new List<Transform>(); var doors = new List<EmergencyExitDoor>();
            var beacons = new List<Transform>(); var lenses = new List<Renderer>();
            for (int i = 0; i < building.exits.Count; i++)
            {
                var d = BuildExit(exitsRoot, building.exits[i], i, M, beacons, lenses);
                destinations.Add(d.destination); doors.Add(d.door);
            }
            em.exits = destinations.ToArray(); em.exitSampleRadius = 4f;

            // ---------------- hazards (scene fire origins; F starts the scenario fire)
            var hz = Group("Hazards");
            var scenario = Hazard(hz, "Fire_Hazard_OpenOffice", new Vector3(10f, 0, 22f), KeyCode.F, KeyCode.G, M);
            Hazard(hz, "Fire_Hazard_Kitchen", new Vector3(23f, 0, 20f), KeyCode.None, KeyCode.None, M);
            Hazard(hz, "Fire_Hazard_ServerRoom", new Vector3(16f, 0, 4.8f), KeyCode.None, KeyCode.None, M);

            // ---------------- crowd: spawn zones in every occupied room + the instanced renderer
            var crowdRoot = Group("Crowd");
            var spawnRoot = Group("Spawn Zones", crowdRoot);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AgentPrefab);
            foreach (var r in building.rooms.Where(r => r.spawn > 0))
            {
                var g = new GameObject("Spawn_" + r.name.Replace(' ', '_').Replace("&", "and")); g.transform.SetParent(spawnRoot, false);
                var inset = 0.6f; var rr = r.r;
                g.transform.position = new Vector3(rr.center.x, 1f, rr.center.y);
                var bc = g.AddComponent<BoxCollider>(); bc.isTrigger = true; bc.size = new Vector3(Mathf.Max(0.5f, rr.width - 2 * inset), 2f, Mathf.Max(0.5f, rr.height - 2 * inset));
                var sp = g.AddComponent<CrowdSpawner>(); sp.agentPrefab = prefab; sp.spawnZone = bc; sp.exitManager = em; sp.agentCount = Mathf.Max(2, r.spawn / 6); sp.spawnSpacing = 1.0f;
            }
            var crowdGo = new GameObject("GPU Instanced Crowd"); crowdGo.transform.SetParent(crowdRoot, false);
            var crowd = crowdGo.AddComponent<CrowdInstancedRenderer>(); crowd.crowdMaterial = M.crowd;

            // ---------------- simulation managers
            var simRoot = Group("Simulation");
            var bridge = new GameObject(EvacBridgeSetup.DriverName); bridge.transform.SetParent(simRoot, false);
            var driver = bridge.AddComponent<EvacBuildingDriver>();
            driver.sceneId = SceneId; driver.useBridge = true; driver.autoRun = true; driver.agentsOverride = 600;
            driver.instancedCrowd = crowd; driver.legacyOverlay = false; driver.tintExitObjects = false; driver.clickToIgnite = true;
            driver.showHud = false; driver.heatMap = analysis; driver.overlayShader = Shader.Find("Sprites/Default");
            crowd.driver = driver;
            var managers = new GameObject("Simulation Managers"); managers.transform.SetParent(simRoot, false);
            managers.AddComponent<PerformanceMonitor>();
            var bench = managers.AddComponent<CrowdScalingBenchmark>(); bench.driver = driver; bench.crowd = crowd;
            var demo = managers.AddComponent<DemoScenarioDirector>(); demo.driver = driver; demo.scenarioHazard = scenario.GetComponent<HazardController>(); demo.autoStart = false;
            var boot = managers.AddComponent<ScenarioBootstrap>(); boot.driver = driver; boot.analysisScene = analysis; boot.defaultAgents = 600;
            foreach (var d in doors) d.driver = driver;

            // ---------------- visualisation
            var vis = Group("Visualization"); vis.gameObject.AddComponent<EvacNonBlocking>();
            var ho = Comp<HazardOverlay>(vis, "Hazard Overlay"); ho.driver = driver; ho.overlayMaterial = M.hazardOverlay; ho.smokeMaterial = M.smokeLayer; ho.ceilingHeight = EvacBuildingGenerator.H - 0.06f;
            var fv = Comp<FireVisualizer>(vis, "Fire & Smoke"); fv.driver = driver; fv.overlay = ho; fv.flameMaterial = M.flame; fv.smokeMaterial = M.smoke; fv.emberMaterial = M.ember; fv.ceilingHeight = EvacBuildingGenerator.H; fv.EnsureSystems();
            var dh = Comp<DensityHeatmap>(vis, "Density Heatmap"); dh.driver = driver; dh.heatmapMaterial = M.heatmap;
            var rf = Comp<RouteFlowVisualizer>(vis, "Route Flow Field"); rf.driver = driver; rf.arrowMaterial = M.floorArrow; rf.worldFootprint = new Rect(0.2f, 0.2f, EvacBuildingGenerator.W - 0.4f, EvacBuildingGenerator.D - 0.4f); rf.show = true;
            demo.routes = rf;
            var alarm = Comp<AlarmLighting>(vis, "Fire Alarm"); alarm.driver = driver; alarm.roomLights = building.roomLights.ToArray(); alarm.beacons = beacons.ToArray(); alarm.beaconLenses = lenses.ToArray();
            var sirenGo = new GameObject("Siren"); sirenGo.transform.SetParent(alarm.transform, false); var siren = sirenGo.AddComponent<AudioSource>(); siren.playOnAwake = false; sirenGo.AddComponent<SirenGenerator>(); alarm.siren = siren;

            // ---------------- post-processing
            var pp = Group("Post Processing");
            var gv = new GameObject("Global Volume"); gv.transform.SetParent(pp, false); var v = gv.AddComponent<Volume>(); v.isGlobal = true; v.sharedProfile = prof.main; v.priority = 0;
            var av = new GameObject("Alarm Volume"); av.transform.SetParent(pp, false); var a = av.AddComponent<Volume>(); a.isGlobal = true; a.sharedProfile = prof.alarm; a.priority = 1; a.weight = 0;
            alarm.alarmVolume = a;

            // ---------------- players (desktop + VR) and UI
            var players = Group("Players"); players.gameObject.AddComponent<EvacNonBlocking>();
            var selector = players.gameObject.AddComponent<ExperienceModeSelector>();
            var desktop = DesktopRig(players, driver, analysis);
            var vr = VRRig(players, driver, M);
            selector.desktopRig = desktop.gameObject; selector.vrRig = vr.gameObject;
            demo.desktop = desktop;

            var ui = Group("UI");
            var es = new GameObject("EventSystem"); es.transform.SetParent(ui, false); es.AddComponent<EventSystem>(); es.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
            var dash = EvacUIBuilder.BuildDesktopDashboard(ui, building.exits, analysis);
            dash.driver = driver; dash.heatmap = dh; dash.hazardOverlay = ho; dash.fire = fv; dash.routes = rf; dash.crowd = crowd; dash.alarm = alarm;
            dash.desktop = desktop; dash.vrRig = vr; dash.benchmark = bench; dash.demo = demo; dash.scenarioHazard = scenario.GetComponent<HazardController>();
            selector.desktopDashboard = dash.gameObject;
            boot.dashboard = dash;
            var wrist = EvacUIBuilder.BuildWristDashboard(vr.leftHand, building.exits);
            wrist.driver = driver; wrist.heatmap = dh; wrist.hazardOverlay = ho; wrist.fire = fv; wrist.routes = rf; wrist.crowd = crowd; wrist.alarm = alarm; wrist.vrRig = vr; wrist.demo = demo; wrist.scenarioHazard = scenario.GetComponent<HazardController>();
            wrist.keyboard = false; wrist.compact = true;
            vr.wristMenu = wrist.gameObject;

            // ---------------- navigation (for the scene's original NavMesh fallback crowd)
            var nav = new GameObject("Navigation"); var surf = nav.AddComponent<NavMeshSurface>();
            surf.collectObjects = CollectObjects.Volume; surf.center = new Vector3(EvacBuildingGenerator.W / 2, 1.5f, EvacBuildingGenerator.D / 2); surf.size = new Vector3(EvacBuildingGenerator.W + 6, 4, EvacBuildingGenerator.D + 6);
            surf.useGeometry = NavMeshCollectGeometry.PhysicsColliders; surf.layerMask = ~(1 << ceilingLayer);

            RenderSettings.sun = sun;
            EditorSceneManager.SaveScene(scene, path);
        }

        static T Comp<T>(Transform parent, string name) where T : Component { var g = new GameObject(name); g.transform.SetParent(parent, false); return g.AddComponent<T>(); }

        // ================================================================== environment
        static Light Environment(Transform env, Transform lighting, EvacAssetFactory.Set M, (VolumeProfile main, VolumeProfile alarm) prof)
        {
            var sunGo = new GameObject("Sun"); sunGo.transform.SetParent(lighting, false);
            sunGo.transform.rotation = Quaternion.Euler(38f, 32f, 0);
            var sun = sunGo.AddComponent<Light>(); sun.type = LightType.Directional; sun.intensity = 1.9f; sun.color = new Color(1f, 0.94f, 0.85f);
            sun.shadows = LightShadows.Soft; sun.shadowStrength = 0.9f; sun.shadowBias = 0.04f; sun.shadowNormalBias = 0.3f;
            var sky = new Material(Shader.Find("Skybox/Procedural")) { name = "Evac_Sky" };
            sky.SetFloat("_SunSize", 0.035f); sky.SetFloat("_AtmosphereThickness", 0.85f); sky.SetFloat("_Exposure", 1.15f);
            sky.SetColor("_SkyTint", new Color(0.52f, 0.58f, 0.66f)); sky.SetColor("_GroundColor", new Color(0.36f, 0.35f, 0.33f));
            AssetDatabase.CreateAsset(sky, EvacAssetFactory.Root + "/Materials/Evac_Sky_" + System.Guid.NewGuid().ToString("N").Substring(0, 6) + ".mat");
            RenderSettings.skybox = sky;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.62f, 0.68f, 0.76f);
            RenderSettings.ambientEquatorColor = new Color(0.5f, 0.5f, 0.49f);
            RenderSettings.ambientGroundColor = new Color(0.24f, 0.23f, 0.22f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 0.7f;
            RenderSettings.fog = false; RenderSettings.fogColor = new Color(0.62f, 0.66f, 0.7f); RenderSettings.fogDensity = 0.004f;

            // ground, paving apron, entrance plaza, parking, trees, assembly point
            var b = new EvacMeshBuilder(); float W = EvacBuildingGenerator.W, D = EvacBuildingGenerator.D;
            b.Box(M.grass, new Vector3(W / 2, -0.09f, D / 2), new Vector3(220, 0.12f, 180), 0, true);
            b.Box(M.paving, new Vector3(W / 2, -0.045f, D / 2), new Vector3(W + 10, 0.07f, D + 10), 0, true);
            b.Box(M.paving, new Vector3(25f, -0.045f, -14f), new Vector3(14f, 0.07f, 20f), 0, true);
            b.Box(M.asphalt, new Vector3(W + 22f, -0.05f, 10f), new Vector3(26f, 0.07f, 40f), 0, true);
            for (int i = 0; i < 9; i++) { b.FloorQuad(M.plastic, new Vector3(W + 15f, -0.012f, -6f + i * 3f), new Vector2(5f, 0.1f)); b.FloorQuad(M.plastic, new Vector3(W + 29f, -0.012f, -6f + i * 3f), new Vector2(5f, 0.1f)); }
            b.Box(M.asphalt, new Vector3(W / 2, -0.05f, -32f), new Vector3(220, 0.07f, 9f), 0, true);
            var rnd = new System.Random(7);
            float R(float x, float y) => x + (float)rnd.NextDouble() * (y - x);
            var trees = new List<Vector3>();
            for (int i = 0; i < 22; i++) trees.Add(new Vector3(-8 + i * 3.1f + R(-0.6f, 0.6f), 0, -22 + R(-1f, 1f)));
            for (int i = 0; i < 10; i++) trees.Add(new Vector3(-12 + R(-1, 1), 0, -6 + i * 4.6f));
            for (int i = 0; i < 14; i++) trees.Add(new Vector3(-6 + i * 4.2f + R(-0.6f, 0.6f), 0, D + 11 + R(-1, 1)));
            foreach (var t in trees)
            {
                float s = R(0.8f, 1.25f);
                b.Cylinder(M.trunk, t, 0.14f * s, 2.4f * s, 8, false, 0.1f * s);
                b.Ellipsoid(M.tree, t + Vector3.up * 3.2f * s, new Vector3(1.6f, 1.5f, 1.6f) * s, 10, 7);
                b.Ellipsoid(M.tree, t + new Vector3(0.5f, 3.9f, 0.3f) * s, new Vector3(1.1f, 1.1f, 1.1f) * s, 9, 6);
            }
            // planters along the façade
            for (int i = 0; i < 4; i++) { var p = new Vector3(19.5f + i * 3.6f + (i >= 2 ? 3f : 0f), 0, -2.4f); b.Box(M.concrete, p + Vector3.up * 0.25f, new Vector3(2.0f, 0.5f, 0.8f)); b.Box(M.grass, p + Vector3.up * 0.48f, new Vector3(1.85f, 0.06f, 0.65f)); }
            // assembly point
            var ap = new Vector3(25f, 0, -20f);
            b.Cylinder(M.metal, ap, 0.05f, 2.4f, 8, true);
            b.Box(M.markerGreen, ap + new Vector3(0, 2.3f, 0.05f), new Vector3(1.4f, 0.9f, 0.04f));
            b.Commit(env, "Grounds");
            var gc = new GameObject("Ground Collider"); gc.transform.SetParent(env, false); gc.transform.position = new Vector3(W / 2, -0.53f, D / 2); gc.AddComponent<BoxCollider>().size = new Vector3(220, 1f, 180);
            var apText = new GameObject("Assembly Point Text"); apText.transform.SetParent(env, false); apText.transform.position = ap + new Vector3(0, 2.3f, 0.02f);
            var tmp = apText.AddComponent<TMPro.TextMeshPro>(); tmp.text = "ASSEMBLY\nPOINT"; tmp.fontSize = 2.2f; tmp.alignment = TMPro.TextAlignmentOptions.Center; tmp.color = Color.white; tmp.fontStyle = TMPro.FontStyles.Bold; tmp.rectTransform.sizeDelta = new Vector2(1.4f, 0.9f);
            return sun;
        }

        static void ReflectionProbes(Transform lighting)
        {
            var specs = new (string n, Vector3 c, Vector3 s)[]
            {
                ("Probe_Lobby", new Vector3(25, 1.5f, 6.6f), new Vector3(14, 3, 13.25f)),
                ("Probe_MainCorridor", new Vector3(24, 1.5f, 15f), new Vector3(48, 3, 3.5f)),
                ("Probe_OpenOffice", new Vector3(10, 1.5f, 23.4f), new Vector3(20, 3, 13.25f)),
                ("Probe_North", new Vector3(34, 1.5f, 23.4f), new Vector3(28, 3, 13.25f)),
                ("Probe_South", new Vector3(9, 1.5f, 6.6f), new Vector3(18, 3, 13.25f)),
                ("Probe_SouthEast", new Vector3(40, 1.5f, 6.6f), new Vector3(16, 3, 13.25f)),
            };
            foreach (var p in specs)
            {
                var g = new GameObject(p.n); g.transform.SetParent(lighting, false); g.transform.position = p.c;
                var rp = g.AddComponent<ReflectionProbe>(); rp.mode = ReflectionProbeMode.Baked; rp.size = p.s; rp.boxProjection = true; rp.resolution = 128; rp.intensity = 1f; rp.blendDistance = 1f;
            }
        }

        public static void BakeProbes()
        {
            Directory.CreateDirectory(EvacAssetFactory.Root + "/Probes");
            var sceneName = Path.GetFileNameWithoutExtension(EditorSceneManager.GetActiveScene().path);
            foreach (var rp in Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None))
                Lightmapping.BakeReflectionProbe(rp, $"{EvacAssetFactory.Root}/Probes/{sceneName}_{rp.name}.exr");
        }

        // ================================================================== exits
        struct ExitBuild { public Transform destination; public EmergencyExitDoor door; }

        static ExitBuild BuildExit(Transform parent, EvacBuildingGenerator.ExitDef e, int index, EvacAssetFactory.Set M, List<Transform> beacons, List<Renderer> lenses)
        {
            float t = EvacBuildingGenerator.ExtT;
            var g = new GameObject($"Exit_{e.id}"); g.transform.SetParent(parent, false);
            var wallCentre = e.outside + e.inward * 0.75f;
            g.transform.position = wallCentre; g.transform.rotation = Quaternion.LookRotation(-e.inward);
            var tr = g.transform;
            var dest = new GameObject($"Exit_{e.id}_{e.name.Replace(' ', '_')}_Destination").transform; dest.SetParent(tr, false); dest.position = e.outside;

            Vector3 Lp(float x, float y, float z) => tr.TransformPoint(new Vector3(x, y, z));
            float yaw = tr.eulerAngles.y;
            // frame (outside the 1.8 m clear opening so the full width stays walkable)
            var fb = new EvacMeshBuilder();
            fb.Box(M.metal, Lp(-0.95f, 1.12f, 0), new Vector3(0.1f, 2.24f, t + 0.06f), yaw);
            fb.Box(M.metal, Lp(0.95f, 1.12f, 0), new Vector3(0.1f, 2.24f, t + 0.06f), yaw);
            fb.Box(M.metal, Lp(0, 2.25f, 0), new Vector3(2.0f, 0.1f, t + 0.06f), yaw);
            fb.Box(M.rubber, Lp(0, 0.005f, 0), new Vector3(1.8f, 0.01f, t), yaw);
            // signs inside and outside
            fb.Box(M.metalDark, Lp(0, 2.58f, -t / 2 - 0.05f), new Vector3(1.0f, 0.36f, 0.06f), yaw);
            fb.Box(M.metalDark, Lp(0, 2.58f, t / 2 + 0.05f), new Vector3(1.0f, 0.36f, 0.06f), yaw);
            // floor markers inside: open = three chevrons towards the door, closed = red X
            var frame = fb.Commit(tr, "Frame", true, 0, false);
            var signIn = Box(tr, "Sign_Inside", M.exitSign, Lp(0, 2.58f, -t / 2 - 0.085f), new Vector3(0.94f, 0.3f, 0.01f), yaw, true);
            var signOut = Box(tr, "Sign_Outside", M.exitSign, Lp(0, 2.58f, t / 2 + 0.085f), new Vector3(0.94f, 0.3f, 0.01f), yaw, false);
            // text faces: inside readers look outwards (+local z), outside readers look inwards
            Text(tr, "EXIT " + e.id, Lp(0, 2.58f, -t / 2 - 0.095f), yaw, 2.4f, Color.white);
            Text(tr, "EXIT " + e.id, Lp(0, 2.58f, t / 2 + 0.095f), yaw + 180, 2.2f, Color.white);
            var status = Text(tr, "EXIT OPEN", Lp(0, 2.86f, -t / 2 - 0.02f), yaw, 1.1f, new Color(0.1f, 1f, 0.35f));
            Text(tr, e.name.ToUpperInvariant(), Lp(0, 2.33f, -t / 2 - 0.02f), yaw, 0.75f, new Color(0.85f, 0.9f, 0.92f));

            var openM = new EvacMeshBuilder();
            for (int k = 0; k < 3; k++)
                foreach (int s in new[] { -1, 1 })
                {
                    var p = Lp(s * 0.22f, 0.006f, -t / 2 - 1.0f - k * 0.7f + 0.15f);
                    openM.FloorQuad(M.markerGreen, p, new Vector2(0.55f, 0.1f), yaw + s * 35f);
                }
            var openGo = openM.Commit(tr, "Marker_Open", false, 0, false);
            var closedM = new EvacMeshBuilder();
            closedM.FloorQuad(M.markerRed, Lp(0, 0.007f, -t / 2 - 1.1f), new Vector2(1.9f, 0.16f), yaw + 40);
            closedM.FloorQuad(M.markerRed, Lp(0, 0.007f, -t / 2 - 1.1f), new Vector2(1.9f, 0.16f), yaw - 40);
            closedM.FloorQuad(M.markerRed, Lp(0, 0.006f, -t / 2 - 0.25f), new Vector2(1.8f, 0.1f), yaw);
            var closedGo = closedM.Commit(tr, "Marker_Closed", false, 0, false);

            // leaves: hinge pivots at the outer face of the opening edges; open = swung outwards
            Transform Leaf(string n, float x, float dir)
            {
                var hinge = new GameObject(n + "_Hinge").transform; hinge.SetParent(tr, false); hinge.localPosition = new Vector3(x, 0, t / 2 + 0.03f);
                var lb = new EvacMeshBuilder();
                var c = hinge.TransformPoint(new Vector3(dir * 0.445f, 1.075f, 0));
                lb.Box(M.doorSteelGreen, c, new Vector3(0.88f, 2.13f, 0.05f), yaw);
                lb.Box(M.glass, hinge.TransformPoint(new Vector3(dir * 0.445f, 1.55f, 0)), new Vector3(0.2f, 0.7f, 0.055f), yaw);
                var leafRoot = lb.Commit(hinge, n, true, 0, false);
                var bar = Box(hinge, n + "_PushBar", M.metal, hinge.TransformPoint(new Vector3(dir * 0.45f, 1.0f, -0.07f)), new Vector3(0.72f, 0.06f, 0.05f), yaw, false);
                var col = new GameObject(n + "_Collider"); col.transform.SetParent(hinge, false); col.transform.localPosition = new Vector3(dir * 0.445f, 1.075f, 0);
                col.AddComponent<BoxCollider>().size = new Vector3(0.88f, 2.13f, 0.12f);
                return hinge;
            }
            var left = Leaf("Leaf_Left", -0.9f, 1); var right = Leaf("Leaf_Right", 0.9f, -1);
            // status lamp + light
            var lamp = Box(tr, "Status_Lamp", M.exitSign, Lp(1.2f, 2.15f, -t / 2 - 0.04f), new Vector3(0.12f, 0.12f, 0.06f), yaw, false);
            var lg = new GameObject("Status_Light"); lg.transform.SetParent(tr, false); lg.transform.position = Lp(0, 2.3f, -t / 2 - 0.5f);
            var sl = lg.AddComponent<Light>(); sl.type = LightType.Point; sl.range = 3.5f; sl.intensity = 1.2f; sl.shadows = LightShadows.None;
            // rotating alarm beacon above the door (active while the fire alarm sounds)
            var beacon = new GameObject("Alarm_Beacon"); beacon.transform.SetParent(tr, false); beacon.transform.position = Lp(-1.25f, 2.6f, -t / 2 - 0.12f);
            var lens = Box(beacon.transform, "Lens", M.beaconLens, beacon.transform.position, new Vector3(0.12f, 0.12f, 0.12f), 0, false);
            var spot = new GameObject("Beacon_Spot"); spot.transform.SetParent(beacon.transform, false); spot.transform.localRotation = Quaternion.Euler(10, 0, 0);
            var bl = spot.AddComponent<Light>(); bl.type = LightType.Spot; bl.spotAngle = 50; bl.range = 9; bl.color = new Color(1f, 0.1f, 0.05f); bl.intensity = 0; bl.shadows = LightShadows.None; bl.enabled = false;
            beacons.Add(beacon.transform); lenses.Add(lens);
            // click target over the doorway sign
            var sc = signIn.gameObject.AddComponent<BoxCollider>(); sc.size = new Vector3(1f, 1f, 6f);

            var door = g.AddComponent<EmergencyExitDoor>();
            door.exitIndex = index; door.exitName = $"Exit {e.id} ({e.name})";
            door.leftLeafHinge = left; door.rightLeafHinge = right;
            door.signPanels = new[] { signIn, signOut }; door.statusLamp = lamp; door.statusLight = sl; door.statusText = status;
            door.openMarker = openGo.GetComponentInChildren<Renderer>(); door.closedMarker = closedGo.GetComponentInChildren<Renderer>();
            door.hoverHighlight = new[] { left.Find("Leaf_Left_PushBar")?.GetComponent<Renderer>(), right.Find("Leaf_Right_PushBar")?.GetComponent<Renderer>() };
            return new ExitBuild { destination = dest, door = door };
        }

        static Renderer Box(Transform parent, string name, Material m, Vector3 pos, Vector3 size, float yaw, bool keepCollider)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube); g.name = name;
            g.transform.SetParent(parent, true); g.transform.position = pos; g.transform.rotation = Quaternion.Euler(0, yaw, 0); g.transform.localScale = size;
            Object.DestroyImmediate(g.GetComponent<Collider>()); // colliders are added explicitly where needed
            var r = g.GetComponent<MeshRenderer>(); r.sharedMaterial = m; r.shadowCastingMode = ShadowCastingMode.Off;
            return r;
        }

        static TMPro.TextMeshPro Text(Transform parent, string text, Vector3 pos, float yaw, float size, Color c)
        {
            var g = new GameObject("Text_" + text.Replace(' ', '_')); g.transform.SetParent(parent, true);
            g.transform.position = pos; g.transform.rotation = Quaternion.Euler(0, yaw, 0);
            var t = g.AddComponent<TMPro.TextMeshPro>(); t.text = text; t.fontSize = size; t.color = c; t.alignment = TMPro.TextAlignmentOptions.Center; t.fontStyle = TMPro.FontStyles.Bold;
            t.textWrappingMode = TMPro.TextWrappingModes.NoWrap; t.rectTransform.sizeDelta = new Vector2(1.2f, 0.4f);
            g.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            return t;
        }

        // ================================================================== hazards
        static GameObject Hazard(Transform parent, string name, Vector3 pos, KeyCode on, KeyCode off, EvacAssetFactory.Set M)
        {
            var g = new GameObject(name); g.transform.SetParent(parent, false); g.transform.position = pos;
            var h = g.AddComponent<HazardController>(); h.activationKey = on; h.deactivationKey = off;
            ParticleSystem FX(string n, Material m, bool flames)
            {
                var fx = new GameObject(n); fx.transform.SetParent(g.transform, false);
                var ps = fx.AddComponent<ParticleSystem>(); ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = ps.main; main.loop = true; main.playOnAwake = false; main.maxParticles = flames ? 200 : 120;
                main.startLifetime = flames ? new ParticleSystem.MinMaxCurve(0.5f, 0.9f) : new ParticleSystem.MinMaxCurve(3f, 5f);
                main.startSpeed = flames ? new ParticleSystem.MinMaxCurve(0.8f, 1.6f) : new ParticleSystem.MinMaxCurve(0.4f, 0.8f);
                main.startSize = flames ? new ParticleSystem.MinMaxCurve(0.4f, 0.8f) : new ParticleSystem.MinMaxCurve(0.8f, 1.4f);
                main.startColor = flames ? new ParticleSystem.MinMaxGradient(new Color(1f, 0.6f, 0.2f), new Color(1f, 0.85f, 0.4f)) : new ParticleSystem.MinMaxGradient(new Color(0.2f, 0.2f, 0.2f, 0.5f));
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                var em = ps.emission; em.rateOverTime = flames ? 60 : 12;
                var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Cone; sh.angle = flames ? 8 : 15; sh.radius = 0.35f; sh.rotation = new Vector3(-90, 0, 0);
                var col = ps.colorOverLifetime; col.enabled = true; var gr = new Gradient();
                gr.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(flames ? new Color(1, 0.3f, 0.05f) : Color.gray, 1) }, new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.15f), new GradientAlphaKey(0, 1) });
                col.color = gr;
                fx.GetComponent<ParticleSystemRenderer>().sharedMaterial = m;
                fx.SetActive(false);
                return ps;
            }
            h.fireEffect = FX("FireFX", M.flame, true).gameObject;
            h.smokeEffect = FX("SmokeFX", M.smoke, false).gameObject;
            return g;
        }

        // ================================================================== player rigs
        static DesktopPlayerController DesktopRig(Transform parent, EvacBuildingDriver driver, bool analysis)
        {
            var rig = new GameObject("Desktop Player"); rig.transform.SetParent(parent, false);
            rig.transform.position = new Vector3(25f, 0.05f, 3.2f); rig.transform.rotation = Quaternion.Euler(0, 0, 0);
            rig.AddComponent<CharacterController>();
            var camGo = new GameObject("Main Camera"); camGo.tag = "MainCamera"; camGo.transform.SetParent(rig.transform, false); camGo.transform.localPosition = new Vector3(0, 1.65f, 0);
            var cam = camGo.AddComponent<Camera>(); cam.nearClipPlane = 0.05f; cam.farClipPlane = 400; cam.fieldOfView = 68;
            camGo.AddComponent<AudioListener>();
            var cd = camGo.AddComponent<UniversalAdditionalCameraData>(); cd.renderPostProcessing = true; cd.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing; cd.antialiasingQuality = AntialiasingQuality.Medium; cd.renderShadows = true;
            var dp = rig.AddComponent<DesktopPlayerController>(); dp.viewCamera = cam; dp.driver = driver;
            dp.overviewPivot = new Vector3(EvacBuildingGenerator.W / 2, 0, EvacBuildingGenerator.D / 2);
            if (analysis) dp.mode = DesktopPlayerController.Mode.Overview;
            return dp;
        }

        static VRRigController VRRig(Transform parent, EvacBuildingDriver driver, EvacAssetFactory.Set M)
        {
            var rig = new GameObject("VR Player (OpenXR)"); rig.transform.SetParent(parent, false);
            rig.transform.position = new Vector3(25f, 0.02f, 3.2f);
            var cc = rig.AddComponent<CharacterController>(); cc.height = 1.7f; cc.radius = 0.25f; cc.center = new Vector3(0, 0.87f, 0);
            var offset = new GameObject("Camera Offset").transform; offset.SetParent(rig.transform, false);
            var camGo = new GameObject("XR Camera"); camGo.tag = "MainCamera"; camGo.transform.SetParent(offset, false); camGo.transform.localPosition = new Vector3(0, 1.65f, 0);
            var cam = camGo.AddComponent<Camera>(); cam.nearClipPlane = 0.05f; cam.farClipPlane = 300;
            camGo.AddComponent<AudioListener>();
            var cd = camGo.AddComponent<UniversalAdditionalCameraData>(); cd.renderPostProcessing = true; cd.antialiasing = AntialiasingMode.None;
            Transform Hand(string n, float x)
            {
                var h = new GameObject(n).transform; h.SetParent(offset, false); h.localPosition = new Vector3(x, 1.1f, 0.3f);
                var b = new EvacMeshBuilder();
                b.Box(M.metalDark, h.TransformPoint(new Vector3(0, -0.02f, -0.02f)), new Vector3(0.045f, 0.035f, 0.13f));
                b.Cylinder(M.rubber, h.TransformPoint(new Vector3(0, -0.11f, -0.05f)), 0.022f, 0.09f, 10, true);
                b.Box(M.exitSign, h.TransformPoint(new Vector3(0, 0.0f, 0.045f)), new Vector3(0.02f, 0.01f, 0.02f));
                b.Commit(h, "Controller Model", false, 0, false);
                return h;
            }
            var left = Hand("Left Controller", -0.2f); var right = Hand("Right Controller", 0.2f);
            var lrGo = new GameObject("Pointer Ray"); lrGo.transform.SetParent(right, false);
            var lr = lrGo.AddComponent<LineRenderer>(); lr.widthMultiplier = 0.006f; lr.positionCount = 2; lr.useWorldSpace = true; lr.numCapVertices = 2;
            lr.sharedMaterial = M.ember; lr.shadowCastingMode = ShadowCastingMode.Off;
            var ret = GameObject.CreatePrimitive(PrimitiveType.Cylinder); ret.name = "Pointer Reticle"; Object.DestroyImmediate(ret.GetComponent<Collider>());
            ret.transform.SetParent(rig.transform, false); ret.transform.localScale = new Vector3(0.18f, 0.003f, 0.18f); ret.GetComponent<Renderer>().sharedMaterial = M.markerGreen; ret.SetActive(false);
            var vr = rig.AddComponent<VRRigController>(); vr.head = cam; vr.leftHand = left; vr.rightHand = right; vr.pointerLine = lr; vr.reticle = ret.transform; vr.driver = driver;
            vr.teleportMask = ~(1 << LayerMask.NameToLayer("Ceiling"));
            return vr;
        }

        // ================================================================== nav mesh + export
        static void BakeNavMeshAndExport(string path)
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            var surf = Object.FindFirstObjectByType<NavMeshSurface>();
            if (surf)
            {
                surf.BuildNavMesh();
                string dir = Path.ChangeExtension(path, null); Directory.CreateDirectory(dir);
                string asset = dir + "/NavMesh-Office.asset";
                if (AssetDatabase.LoadAssetAtPath<NavMeshData>(asset)) AssetDatabase.DeleteAsset(asset);
                AssetDatabase.CreateAsset(surf.navMeshData, asset);
                EditorUtility.SetDirty(surf);
            }
            BakeProbes();
            EditorSceneManager.SaveScene(scene);
            string json = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/scenes/evacuation_office.json"));
            EvacSceneExporter.ExportScene(path, json, SceneId, "Northgate Research Centre (Unity office building)");
            ApplyOrigin(path);
        }

        /// <summary>Re-open the scene (drops the exporter's temporary colliders) and store the plan origin on the driver.</summary>
        static void ApplyOrigin(string path)
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            var d = Object.FindFirstObjectByType<EvacBuildingDriver>();
            var o = EvacSceneExporter.LastOrigin;
            // the floor slab top is exactly y = 0 (the NavMesh sample sits a few cm above it)
            if (d) { d.originX = o.x; d.originZ = o.z; d.floorY = Mathf.Abs(o.y) < 0.15f ? 0f : o.y; EditorUtility.SetDirty(d); }
            var surf = Object.FindFirstObjectByType<NavMeshSurface>();
            if (surf && !surf.navMeshData) { var nm = AssetDatabase.LoadAssetAtPath<NavMeshData>(Path.ChangeExtension(SimScene, null) + "/NavMesh-Office.asset"); if (nm) { surf.navMeshData = nm; EditorUtility.SetDirty(surf); } }
            if (path != SimScene) BakeProbes();
            EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene);
        }

        // ================================================================== main menu
        static void BuildMenu(EvacAssetFactory.Set M, (VolumeProfile main, VolumeProfile alarm) prof)
        {
            EvacMeshBuilder.BeginSession();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var env = Group("Environment"); var lighting = Group("Lighting");
            var sun = Environment(env, lighting, M, prof);
            var building = EvacBuildingGenerator.Build(null, M, LayerMask.NameToLayer("Ceiling"));
            building.lightsRoot.SetParent(lighting, true);
            var camGo = new GameObject("Menu Camera"); camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>(); cam.farClipPlane = 500; cam.fieldOfView = 40;
            cam.cullingMask = ~(1 << LayerMask.NameToLayer("Ceiling"));
            var cd = camGo.AddComponent<UniversalAdditionalCameraData>(); cd.renderPostProcessing = true; cd.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            camGo.AddComponent<AudioListener>();
            var orbit = camGo.AddComponent<MenuCameraOrbit>(); orbit.pivot = new Vector3(EvacBuildingGenerator.W / 2 + 6, 0, EvacBuildingGenerator.D / 2); orbit.radius = 52; orbit.height = 30;
            var gv = new GameObject("Global Volume"); var v = gv.AddComponent<Volume>(); v.isGlobal = true; v.sharedProfile = prof.main;
            var ui = Group("UI");
            var es = new GameObject("EventSystem"); es.transform.SetParent(ui, false); es.AddComponent<EventSystem>(); es.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
            EvacUIBuilder.BuildMainMenu(ui);
            RenderSettings.sun = sun;
            EditorSceneManager.SaveScene(scene, MenuScene);
        }

        static void SetBuildScenes()
        {
            var list = new List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(MenuScene, true), new EditorBuildSettingsScene(SimScene, true), new EditorBuildSettingsScene(AnalysisScene, true) };
            foreach (var s in EditorBuildSettings.scenes) if (!list.Any(l => l.path == s.path)) list.Add(s);
            EditorBuildSettings.scenes = list.ToArray();
        }
    }
}
