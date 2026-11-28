# Implementation status report

## Update 2026-11-26: plan completed where this hardware allows, and integrated

Host: Apple M2 (8 cores), macOS, WebGPU over Metal; no NVIDIA GPU, no VR headset connected.

### Implemented and verified in this pass

- **Shared social-force engine** (`src/sim/`): Helbing goal / agent / wall forces with the plan's
  parameters, per-wall-rectangle wall force (fixes a door-jamming defect of the SDF formulation),
  semi-implicit Euler with speed clamp, fixed-dt accumulator with a step cap and HUD warning,
  three neighbour-search variants, fire CA + smoke + danger-cost routing, no-route handling,
  VR participant as a static agent, casualty/exposure flags, density grid, telemetry.
- **WebGPU backend** (`src/gpu/webgpuSim.js`): 12 WGSL kernels (tiled brute force; cell keys +
  bitonic sort + find-cell-start; counting histogram + scan + scatter; fused force/integrate/exit;
  clock; Bellman-Ford flow relaxation), ping-pong agent buffers, double-buffered async readback,
  timestamp queries, workgroup-size override, shared device.
- **3D renderer + WebXR** (`src/render/view3d.js`): instanced agents (one draw call; LOD tiers
  optional), extruded walls, exit doors coloured by state, fire/smoke/heat-map/route overlays,
  overview and first-person modes, WebXR teleport, controller-ray exit toggling, HUD buttons, snap turn,
  frame statistics with dropped-frame fraction.
- **App** (`src/main.jsx`): control desk, live telemetry and evacuation curve, Experiments tab
  (E1/E3, E4, O1, O7, E5), Study tab (consent -> task -> questionnaire -> API), Results tab that
  browses native and web result files together.
- **API** (`server/index.mjs`): benchmark CSV in the shared schema, generic result tables, study
  records with validation (anonymous code, consent, bounded Likert), results listing/serving, and
  production static serving.
- **Headless experiments** (`tools/web_experiments.mjs`, worker-thread pool): Phase 9 validation and
  E1/E3/E6/E7/E8/O7 on the CPU engine; `tools/plot_e1.mjs`, `tools/analyze_e2_web.mjs`,
  `tools/analyze_study.py` (exact Wilcoxon signed-rank).
- **Native on macOS**: OpenGL renderer ported to GL 4.1 core (`gl_platform.hpp`), OpenMP via libomp,
  CMake/Ninja build script, 300-frame render capture validated, E2 baseline runs.
- **Integration**: one results folder and one CSV schema for native and web (`backend` = cpu_reference,
  cuda, web_cpu or webgpu); the Python validator and plotter accept all four.

### Verified commands

```bash
npm test && npm run check && npm run build
npm run experiments
node tools/plot_e1.mjs experiments/results/web_e1_scaling_webgpu.csv
./scripts/build_native_desktop_mac.sh && ./scripts/run_e2_mac.sh
python3 tools/validate_benchmark_csv.py experiments/results/web_e1_scaling_webgpu.csv
```

### Still requiring other hardware or people

- CUDA kernels / pipeline / interop / Nsight (NVIDIA host): see `docs/GPU_EXECUTION_CHECKLIST.md`.
- VR frame timing and controller testing on a headset (WebXR on Quest, or native OpenXR on Windows/Linux).
- User-study sessions (10-15 participants) and any RVCE approval step.

---

## Previous report (2026-10-24)


Date: 2026-10-24

## Implemented in this pass

