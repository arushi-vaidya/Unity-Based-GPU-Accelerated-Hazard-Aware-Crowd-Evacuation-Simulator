# Objective coverage

Status per objective of the plan (Section 2). The measured values and their sources are in the
README results table; this page records where each objective is implemented and what is still open.

| Objective | Implementation | Evidence | Open |
| --- | --- | --- | --- |
| O1 GPU correctness | `src/gpu/webgpuSim.js` vs `src/sim/engine.js` (same equations); native CUDA vs C++ | `web_o1_cpu_gpu_agreement.csv`; per-row `indexing_valid` | CUDA comparison on NVIDIA |
| O2 Plausible behaviour | per-wall Helbing forces, plan parameters | `web_experiments.md` validation table + SVG figures | calibration against video/drill data (out of scope) |
| O3 Neighbour-search comparison | variants A/B/C on CPU (JS, C++) and WebGPU | `web_e1_scaling_*.csv`, `web_e1_scaling_webgpu_summary.md`, E3 occupancy | CUDA variants + Nsight metrics |
| O4 Real-time scale | fixed-dt accumulator; max-N at 60/90 FPS computed from step time | `web_e1_scaling_webgpu_summary.md` | CUDA numbers |
| O5 Hazard coupling | fire CA, smoke, danger cost, event-driven flow recompute (CPU or GPU) | `web_e6_hazard.csv`, `web_e7_exit_configs.csv`, `web_e8_overhead.csv` | overhead under 10% (fails on CPU at 0.5 s cadence) |
| O6 VR rendering | three.js instancing + WebXR; native OpenGL + OpenXR | draw-call counter; native frame capture on macOS | headset frame timing (E5 in VR) |
| O7 Live exit editing | click / controller ray -> `setExit` -> route rebuild | `web_o7_route_latency*.csv`; regression tests | hitch measurement in a headset |
| O8 User evidence | Study tab, `/api/study`, `tools/analyze_study.py` | flow tested end to end (test record deleted) | 10-15 participants, approval |
| O9 Reproducibility | one-command scripts, metadata sidecars, shared CSV schema | `npm run experiments`, `tools/plot_e1.mjs` | put the project under git |
