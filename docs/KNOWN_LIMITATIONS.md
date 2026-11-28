# Known limitations

## Hardware on the development machine (Apple M2, macOS)

- No NVIDIA GPU: the CUDA kernels, CUDA pipeline, CUDA-OpenGL interop and Nsight profiling (native
  track) cannot be compiled or run here. The GPU results in this repository are **WebGPU on the Apple
  GPU (Metal)**, not CUDA, and are labelled `webgpu` everywhere.
- No headset was connected: WebXR code paths (session start, controller rays, teleport, HUD, frame
  statistics) are implemented, but VR frame timing (E5 in VR) has not been measured. macOS has no
  OpenXR OpenGL binding, so the native OpenXR renderer is Windows/Linux only.
- The browser pane used for automated checks was hidden, which throttles `requestAnimationFrame`;
  desktop frame-time numbers from that session are not meaningful. GPU step times are measured with
  queue-completion timing and are unaffected. Re-capture E5 on a visible window or in a headset.

## Model and method

- 2D single-storey floor plans; social-force parameters from the literature, not calibrated to drills.
- Fire is a cellular automaton with a hash RNG; smoke is a diffusing scalar. Neither is fire physics.
- Casualty flags (agent inside a burning cell) and exposure are model assumptions, not predictions of harm.
- GPU and CPU trajectories diverge after many steps (float32 vs float64 summation order); agreement is
  therefore checked statistically over seeds (O1), plus a short-horizon state check per benchmark row.
- WebGPU timestamp queries are quantised by the browser (about 65 µs here), so per-stage GPU
  breakdowns (`neighbour_ms`, `force_ms`) are coarse; `mean_step_ms` uses queue-completion timing over
  hundreds of steps and is the number to quote.
- WebXR renders with WebGL, so agent state reaches the renderer through an asynchronous GPU readback
  (double-buffered), not zero-copy interop as in the native CUDA-OpenGL path.
- The bitonic sort (variant B) uses one dispatch per (j, k) stage without a shared-memory local sort,
  which makes it slower than a production radix sort (Thrust in the native path).
- Scene C can place about 20,000 non-overlapping agents; counts above that use Scene C-XL (300 m hall).

## Study

- No participant data has been collected. The study tooling (consent, anonymous codes, task timer,
  default-configuration baseline, Likert questionnaire, Wilcoxon analysis) is ready; check whether
  RVCE requires an ethics or permission step first.
