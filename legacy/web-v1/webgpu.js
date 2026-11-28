const shader = `
struct Params { count: u32, dt: f32, speedLimit: f32, repulsion: f32 };
@group(0) @binding(0) var<storage, read_write> positions: array<vec2<f32>>;
@group(0) @binding(1) var<storage, read_write> velocities: array<vec2<f32>>;
@group(0) @binding(2) var<storage, read> goals: array<vec2<f32>>;
@group(0) @binding(3) var<uniform> params: Params;
@group(0) @binding(4) var<storage, read> alive: array<u32>;
@group(0) @binding(5) var<storage, read> costs: array<f32>;

@compute @workgroup_size(64)
fn main(@builtin(global_invocation_id) id: vec3<u32>) {
  let i = id.x;
  if (i >= params.count || alive[i] == 0u) { return; }
  var p = positions[i];
  var v = velocities[i];
  let walkCost = clamp(costs[i], 0.0, 1.0);
  var force = goals[i] * (1.9 * walkCost) - v * 1.35;
  for (var j: u32 = 0u; j < params.count; j++) {
    if (j == i) { continue; }
    let delta = p - positions[j];
    let d = max(length(delta), 0.05);
    if (d < 1.25) {
      let push = max(0.0, 0.46 - d) * params.repulsion + exp((0.42 - d) / 0.16) * 0.12;
      force += normalize(delta) * push;
    }
  }
  v += force * params.dt;
  let speed = length(v);
  if (speed > params.speedLimit) { v = normalize(v) * params.speedLimit; }
  positions[i] = p + v * params.dt * walkCost;
  velocities[i] = v;
}
`;

export class WebGPUComputeBackend {
  constructor() { this.device = null; this.ready = false; this.count = 0; this.timestampSupported = false; this.lastTimestamp = null; }
  dispose() { for (const buffer of [this.positions, this.velocities, this.goals, this.alive, this.costs, this.params, this.readback, this.timestampReadback, this.timestampMap]) buffer?.destroy?.(); this.timestampQuerySet?.destroy?.(); this.device = null; this.ready = false; this.count = 0; }
  async init(count) {
    if (!navigator.gpu) return false;
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) return false;
    this.timestampSupported = adapter.features.has('timestamp-query');
    this.device = await adapter.requestDevice({ requiredFeatures: this.timestampSupported ? ['timestamp-query'] : [] }); this.count = count;
    const usage = GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST | GPUBufferUsage.COPY_SRC;
    this.positions = this.device.createBuffer({ size: count * 8, usage });
    this.velocities = this.device.createBuffer({ size: count * 8, usage });
    this.goals = this.device.createBuffer({ size: count * 8, usage });
    this.alive = this.device.createBuffer({ size: count * 4, usage });
    this.costs = this.device.createBuffer({ size: count * 4, usage });
    this.params = this.device.createBuffer({ size: 16, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST });
    this.readback = this.device.createBuffer({ size: count * 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
    if (this.timestampSupported) { this.timestampQuerySet = this.device.createQuerySet({ type: 'timestamp', count: 2 }); this.timestampReadback = this.device.createBuffer({ size: 16, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC }); this.timestampMap = this.device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ }); }
    this.pipeline = this.device.createComputePipeline({ layout: 'auto', compute: { module: this.device.createShaderModule({ code: shader }), entryPoint: 'main' } });
    this.bindGroup = this.device.createBindGroup({ layout: this.pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: this.positions } }, { binding: 1, resource: { buffer: this.velocities } }, { binding: 2, resource: { buffer: this.goals } }, { binding: 3, resource: { buffer: this.params } }, { binding: 4, resource: { buffer: this.alive } }, { binding: 5, resource: { buffer: this.costs } }] });
    this.ready = true; return true;
  }
  async step(agents, goals, dt) {
    if (!this.ready || agents.length !== this.count) return false;
    const positions = new Float32Array(this.count * 2), velocities = new Float32Array(this.count * 2), goalData = new Float32Array(this.count * 2), aliveData = new Uint32Array(this.count), costData = new Float32Array(this.count);
    agents.forEach((a, i) => { positions[i * 2] = a.x; positions[i * 2 + 1] = a.y; velocities[i * 2] = a.vx; velocities[i * 2 + 1] = a.vy; goalData[i * 2] = goals[i]?.x || 0; goalData[i * 2 + 1] = goals[i]?.y || 0; aliveData[i] = a.alive ? 1 : 0; costData[i] = goals[i]?.cost ?? 1; });
    const paramBytes = new ArrayBuffer(16); new Uint32Array(paramBytes, 0, 1)[0] = this.count; new Float32Array(paramBytes, 4, 3).set([dt, 2.6, 16]);
    this.device.queue.writeBuffer(this.positions, 0, positions); this.device.queue.writeBuffer(this.velocities, 0, velocities); this.device.queue.writeBuffer(this.goals, 0, goalData); this.device.queue.writeBuffer(this.alive, 0, aliveData); this.device.queue.writeBuffer(this.costs, 0, costData); this.device.queue.writeBuffer(this.params, 0, paramBytes);
    const encoder = this.device.createCommandEncoder(); if (this.timestampSupported) encoder.writeTimestamp(this.timestampQuerySet, 0); const pass = encoder.beginComputePass(); pass.setPipeline(this.pipeline); pass.setBindGroup(0, this.bindGroup); pass.dispatchWorkgroups(Math.ceil(this.count / 64)); pass.end(); if (this.timestampSupported) { encoder.writeTimestamp(this.timestampQuerySet, 1); encoder.resolveQuerySet(this.timestampQuerySet, 0, 2, this.timestampReadback, 0); encoder.copyBufferToBuffer(this.timestampReadback, 0, this.timestampMap, 0, 16); } encoder.copyBufferToBuffer(this.positions, 0, this.readback, 0, this.count * 8); encoder.copyBufferToBuffer(this.velocities, 0, this.readback, this.count * 8, this.count * 8); this.device.queue.submit([encoder.finish()]); await this.readback.mapAsync(GPUMapMode.READ); const result = new Float32Array(this.readback.getMappedRange().slice(0)); this.readback.unmap(); if (this.timestampSupported) { await this.timestampMap.mapAsync(GPUMapMode.READ); this.lastTimestamp = new BigUint64Array(this.timestampMap.getMappedRange().slice(0)); this.timestampMap.unmap(); } agents.forEach((a, i) => { a.x = result[i * 2]; a.y = result[i * 2 + 1]; a.vx = result[this.count * 2 + i * 2]; a.vy = result[this.count * 2 + i * 2 + 1]; }); return true;
  }
}
