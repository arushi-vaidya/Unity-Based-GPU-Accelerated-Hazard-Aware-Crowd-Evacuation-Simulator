# Integrated web platform: social-force engine, WebGPU compute, WebXR

This is the part of the project that runs end to end on any machine with a modern browser, including
the development Mac (Apple M2, no NVIDIA GPU). It implements the plan's simulation, hazard,
rendering, VR-interaction, experiment and user-study phases with one shared engine, and it reads
and writes the same `experiments/results/` folder and benchmark CSV schema as the native C++/CUDA track.

```
src/sim/scenes.js        Scene A (20 m room, door width 0.8-2.0 m), B (college block, 4 exits),
                         C (100 m hall, 6 exits), C-XL (300 m hall, up to 120k agents), maze
src/sim/fields.js        NavGrid: wall SDF, cost grid, Dijkstra distance-to-exit, direction field
                         Hazard: fire CA (0.5 m cells, unburned/burning/burnt) + smoke diffusion
src/sim/engine.js        CPU reference: Helbing social force, variants A/B/C, fixed dt accumulator,
                         exits, hazard coupling, VR participant as a static agent, telemetry
src/gpu/webgpuSim.js     WebGPU backend: 12 WGSL kernels, same equations, persistent device buffers
src/render/view3d.js     three.js: building mesh, instanced agents (1 draw call or 3 LOD tiers),
                         fire/smoke/heat-map/route overlays, first-person, WebXR (teleport, ray exit
                         toggling, floating HUD, snap turn)
src/experiments/         In-browser GPU experiments (E1/E3, E4, O1, O7, E5)
src/main.jsx             Control desk, live telemetry, experiments, user study, results browser
server/index.mjs         API: runs, benchmark CSV, generic tables, study records, results browser,
                         serves dist/ in production
tools/web_experiments.mjs  Headless validation + CPU experiments (worker_threads pool)
```

## Model (identical on CPU and GPU)

For agent *i* with mass m, desired speed v0, desired direction **e** (from the flow field) and
velocity **v**:

- Goal force: m (v0 **e** - **v**) / tau
- Agent force: [A exp((r_ij - d)/B) + k g(r_ij - d)] **n** + kappa g(r_ij - d) (Δv · **t**) **t**
- Wall force: same form, **summed over every wall rectangle** within the cutoff of the agent's grid cell
- Semi-implicit Euler, speed clamp 2 v0, positions never step into a wall (SDF check)

Parameters (DEFAULT_PARAMS). In Scene B the fire starts inside the second north classroom.
Parameters: m = 80 kg, tau = 0.5 s, A = 2000 N, B = 0.08 m, k = 1.2e5,
kappa = 2.4e5, radius 0.25-0.35 m, v0 = 1.3 m/s (±10%), cutoff 1.0 m, dt = 5 ms.

**Design finding: wall force from an SDF blocks narrow doors.** The plan suggests one SDF lookup for
the wall force. In front of a door gap the two jambs then merge into a single normal pointing straight
back (≈375 N against a 208 N goal force for r = 0.34 m), so a 1.0 m door jammed permanently at
normal speeds. Summing per wall rectangle (the original Helbing formulation) cancels the sideways
components; the regression test `1.0 m door does not jam` guards this. The SDF is still used for
routing clearance, spawning and anti-tunnelling.

## Neighbour search (core PAGP comparison)

| Variant | CPU (`engine.js`) | GPU (`webgpuSim.js`) |
|---|---|---|
| A brute force | all pairs | `forceA`: workgroup-shared-memory tiles (n-body pattern) |
| B uniform grid + sort | keys sorted with typed-array sort, cell start/end | `cellKeysB` → bitonic `sort_by_key` (dynamic-offset uniform per (j,k) pass) → `findCellStart` → `forceB` (indirect reads) |
| C counting-sort grid | histogram + rank, exclusive scan, scatter into sorted SoA | `countC` (atomicAdd rank) → `scanC` (single-workgroup two-level scan) → `scatterC` → `forceC` (contiguous neighbours; a 3-cell row is one contiguous range) |

Grid cell = cutoff = 1 m; force body is shared so only the neighbour iteration differs. Each GPU
benchmark row checks GPU positions against the CPU reference after 3 steps (`indexing_valid`).

**GPU finding:** writing `.x` and `.y` of the same `vec2<u32>` element from different invocations
(cell start/end) raced on Metal and dropped neighbours (2 mm position error after 5 steps). Storing
start/end in a flat `u32` array fixed it (error ≤ 2 µm after 20 steps).

## Environment ("stream 2")

- Fire CA on a 0.5 m grid: ignition probability 1 - (1 - p)^nb per hazard step (0.25 s) with
  p = 0.03 (a classroom burns through in about a minute; p = 0.06 engulfed most of Scene B within
  60 s and was rejected as a modelling choice), burning lifetime 40 s, links through walls removed, deterministic hash RNG (identical on every backend).
- Smoke: explicit diffusion from burning cells with decay; desired speed × max(0.2, 1 - s).
- Cost grid: walls / closed exits / burning = impassable; danger radius 2 m adds cost; smoke adds cost.
- Flow field: Dijkstra on the CPU (default) or Bellman-Ford relaxation on the GPU (`relax` kernel,
  `computeFlowGPU`), both 8-neighbour without corner cutting; matched to 1e-6 relative on Scene B.
  Recomputed immediately on exit toggles and at most every 0.5 s after hazard changes.
- Closing every exit raises a "no route" warning; agents stop instead of producing NaNs.

## Rendering and VR

- Agents: one `InstancedMesh` draw (capsules) or, with LOD on, capsule / hexagonal prism / billboard
  tiers chosen per agent by camera distance (≤3 draws). Colour by speed or local density.
- Overlays: fire, smoke and 1 m density heat-map on the 0.5 m hazard texture; optional route field.
- Modes: overview (orbit), first person (pointer lock, WASD, collision with walls; the user is
  injected into the simulation as a static agent), immersive VR (`immersive-vr`, `local-floor`).
- VR controls: trigger on an exit toggles it, trigger on the floor teleports, trigger on the HUD
  presses buttons (run/pause, heat-map, fire, reset); grip toggles the heat-map; thumbstick snap turn.
- Frame statistics: mean, p95, p99 and dropped-frame fraction (frames > 1.5× the XR frame period).
- Difference from the plan's CUDA path: WebXR is driven from WebGL, so agent state is read back
  from the GPU asynchronously through double-buffered staging buffers (rendering shows the last
  completed step). The zero-copy equivalent is the native CUDA-OpenGL interop path.

## Running

```bash
npm install
npm run dev            # API on :8787 + Vite on :5173 (open http://localhost:5173)
npm test               # engine verification + API tests
npm run experiments    # Phase 9 validation + E1/E3/E6/E7/E8 on the CPU engine (~10 min)
npm start              # production: build, then serve app + API on :8787
```

VR on a Quest: serve over HTTPS or use `adb reverse tcp:5173 tcp:5173`, open the page in the Quest
browser and press **Enter VR**. Without a headset, the Immersive Web Emulator browser extension
provides a simulated `immersive-vr` device.

GPU experiments (WebGPU E1/E3, E4 workgroup sweep, O1 CPU/GPU agreement, O7 route latency, E5
render capture) run from the **Experiments** tab and save CSV + metadata through the API.
