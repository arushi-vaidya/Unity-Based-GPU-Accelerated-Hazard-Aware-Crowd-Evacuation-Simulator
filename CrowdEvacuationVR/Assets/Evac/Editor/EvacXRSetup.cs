// OpenXR configuration for the VR experience:
//  - OpenXR loader assigned for Standalone (Windows: Quest Link / SteamVR / WMR) and Android (Quest);
//  - XR is NOT initialised automatically at start-up: ExperienceModeSelector starts it when VR is requested
//    (main menu "Start in VR", or Auto with a headset), so the same build runs on a laptop without a headset;
//  - controller interaction profiles: Oculus/Meta Touch, Touch Plus/Pro, Valve Index, HTC Vive, HP Reverb G2,
//    Windows MR, Khronos simple;
//  - render mode Multi-pass: the instanced crowd and overlay shaders use plain SV_InstanceID, which multi-pass
//    keeps valid (single-pass instanced would double the instance IDs).
//  Evacuation > Configure OpenXR
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Evac.EditorTools
{
    public static class EvacXRSetup
    {
        static readonly string[] Profiles = { "OculusTouchControllerProfile", "MetaQuestTouchPlusControllerProfile", "MetaQuestTouchProControllerProfile", "ValveIndexControllerProfile", "HTCViveControllerProfile", "HPReverbG2ControllerProfile", "MicrosoftMotionControllerProfile", "KHRSimpleControllerProfile" };

        [MenuItem("Evacuation/Configure OpenXR", priority = 20)]
        public static void Configure()
        {
            var per = GetOrCreate();
            foreach (var group in new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android })
            {
                if (!per.HasSettingsForBuildTarget(group)) per.CreateDefaultSettingsForBuildTarget(group);
                var gs = per.SettingsForBuildTarget(group);
                if (!per.HasManagerSettingsForBuildTarget(group)) per.CreateDefaultManagerSettingsForBuildTarget(group);
                gs.InitManagerOnStart = false;
                var mgr = per.ManagerSettingsForBuildTarget(group);
                bool ok = XRPackageMetadataStore.AssignLoader(mgr, "UnityEngine.XR.OpenXR.OpenXRLoader", group);
                EditorUtility.SetDirty(gs); EditorUtility.SetDirty(mgr);
                var ox = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
                if (ox)
                {
                    ox.renderMode = OpenXRSettings.RenderMode.MultiPass;
                    int enabled = 0;
                    foreach (var f in ox.GetFeatures())
                        if (System.Array.IndexOf(Profiles, f.GetType().Name) >= 0 && (group == BuildTargetGroup.Standalone || f.GetType().Name.Contains("Touch") || f.GetType().Name.Contains("KHR")))
                        { f.enabled = true; enabled++; EditorUtility.SetDirty(f); }
                    EditorUtility.SetDirty(ox);
                    Debug.Log($"[EvacXR] {group}: OpenXR loader assigned={ok}, init on start=false, render mode=MultiPass, interaction profiles enabled={enabled}");
                }
            }
            AssetDatabase.SaveAssets();
        }

        static XRGeneralSettingsPerBuildTarget GetOrCreate()
        {
            EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.settingsKey, out XRGeneralSettingsPerBuildTarget s);
            if (s) return s;
            var found = AssetDatabase.FindAssets("t:XRGeneralSettingsPerBuildTarget");
            if (found.Length > 0) s = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(AssetDatabase.GUIDToAssetPath(found[0]));
            if (!s)
            {
                s = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                System.IO.Directory.CreateDirectory("Assets/XR");
                AssetDatabase.CreateAsset(s, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
            }
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, s, true);
            return s;
        }
    }
}
