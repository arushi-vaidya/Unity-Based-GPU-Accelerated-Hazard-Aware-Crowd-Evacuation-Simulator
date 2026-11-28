// Editor menu + command-line entry points for driving EvacuationBuilding.unity from the simulator.
//   Unity -batchmode -quit -projectPath CrowdEvacuationVR -executeMethod Evac.EvacBridgeSetup.SetupCli
//   Unity -batchmode -quit -projectPath CrowdEvacuationVR -executeMethod Evac.EvacBridgeSetup.BuildMacCli
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Evac
{
    public static class EvacBridgeSetup
    {
        public const string DriverName = "Simulation_Bridge";

        /// <summary>Export the building layout, then add (or update) the bridge driver in EvacuationBuilding.unity.</summary>
        [MenuItem("Evacuation/Add Bridge Driver To EvacuationBuilding")]
        public static void Setup()
        {
            EvacSceneExporter.Export(); // opens the scene and writes data/scenes/evacuation_building.json
            var scene = EditorSceneManager.OpenScene(EvacSceneExporter.SourceScene, OpenSceneMode.Single);
            var go = GameObject.Find(DriverName) ?? new GameObject(DriverName);
            var d = go.GetComponent<EvacBuildingDriver>() ?? go.AddComponent<EvacBuildingDriver>();
            var o = EvacSceneExporter.LastOrigin;
            d.originX = o.x; d.floorY = o.y; d.originZ = o.z;
            d.overlayShader = Shader.Find("Sprites/Default");
            EditorUtility.SetDirty(d);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[EvacSetup] driver added to {EvacSceneExporter.SourceScene}: origin=({o.x:F2},{o.z:F2}) floorY={o.y:F2}");
        }

        [MenuItem("Evacuation/Build macOS Player (EvacuationBuilding)")]
        public static void BuildMac() => Build(BuildTarget.StandaloneOSX, "Builds/mac/EvacuationBuilding.app");

        [MenuItem("Evacuation/Build Windows Player (EvacuationBuilding)")]
        public static void BuildWindows() => Build(BuildTarget.StandaloneWindows64, "Builds/win/EvacuationBuilding.exe");

        static void Build(BuildTarget target, string path)
        {
            PlayerSettings.runInBackground = true;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { EvacSceneExporter.SourceScene }, locationPathName = path, target = target, options = BuildOptions.None });
            Debug.Log($"[EvacSetup] build {report.summary.result} -> {path} ({report.summary.totalSize / 1e6:F1} MB)");
            if (Application.isBatchMode && report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        public static void SetupCli() => Setup();
        public static void BuildMacCli() => BuildMac();
    }
}
