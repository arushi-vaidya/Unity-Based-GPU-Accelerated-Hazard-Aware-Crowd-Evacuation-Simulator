# Native desktop graphics

`native/src/desktop_gl.cpp` is an optional OpenGL 4.5 desktop visualization for the CPU reference
simulation. It is deliberately separate from the browser and Unity applications and is disabled by
default so CPU-only builds remain portable.

## Dependencies

The target expects CMake packages exporting GLFW, GLAD, and GLM targets, plus an OpenGL development
library. Configure it on a graphics host with:

```bash
cmake -S . -B native/build/desktop-gl \
  -DEVAC_ENABLE_OPENGL=ON -DEVAC_ENABLE_CUDA=OFF -DEVAC_BUILD_TESTS=ON
cmake --build native/build/desktop-gl --target evac_desktop_gl
native/build/desktop-gl/evac_desktop_gl
```

For a bounded rendering capture on a configured display host:

```bash
native/build/desktop-gl/evac_desktop_gl --scene block --agents 400 \
  --variant counting_grid --lod half --frames 600 --frame-csv experiments/results/e5_render_half.csv
```

The CSV records wall-clock frame time, CPU simulation step time, live/evacuated counts, scene,
variant, and rendering LOD. It is only an E5 measurement when the OpenGL executable actually runs;
the source and command do not substitute for a missing graphics runtime.

The reproducible wrapper is `./scripts/run_render_capture.sh`; it captures both `full` and `half`
LOD CSVs and returns exit code 2 when the desktop target has not been built.

The renderer draws walls, exits, hazards, sampled flow cells, optional trails, and agents. Agents use
one instanced draw call and are updated through a host-copy fallback from the CPU simulation.
Controls are:

- `1` / `2` / `3`: select room, block, or hall and reset.
- `+` / `-`: add or remove 100 agents, clamped to 100–10,000.
- `V`: cycle brute, sorted-grid, and counting-grid neighbour search.
- `Space`: pause/resume; `R`: reset; `E`: toggle the first exit; `H`: toggle fire.
- `F`: show/hide sampled flow cells; `T`: show/hide trails; `L`: toggle half-density rendering.

The window title reports the current scene, variant, alive/evacuated agents, and latest CPU step
time.

When configured with both `EVAC_ENABLE_OPENGL=ON` and `EVAC_ENABLE_CUDA=ON`, `--backend cuda` uses
the persistent CUDA pipeline and registers the agent instance buffer with CUDA graphics interop.
Device/GL selection, registration, mapping, kernel update, synchronization, and unregister failures
are fatal and are not silently replaced by CPU simulation. `--backend cpu` is the explicit host-copy
fallback.

## Verification status

This target is implemented but not verified locally because the current host does not provide CMake
or a configured GLFW/GLAD/GLM/OpenGL development toolchain. CUDA/OpenGL buffer interop and OpenXR
remain separate, hardware/runtime-gated work; this renderer must not be presented as VR validation.
