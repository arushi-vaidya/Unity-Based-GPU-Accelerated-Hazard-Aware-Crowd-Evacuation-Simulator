# WebGPU/WebXR Route

Superseded by `docs/WEB_PLATFORM.md`, which documents the complete web implementation (shared
CPU/GPU social-force model, 12 WGSL kernels for neighbour-search variants A/B/C and the GPU flow
field, three.js instanced rendering, WebXR teleport / ray exit editing / HUD, experiments and the
user study). The first-generation browser prototype is kept in `legacy/web-v1/` for reference.

## Measurement rule (unchanged)

Every benchmark row records the backend (`web_cpu` or `webgpu`), the GPU adapter, browser user
agent, scene, agent count, density regime, workgroup size and a CPU/GPU state check
(`indexing_valid`). CPU results are never labelled as WebGPU, and WebGPU results are never labelled
as CUDA.
