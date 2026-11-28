// Chooses VR or desktop at start-up. VR when an OpenXR runtime + headset starts (XR Management loader),
// otherwise the desktop rig, so the same scene demonstrates with or without a headset.
// Mode comes from ScenarioSettings (main menu) or the command line (-vr / -desktop); default Auto tries XR.
using System.Collections;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Management;

namespace Evac
{
    [DefaultExecutionOrder(-500)]
    public class ExperienceModeSelector : MonoBehaviour
    {
        public GameObject desktopRig;
        public GameObject vrRig;
        public GameObject desktopDashboard;
        public bool IsVR { get; private set; }
        public static ExperienceModeSelector Instance { get; private set; }
        public event System.Action<bool> ModeResolved;

        void Awake()
        {
            Instance = this;
            if (vrRig) vrRig.SetActive(false);
            if (desktopRig) desktopRig.SetActive(true);
        }

        IEnumerator Start()
        {
            var want = ScenarioSettings.Experience;
            foreach (var a in System.Environment.GetCommandLineArgs()) { if (a == "-vr") want = ScenarioSettings.ExperienceMode.VR; if (a == "-desktop") want = ScenarioSettings.ExperienceMode.Desktop; }
            bool vr = false;
            if (want != ScenarioSettings.ExperienceMode.Desktop)
            {
                if (XRSettings.isDeviceActive) vr = true;
                else
                {
                    var mgr = XRGeneralSettings.Instance ? XRGeneralSettings.Instance.Manager : null;
                    if (mgr != null && mgr.activeLoaders != null && mgr.activeLoaders.Count > 0)
                    {
                        if (!mgr.isInitializationComplete) yield return mgr.InitializeLoader();
                        if (mgr.activeLoader != null) { mgr.StartSubsystems(); yield return null; vr = XRSettings.isDeviceActive; if (!vr) { mgr.StopSubsystems(); mgr.DeinitializeLoader(); } }
                    }
                }
            }
            IsVR = vr;
            if (vrRig) vrRig.SetActive(vr);
            if (desktopRig) desktopRig.SetActive(!vr);
            if (desktopDashboard) desktopDashboard.SetActive(true); // also mirrors on the monitor in VR
            Debug.Log(vr ? "[Evac] VR mode: " + XRSettings.loadedDeviceName : "[Evac] desktop mode (no XR headset active)");
            ModeResolved?.Invoke(vr);
        }

        void OnApplicationQuit()
        {
            var mgr = XRGeneralSettings.Instance ? XRGeneralSettings.Instance.Manager : null;
            if (IsVR && mgr != null && mgr.isInitializationComplete) { mgr.StopSubsystems(); mgr.DeinitializeLoader(); }
        }
    }
}
