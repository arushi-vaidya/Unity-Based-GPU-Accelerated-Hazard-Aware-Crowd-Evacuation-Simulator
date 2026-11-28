# Implementation audit

Status date: 2026-10-24.

## Workspace layout

| Area | Current role | Status |
| --- | --- | --- |
| Root React app | Portable browser reference, UI, CPU simulation, WebGPU/WebXR experiments | Builds and runs; not the final CUDA/OpenXR research backend |
| `native/` | Primary native research track | CPU reference, complete CUDA pipeline source, optional CUDA/GL path, and supported-platform OpenXR stereo source are implemented but dependency/runtime unverified locally |
| `CrowdEvacuationVR/` | Unity 6 3D/NavMesh prototype and asset source | Preserved; useful visualization prototype, not the research-critical simulator |
| `server/` and `data/` | Benchmark history API | Implemented; browser benchmark persistence bug fixed |
| `experiments/` and `tools/` | Reproducible CSV validation, plotting, and E6-E8 scenario analysis | CPU smoke and scenario workflows implemented |
| Optional native runtime targets | Desktop OpenGL CPU/CUDA renderer, OpenXR probe/lifecycle/stereo harness | Source and CMake gates added; dependency/runtime execution unverified locally |

## Verification performed

- `npm run check`: passed.
- `npm run build`: passed.
- Native Clang build with warnings enabled: passed.
- Native smoke test: passed for brute-force, sorted-grid, and counting-grid modes.
- Native CPU benchmark CSV validation: passed.
- Native CUDA/OpenGL/OpenXR execution: not run; this machine has no `nvcc`, NVIDIA GPU, CMake, or Unity CLI.

## Important repository condition

`git rev-parse --show-toplevel` resolves to `/Users/animesh`, not this workspace, so normal Git status exposes unrelated home-directory files. Initializing a nested repository was attempted but blocked because the workspace `.git` path is read-only in this environment. The parent repository and global Git configuration were not changed.

## Existing implementation findings

- The browser simulation contains real deterministic scene, hazard, flow-field, and neighbour-search logic, but the WebGPU path is still all-pairs and performs host readback each step.
- The browser WebXR entry point creates a session and clears the XR framebuffer; it does not yet render the crowd or implement controller interaction.
- The Unity project has NavMesh movement, particle hazards, and exit selection. It has no OpenXR package or completed controller interaction path.
- The native CPU scenario runner exercises paired hazard state, fixed-step exit editing, route-update latency, and hazard/flow overhead fields; it remains a CPU reference path.
- The Unity build settings originally selected only `SampleScene`; they now include `EvacuationBuilding` first, followed by `EvacuationRoom` and `SampleScene`.
