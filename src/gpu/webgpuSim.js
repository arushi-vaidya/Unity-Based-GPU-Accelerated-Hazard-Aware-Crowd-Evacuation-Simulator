// WebGPU compute backend: the same social-force equations as src/sim/engine.js, run as WGSL
// compute kernels with persistent device buffers. Three neighbour-search variants:
//   A  brute force, shared-memory (workgroup) tiles            - O(N^2)
//   B  uniform grid: cell keys + bitonic sort_by_key + findCellStart
//   C  counting-sort grid: atomic histogram (rank) + exclusive scan + scatter (reordered data)
// plus optional GPU flow-field relaxation. Host keeps the fire CA (deterministic hash RNG shared
// with the CPU reference), events and metrics; agent state lives on the GPU and is read back
// asynchronously through double-buffered staging buffers for rendering.
//
// Agent layout: interleaved vec4f pairs per agent i:
//   agents[2i]   = (x, y, vx, vy)
//   agents[2i+1] = (radius, v0, status, exitTime)   status: 1 alive, 0 evacuated, 2 casualty

import { INF } from '../sim/fields.js';

const SENT = 0xffffffff;

const DECL = {
  P: 'var<uniform> P: Params',
  EX: 'var<uniform> EX: Exits',
  JK: 'var<uniform> JK: vec4u',
  WR: 'var<uniform> WR: WallRects',
  wl: 'var<storage, read> wl: array<u32>',
  agentsIn: 'var<storage, read> agentsIn: array<vec4f>',
  agentsOut: 'var<storage, read_write> agentsOut: array<vec4f>',
  sAgents: 'var<storage, read_write> sAgents: array<vec4f>',
  sAgentsR: 'var<storage, read> sAgentsR: array<vec4f>',
  nav: 'var<storage, read> nav: array<vec4f>',
  navRW: 'var<storage, read_write> navRW: array<vec4f>',
  haz: 'var<storage, read> haz: array<vec2f>',
  ctr: 'var<storage, read_write> ctr: array<atomic<u32>>',
  keys: 'var<storage, read_write> keys: array<u32>',
  idx: 'var<storage, read_write> idx: array<u32>',
  idxR: 'var<storage, read> idxR: array<u32>',
  cellSE: 'var<storage, read_write> cellSE: array<u32>', // [2c] start, [2c+1] end (scalar writes: no vec2 RMW race)
  cellSER: 'var<storage, read> cellSER: array<u32>',
  cnt: 'var<storage, read_write> cnt: array<atomic<u32>>',
  rank: 'var<storage, read_write> rank: array<u32>',
  starts: 'var<storage, read_write> starts: array<u32>',
  startsR: 'var<storage, read> startsR: array<u32>',
  cost: 'var<storage, read> cost: array<f32>',
  dIn: 'var<storage, read> dIn: array<f32>',
  dOut: 'var<storage, read_write> dOut: array<f32>',
  changed: 'var<storage, read_write> changed: array<atomic<u32>>',
};

const COMMON = /* wgsl */`
struct Params {
  n: u32, gw: u32, gh: u32, gn: u32, navW: u32, navH: u32, hazW: u32, hazH: u32,
  gcell: f32, navCell: f32, hazCell: f32, dt: f32,
  mass: f32, tau: f32, A: f32, B: f32,
  k: f32, kappa: f32, cutoff: f32, speedClamp: f32,
  smokeOn: f32, smokeFloor: f32, fireOn: f32, numExits: f32,
  userX: f32, userY: f32, userR: f32, userOn: f32,
  npow2: u32, p1: u32, p2: u32, p3: u32,
};
struct Exits { r: array<vec4f, 8> };
struct WallRects { r: array<vec4f, 1024> };
override WG: u32 = 128u;
const SENT: u32 = 0xffffffffu;
const INF: f32 = ${INF.toExponential()};
`;

const FN_FIELDS = /* wgsl */`
fn navAt(x: i32, y: i32) -> vec4f {
  let cx = clamp(x, 0, i32(P.navW) - 1); let cy = clamp(y, 0, i32(P.navH) - 1);
  return nav[u32(cy) * P.navW + u32(cx)];
}
fn sampleNav(p: vec2f) -> vec4f {
  let f = p / P.navCell - vec2f(0.5);
  let fl = floor(f); let t = f - fl; let i = vec2i(fl);
  let a = navAt(i.x, i.y); let b = navAt(i.x + 1, i.y); let c = navAt(i.x, i.y + 1); let d = navAt(i.x + 1, i.y + 1);
  return mix(mix(a, b, t.x), mix(c, d, t.x), t.y);
}
fn sdfAt(p: vec2f) -> f32 { return sampleNav(p).x; }
fn hazAt(p: vec2f) -> vec2f {
  let x = clamp(i32(floor(p.x / P.hazCell)), 0, i32(P.hazW) - 1);
  let y = clamp(i32(floor(p.y / P.hazCell)), 0, i32(P.hazH) - 1);
  return haz[u32(y) * P.hazW + u32(x)];
}
fn gridCell(p: vec2f) -> u32 {
  let x = clamp(i32(floor(p.x / P.gcell)), 0, i32(P.gw) - 1);
  let y = clamp(i32(floor(p.y / P.gcell)), 0, i32(P.gh) - 1);
  return u32(y) * P.gw + u32(x);
}
`;

