# CrowdEvacuationVR

This is the Unity project within the larger [Hazard-Aware Crowd Evacuation Simulator](../README.md). It contains standalone evacuation scenes, a desktop/VR presentation layer, and an optional bridge to the repository's JavaScript social-force simulator.

## Requirements

- Unity **6000.6.6f1** (see `ProjectSettings/ProjectVersion.txt`)
- Git checkout of the complete repository
- Node.js 18+ and npm to run the simulator bridge
- For VR: a compatible OpenXR runtime, headset, and platform-specific Unity XR settings

The project manifest includes XR Plug-in Management and OpenXR packages. A headset and configured runtime are still required to run and validate VR on a target device.

## Open and run

1. In Unity Hub, choose **Add > Add project from disk** and select the `CrowdEvacuationVR` directory.
2. Open the project with Unity 6000.6.6f1 and allow Unity to resolve packages and import assets.
3. Open a scene from `Assets/Scenes/` and press **Play**. `ProjectSettings/EditorBuildSettings.asset` lists the scenes included in player builds:
   - `MainMenu` — project entry point.
   - `EvacuationSimulation` — simulation presentation.
   - `SimulationAnalysis` — analysis and visualization.
   - `EvacuationBuilding` — modular building and the simulator bridge integration.
   - `EvacuationRoom` — room-scale evacuation scene.
   - `SampleScene` — Unity sample scene.

The project supports desktop operation. In scenes configured for the XR mode selector, VR is selected when an OpenXR device/runtime starts successfully; otherwise the experience uses its desktop rig.

## Run `EvacuationBuilding` with the shared simulator

Start the bridge from the repository root in a terminal:

```sh
npm ci
npm run unity-bridge
```

Then open `Assets/Scenes/EvacuationBuilding.unity` and press Play. The bridge listens at `ws://localhost:8790` by default. It loads scene layouts from the repository's `data/scenes/` directory; the exported building layout is `data/scenes/evacuation_building.json`.

The bridge drives agent positions and sends hazard, route, and simulation state to Unity. Unity renders the characters and building and sends interactions back. If the bridge is not available within the driver's connection timeout, the scene falls back to its NavMesh crowd behavior.

| Input | Effect while bridged |
|---|---|
| `P` | Run or pause |
| `Backspace` | Reset |
| `1`–`9` | Toggle the corresponding exit |
| `H` | Toggle the density heat map |
| `F` / `G` | Start or stop the scene's fire effects; the bridge mirrors the hazard state |

If Unity is running on a different computer from the bridge, change the driver's `bridgeUrl` from `localhost` to the bridge host's reachable address and allow the WebSocket port through the local network firewall. The default URL is intended for both processes on the same machine.

### Export or refresh the building layout

In the Unity editor, use the **Evacuation** menu:

- **Export Building Layout** writes the building layout used by the bridge.
- **Add Bridge Driver To EvacuationBuilding** exports the layout and adds or updates the bridge driver in the scene.

Re-export after changing the building geometry, exits, spawn zones, or hazard locations. The exported JSON is consumed by the bridge; the preview image and log are generated alongside it.

### Build a player

Use the **Evacuation** menu to build the `EvacuationBuilding` scene for macOS or Windows. Build output is written under `Builds/` and is intentionally excluded from Git. The editor entry points can also be invoked in batch mode from the repository root:

```sh
Unity -batchmode -quit -projectPath CrowdEvacuationVR \
  -executeMethod Evac.EvacBridgeSetup.SetupCli

Unity -batchmode -quit -projectPath CrowdEvacuationVR \
  -executeMethod Evac.EvacBridgeSetup.BuildMacCli
```

## Project layout

```text
Assets/Scenes/       Unity scenes
Assets/Scripts/      Original crowd, exit, and hazard behavior
Assets/Evac/         Simulation presentation, UI, analysis, and XR scripts
Assets/EvacBridge/   WebSocket client, protocol, building driver, editor tools
Packages/            Unity package manifest and lock file
ProjectSettings/     Editor, player, input, and XR configuration
```

For simulator internals and the other implementation tracks, see the [repository README](../README.md) and [web platform guide](../docs/WEB_PLATFORM.md).
