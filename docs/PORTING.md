# WebGPU/WebXR Implementation Boundary

The selected implementation route is browser-native WebGPU and WebXR. The CPU canvas implementation remains available as a deterministic fallback when a browser does not expose WebGPU or immersive WebXR.

## WebGPU compute

The simulation state is separated into agents, scene grids, fire state, cost field and flow field. `src/webgpu.js` owns the compute adapter and WGSL kernel. It currently dispatches a per-agent update with goal steering and local repulsion, then reads the updated positions back for the canvas and route/hazard logic.

The next optimization stages are:

1. Keep positions, velocities and goals in storage buffers.
2. Add a WebGPU uniform-grid hash and cell ranges.
3. Add counting-sort buffers using prefix sums.
4. Move wall SDF, hazard cost and flow direction into GPU textures.
5. Use timestamp queries for dispatch timing where supported.
6. Replace readback rendering with a WebGPU canvas renderer for scale.

The same scenes, seed policy, experiment names and acceptance criteria should be retained. Browser timings should be reported with the browser, adapter and feature set recorded.

## WebXR

`src/webxr.js` owns the immersive session entrypoint. The intended order is:

1. Request an `immersive-vr` session with `local-floor`.
2. Add controller input sources and select events.
3. Render the same building and agent buffers through a WebGL or WebGPU XR layer.
4. Add controller ray picking for exit markers.
5. Add teleportation and comfort settings.
6. Add the in-headset HUD and XR frame timing.

Desktop mode remains available as the fallback and debugging target.

## Research reporting

Record whether each run used WebGPU or CPU fallback. Do not mix WebGPU and CPU timings in one performance series without labelling the compute backend and browser adapter.