const FN_FORCES = /* wgsl */`
fn pairF(si: vec4f, ri: f32, sj: vec4f, rj: f32) -> vec2f {
  let dd = si.xy - sj.xy; let d2 = dot(dd, dd);
  if (d2 >= P.cutoff * P.cutoff || d2 < 1e-12) { return vec2f(0.0); }
  let d = sqrt(d2); let n = dd / d; let over = ri + rj - d; let g = max(over, 0.0);
  var f = (P.A * exp(over / P.B) + P.k * g) * n;
  if (g > 0.0) { let t = vec2f(-n.y, n.x); let dvt = dot(sj.zw - si.zw, t); f += P.kappa * g * dvt * t; }
  return f;
}
fn selfF(s: vec4f, m: vec4f) -> vec2f {
  let nv = sampleNav(s.xy);
  var e = nv.yz; let el = length(e);
  if (el > 1e-6) { e = e / el; } else { e = vec2f(0.0); }
  var v0 = m.y;
  if (P.smokeOn > 0.5) { v0 = v0 * max(P.smokeFloor, 1.0 - hazAt(s.xy).y); }
  var f = P.mass * (v0 * e - s.zw) / P.tau;
  // wall force summed over the wall rectangles listed for this agent's grid cell (see engine.js)
  let c = gridCell(s.xy); let ws = wl[c]; let we = wl[c + 1u];
  for (var q = ws; q < we; q++) {
    let r = WR.r[wl[P.gn + 1u + q]];
    let cp = clamp(s.xy, r.xy, r.zw); var dd = s.xy - cp; var d = length(dd); var n = vec2f(0.0);
    if (d < 1e-9) {
      let l = s.x - r.x; let rr = r.z - s.x; let t = s.y - r.y; let b = r.w - s.y; let mn = min(min(l, rr), min(t, b));
      if (mn == l) { n = vec2f(-1.0, 0.0); } else if (mn == rr) { n = vec2f(1.0, 0.0); } else if (mn == t) { n = vec2f(0.0, -1.0); } else { n = vec2f(0.0, 1.0); }
      d = -mn;
    } else { if (d >= P.cutoff) { continue; } n = dd / d; }
    let over = m.x - d; let g = max(over, 0.0);
    f += (P.A * exp(over / P.B) + P.k * g) * n;
    if (g > 0.0) { let t2 = vec2f(-n.y, n.x); f -= P.kappa * g * dot(s.zw, t2) * t2; }
  }
  if (P.userOn > 0.5) {
    let u = vec4f(P.userX, P.userY, 0.0, 0.0);
    f += pairF(s, m.x, u, P.userR);
  }
  return f;
}
fn simTime() -> f32 { return f32(atomicLoad(&ctr[15])) * P.dt; } // integer step counter: no float32 drift
fn integrateWrite(i: u32, s: vec4f, m: vec4f, F: vec2f) {
  var v = s.zw + P.dt * F / P.mass;
  let vmax = P.speedClamp * m.y; let sp = length(v);
  if (sp > vmax) { v = v * (vmax / sp); }
  var x = s.xy + P.dt * v;
  let sNew = sdfAt(x);
  if (sNew < 0.02 && sNew < sdfAt(s.xy)) { x = s.xy; v = v * 0.1; } // same rule as engine.js
  var mo = m;
  let ne = u32(P.numExits);
  for (var e = 0u; e < ne; e++) {
    let r = EX.r[e];
    if (x.x >= r.x && x.x <= r.z && x.y >= r.y && x.y <= r.w) {
      mo.z = 0.0; mo.w = simTime();
      atomicAdd(&ctr[0], 1u); atomicAdd(&ctr[2u + e], 1u);
      break;
    }
  }
  if (mo.z == 1.0 && P.fireOn > 0.5) {
    if (hazAt(x).x == 1.0) { mo.z = 2.0; atomicAdd(&ctr[1], 1u); }
  }
  agentsOut[2u * i] = vec4f(x, v);
  agentsOut[2u * i + 1u] = mo;
}
`;

