// Main menu: pick desktop / VR / analysis, the number of occupants, the guided demo and the simulation speed.
// Wired by name like the dashboard: Btn_Desktop, Btn_VR, Btn_Analysis, Btn_Quit, Sld_Agents, Tgl_Demo,
// Sld_Speed, Val_Agents, Val_Speed, Val_Bridge (simulator reachability, checked live).
using System.Net.Sockets;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Evac
{
    public class MainMenuController : MonoBehaviour
    {
        public string simulationScene = "EvacuationSimulation";
        public string analysisScene = "SimulationAnalysis";
        public string bridgeHost = "localhost"; public int bridgePort = 8790;
        TMP_Text agentsVal, speedVal, bridgeVal; Slider agents, speed; Toggle demo;
        float nextProbe; System.Threading.Tasks.Task<bool> probe;

        void Awake()
        {
            foreach (var b in GetComponentsInChildren<Button>(true))
            {
                string k = b.name;
                b.onClick.AddListener(() => Click(k));
            }
            foreach (var s in GetComponentsInChildren<Slider>(true)) { if (s.name == "Sld_Agents") agents = s; if (s.name == "Sld_Speed") speed = s; }
            foreach (var t in GetComponentsInChildren<Toggle>(true)) if (t.name == "Tgl_Demo") demo = t;
            foreach (var t in GetComponentsInChildren<TMP_Text>(true)) { if (t.name == "Val_Agents") agentsVal = t; if (t.name == "Val_Speed") speedVal = t; if (t.name == "Val_Bridge") bridgeVal = t; }
            if (agents) { agents.SetValueWithoutNotify(ScenarioSettings.Agents); agents.onValueChanged.AddListener(v => { ScenarioSettings.Agents = Mathf.RoundToInt(v / 10f) * 10; Show(); }); }
            if (speed) { speed.SetValueWithoutNotify(ScenarioSettings.SimSpeed); speed.onValueChanged.AddListener(v => { ScenarioSettings.SimSpeed = Mathf.Round(v * 4) / 4f; Show(); }); }
            if (demo) { demo.SetIsOnWithoutNotify(ScenarioSettings.GuidedDemo); demo.onValueChanged.AddListener(v => ScenarioSettings.GuidedDemo = v); }
            Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
            Show();
        }

        void Show()
        {
            if (agentsVal) agentsVal.text = ScenarioSettings.Agents.ToString("N0");
            if (speedVal) speedVal.text = "x" + ScenarioSettings.SimSpeed.ToString("0.##");
        }

        void Update()
        {
            if (!bridgeVal) return;
            if (probe != null && probe.IsCompleted)
            {
                bool ok = probe.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && probe.Result;
                bridgeVal.text = ok ? "<color=#2EE6A6>●</color> Simulator bridge online (ws://" + bridgeHost + ":" + bridgePort + ")" : "<color=#FFB020>●</color> Simulator offline: run <b>npm run unity-bridge</b> (scene falls back to NavMesh)";
                probe = null;
            }
            if (probe == null && Time.unscaledTime > nextProbe)
            {
                nextProbe = Time.unscaledTime + 3f;
                string h = bridgeHost; int p = bridgePort;
                probe = System.Threading.Tasks.Task.Run(() => { try { using var c = new TcpClient(); return c.ConnectAsync(h, p).Wait(400) && c.Connected; } catch { return false; } });
            }
        }

        void Click(string k)
        {
            switch (k)
            {
                case "Btn_Desktop": Go(simulationScene, ScenarioSettings.ExperienceMode.Desktop); break;
                case "Btn_VR": Go(simulationScene, ScenarioSettings.ExperienceMode.VR); break;
                case "Btn_Auto": Go(simulationScene, ScenarioSettings.ExperienceMode.Auto); break;
                case "Btn_Analysis": Go(analysisScene, ScenarioSettings.ExperienceMode.Desktop); break;
                case "Btn_Quit":
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit();
#endif
                    break;
            }
        }

        void Go(string scene, ScenarioSettings.ExperienceMode mode)
        {
            ScenarioSettings.Experience = mode; ScenarioSettings.FromMenu = true; PlayerPrefs.Save();
            SceneManager.LoadScene(scene);
        }
    }
}
