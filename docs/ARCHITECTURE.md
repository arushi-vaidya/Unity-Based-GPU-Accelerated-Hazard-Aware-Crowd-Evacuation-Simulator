# Architecture

The native research track is kept separate from the browser and Unity prototypes so that performance claims cannot accidentally mix implementations.

```text
Native CLI / future desktop or XR host
              |
        Simulation API
   +----------+----------+
   |                     |
CPU reference       CUDA backend
serial/OpenMP       A brute force
                    B sorted grid
                    C counting grid
   |                     |
   +----------+----------+
              |
      shared scene/agent contracts
              |
    hazards -> cost grid -> flow field
              |
      telemetry + experiment CSV
```

## Native contracts

- `Scene` owns SI-scaled grid geometry, walls, hazards, and exits.
- `Agent` owns position, velocity, radius, preferred speed, alive state, and exit time.
- `Simulation` owns deterministic fixed-timestep integration and selects only the neighbour retrieval strategy; the force body is shared.
- `runCpuBenchmark` produces machine-readable smoke data with explicit `backend=cpu_reference` labelling.
- CUDA kernels in `native/cuda/` provide real brute-force, sorted-cell, counting-cell, hazard, and relaxation kernels. They are dependency-gated and not claimed verified on this host.
- `native/cuda/benchmark.cu` is the CUDA host path: it uploads the CPU scene's flow/SDF fields, builds device indices with Thrust, launches the three force variants with the shared goal/wall/repulsion/friction force body, records CUDA-event timings, validates index coverage, and writes the shared benchmark CSV format.
- `native/cuda/pipeline.cu` is the complete device-state path: persistent agents, exits, hazards, flow-field relaxation, all three neighbour-search dispatches, force/integration, exit capacity, and host telemetry download.
- `native/src/desktop_gl.cpp` is an optional host-copy OpenGL visualization. It keeps the CPU simulation as the fallback source of truth and uses instanced agent drawing; CUDA/OpenGL interop is intentionally a separate unverified target.
- `native/src/scenarios.cpp` is the deterministic CPU scenario harness for paired hazard outcomes, exit-edit latency, and hazard/flow overhead; `tools/analyze_scenarios.py` validates and summarizes its rows.
- `Simulation::telemetry()` records one row per fixed timestep, including evacuation state, reachability, route/hazard updates, hazard exposure, speed, and step cost; the CLI exports it with `--telemetry PATH`.
- `native/cuda/interop.cu` provides checked CUDA/OpenGL device selection, buffer registration, map/unmap, and agent-position update helpers; the native renderer binds them only when both CUDA and OpenGL targets are enabled.
- When built with both CUDA and OpenGL, `desktop_gl.cpp --backend cuda` binds the persistent CUDA agent buffer to the OpenGL instance buffer; `--backend cpu` is the explicit host-copy fallback.
- `native/src/openxr_lifecycle.cpp` provides a headless-capable OpenXR session/action/frame harness; `native/src/openxr_graphics.cpp` provides the separately gated Win32/X11 OpenGL stereo session, swapchains, projection submission, interaction, and telemetry path.

## Data-flow rules

1. Rebuild spatial indexing once per simulation step.
2. Query only cells that can contain agents inside the interaction cutoff.
3. Apply the same force equations for all variants.
4. Integrate with fixed `dt`; rendering time must not change the physics.
5. Recompute the route field after exit or hazard changes.
6. Record simulation time, wall-clock time, kernel time, and rendering time as different quantities.

## Deferred native graphics boundary

The browser app remains the portable interaction reference. Native OpenGL/OpenXR work is intentionally dependency-gated until a supported GLFW/GLAD/OpenXR environment is available. No browser or Unity frame time is presented as native CUDA/OpenXR evidence.