const KERNELS = {
  // ---- variant A: tiled brute force
  forceA: {
    bind: ['P', 'EX', 'agentsIn', 'agentsOut', 'nav', 'haz', 'ctr', 'WR', 'wl'],
    code: `${FN_FIELDS}${FN_FORCES}
var<workgroup> tile: array<vec4f, 1024>;
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u, @builtin(local_invocation_id) lid: vec3u) {
  let i = gid.x; let valid = i < P.n;
  var s = vec4f(0.0); var m = vec4f(0.0);
  if (valid) { s = agentsIn[2u * i]; m = agentsIn[2u * i + 1u]; }
  let live = valid && m.z == 1.0;
  var F = vec2f(0.0);
  if (live) { F = selfF(s, m); }
  let tiles = (P.n + WG - 1u) / WG;
  for (var t = 0u; t < tiles; t++) {
    let j = t * WG + lid.x;
    if (j < P.n) { tile[2u * lid.x] = agentsIn[2u * j]; tile[2u * lid.x + 1u] = agentsIn[2u * j + 1u]; }
    else { tile[2u * lid.x + 1u] = vec4f(0.0); }
    workgroupBarrier();
    if (live) {
      for (var q = 0u; q < WG; q++) {
        let mj = tile[2u * q + 1u];
        if (t * WG + q != i && mj.z == 1.0) { F += pairF(s, m.x, tile[2u * q], mj.x); }
      }
    }
    workgroupBarrier();
  }
  if (valid) {
    if (live) { integrateWrite(i, s, m, F); } else { agentsOut[2u * i] = s; agentsOut[2u * i + 1u] = m; }
  }
}` },

  // ---- variant B: uniform grid + bitonic sort by cell key
  cellKeysB: {
    bind: ['P', 'agentsIn', 'keys', 'idx'],
    code: `${FN_FIELDS.replace(/fn navAt[\s\S]*?fn gridCell/, 'fn gridCell')}
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let k = gid.x; if (k >= P.npow2) { return; }
  idx[k] = k;
  if (k < P.n && agentsIn[2u * k + 1u].z == 1.0) { keys[k] = gridCell(agentsIn[2u * k].xy); } else { keys[k] = SENT; }
}` },
  bitonic: {
    bind: ['P', 'JK', 'keys', 'idx'],
    dynamic: ['JK'],
    code: `
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let i = gid.x; if (i >= P.npow2) { return; }
  let j = JK.x; let k = JK.y; let l = i ^ j;
  if (l > i) {
    let a = keys[i]; let b = keys[l];
    let asc = (i & k) == 0u;
    if ((asc && a > b) || (!asc && a < b)) {
      keys[i] = b; keys[l] = a;
      let t = idx[i]; idx[i] = idx[l]; idx[l] = t;
    }
  }
}` },
  clearCells: {
    bind: ['P', 'cellSE', 'cnt'],
    code: `
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let c = gid.x; if (c >= P.gn) { return; }
  cellSE[2u * c] = 0u; cellSE[2u * c + 1u] = 0u; atomicStore(&cnt[c], 0u);
}` },
  findCellStart: {
    bind: ['P', 'keys', 'cellSE'],
    code: `
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let k = gid.x; if (k >= P.n) { return; }
  let c = keys[k]; if (c == SENT) { return; }
  if (k == 0u || keys[k - 1u] != c) { cellSE[2u * c] = k; }
  if (k == P.n - 1u || keys[k + 1u] != c) { cellSE[2u * c + 1u] = k + 1u; }
}` },
  forceB: {
    bind: ['P', 'EX', 'agentsIn', 'agentsOut', 'nav', 'haz', 'ctr', 'idxR', 'cellSER', 'WR', 'wl'],
    code: `${FN_FIELDS}${FN_FORCES}
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let i = gid.x; if (i >= P.n) { return; }
  let s = agentsIn[2u * i]; let m = agentsIn[2u * i + 1u];
  if (m.z != 1.0) { agentsOut[2u * i] = s; agentsOut[2u * i + 1u] = m; return; }
  var F = selfF(s, m);
  let cx = clamp(i32(floor(s.x / P.gcell)), 0, i32(P.gw) - 1); let cy = clamp(i32(floor(s.y / P.gcell)), 0, i32(P.gh) - 1);
  for (var yy = max(cy - 1, 0); yy <= min(cy + 1, i32(P.gh) - 1); yy++) {
    for (var xx = max(cx - 1, 0); xx <= min(cx + 1, i32(P.gw) - 1); xx++) {
      let cc = u32(yy) * P.gw + u32(xx);
      for (var q = cellSER[2u * cc]; q < cellSER[2u * cc + 1u]; q++) {
        let j = idxR[q];
        if (j != i) { F += pairF(s, m.x, agentsIn[2u * j], agentsIn[2u * j + 1u].x); }
      }
    }
  }
  integrateWrite(i, s, m, F);
}` },

  // ---- variant C: counting sort (histogram + scan + scatter), neighbours contiguous
  countC: {
    bind: ['P', 'agentsIn', 'keys', 'cnt', 'rank'],
    code: `${FN_FIELDS.replace(/fn navAt[\s\S]*?fn gridCell/, 'fn gridCell')}
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let i = gid.x; if (i >= P.n) { return; }
  if (agentsIn[2u * i + 1u].z == 1.0) {
    let c = gridCell(agentsIn[2u * i].xy); keys[i] = c; rank[i] = atomicAdd(&cnt[c], 1u);
  } else { keys[i] = SENT; }
}` },
  scanC: {
    bind: ['P', 'cnt', 'starts'],
    code: `
var<workgroup> part: array<u32, 256>;
@compute @workgroup_size(256) fn main(@builtin(local_invocation_id) lid: vec3u) {
  let t = lid.x; let chunk = (P.gn + 255u) / 256u; let b = t * chunk; let e = min(b + chunk, P.gn);
  var sum = 0u;
  for (var c = b; c < e; c++) { sum += atomicLoad(&cnt[c]); }
  part[t] = sum; workgroupBarrier();
  // Hillis-Steele inclusive scan over the 256 partial sums
  for (var off = 1u; off < 256u; off = off * 2u) {
    var v = 0u; if (t >= off) { v = part[t - off]; }
    workgroupBarrier(); part[t] = part[t] + v; workgroupBarrier();
  }
  var run = 0u; if (t > 0u) { run = part[t - 1u]; }
  for (var c = b; c < e; c++) { starts[c] = run; run += atomicLoad(&cnt[c]); }
  if (t == 255u) { starts[P.gn] = part[255]; }
}` },
  scatterC: {
    bind: ['P', 'agentsIn', 'agentsOut', 'keys', 'rank', 'startsR', 'sAgents', 'idx'],
    code: `
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let i = gid.x; if (i >= P.n) { return; }
  let c = keys[i];
  if (c == SENT) { agentsOut[2u * i] = agentsIn[2u * i]; agentsOut[2u * i + 1u] = agentsIn[2u * i + 1u]; return; }
  let dst = startsR[c] + rank[i];
  sAgents[2u * dst] = agentsIn[2u * i]; sAgents[2u * dst + 1u] = agentsIn[2u * i + 1u]; idx[dst] = i;
}` },
  forceC: {
    bind: ['P', 'EX', 'sAgentsR', 'agentsOut', 'nav', 'haz', 'ctr', 'idxR', 'startsR', 'WR', 'wl'],
    code: `${FN_FIELDS}${FN_FORCES}
@compute @workgroup_size(WG) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let k = gid.x; if (k >= startsR[P.gn]) { return; }
  let s = sAgentsR[2u * k]; let m = sAgentsR[2u * k + 1u];
  var F = selfF(s, m);
  let cx = clamp(i32(floor(s.x / P.gcell)), 0, i32(P.gw) - 1); let cy = clamp(i32(floor(s.y / P.gcell)), 0, i32(P.gh) - 1);
  for (var yy = max(cy - 1, 0); yy <= min(cy + 1, i32(P.gh) - 1); yy++) {
    let row = u32(yy) * P.gw;
    let b = startsR[row + u32(max(cx - 1, 0))]; let e = startsR[row + u32(min(cx + 1, i32(P.gw) - 1)) + 1u];
    for (var q = b; q < e; q++) {   // the 3 cells of a row are contiguous after the counting sort
      if (q != k) { let o = sAgentsR[2u * q + 1u]; F += pairF(s, m.x, sAgentsR[2u * q], o.x); }
    }
  }
  integrateWrite(idxR[k], s, m, F);
}` },

  tick: {
    bind: ['P', 'ctr'],
    code: `
@compute @workgroup_size(1) fn main() {
  atomicAdd(&ctr[15], 1u);
}` },

  // ---- GPU flow field: Bellman-Ford relaxation (ping-pong) + direction field
  relax: {
    bind: ['P', 'cost', 'dIn', 'dOut', 'changed'],
    code: `
fn costAt(x: i32, y: i32) -> f32 { return cost[u32(y) * P.navW + u32(x)]; }
@compute @workgroup_size(16, 16) fn main(@builtin(global_invocation_id) gid: vec3u) {
  let x = i32(gid.x); let y = i32(gid.y);
  if (x >= i32(P.navW) || y >= i32(P.navH)) { return; }
  let id = u32(y) * P.navW + u32(x);
  var best = dIn[id];
  let c0 = cost[id];
  if (c0 < INF) {
    for (var dy = -1; dy <= 1; dy++) {
      for (var dx = -1; dx <= 1; dx++) {
        if (dx == 0 && dy == 0) { continue; }
        let nx = x + dx; let ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= i32(P.navW) || ny >= i32(P.navH)) { continue; }
        let cn = costAt(nx, ny); if (cn >= INF) { continue; }
        if (dx != 0 && dy != 0 && (costAt(nx, y) >= INF || costAt(x, ny) >= INF)) { continue; }
        let dn = dIn[u32(ny) * P.navW + u32(nx)]; if (dn >= INF) { continue; }
        var step = 1.0; if (dx != 0 && dy != 0) { step = 1.41421356; }
        best = min(best, dn + step * P.navCell * 0.5 * (c0 + cn));
      }
    }
  }
  if (best < dIn[id]) { atomicStore(&changed[0], 1u); }
  dOut[id] = best;
}` },
};

