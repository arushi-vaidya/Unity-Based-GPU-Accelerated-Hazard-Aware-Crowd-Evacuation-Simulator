# Final gap analysis

Status date: 2026-10-24.

This document distinguishes implemented source from verified execution. `IMPLEMENTED_NOT_TESTED`
means the source and build wiring exist but the current machine cannot compile or exercise the
target. `PARTIALLY_VERIFIED` means a meaningful subset is tested while required functionality is
still absent. `VERIFIED` is limited to the stated verification scope; it does not imply research
validity or headset/GPU acceptance.

| Component | Existing implementation | Missing work | Required changes | Verification method | Current status |
| --- | --- | --- | --- | --- | --- |
| CPU simulation and fixed timestep | `native/src/simulation.cpp` implements scenes, wall SDF, flow field, hazards, social forces, exit capacity, reachability, three neighbour-search variants, and per-step telemetry. | Larger-scale numerical validation and independent reference comparisons remain open. | Add/retain deterministic fixtures and compare force/indexing/telemetry invariants across variants. | `./scripts/build_native_cpu.sh`; `./scripts/run_native_smoke.sh`; ASAN/UBSAN smoke; benchmark CSV validation. | PARTIALLY_VERIFIED |
| CPU telemetry and scenario state | `native/include/evac/simulation.hpp` and `native/src/main.cpp` expose route/hazard updates, exposure, reachability, speed, and step timing; `native/src/scenarios.cpp` applies fixed-step fire/exit events and writes E6-E8 rows. | The runner is CPU-only and does not yet expose a general event-script file or graphics/VR event stream. | Add a general event timeline format and connect the same events to graphics/VR input. | `./scripts/run_cpu_scenarios.sh`; validate event rows, route latency, and non-negative counters. | PARTIALLY_VERIFIED |
| CUDA force kernels | `native/cuda/brute_force.cu`, `sorted_grid.cu`, and `counting_grid.cu` share goal, wall-SDF, repulsion, body-contact, and friction terms. | No CUDA compiler/GPU is available locally; correctness is not empirically established. | Build on NVIDIA hardware and compare sampled forces/indexes with CPU fixtures. | `cmake --preset native-cuda`; build; `ctest`; CUDA memory checking; CPU/GPU tolerance comparison. | IMPLEMENTED_NOT_TESTED |
| CUDA integration and device fields | `native/cuda/pipeline.cu` owns persistent agents, exits, fields, indices, hazards, flow relaxation, integration, exit capacity, route/hazard updates, and telemetry; CUDA smoke wiring includes all variants and CPU/GPU multi-step checks. | No CUDA compiler/GPU is available locally; numerical agreement is not empirically established. | Build and run the pipeline on NVIDIA hardware; add memory checking and larger deterministic fixtures. | CUDA smoke plus `evac_cuda_pipeline`, finite-state checks, and CPU/GPU tolerance comparison. | IMPLEMENTED_NOT_TESTED |
| CUDA host pipeline | `native/cuda/benchmark.cu` remains a force/index benchmark; `native/cuda/pipeline_main.cu` runs the complete device loop and exports shared telemetry. | No local CUDA execution or full-scale GPU measurements. | Run `scripts/run_cuda_pipeline.sh` and validate the produced telemetry/metadata on NVIDIA hardware. | Full CUDA scenario run, telemetry validation, and benchmark CSV/metadata validation. | IMPLEMENTED_NOT_TESTED |
| CUDA/OpenGL interop | `native/cuda/interop.cu` registers/maps/unmaps buffers, selects the current GL device, and writes persistent device agent positions; renderer uses this under `--backend cuda` when both targets are built. | No real shared-context execution or device match test locally. | Run a matching CUDA+OpenGL context and exercise cleanup/error paths. | `evac_desktop_gl --backend cuda --frame-csv ...` plus interop smoke/runtime logs. | IMPLEMENTED_NOT_TESTED |
| Desktop OpenGL renderer | `native/src/desktop_gl.cpp` supports scene/variant/population controls, hazards, exits, sampled flow, trails, LOD, frame CSV capture, CPU fallback, and optional CUDA buffer updates. | No local build; ImGui/HUD polish and real frame timing remain unverified. | Build/run with GLFW/GLAD/GLM and, for CUDA mode, matching CUDA/GL devices. | `evac_desktop_gl --frames 600 --frame-csv ...`; exercise controls and validate CSV. | IMPLEMENTED_NOT_TESTED |
| OpenXR lifecycle and graphics | `native/src/openxr_probe.cpp` probes capabilities; `native/src/openxr_lifecycle.cpp` adds headless lifecycle/actions; `native/src/openxr_graphics.cpp` adds supported Win32/X11 OpenGL binding, stereo swapchains, per-eye rendering, projection submission, controller actions, exit editing/relocation, teleport, pause/reset, and in-view telemetry. | No OpenXR loader/runtime or compatible headset is installed locally; macOS intentionally does not select an OpenXR OpenGL platform binding. | Build and execute the graphics target on a supported Win32/X11 runtime, then validate with a physical headset. | `native-openxr-gl` configure/build/run, followed by stereo/action/headset tests. | IMPLEMENTED_NOT_TESTED |
| Dynamic exits and hazard-aware routing | CPU `toggleExit`, `relocateExit`, `setFireEnabled`, hazard updates, route recomputation, exit capacity, unreachable counts, and exposure are implemented and covered by smoke/scenario tests; desktop and OpenXR source paths connect interaction to state. | Native runtime interaction and headset timing are not locally verified. | Run desktop/OpenXR interaction tests on configured hosts. | CPU smoke/scenario fixtures plus interactive renderer/OpenXR tests. | PARTIALLY_VERIFIED |
| E1 scaling | `experiments/configs/e1_scaling_cpu.json` and `scripts/run_cpu_e1.sh` execute all six configured counts across uniform/packed density, three configured seeds, and all three variants; the 108-row CSV, metadata, validator, and SVG plot were generated from the native simulation. | The hall scene can place 9,147 agents, so the requested 10,000 count is recorded at the actual 9,147 population; it is CPU evidence only. | Use a scene with at least 10,000 valid spawn cells if the exact top count is required. | `scripts/run_cpu_e1.sh`; validate `experiments/results/e1_scaling_cpu.csv`. | PARTIALLY_VERIFIED |
| E2 CPU vs CUDA | CUDA full pipeline/configuration and `tools/analyze_e2.py` provide paired benchmark comparison; CUDA smoke compares multi-step state against CPU for all variants. | No CUDA measurements locally. | Run paired CPU/CUDA CSVs on NVIDIA hardware. | CUDA build/smoke, `tools/analyze_e2.py`, and tolerance report. | IMPLEMENTED_NOT_TESTED |
| E3 occupancy | CPU uniform/packed benchmark rows and `tools/analyze_density.py` produce a separate density report. | Physical cell occupancy counts are not emitted by the benchmark schema. | Add occupancy-count columns if the study requires them. | `scripts/run_density_analysis.sh`; validate grouped rows. | PARTIALLY_VERIFIED |
| E4 kernel optimization | CUDA event timing and Nsight execution checklist are documented. | No compatible GPU, Nsight capture, or before/after optimization data. | Capture baseline and optimized kernels with identical inputs and export metrics. | Nsight Systems/Compute reports plus validated CSV rows. | IMPLEMENTED_NOT_TESTED |
| E5 rendering/VR timing | Desktop renderer now supports bounded `--frames` execution and `--frame-csv` wall/simulation timing with LOD labels; `tools/analyze_render.py` validates captures; OpenXR/Unity references remain. | No native rendering build, headset frame timing, LOD sweep, or controller test locally. | Run the renderer on a configured display and then OpenXR runtime/headset validation. | `scripts/run_render_capture.sh` followed by OpenXR runtime/headset validation. | IMPLEMENTED_NOT_TESTED |
| E6 hazard outcomes | `native/src/scenarios.cpp` now runs paired fire-off/fire-on cases and `tools/analyze_scenarios.py` reports exposure, hazard updates, evacuation, and congestion fields. | GPU and large-scale paired measurements remain unavailable locally. | Extend the same scenario contract to the CUDA host loop. | `./scripts/run_cpu_scenarios.sh`; paired output validation. | PARTIALLY_VERIFIED |
| E7 exit-edit latency | `native/src/scenarios.cpp` closes exit 0 at a fixed step and records route updates plus zero-step CPU route latency; desktop `E` and OpenXR select/relocate actions connect to real simulation state. | No runtime graphics/headset interaction execution locally. | Run the interactive desktop/OpenXR test sequence. | Scenario CSV plus interactive runtime test. | PARTIALLY_VERIFIED |
| E8 hazard/flow overhead | CPU scenario summary compares fire-off/fire-on step cost and records hazard/route updates. | No isolated CUDA decomposition or separate flow-only kernel timing. | Add ablation stages to the CUDA host loop and profiling capture. | Paired CPU rows now; CUDA event/Nsight analysis on NVIDIA hardware. | PARTIALLY_VERIFIED |
| Browser reference | Root React/Vite app includes deterministic browser simulation, WebGPU/WebXR entry points, and fixed `/api/runs` persistence. `npm run check`, build, and persistence regression pass. | WebGPU remains all-pairs with host readback; WebXR clears the framebuffer without crowd rendering or interaction. | Keep as reference/fallback or complete its renderer separately; do not treat it as the native research backend. | `npm run check`; `npm run build`; `npm test`; browser manual/WebXR test. | PARTIALLY_VERIFIED |
| Unity prototype | `CrowdEvacuationVR/` contains Unity 6 scenes/scripts for NavMesh crowd movement, hazards, exits, and corrected build ordering. | Unity CLI/Editor is unavailable locally; no OpenXR package or verified controller path. | Open in Unity 6, install/configure OpenXR if desired, compile and run Play Mode, then document results. | Unity console, scene build, Play Mode, and headset test. | PARTIALLY_VERIFIED |
| Documentation and experiment provenance | Build/run docs, schemas, metadata sidecars, validation scripts, limitations, and status files exist. | Parent Git root is outside the project workspace, so local metadata cannot claim a project commit. | Track the project in its intended repository before making provenance claims; keep null commit fields otherwise. | Read docs, parse JSON, validate CSVs, and inspect metadata. | VERIFIED |
| Local verification environment | Apple Silicon Clang and Node are available; native CPU, browser checks/build, smoke, benchmark validation, and sanitizers were run. | CMake, `nvcc`, NVIDIA runtime, OpenGL development packages, OpenXR runtime, and Unity CLI are absent. | Use a configured NVIDIA/desktop/VR host for the remaining targets; do not substitute source inspection for execution. | Record command output and preserve measured/deferred status separately. | VERIFIED |

