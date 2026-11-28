# Hazard-Aware Crowd Evacuation Simulator

A research and demonstration project for simulating crowd evacuation in buildings with dynamic exits and fire hazards. It contains a browser-based simulator, a native C++ implementation, and a Unity project. The browser and Unity tracks can also be connected so that the validated simulator drives the Unity scene.

## Project components

| Component | Location | Purpose |
|---|---|---|
| Web application | `src/`, `server/`, `tools/web_experiments.mjs` | Interactive 3D simulator with a JavaScript CPU reference, WebGPU compute, WebXR controls, experiments, and results browser. |
| Native simulator | `native/` | C++17 CPU reference with optional OpenMP, CUDA, OpenGL, and OpenXR targets. Optional targets require their platform dependencies. |
| Unity project | [`CrowdEvacuationVR/`](CrowdEvacuationVR/README.md) | Unity evacuation scenes and VR-capable presentation. The `EvacuationBuilding` scene can receive simulation state over WebSocket. |
| Research material | `docs/`, `experiments/`, `data/` | Architecture, protocols, experiment configurations and schemas, scene layouts, and recorded results. |

These are related implementations, not interchangeable performance backends: browser, Unity, and native measurements should be reported separately.

## Web application quick start

Requirements: Node.js 18 or newer and npm.

```sh
npm ci
npm run dev
```

Open [http://localhost:5173](http://localhost:5173). The development command starts both the Vite application and the API server (port `8787`). WebGPU and immersive WebXR availability depends on the browser, device, and secure-context requirements; `localhost` is suitable for local development.

Useful commands:

```sh
npm test          # persistence/API and simulation tests
npm run check     # JavaScript syntax, module, and WebGPU kernel checks
npm run build     # production frontend build into dist/
npm start         # build, then serve the application and API on port 8787
npm run unity-bridge
```

The UI lets you select a scene, run or pause the simulation, edit exits, and enable hazards. GPU experiments are available from the application when a compatible WebGPU device is available. See [docs/WEB_PLATFORM.md](docs/WEB_PLATFORM.md) for the model, controls, browser requirements, and experiment details.

## Connecting Unity to the simulator

From the repository root, start the bridge:

```sh
npm ci
npm run unity-bridge
```

Open `CrowdEvacuationVR/` in Unity Hub using the editor version in [`ProjectVersion.txt`](CrowdEvacuationVR/ProjectSettings/ProjectVersion.txt), then open `Assets/Scenes/EvacuationBuilding.unity` and press Play. The Unity project can also run without the bridge; see its [README](CrowdEvacuationVR/README.md) for setup, scene controls, exporting the layout, and player builds.

## Native C++ build

The default CMake preset builds the CPU implementation and smoke test. Requirements: CMake 3.24+, a C++17 compiler, and Ninja.

```sh
cmake --preset native-cpu
cmake --build --preset native-cpu
ctest --preset native-cpu
```

The optional CUDA, OpenGL, and OpenXR presets have additional SDK, library, GPU, and/or runtime requirements and are not needed for the web or Unity projects. On macOS, the helper script builds the CPU and desktop OpenGL targets (Homebrew dependencies are listed in the script):

```sh
./scripts/build_native_desktop_mac.sh
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/GRAPHICS_DESKTOP.md](docs/GRAPHICS_DESKTOP.md), and [docs/VR_TESTING.md](docs/VR_TESTING.md) for the native design and optional graphics paths.

## Repository map

```text
src/                  Web UI, simulation, WebGPU, rendering, browser experiments
server/               Local API and results persistence
native/               C++ simulation, optional CUDA and graphics targets
CrowdEvacuationVR/    Unity project (open this directory in Unity Hub)
tools/                Experiment, analysis, Unity bridge, and validation utilities
scripts/              Native build, experiment, and host-check scripts
docs/                 Architecture, usage, experiment, and validation documentation
experiments/configs/  Reproducible experiment configurations
experiments/schemas/  Benchmark CSV and metadata schemas
experiments/results/  Recorded benchmark and validation outputs
data/scenes/          Scene layouts, including exported Unity layouts
tests/                Web/API regression tests
```

## Git and generated files

The repository ignore rules exclude dependency installs, build products, local run persistence, and Unity's generated editor state. Unity source assets and their `.meta` files, project settings, experiment configurations, and useful result data are intended to remain available for version control. Review generated experiment results before adding them.

Unity project files should be edited and saved through the Unity editor where possible. Do not add `Library/`, `Temp/`, `Logs/`, `UserSettings/`, or generated player builds to commits.

## Further documentation

- [docs/WEB_PLATFORM.md](docs/WEB_PLATFORM.md) — web architecture, simulation model, GPU implementation, and browser use
- [docs/EXPERIMENT_PROTOCOL.md](docs/EXPERIMENT_PROTOCOL.md) and [docs/VALIDATION_PROTOCOL.md](docs/VALIDATION_PROTOCOL.md) — experiment and validation procedures
- [docs/KNOWN_LIMITATIONS.md](docs/KNOWN_LIMITATIONS.md) — known limitations and outstanding validation
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — native implementation structure
- [CrowdEvacuationVR/README.md](CrowdEvacuationVR/README.md) — Unity project setup and operation