function buildWGSL(name) {
  const k = KERNELS[name];
  const decls = k.bind.map((b, i) => `@group(0) @binding(${i}) ${DECL[b]};`).join('\n');
  return `${COMMON}\n${decls}\n${k.code}`;
}

function usageOf(b) {
  if (b === 'P' || b === 'EX' || b === 'JK' || b === 'WR') return 'uniform';
  return DECL[b].includes('read_write') ? 'storage' : 'read-only-storage';
}

const nextPow2 = n => { let p = 1; while (p < n) p <<= 1; return p; };

export class WebGpuSim {
  static async isAvailable() {
    if (typeof navigator === 'undefined' || !navigator.gpu) return false;
    try { return !!(await navigator.gpu.requestAdapter()); } catch { return false; }
  }

  /** @param {import('../sim/engine.js').Simulation} sim host simulation (scene, fields, hazard, agents) */
  /** Shared device so repeated benchmark configurations do not recreate it. */
  static async getDevice() {
    if (WebGpuSim.shared && !WebGpuSim.shared.lost) return WebGpuSim.shared;
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) throw new Error('No WebGPU adapter');
    const features = adapter.features.has('timestamp-query') ? ['timestamp-query'] : [];
    const device = await adapter.requestDevice({
      requiredFeatures: features,
      requiredLimits: {
        maxStorageBuffersPerShaderStage: Math.min(10, adapter.limits.maxStorageBuffersPerShaderStage),
        maxStorageBufferBindingSize: adapter.limits.maxStorageBufferBindingSize,
        maxBufferSize: adapter.limits.maxBufferSize,
        maxComputeWorkgroupSizeX: Math.min(1024, adapter.limits.maxComputeWorkgroupSizeX),
        maxComputeInvocationsPerWorkgroup: Math.min(1024, adapter.limits.maxComputeInvocationsPerWorkgroup),
      },
    });
    const info = adapter.info || (adapter.requestAdapterInfo ? await adapter.requestAdapterInfo() : {});
    const shared = { device, info, timestamps: features.length > 0, lost: false };
    device.lost.then(() => { shared.lost = true; });
    WebGpuSim.shared = shared;
    return shared;
  }

  static async create(sim, { workgroupSize = 128 } = {}) {
    const { device, info, timestamps } = await WebGpuSim.getDevice();
    const g = new WebGpuSim(sim, device, workgroupSize, info, timestamps);
    await g.init();
    return g;
  }

  static async createStandalone(sim, { workgroupSize = 128 } = {}) {
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) throw new Error('No WebGPU adapter');
    const features = adapter.features.has('timestamp-query') ? ['timestamp-query'] : [];
    const device = await adapter.requestDevice({
      requiredFeatures: features,
      requiredLimits: {
        maxStorageBuffersPerShaderStage: Math.min(10, adapter.limits.maxStorageBuffersPerShaderStage),
        maxStorageBufferBindingSize: adapter.limits.maxStorageBufferBindingSize,
        maxBufferSize: adapter.limits.maxBufferSize,
        maxComputeWorkgroupSizeX: Math.min(1024, adapter.limits.maxComputeWorkgroupSizeX),
        maxComputeInvocationsPerWorkgroup: Math.min(1024, adapter.limits.maxComputeInvocationsPerWorkgroup),
      },
    });
    const info = adapter.info || (adapter.requestAdapterInfo ? await adapter.requestAdapterInfo() : {});
    const g = new WebGpuSim(sim, device, workgroupSize, info, features.length > 0);
    await g.init();
    return g;
  }

  constructor(sim, device, wg, info, timestamps) {
    this.sim = sim; this.device = device; this.wg = wg; this.timestamps = timestamps;
    this.adapterInfo = { vendor: info?.vendor || '', architecture: info?.architecture || '', description: info?.description || '', device: info?.device || '' };
    this.parity = 0; this.pendingRead = [false, false]; this.lost = false;
    this.navDirty = true; this.hazDirty = true; this.exitsDirty = true; this.timeDirty = true;
    device.lost.then(i => { this.lost = true; this.lostReason = i.message; });
    this.unsub = sim.on(type => {
      if (type === 'routes') { this.navDirty = true; this.exitsDirty = true; }
      if (type === 'exit') { this.exitsDirty = true; this.hazDirty = true; }
      if (type === 'reset') this.needsRebuild = true;
    });
  }

  async init() {
    const { device, sim } = this;
    this.n = sim.n; this.npow2 = nextPow2(Math.max(2, sim.n));
    const S = GPUBufferUsage.STORAGE, C = GPUBufferUsage.COPY_DST, R = GPUBufferUsage.COPY_SRC;
    const mk = (size, usage = S | C | R) => device.createBuffer({ size: Math.max(16, Math.ceil(size / 16) * 16), usage });
    const n = sim.n, nav = sim.nav, hz = sim.hazard;
    this.gn = sim.gn;
    this.buf = {
      P: mk(128, GPUBufferUsage.UNIFORM | C),
      WR: mk(1024 * 16, GPUBufferUsage.UNIFORM | C),
      wl: mk((sim.gn + 1 + sim.wallIdx.length) * 4 * 1.5),
      EX: mk(128, GPUBufferUsage.UNIFORM | C),
      agents: [mk(n * 32), mk(n * 32)],
      sAgents: mk(n * 32),
      nav: mk(nav.n * 16), haz: mk(hz.n * 8),
      ctr: mk(64),
      keys: mk(this.npow2 * 4), idx: mk(this.npow2 * 4),
      cellSE: mk(this.gn * 8), cnt: mk(this.gn * 4), rank: mk(n * 4), starts: mk((this.gn + 1) * 4),
      cost: mk(nav.n * 4), dist: [mk(nav.n * 4), mk(nav.n * 4)], changed: mk(16),
    };
    // bitonic (j, k) pairs in one uniform buffer, addressed with dynamic offsets
    this.jk = [];
    for (let k = 2; k <= this.npow2; k <<= 1) for (let j = k >> 1; j > 0; j >>= 1) this.jk.push([j, k]);
    this.buf.JK = mk(this.jk.length * 256, GPUBufferUsage.UNIFORM | C);
    const jkData = new Uint32Array(this.jk.length * 64);
    this.jk.forEach(([j, k], q) => { jkData[q * 64] = j; jkData[q * 64 + 1] = k; });
    device.queue.writeBuffer(this.buf.JK, 0, jkData);

    this.pipelines = {}; this.layouts = {};
    for (const name of Object.keys(KERNELS)) {
      const k = KERNELS[name];
      const layout = device.createBindGroupLayout({
        entries: k.bind.map((b, i) => ({ binding: i, visibility: GPUShaderStage.COMPUTE, buffer: { type: usageOf(b), hasDynamicOffset: (k.dynamic || []).includes(b) } })),
      });
      const module = device.createShaderModule({ code: buildWGSL(name), label: name });
      const info = await module.getCompilationInfo?.();
      const errs = info?.messages?.filter(m => m.type === 'error') || [];
      if (errs.length) throw new Error(`WGSL ${name}: ${errs.map(e => `${e.lineNum}:${e.linePos} ${e.message}`).join('; ')}`);
      const usesWG = buildWGSL(name).includes('@workgroup_size(WG)');
      this.pipelines[name] = await device.createComputePipelineAsync({
        label: name, layout: device.createPipelineLayout({ bindGroupLayouts: [layout] }),
        compute: { module, entryPoint: 'main', constants: usesWG ? { WG: this.wg } : {} },
      });
      this.layouts[name] = layout;
    }
    this.bindGroups = {};
    for (const name of Object.keys(KERNELS)) this.bindGroups[name] = [0, 1].map(par => this.makeBindGroup(name, par));

    // staging for async readback: agents + counters, double-buffered
    const MR = GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST;
    this.staging = [0, 1].map(() => ({ agents: device.createBuffer({ size: Math.max(16, n * 32), usage: MR }), ctr: device.createBuffer({ size: 64, usage: MR }) }));
    if (this.timestamps) {
      this.qset = device.createQuerySet({ type: 'timestamp', count: 16 });
      this.qbuf = device.createBuffer({ size: 128, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
      this.qread = device.createBuffer({ size: 128, usage: MR });
    }
    this.uploadAgents();
    this.writeParams();
    this.uploadNav(); this.uploadHaz(); this.uploadExits(); this.uploadCounters(); this.uploadWalls();
  }

  makeBindGroup(name, par) {
    const b = this.buf, dynamic = KERNELS[name].dynamic || [];
    const res = {
      P: b.P, EX: b.EX, JK: b.JK, WR: b.WR, wl: b.wl, agentsIn: b.agents[par], agentsOut: b.agents[1 - par], sAgents: b.sAgents, sAgentsR: b.sAgents,
      nav: b.nav, navRW: b.nav, haz: b.haz, ctr: b.ctr, keys: b.keys, idx: b.idx, idxR: b.idx, cellSE: b.cellSE, cellSER: b.cellSE,
      cnt: b.cnt, rank: b.rank, starts: b.starts, startsR: b.starts, cost: b.cost, dIn: b.dist[par], dOut: b.dist[1 - par], changed: b.changed,
    };
    return this.device.createBindGroup({
      layout: this.layouts[name],
      entries: KERNELS[name].bind.map((key, i) => ({ binding: i, resource: dynamic.includes(key) ? { buffer: res[key], size: 16 } : { buffer: res[key] } })),
    });
  }

  uploadAgents() {
    const s = this.sim, n = s.n, data = new Float32Array(n * 8);
    for (let i = 0; i < n; i++) {
      data.set([s.px[i], s.py[i], s.vx[i], s.vy[i], s.rad[i], s.v0[i], s.alive[i] ? 1 : s.casualty[i] ? 2 : 0, s.exitTime[i]], i * 8);
    }
    this.device.queue.writeBuffer(this.buf.agents[this.parity], 0, data);
  }
  writeParams() {
    const s = this.sim, p = s.p, nav = s.nav, hz = s.hazard, u = s.user;
    const ab = new ArrayBuffer(128), U = new Uint32Array(ab), F = new Float32Array(ab);
    U.set([s.n, s.gw, s.gh, s.gn, nav.w, nav.h, hz.w, hz.h], 0);
    F.set([s.gcell, nav.cell, hz.cell, p.dt, p.mass, p.tau, p.A, p.B, p.k, p.kappa, p.cutoff, p.speedClampFactor,
      s.opts.smoke ? 1 : 0, p.smokeSpeedFloor, s.fireOn ? 1 : 0, s.scene.exits.length,
      u ? u.x : 0, u ? u.y : 0, u ? u.r : 0, u ? 1 : 0], 8);
    U.set([this.npow2, 0, 0, 0], 28);
    this.device.queue.writeBuffer(this.buf.P, 0, ab);
  }
  uploadNav() {
    const nav = this.sim.nav, d = new Float32Array(nav.n * 4);
    for (let i = 0; i < nav.n; i++) { d[i * 4] = nav.sdf[i]; d[i * 4 + 1] = nav.dirX[i]; d[i * 4 + 2] = nav.dirY[i]; }
    this.device.queue.writeBuffer(this.buf.nav, 0, d); this.navDirty = false;
  }
  uploadWalls() {
    const s = this.sim, R = s.wallRects.length / 4;
    if (R > 1024) throw new Error(`scene has ${R} wall rectangles; the GPU path supports 1024`);
    const need = (s.gn + 1 + s.wallIdx.length) * 4;
    if (need > this.buf.wl.size) { this.buf.wl.destroy(); this.buf.wl = this.device.createBuffer({ size: Math.ceil(need * 1.5 / 16) * 16, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST }); for (const name of Object.keys(KERNELS)) this.bindGroups[name] = [0, 1].map(par => this.makeBindGroup(name, par)); }
    const list = new Uint32Array(s.gn + 1 + s.wallIdx.length); list.set(s.wallStart); list.set(s.wallIdx, s.gn + 1);
    this.device.queue.writeBuffer(this.buf.WR, 0, s.wallRects);
    this.device.queue.writeBuffer(this.buf.wl, 0, list);
    this.wallsVersion = s.wallsVersion;
  }
  uploadHaz() {
    const hz = this.sim.hazard, d = new Float32Array(hz.n * 2);
    for (let i = 0; i < hz.n; i++) { d[i * 2] = hz.state[i]; d[i * 2 + 1] = hz.smoke[i]; }
    this.device.queue.writeBuffer(this.buf.haz, 0, d); this.hazDirty = false;
  }
  uploadExits() {
    const s = this.sim, d = new Float32Array(32);
    s.scene.exits.forEach((e, i) => { const r = s.exitOpen[i] ? e.sink : { x0: 1, y0: 1, x1: 0, y1: 0 }; d.set([r.x0, r.y0, r.x1, r.y1], i * 4); });
    this.device.queue.writeBuffer(this.buf.EX, 0, d); this.exitsDirty = false;
  }
  uploadCounters() {
    const s = this.sim, ab = new ArrayBuffer(64), U = new Uint32Array(ab), F = new Float32Array(ab);
    U[0] = s.evacuated; U[1] = s.casualties; s.exitCounts.forEach((c, i) => { U[2 + i] = c; }); U[15] = Math.round(s.time / s.p.dt); void F;
    this.device.queue.writeBuffer(this.buf.ctr, 0, ab);
  }

  groups(n) { return Math.ceil(n / this.wg); }

  /** Encode one full simulation step (neighbour build + fused force/integrate + clock tick). */
  encodeStep(pass) {
    const v = this.sim.opts.variant, par = this.parity, bg = this.bindGroups, pl = this.pipelines, n = this.n;
    const run = (name, x, y = 1, offsets) => { pass.setPipeline(pl[name]); if (offsets) pass.setBindGroup(0, bg[name][par], offsets); else pass.setBindGroup(0, bg[name][par]); pass.dispatchWorkgroups(x, y); };
    if (v === 'brute') run('forceA', this.groups(n));
    else if (v === 'sorted') {
      run('cellKeysB', this.groups(this.npow2));
      for (let q = 0; q < this.jk.length; q++) run('bitonic', this.groups(this.npow2), 1, [q * 256]);
      run('clearCells', this.groups(this.gn));
      run('findCellStart', this.groups(n));
      run('forceB', this.groups(n));
    } else {
      run('clearCells', this.groups(this.gn));
      run('countC', this.groups(n));
      run('scanC', 1);
      run('scatterC', this.groups(n));
      run('forceC', this.groups(n));
    }
    run('tick', 1);
    this.parity = 1 - par;
  }

  syncHostToDevice() {
    if (this.navDirty) this.uploadNav();
    if (this.hazDirty) this.uploadHaz();
    if (this.exitsDirty) this.uploadExits();
    if (this.wallsVersion !== this.sim.wallsVersion) this.uploadWalls();
    this.writeParams();
  }

  /** Advance `steps` fixed steps on the GPU. Environment updates run on the host first. */
  run(steps) {
    if (steps <= 0) return;
    const env = this.sim.envUpdate(steps * this.sim.p.dt);
    if (env.hazardChanged) this.hazDirty = true;
    this.syncHostToDevice();
    const enc = this.device.createCommandEncoder();
    const pass = enc.beginComputePass();
    for (let s = 0; s < steps; s++) this.encodeStep(pass);
    pass.end();
    this.device.queue.submit([enc.finish()]);
    this.sim.time += steps * this.sim.p.dt; this.sim.steps += steps;
  }

  /** Frame entry point: accumulator + GPU steps + async readback into the host arrays. */
  frame(frameSeconds) {
    const s = this.sim, p = s.p;
    s.accumulator += Math.min(frameSeconds, 0.1);
    let steps = Math.floor(s.accumulator / p.dt);
    const cap = p.maxStepsPerFrame * 4; // GPU steps are cheap; allow more per frame
    s.capHit = steps > cap; if (steps > cap) steps = cap;
    s.accumulator = s.capHit ? 0 : s.accumulator - steps * p.dt;
    this.run(steps);
    this.readback();
    return steps;
  }

  readback() {
    const slot = this.pendingRead[0] ? (this.pendingRead[1] ? -1 : 1) : 0;
    if (slot < 0) return; // both staging buffers busy: render the last completed state
    const st = this.staging[slot], src = this.buf.agents[this.parity];
    const enc = this.device.createCommandEncoder();
    enc.copyBufferToBuffer(src, 0, st.agents, 0, this.n * 32);
    enc.copyBufferToBuffer(this.buf.ctr, 0, st.ctr, 0, 64);
    this.device.queue.submit([enc.finish()]);
    this.pendingRead[slot] = true;
    const stamp = ++this.readSeq;
    Promise.all([st.agents.mapAsync(GPUMapMode.READ), st.ctr.mapAsync(GPUMapMode.READ)]).then(() => {
      if (stamp >= (this.appliedSeq || 0)) { this.applyReadback(new Float32Array(st.agents.getMappedRange()), st.ctr.getMappedRange()); this.appliedSeq = stamp; }
      st.agents.unmap(); st.ctr.unmap(); this.pendingRead[slot] = false;
    }).catch(() => { this.pendingRead[slot] = false; });
  }
  readSeq = 0;

  applyReadback(a, ctrBuf) {
    const s = this.sim, n = this.n, U = new Uint32Array(ctrBuf);
    let alive = 0;
    for (let i = 0; i < n; i++) {
      const o = i * 8;
      s.px[i] = a[o]; s.py[i] = a[o + 1]; s.vx[i] = a[o + 2]; s.vy[i] = a[o + 3];
      const st = a[o + 6]; s.alive[i] = st === 1 ? 1 : 0; s.casualty[i] = st === 2 ? 1 : 0; s.exitTime[i] = a[o + 7];
      if (st === 1) alive++;
    }
    s.aliveCount = alive; s.evacuated = U[0]; s.casualties = U[1];
    s.exitCounts = s.scene.exits.map((_, e) => U[2 + e]);
    if (s.evacuationTime === null && alive === 0) { s.evacuationTime = Math.max(0, ...Array.from(s.exitTime)); s.emit('done', { time: s.evacuationTime }); }
  }

  /** Wait for all queued work and the latest readback; returns host-visible state. */
  async flush() {
    await this.device.queue.onSubmittedWorkDone();
    const st = this.staging[0];
    while (this.pendingRead[0] || this.pendingRead[1]) await new Promise(r => setTimeout(r, 1));
    const enc = this.device.createCommandEncoder();
    enc.copyBufferToBuffer(this.buf.agents[this.parity], 0, st.agents, 0, this.n * 32);
    enc.copyBufferToBuffer(this.buf.ctr, 0, st.ctr, 0, 64);
    this.device.queue.submit([enc.finish()]);
    await Promise.all([st.agents.mapAsync(GPUMapMode.READ), st.ctr.mapAsync(GPUMapMode.READ)]);
    this.applyReadback(new Float32Array(st.agents.getMappedRange()), st.ctr.getMappedRange());
    st.agents.unmap(); st.ctr.unmap();
  }

  /** Headless run on the GPU until everyone is out (batches of `batch` steps). */
  async runToCompletion(maxTime = 600, batch = 200) {
    while (this.sim.time < maxTime) {
      this.run(batch);
      await this.flush();
      if (this.sim.aliveCount === 0) break;
    }
    return this.sim.evacuationTime ?? this.sim.time;
  }

  /**
   * Time `steps` GPU steps after `warmup` steps. Wall-clock per step from queue completion,
   * plus a per-stage breakdown from timestamp queries when the adapter supports them.
   */
  async benchmark({ warmup = 50, steps = 300, chunk = 50 } = {}) {
    const savedTime = this.sim.time;
    for (let w = 0; w < warmup; w += chunk) { this.encodeBatch(Math.min(chunk, warmup - w)); }
    await this.device.queue.onSubmittedWorkDone();
    const t0 = performance.now();
    for (let s = 0; s < steps; s += chunk) this.encodeBatch(Math.min(chunk, steps - s));
    await this.device.queue.onSubmittedWorkDone();
    const ms = (performance.now() - t0) / steps;
    const stages = this.timestamps ? await this.stageTimes() : null;
    this.sim.time = savedTime;
    return { stepMs: ms, stages };
  }
  encodeBatch(k) {
    this.writeParams();
    const enc = this.device.createCommandEncoder(), pass = enc.beginComputePass();
    for (let i = 0; i < k; i++) this.encodeStep(pass);
    pass.end(); this.device.queue.submit([enc.finish()]);
  }
  /** One step with each stage in its own timestamped pass: neighbour build vs force+integrate. */
  async stageTimes() {
    const v = this.sim.opts.variant, par = this.parity, bg = this.bindGroups, pl = this.pipelines, n = this.n;
    const enc = this.device.createCommandEncoder();
    const stage = (q, fn) => { const pass = enc.beginComputePass({ timestampWrites: { querySet: this.qset, beginningOfPassWriteIndex: q, endOfPassWriteIndex: q + 1 } }); fn(pass); pass.end(); };
    const run = (pass, name, x, offsets) => { pass.setPipeline(pl[name]); if (offsets) pass.setBindGroup(0, bg[name][par], offsets); else pass.setBindGroup(0, bg[name][par]); pass.dispatchWorkgroups(x); };
    stage(0, pass => {
      if (v === 'sorted') { run(pass, 'cellKeysB', this.groups(this.npow2)); for (let q = 0; q < this.jk.length; q++) run(pass, 'bitonic', this.groups(this.npow2), [q * 256]); run(pass, 'clearCells', this.groups(this.gn)); run(pass, 'findCellStart', this.groups(n)); }
      else if (v === 'counting') { run(pass, 'clearCells', this.groups(this.gn)); run(pass, 'countC', this.groups(n)); run(pass, 'scanC', 1); run(pass, 'scatterC', this.groups(n)); }
    });
    stage(2, pass => { run(pass, v === 'brute' ? 'forceA' : v === 'sorted' ? 'forceB' : 'forceC', this.groups(n)); run(pass, 'tick', 1); });
    enc.resolveQuerySet(this.qset, 0, 4, this.qbuf, 0);
    enc.copyBufferToBuffer(this.qbuf, 0, this.qread, 0, 32);
    this.device.queue.submit([enc.finish()]);
    this.parity = 1 - par;
    await this.qread.mapAsync(GPUMapMode.READ);
    const t = new BigInt64Array(this.qread.getMappedRange().slice(0)); this.qread.unmap();
    return { neighbourMs: Number(t[1] - t[0]) / 1e6, forceMs: Number(t[3] - t[2]) / 1e6 };
  }

  /**
   * GPU flow-field relaxation (Phase 5): Bellman-Ford sweeps on the cost grid until no cell
   * changes, then the result is copied back so the host direction field and overlays match.
   * Returns { ms, iterations }.
   */
  async computeFlowGPU() {
    const s = this.sim, nav = s.nav, t0 = performance.now();
    nav.buildCost(s.fireOn ? s.hazard : null, s.p);
    const init = new Float32Array(nav.n).fill(INF);
    for (let i = 0; i < nav.n; i++) { const e = nav.sinkId[i]; if (e >= 0 && s.exitOpen[e] && nav.cost[i] < INF) init[i] = 0; }
    this.device.queue.writeBuffer(this.buf.cost, 0, nav.cost);
    this.device.queue.writeBuffer(this.buf.dist[0], 0, init);
    let par = 0, iterations = 0;
    const flagRead = this.device.createBuffer({ size: 16, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST });
    const wx = Math.ceil(nav.w / 16), wy = Math.ceil(nav.h / 16);
    for (;;) {
      this.device.queue.writeBuffer(this.buf.changed, 0, new Uint32Array(4));
      const enc = this.device.createCommandEncoder(), pass = enc.beginComputePass();
      pass.setPipeline(this.pipelines.relax);
      for (let it = 0; it < 64; it++) { pass.setBindGroup(0, this.bindGroups.relax[par]); pass.dispatchWorkgroups(wx, wy); par = 1 - par; }
      pass.end();
      enc.copyBufferToBuffer(this.buf.changed, 0, flagRead, 0, 16);
      this.device.queue.submit([enc.finish()]);
      iterations += 64;
      await flagRead.mapAsync(GPUMapMode.READ);
      const changed = new Uint32Array(flagRead.getMappedRange())[0]; flagRead.unmap();
      if (!changed || iterations > 20000) break;
    }
    const read = this.device.createBuffer({ size: nav.n * 4, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST });
    const enc = this.device.createCommandEncoder();
    enc.copyBufferToBuffer(this.buf.dist[par], 0, read, 0, nav.n * 4);
    this.device.queue.submit([enc.finish()]);
    await read.mapAsync(GPUMapMode.READ);
    nav.dist.set(new Float32Array(read.getMappedRange())); read.unmap(); read.destroy(); flagRead.destroy();
    nav.buildDirections();
    this.uploadNav();
    return { ms: performance.now() - t0, iterations };
  }

  destroy() {
    this.unsub?.();
    for (const v of Object.values(this.buf)) (Array.isArray(v) ? v : [v]).forEach(b => b.destroy?.());
    this.staging?.forEach(st => { st.agents.destroy(); st.ctr.destroy(); });
    this.qset?.destroy(); this.qbuf?.destroy(); this.qread?.destroy();
  }
}
