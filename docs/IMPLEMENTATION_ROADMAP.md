# Implementation roadmap

Status values: `VERIFIED`, `IMPLEMENTED_NOT_TESTED`, `PARTIALLY_VERIFIED`, `TESTED_FAILED`, and `NOT_IMPLEMENTED`.

| Phase | Component | Status | Evidence / next action |
| --- | --- | --- | --- |
| 0 | Workspace audit and source separation | VERIFIED | `IMPLEMENTATION_AUDIT.md`, `native/` |
| 1 | Native CPU scene, flow field, hazards, fixed timestep | PARTIALLY_VERIFIED | Clang smoke test passes; expand validation fixtures |
| 2 | CPU brute/sorted/counting variants | VERIFIED for smoke scope | Neighbour-index checks and 18-row benchmark pass |
| 3 | CUDA A/B/C/hazard/flow kernels and complete device host loop | IMPLEMENTED_NOT_TESTED | `native/cuda/pipeline.cu` and `evac_cuda_pipeline` implement persistent GPU state; build, memory-check, and compare on an NVIDIA host |
| 4 | Native OpenGL desktop renderer and CUDA interop | IMPLEMENTED_NOT_TESTED | `native/src/desktop_gl.cpp` provides CPU fallback plus explicit CUDA/GL buffer path; build and interop test on a configured matching graphics host |
| 5 | OpenXR capability probe; session, stereo graphics, and interaction | IMPLEMENTED_NOT_TESTED | Probe, headless lifecycle, and supported Win32/X11 OpenGL graphics/action source are implemented; configured runtime/headset execution remains |
| 6 | Experiment schemas, runners, validators, plots | PARTIALLY_VERIFIED | CPU smoke, E1 launch, E3 analysis, and E6-E8 runners pass; CUDA/E5 measurements remain hardware/scale-gated |
| 7 | Browser reference regression | PARTIALLY_VERIFIED | Build/check pass; benchmark persistence defect fixed, browser test still needed |
| 8 | Unity prototype integration | PARTIALLY_VERIFIED | Preserved as optional NavMesh/visualization source; build scene corrected, but Unity compile/Play Mode remains unavailable locally |

## Immediate next native task on an NVIDIA machine

```bash
cmake --preset native-cuda
cmake --build native/build/cuda
ctest --test-dir native/build/cuda --output-on-failure
```

The CUDA host runner is implemented at `native/cuda/benchmark.cu`; run it through `./scripts/run_cuda_benchmark.sh` on an NVIDIA host. Full scaling, Nsight, and VR measurements remain empirical tasks.
