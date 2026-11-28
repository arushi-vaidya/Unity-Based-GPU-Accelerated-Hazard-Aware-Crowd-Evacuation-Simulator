# Release Readiness Audit

Audit date: 2026-10-24. The repository was inspected in place; no reset, clean, or
recreation of existing work was performed. Git detects `/Users/animesh` as the parent
root rather than this project as an independent worktree, so experiment metadata records
that provenance limitation instead of inventing a project revision.

## Status summary

| Area | Status | Evidence / blocker |
| --- | --- | --- |
| CPU reference and all three search variants | VERIFIED | Native smoke, benchmark, scenario, and sanitizer runs pass. |
| CPU edge/correctness fixtures | VERIFIED | Empty, dense/coincident cells, boundaries, hazards, obstacles, multiple exits, exit toggles, and perimeter relocation are covered. |
| CUDA kernels and persistent device loop | IMPLEMENTED_NOT_TESTED | All force variants, flow/hazard/integration code, and `evac_cuda_smoke` are wired; this host lacks CMake, `nvcc`, an NVIDIA driver, and a GPU. |
| CUDA/OpenGL ownership and interop | IMPLEMENTED_NOT_TESTED | Registration, mapping, synchronization, checked writes, and cleanup are source-implemented; no compatible CUDA/GL context exists locally. |
| Desktop OpenGL renderer | IMPLEMENTED_NOT_TESTED | CPU host-copy and explicit CUDA paths, actual state uploads, controls, LOD, trails, hazards, flow, and bounded CSV capture are source-implemented; OpenGL dependencies are absent locally. |
| OpenXR headless lifecycle | PARTIALLY_VERIFIED | Instance/system/session/action/frame cleanup exists; no loader/runtime is installed locally. |
| OpenXR OpenGL stereo renderer | IMPLEMENTED_NOT_TESTED | Supported Win32/X11 binding, stereo swapchains, per-eye framebuffers, projection submission, controller actions, exit editing/relocation, teleport, pause/reset, and in-view telemetry are source-implemented; runtime/headset execution is pending. |
| E1–E3 CPU experiments | PARTIALLY_VERIFIED | The 108-row six-count E1 CPU run, density analysis, schema validation, provenance, and plotting were generated from native execution; the hall scene caps the requested 10,000 case at 9,147 agents, and all results remain CPU reference evidence only. |
| E2, E4, E5 GPU/graphics experiments | IMPLEMENTED_NOT_TESTED | Matching CSV validation, profiler and renderer runners, and explicit dependency failure paths exist; target hardware/display execution is pending. |
| E6–E8 CPU scenarios | VERIFIED | Paired hazard cases, exit-edit route latency, explicit E8 denominator fields, analysis, and CSV validation pass. |
| Browser and Unity tracks | PARTIALLY_VERIFIED | Browser checks/build/persistence pass; WebXR crowd rendering and Unity/OpenXR Play Mode require runtime/editor validation. |

## Correctness fixes made during this audit

- GPU flow cost now marks active fire (`hazard == 1`) non-walkable, matching
  `Scene::walkable`; unreachable flow directions are zeroed.
- GPU flow exit initialization no longer constructs a brittle aggregate `DeviceParams`
  object inside device code.
- CUDA pipeline construction and initialization reject invalid scene dimensions,
  mismatched wall/hazard buffers, non-finite/non-positive physical parameters, and
  agent counts outside the device index range.
- CUDA/OpenGL mapped-pointer failures unmap the resource before returning, and null
  resource/argument cases return explicit CUDA errors.
- CPU exit relocation is an actual state operation that rebuilds perimeter walls, the
  wall SDF, and route flow; the native smoke test covers it.
- E8 records baseline time, hazard time, absolute overhead, and overhead fraction, so
  its denominator is explicit rather than implied.
- `scripts/verify_nvidia_host.sh` and `scripts/verify_graphics_host.sh` distinguish
  `PASS`, `FAIL`, and `SKIP`, preserve stage failures, and never substitute CPU for a
  requested CUDA result.

## Local evidence

Passed locally: `npm run check`, `npm run build`, `npm test`,
`./scripts/build_native_cpu.sh`, `./scripts/run_native_smoke.sh`,
`./scripts/run_cpu_benchmark.sh`, `./scripts/run_cpu_scenarios.sh`,
`./scripts/run_cpu_e1.sh`, `./scripts/run_density_analysis.sh`, native ASAN/UBSAN smoke, Python syntax checks,
JSON validation, and `git diff --check`.

Dependency-gated results:

- `./scripts/verify_nvidia_host.sh`: exit `2`; CMake, `nvcc`, and `nvidia-smi` are
  missing. CUDA configure/build/smoke/pipeline/benchmark stages were recorded as
  `SKIP`, not pass.
- `./scripts/verify_graphics_host.sh`: exit `2`; CMake is missing. Desktop OpenGL,
  CUDA/OpenGL interop, and OpenXR graphics stages were recorded as `SKIP`.
- `./scripts/build_native_cuda.sh`: exit `2`, CMake is not installed.
- `./scripts/run_cuda_pipeline.sh`: exit `2`, the CUDA executable is not built.
- `./scripts/run_cuda_profile.sh`: exit `2`, `ncu` is not installed.
- `./scripts/run_render_capture.sh`: exit `2`, the desktop OpenGL executable is not built.

## Release blockers

The source is prepared for the feasible code paths but is not empirically release-verified
for CUDA, shared CUDA/OpenGL memory, OpenXR stereo rendering, or headset input. A release
with GPU or VR performance claims must not promote current CPU artifacts to GPU/VR evidence.

The OpenXR graphics target supports Windows WGL and Linux X11/GLX bindings. macOS
configuration intentionally reports the unsupported-binding condition; a Metal/Vulkan
route would be a separate implementation choice, not an implicit OpenGL claim.