- Audited and separated the browser reference, Unity prototype, and native research track.
- Added a deterministic native C++17 CPU simulation with Scene A/B/C generation, wall distance queries, flow fields, hazards, fixed timestep, exit capacity, reachability, and telemetry.
- Added brute-force, sorted-uniform-grid, and counting-sort CPU neighbour search with index and query-equivalence validation.
- Added CUDA source for brute force, sorted grid, counting grid, hazard stepping, distance relaxation, flow direction, and CUDA/OpenGL buffer interop wrappers.
- Added optional CUDA smoke executable wiring in CMake.
- Added a CUDA host benchmark runner using Thrust sorting/scanning, CUDA events, device-index validation, and the shared benchmark CSV schema.
- Extended the benchmark schema and both CPU/CUDA writers with sample standard deviation; added a six-count E1 configuration without fabricating its measurements.
- Updated CUDA force kernels to consume uploaded flow-field and wall-SDF data and to include the CPU reference's goal, wall, repulsion, body-contact, and tangential-friction terms.
- Added a dependency-gated native desktop OpenGL renderer with instanced agent drawing, scene/variant/population controls, sampled flow/trail overlays, hazard points, pause/reset/exit/fire keyboard controls, and telemetry in the window title.
- Updated the preserved Unity prototype build settings to open `EvacuationBuilding` first and documented its role and Unity-only verification steps.
- Added a dependency-gated OpenXR capability probe that reports loader, OpenGL-extension, and HMD-system availability without pretending to validate a headset session.
- Added an OpenXR lifecycle harness for headless-capable runtimes: session state, local reference space, select/aim actions, controller spaces, frame loop, synchronization, and cleanup.
- Added a separately gated OpenXR OpenGL renderer for supported Win32/X11 runtimes: graphics requirements, session binding, stereo swapchains, per-eye framebuffers, projection layers, controller actions, exit editing/relocation, teleport, pause/reset, and in-view telemetry.
- Added a persistent CUDA device simulation pipeline with all three neighbour-search dispatches, GPU flow-field/hazard updates, integration, device exit capacity, telemetry download, CPU/GPU smoke comparison, and a dedicated `evac_cuda_pipeline` executable.
- Added CUDA/OpenGL device selection and agent-buffer update helpers; the renderer can use them under the explicit `--backend cuda` build/runtime path.
- Added a CUDA semi-implicit integration kernel with wall blocking and CUDA smoke coverage; the host benchmark remains intentionally scoped to force/index timing.
- Added reproducible CPU benchmark CLI, JSON config, CSV schema, validator, experiment runner, and SVG plotting tool.
- Added E1/E3/E4/E5 experiment launch/analysis tooling with explicit dependency gates and no synthetic outputs.
- Added automatic experiment metadata sidecars and a JSON schema for timestamp, host/toolchain/GPU discovery, configuration, row count, and Git provenance.
- Added native per-step telemetry export with hazard exposure, route/hazard update counts, reachability, evacuation state, speed, and timestep cost.
- Added a deterministic native E6-E8 scenario runner with paired fire-on/off cases, scheduled exit editing, route-update latency, CSV output, and dependency-free Markdown analysis.
- Fixed browser benchmark persistence by replacing the undefined `TPL` endpoint with `/api/runs`.
- Added a regression test for benchmark validation/persistence logic.
- Added audit, architecture, roadmap, donor, limitation, validation, experiment, GPU, and VR documentation.

## Verified locally

- Root JavaScript syntax checks.
- Vite production build.
- Browser benchmark persistence regression test without opening a network listener.
- Native Clang build with warnings enabled.
- Native smoke tests for all three neighbour-search modes, hazards, exit updates, reachability, and query equivalence.
- Native CSV validation and the six-count E1 CPU experiment (`e1_scaling_cpu.csv`, 108 rows; the hall scene's highest actual population is 9,147).
- Native E6-E8 scenario execution and analysis validation (`cpu_scenarios.csv`, four rows).
- Dependency-free SVG plot generation.
- AddressSanitizer/UndefinedBehaviorSanitizer native smoke test.

## Not verified locally

- CUDA compilation or execution: no CMake, `nvcc`, NVIDIA GPU, or CUDA driver is available.
- The CUDA host benchmark is implemented but remains unverified on this machine for the same reason.
- The full CUDA pipeline and CUDA/OpenGL renderer path are source-implemented but unverified on this machine for the same reason.
- Native OpenGL renderer and CUDA/OpenGL interop in a real GL context.
- Native OpenXR loader/runtime execution, platform stereo rendering, controller-ray interaction, or headset timing.
- Unity compilation or play-mode execution: Unity CLI is unavailable.
- Full-scale GPU experiments, Nsight profiling, physical VR testing, or user study.

No empirical GPU, VR, or user-study result has been fabricated.
