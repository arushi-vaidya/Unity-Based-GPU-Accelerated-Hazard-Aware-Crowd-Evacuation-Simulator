// Applies the main-menu choices (agent count, simulation speed) to the driver when the scene was opened
// from the menu, and starts the analysis view in the SimulationAnalysis scene.
using System.Collections;
using UnityEngine;

namespace Evac
{
    [DefaultExecutionOrder(-50)]
    public class ScenarioBootstrap : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public EvacDashboard dashboard;
        public bool analysisScene;
        [Tooltip("Agents when the scene is played directly (not from the menu); 0 keeps the spawners' total")]
        public int defaultAgents = 600;

        void Awake()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!driver) return;
            driver.agentsOverride = ScenarioSettings.FromMenu ? ScenarioSettings.Agents : defaultAgents > 0 ? defaultAgents : driver.agentsOverride;
            foreach (var a in System.Environment.GetCommandLineArgs()) if (a.StartsWith("-evacAgents=") && int.TryParse(a.Substring(12), out int n)) driver.agentsOverride = n;
        }

        IEnumerator Start()
        {
            if (!driver) yield break;
            while (!driver.Bridged && !driver.FellBack) yield return null;
            if (ScenarioSettings.FromMenu && !Mathf.Approximately(ScenarioSettings.SimSpeed, 1f)) driver.SetSpeed(ScenarioSettings.SimSpeed);
            if (analysisScene && dashboard) { yield return null; dashboard.SetAnalysis(true); }
        }
    }
}
