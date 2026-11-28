// Settings chosen in the main menu and carried into the simulation scene (also saved in PlayerPrefs).
// Nothing here fixes an outcome: agent count, the optional guided demo and the simulation speed are
// inputs sent to the simulator; everything you see afterwards is the simulator's result.
using UnityEngine;

namespace Evac
{
    public static class ScenarioSettings
    {
        public enum ExperienceMode { Auto, Desktop, VR }

        public static ExperienceMode Experience { get => (ExperienceMode)PlayerPrefs.GetInt("evac.mode", 0); set => PlayerPrefs.SetInt("evac.mode", (int)value); }
        public static int Agents { get => PlayerPrefs.GetInt("evac.agents", 600); set => PlayerPrefs.SetInt("evac.agents", Mathf.Clamp(value, 20, 3000)); }
        public static bool GuidedDemo { get => PlayerPrefs.GetInt("evac.demo", 1) == 1; set => PlayerPrefs.SetInt("evac.demo", value ? 1 : 0); }
        public static float SimSpeed { get => PlayerPrefs.GetFloat("evac.speed", 1f); set => PlayerPrefs.SetFloat("evac.speed", Mathf.Clamp(value, 0.1f, 4f)); }
        /// <summary>Set when the menu loads a scene, so the scene knows to apply these values (direct Play keeps the scene's own).</summary>
        public static bool FromMenu;
    }
}
