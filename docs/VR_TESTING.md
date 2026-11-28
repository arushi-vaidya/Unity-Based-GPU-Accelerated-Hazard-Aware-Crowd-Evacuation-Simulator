# VR testing

## Native capability probe and lifecycle harness

The optional `native-openxr-probe` CMake preset builds `native/src/openxr_probe.cpp`. It checks that
the OpenXR loader can create an instance, whether the OpenGL graphics extension is advertised, and
whether a head-mounted-display system is available. A missing runtime is reported as a hardware/runtime
skip; it is not treated as a successful VR test.

```bash
cmake --preset native-openxr-probe
cmake --build native/build/openxr-probe --target evac_openxr_probe
native/build/openxr-probe/evac_openxr_probe
```

This probe does not create a session or swapchains and does not validate stereo rendering, actions,
teleportation, exit interaction, frame timing, or physical headset behavior.

`evac_openxr_lifecycle` is an additional core lifecycle harness. On a runtime advertising
`XR_MND_headless`, it creates an instance/system/session, local reference space, action set, select
and aim-pose actions, controller action spaces, polls session state, synchronizes actions, runs
wait/begin/end frame calls, and cleans up every resource. It intentionally submits no graphics layers
because headless mode has no OpenGL swapchain. A real desktop/VR build still needs a platform OpenGL
graphics binding and per-eye swapchains.

For supported Win32 or X11/GLX runtimes, `native/src/openxr_graphics.cpp` is the separate graphics
path. It creates the OpenGL-bound session, enumerates two views and swapchains, renders the current
CPU crowd into each eye, submits a projection layer, and connects controller actions to exit
selection/toggling, perimeter relocation, teleport, pause, and reset. It also renders three state
bars for alive, evacuated, and hazard-exposure telemetry. Build it with `cmake --preset native-openxr-gl`
on a supported host. The preset intentionally fails on macOS because this project has no selected
macOS OpenXR OpenGL binding.

```bash
cmake --build native/build/openxr-probe --target evac_openxr_lifecycle
native/build/openxr-probe/evac_openxr_lifecycle --frames 120
```

## Current status

The browser app can detect an immersive WebXR runtime and enter a session, but its XR renderer currently clears the XR framebuffer only. The Unity project has XR input-action assets but no OpenXR package or complete XR scene setup. Native OpenXR now has a probe, a headless lifecycle/action harness, and a source-complete supported-platform OpenGL stereo path; runtime execution, controller timing, and physical headset validation remain unverified.

## Required native test sequence

1. Start desktop mode without a headset.
2. Confirm scene rendering, agent rendering, exit indicators, hazard overlay, and HUD.
3. Confirm OpenXR loader and runtime discovery.
4. Confirm one-eye test pattern, then stereo projection layer.
5. Confirm controller action synchronization and ray intersection with exit markers.
6. Confirm teleportation and comfort settings.
7. Confirm exit toggling triggers route recomputation while the crowd continues.
8. Record frame-time percentiles and dropped-frame measurements at each tested population.

Do not claim physical headset validation unless the runtime, headset, controller input, and frame timings were actually exercised.
