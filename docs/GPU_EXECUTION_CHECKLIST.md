# GPU execution checklist

The current host is Apple Silicon and cannot satisfy this checklist. Run it on a supported NVIDIA machine.

1. Record OS, GPU, VRAM, driver, CUDA toolkit, compiler, power mode, and display GPU.
2. Confirm `nvcc --version`, `nvidia-smi`, and CMake availability.
3. Configure with `cmake --preset native-cuda`.
4. Build with `cmake --build native/build/cuda --target evac_cuda_smoke evac_cuda_pipeline evac_cuda_benchmark`.
5. Run `ctest --test-dir native/build/cuda --output-on-failure`.
6. Run CUDA memory checking on the headless smoke test; it covers force, integration, fire, and flow kernels.
7. Verify all three variants use the same force body and timestep.
8. Run `./scripts/run_cuda_pipeline.sh`; it executes brute, sorted-grid, and counting-grid full loops and validates one telemetry CSV per variant.
9. Record CUDA-event timings separately from host wall-clock timings.
10. Run E1-E4 before enabling graphics interop.
   `./scripts/run_cuda_profile.sh` is the E4 Nsight Compute capture wrapper.
11. Verify CUDA and OpenGL devices match before registering buffers; failures must be fatal.
12. Run `evac_desktop_gl --backend cuda` and then OpenXR runtime tests.
13. Label all unrun or hardware-skipped experiments explicitly.

The CUDA force/index host benchmark is included at `native/cuda/benchmark.cu`. On a compatible host, run
`./scripts/run_cuda_benchmark.sh`. It exercises the brute-force, sorted-grid, and counting-grid
force kernels, records CUDA-event timing for the index-build/force path, validates the device index,
and writes the shared benchmark CSV schema. It is intentionally a force-kernel benchmark; it is
not a substitute for the full device-state loop. The complete loop is in `native/cuda/pipeline.cu`
and `native/cuda/pipeline_main.cu`; it owns device agents, exits, hazards, flow, integration, and
telemetry. The command also writes the matching metadata sidecar through `tools/run_experiment.py`.

For the complete NVIDIA-host gate, including dependency discovery, CUDA smoke, all pipeline variants,
benchmark CSV validation, and a matching CPU/CUDA comparison, run `./scripts/verify_nvidia_host.sh`.
It writes `experiments/results/nvidia_verification_report.txt` and records `PASS`, `FAIL`, or `SKIP`
for each stage. Missing hardware is never counted as a successful simulation.
