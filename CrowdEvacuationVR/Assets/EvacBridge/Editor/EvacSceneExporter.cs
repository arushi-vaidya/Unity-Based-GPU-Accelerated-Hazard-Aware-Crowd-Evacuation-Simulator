// Exports the user's Unity building (EvacuationBuilding.unity) to the simulator's floor-plan format.
//   Unity -batchmode -quit -projectPath CrowdEvacuationVR -executeMethod Evac.EvacSceneExporter.ExportCli
// Walls: every non-trigger collider or mesh renderer that is not floor, agent, exit marker, hazard or
// spawn zone is rasterised at body height (0.3-1.8 m) on a 0.1 m grid, then merged into rectangles.
// Exits come from ExitManager.exits, spawn regions + agent counts from the CrowdSpawners, fire
// origins from the HazardControllers. Output: data/scenes/evacuation_building.json (+ a PNG preview).
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Evac
{
    public static class EvacSceneExporter
    {
        public const string SourceScene = "Assets/Scenes/EvacuationBuilding.unity";
        const float Cell = 0.1f, Margin = 2f, BodyLow = 0.3f, BodyHigh = 1.8f;

        [MenuItem("Evacuation/Export Building Layout")]
        public static void Export() => ExportTo(Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/scenes/evacuation_building.json")));

        public static void ExportCli() => Export();

        static bool Excluded(GameObject go)
        {
            for (var t = go.transform; t; t = t.parent)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("spawn") || n.Contains("exit") || n.Contains("hazard") || n.Contains("fire") || n.Contains("smoke") || n.Contains("label") || n.Contains("camera") || n.Contains("light") || n.Contains("navigation") || n.Contains("eventsystem")) return true;
                if (t.GetComponent<EvacNonBlocking>()) return true; // visual-only geometry (floors, decor, overlays)
                if (t.GetComponent<HazardController>() || t.GetComponent<CrowdSpawner>() || t.GetComponent<ExitManager>() || t.GetComponent<NavMeshAgent>() || t.GetComponent<Camera>()) return true;
            }
            return false;
        }

        public static Vector3 LastOrigin; // x = originX, y = floor height, z = originZ

        public static void ExportTo(string outPath) => ExportScene(SourceScene, outPath, "UNITY", "Unity EvacuationBuilding");

        /// <summary>Export any building scene to a simulator floor plan with the given scene id.</summary>
        public static void ExportScene(string scenePath, string outPath, string id, string displayName)
        {
            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var log = new StringBuilder();
            var all = Object.FindObjectsByType<GameObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

            // temporary colliders for mesh renderers without one (never saved: the scene is not written)
            int added = 0;
            foreach (var mr in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (Excluded(mr.gameObject) || mr.GetComponent<Collider>()) continue;
                var mf = mr.GetComponent<MeshFilter>(); if (!mf || !mf.sharedMesh) continue;
                mr.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh; added++;
            }
            Physics.SyncTransforms();

            // building extent from the NavMesh plus all solid geometry
            var tri = NavMesh.CalculateTriangulation();
            Bounds b = new Bounds();
            bool init = false;
            void Grow(Bounds x) { if (!init) { b = x; init = true; } else b.Encapsulate(x); }
            foreach (var v in tri.vertices) Grow(new Bounds(v, Vector3.zero));
            var solids = Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Where(c => !c.isTrigger && !Excluded(c.gameObject)).ToList();
            foreach (var c in solids) Grow(c.bounds);
            log.AppendLine($"navmesh vertices={tri.vertices.Length} solids={solids.Count} (temp mesh colliders added={added}) extent min={b.min} max={b.max}");

            float ox = b.min.x - Margin, oz = b.min.z - Margin;
            float width = b.size.x + 2 * Margin, height = b.size.z + 2 * Margin;
            int gw = Mathf.CeilToInt(width / Cell), gh = Mathf.CeilToInt(height / Cell);
            var solid = new bool[gw * gh];
            var half = new Vector3(Cell * 0.5f, (BodyHigh - BodyLow) * 0.5f, Cell * 0.5f);
            int solidCount = 0;
            var mask = ~0;
            for (int y = 0; y < gh; y++)
                for (int x = 0; x < gw; x++)
                {
                    var c = new Vector3(ox + (x + 0.5f) * Cell, (BodyLow + BodyHigh) * 0.5f, oz + (y + 0.5f) * Cell);
                    var hits = Physics.OverlapBox(c, half, Quaternion.identity, mask, QueryTriggerInteraction.Ignore);
                    if (hits.Any(h => !Excluded(h.gameObject))) { solid[y * gw + x] = true; solidCount++; }
                }
            log.AppendLine($"grid {gw}x{gh} cells of {Cell} m, solid cells={solidCount}");

            // greedy merge of solid cells into rectangles
            var used = new bool[gw * gh];
            var rects = new List<float[]>();
            for (int y = 0; y < gh; y++)
                for (int x = 0; x < gw; x++)
                {
                    if (!solid[y * gw + x] || used[y * gw + x]) continue;
                    int x1 = x; while (x1 + 1 < gw && solid[y * gw + x1 + 1] && !used[y * gw + x1 + 1]) x1++;
                    int y1 = y;
                    while (y1 + 1 < gh) { bool ok = true; for (int k = x; k <= x1; k++) if (!solid[(y1 + 1) * gw + k] || used[(y1 + 1) * gw + k]) { ok = false; break; } if (!ok) break; y1++; }
                    for (int yy = y; yy <= y1; yy++) for (int k = x; k <= x1; k++) used[yy * gw + k] = true;
                    rects.Add(new[] { x * Cell, y * Cell, (x1 + 1) * Cell, (y1 + 1) * Cell });
                }
            log.AppendLine($"wall rectangles={rects.Count}");

            // exits, spawn zones, hazards
            var em = Object.FindFirstObjectByType<ExitManager>();
            var exits = new List<string>();
            if (em != null && em.exits != null)
                for (int i = 0; i < em.exits.Length; i++)
                {
                    var t = em.exits[i]; if (!t) continue;
                    float ex = t.position.x - ox, ey = t.position.z - oz;
                    // door: a 1.8 m square around the exit point (becomes a wall when the exit is closed)
                    // sink: a 2.4 m square around the exit point (reaching it counts as evacuated)
                    exits.Add(Inv($"{{\"id\":{exits.Count},\"name\":\"{t.name.Replace("_Destination", "").Replace('_', ' ')}\",\"unityName\":\"{t.name}\",\"door\":{{\"x0\":{ex - 0.9f},\"y0\":{ey - 0.9f},\"x1\":{ex + 0.9f},\"y1\":{ey + 0.9f}}},\"sink\":{{\"x0\":{ex - 1.2f},\"y0\":{ey - 1.2f},\"x1\":{ex + 1.2f},\"y1\":{ey + 1.2f}}},\"width\":1.8}}"));
                    log.AppendLine(Inv($"exit {t.name} world=({t.position.x:F2},{t.position.z:F2}) plan=({ex:F2},{ey:F2}) cellSolid={solid[Mathf.Clamp((int)(ey / Cell), 0, gh - 1) * gw + Mathf.Clamp((int)(ex / Cell), 0, gw - 1)]}"));
                }
            var interior = new List<string>(); int agents = 0; float floorY = 0f; bool floorFound = false;
            foreach (var sp in Object.FindObjectsByType<CrowdSpawner>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                if (!sp.spawnZone) continue;
                var zb = sp.spawnZone.bounds; agents += sp.agentCount;
                if (!floorFound && NavMesh.SamplePosition(zb.center, out var nh, 5f, NavMesh.AllAreas)) { floorY = nh.position.y; floorFound = true; }
                interior.Add(Inv($"{{\"x0\":{zb.min.x - ox},\"y0\":{zb.min.z - oz},\"x1\":{zb.max.x - ox},\"y1\":{zb.max.z - oz}}}"));
                log.AppendLine(Inv($"spawner {sp.name} zone=({zb.min.x - ox:F1},{zb.min.z - oz:F1})-({zb.max.x - ox:F1},{zb.max.z - oz:F1}) agents={sp.agentCount} prefab={(sp.agentPrefab ? sp.agentPrefab.name : "none")}"));
            }
            var fires = new List<string>();
            foreach (var h in Object.FindObjectsByType<HazardController>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                fires.Add(Inv($"{{\"x\":{h.transform.position.x - ox},\"y\":{h.transform.position.z - oz},\"unityName\":\"{h.name}\"}}"));
                log.AppendLine(Inv($"hazard {h.name} plan=({h.transform.position.x - ox:F2},{h.transform.position.z - oz:F2})"));
            }

            var json = new StringBuilder();
            json.Append("{\n");
            json.Append($"  \"id\": \"{id}\", \"name\": \"{displayName}\", \"description\": \"Exported from {scenePath}\",\n");
            json.Append(Inv($"  \"width\": {width}, \"height\": {height}, \"cell\": 0.1,\n"));
            json.Append(Inv($"  \"unityOrigin\": {{\"x\": {ox}, \"z\": {oz}, \"floorY\": {floorY}}},\n"));
            LastOrigin = new Vector3(ox, floorY, oz);
            log.AppendLine(Inv($"origin=({ox:F2},{oz:F2}) floorY={floorY:F2}"));
            json.Append($"  \"recommendedAgents\": {Mathf.Max(agents, 1)}, \"maxAgents\": 3000,\n");
            json.Append("  \"interior\": [" + string.Join(", ", interior) + "],\n");
            json.Append("  \"exits\": [" + string.Join(",\n    ", exits) + "],\n");
            json.Append("  \"fireOrigins\": [" + string.Join(", ", fires) + "],\n");
            json.Append("  \"walls\": [" + string.Join(", ", rects.Select(r => Inv($"{{\"x0\":{r[0]},\"y0\":{r[1]},\"x1\":{r[2]},\"y1\":{r[3]}}}"))) + "]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, json.ToString());

            // preview image: walls dark, spawn zones blue, exits green, hazards red
            var tex = new Texture2D(gw, gh, TextureFormat.RGB24, false);
            var px = new Color32[gw * gh];
            for (int i = 0; i < px.Length; i++) px[i] = solid[i] ? new Color32(40, 55, 62, 255) : new Color32(235, 238, 236, 255);
            tex.SetPixels32(px); tex.Apply();
            File.WriteAllBytes(Path.ChangeExtension(outPath, ".png"), tex.EncodeToPNG());
            File.WriteAllText(Path.ChangeExtension(outPath, ".log.txt"), log.ToString());
            Debug.Log("[EvacExport]\n" + log + "wrote " + outPath);
        }

        static string Inv(System.FormattableString s) => System.FormattableString.Invariant(s);
    }
}