## Commands verified on the current host

```bash
./scripts/build_native_cpu.sh
./scripts/run_native_smoke.sh
./scripts/run_cpu_benchmark.sh
./scripts/run_cpu_scenarios.sh
./scripts/run_density_analysis.sh
python3 tools/validate_benchmark_csv.py experiments/results/cpu_smoke_benchmark.csv
npm run check
npm run build
npm test
```

CUDA, OpenGL, OpenXR, and Unity commands are documented in
`docs/GPU_EXECUTION_CHECKLIST.md`, `docs/GRAPHICS_DESKTOP.md`, `docs/VR_TESTING.md`, and
`CrowdEvacuationVR/README.md`. They are not reported as successful until their dependencies and
runtimes are present.

On this host, the CUDA build gate returned exit code 2 because CMake is absent; the full CUDA
pipeline, Nsight profile, and OpenGL capture wrappers likewise returned explicit dependency/build
diagnostics. The OpenGL/OpenXR CMake presets could not be configured because the `cmake` command is
absent.

## Update 2026-11-26: integrated web platform and macOS native build

The plan phases that do not need NVIDIA/OpenXR hardware are now implemented, executed and measured
on this machine (Apple M2, WebGPU over Metal). See `docs/WEB_PLATFORM.md` for the design.

| Plan phase | Implementation | Verification on this host | Status |
| --- | --- | --- | --- |
| 1 Scenes and static fields | `src/sim/scenes.js` (A with 0.8-2.0 m door, B, C, C-XL, maze), wall SDF, per-cell wall lists | spawn without overlap test; SDF used for routing/anti-tunnelling | VERIFIED |
| 2 CPU reference | `src/sim/engine.js`, Helbing forces, plan parameters, fixed-dt accumulator | `npm test` (Newton 3, reproducibility, door, maze, no-route) | VERIFIED |
| 3-4 GPU social force, variants A/B/C | `src/gpu/webgpuSim.js` (tiled brute force, bitonic sort grid, counting-sort grid) | per-row CPU state check; O1 10-seed agreement 1.3% / 0.02% | VERIFIED (WebGPU, not CUDA) |
| 5 Flow field | CPU Dijkstra + GPU Bellman-Ford relaxation, no-route handling | GPU matches CPU to 1e-6; maze test; O7 latency < 500 ms | VERIFIED |
| 6 Hazard | fire CA + smoke + danger cost, wall-aware spread, casualty/exposure flags | fire test; E6, E8 | VERIFIED |
| 7 Rendering | three.js instanced agents (1 draw or 3 LOD tiers), building mesh, fire/smoke/heat-map/route overlays | runs in browser; draw-call counter | VERIFIED (desktop) |
| 8 VR | WebXR session, teleport, controller-ray exit toggling, HUD panel, user as static agent | no headset available | IMPLEMENTED_NOT_TESTED_ON_HEADSET |
| 9 Validation | door flow vs width, arching, faster-is-slower, dt sensitivity, maze | `web_experiments.md` | VERIFIED |
| 10 Experiments | E1/E3 (CPU + WebGPU), E2 (WebGPU vs native C++ 1T/NT), E4, E6, E7, E8, O7; E5 capture tool | CSV + metadata + SVG in `experiments/results/` | VERIFIED except VR-mode E5 |
| 11 User study | consent, anonymous code, 3-minute task, default baseline in a worker, Likert + discomfort, API storage, Wilcoxon analysis | flow exercised; no participants yet | TOOLING VERIFIED, DATA NOT COLLECTED |
| 12 Reproducibility | `npm run experiments`, `tools/plot_e1.mjs`, metadata sidecars, shared CSV schema | rerun from clean state | VERIFIED (no git repo yet, so `git_commit` is null) |
| Native OpenGL on macOS | `native/include/evac/gl_platform.hpp` (GL 4.1 core / GLSL 410, no GLAD on Apple), CMake gate | `scripts/build_native_desktop_mac.sh`; 300-frame capture validated | VERIFIED |
| Native OpenMP baseline | Homebrew libomp wiring | E2 1-thread vs N-thread runs | VERIFIED |
