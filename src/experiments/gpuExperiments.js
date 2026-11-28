// In-browser experiments that need the GPU (or the browser) and therefore cannot run in Node:
//  E1/E3 WebGPU scaling per neighbour-search variant and density regime (benchmark CSV schema)
//  E4    workgroup (block) size sweep
//  O1    CPU vs GPU agreement on mean evacuation time over seeds (Scene A and B)
//  O7    exit-toggle route update: GPU relaxation vs CPU Dijkstra
// Every result is measured here; nothing is synthesised. Rows are posted to /api/bench or /api/table.

import { Simulation, DEFAULT_PARAMS } from '../sim/engine.js';
import { WebGpuSim } from '../gpu/webgpuSim.js';

const VNAME = { brute: 'brute', sorted: 'sorted_grid', counting: 'counting_grid' };
const mean = a => a.reduce((x, y) => x + y, 0) / a.length;
const sd = a => { if (a.length < 2) return 0; const m = mean(a); return Math.sqrt(a.reduce((x, y) => x + (y - m) ** 2, 0) / (a.length - 1)); };
const tick = () => new Promise(r => setTimeout(r, 0));

export function gpuLabel(g) { const i = g?.adapterInfo || WebGpuSim.shared?.info || {}; return [i.vendor, i.architecture, i.description || i.device].filter(Boolean).join(' ') || 'WebGPU adapter'; }

/** One GPU step vs one CPU step from identical state: max position difference in metres. */
export async function stepAgreement(sim, g, steps = 5) {
  const twin = new Simulation({ ...sim.opts, variant: sim.n > 4000 ? 'counting' : sim.opts.variant });
  for (let i = 0; i < steps; i++) twin.step();
  g.run(steps); await g.flush();
  let maxErr = 0;
  for (let i = 0; i < sim.n; i++) maxErr = Math.max(maxErr, Math.abs(sim.px[i] - twin.px[i]), Math.abs(sim.py[i] - twin.py[i]));
  return maxErr;
}

export async function runGpuScaling({ Ns, variants = ['brute', 'sorted', 'counting'], densities = ['uniform', 'packed'], seeds = [101], workgroupSizes = [128], warmup = 50, steps = 300, bruteMax = 20000, onProgress = () => {}, shouldStop = () => false }) {
  const rows = [];
  const total = Ns.length * variants.length * densities.length * seeds.length * workgroupSizes.length;
  let done = 0;
  for (const density of densities) for (const seed of seeds) for (const N of Ns) for (const variant of variants) for (const wg of workgroupSizes) {
    if (shouldStop()) return rows;
    done++;
    if (variant === 'brute' && N > bruteMax) continue;
    const scene = N > 18000 ? 'CXL' : 'C';
    onProgress({ done, total, label: `${VNAME[variant]} ${density} N=${N} wg=${wg}` });
    await tick();
    const sim = new Simulation({ scene, agents: N, density, seed, variant });
    const g = await WebGpuSim.create(sim, { workgroupSize: wg });
    try {
      const err = await stepAgreement(sim, g, 3);
      const samples = [];
      for (let rep = 0; rep < 3; rep++) samples.push((await g.benchmark({ warmup: rep ? 10 : warmup, steps })).stepMs);
      const stages = g.timestamps ? await g.stageTimes() : null;
      const ms = mean(samples);
      rows.push({
        backend: 'webgpu', scene, variant: VNAME[variant], density, agents: sim.n, seed, warmup, samples: steps * samples.length,
        mean_step_ms: ms, std_step_ms: sd(samples), evacuated: sim.evacuated, indexing_valid: err < 2e-3,
        workgroup: wg, neighbour_ms: stages?.neighbourMs ?? '', force_ms: stages?.forceMs ?? '',
        realtime_frame_ms_90: ms * (1 / DEFAULT_PARAMS.dt) / 90, gpu: gpuLabel(g), host: navigator.userAgent.match(/\(([^)]+)\)/)?.[1] || '', recorded_at: new Date().toISOString(),
        cpu_gpu_max_pos_err_m: err,
      });
    } finally { g.destroy(); }
  }
  return rows;
}

/** O1: mean evacuation time on GPU vs CPU over seeds. CPU runs go to the worker pool in parallel. */
export async function runAgreement({ scenes = [{ id: 'A', agents: 200, sceneOptions: { doorWidth: 1.2 } }, { id: 'B', agents: 500 }], seeds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], variant = 'counting', workers, onProgress = () => {}, shouldStop = () => false }) {
  const rows = [];
  for (const sc of scenes) {
    const cpuJobs = seeds.map(seed => workers.run({ opts: { scene: sc.id, sceneOptions: sc.sceneOptions, agents: sc.agents, seed, variant }, maxTime: 900 }));
    for (const [k, seed] of seeds.entries()) {
      if (shouldStop()) return rows;
      onProgress({ done: k + 1, total: seeds.length, label: `GPU run scene ${sc.id} seed ${seed}` });
      const sim = new Simulation({ scene: sc.id, sceneOptions: sc.sceneOptions, agents: sc.agents, seed, variant });
      const g = await WebGpuSim.create(sim, { workgroupSize: 128 });
      try {
        const t = await g.runToCompletion(900, 400);
        rows.push({ scene: sc.id, seed, agents: sim.n, backend: 'webgpu', evacuation_time_s: t, completed: sim.aliveCount === 0, gpu: gpuLabel(g) });
      } finally { g.destroy(); }
    }
    onProgress({ done: seeds.length, total: seeds.length, label: `waiting for CPU runs, scene ${sc.id}` });
    const cpu = await Promise.all(cpuJobs);
    cpu.forEach((r, k) => rows.push({ scene: sc.id, seed: seeds[k], agents: r.agents, backend: 'web_cpu', evacuation_time_s: r.evacuationTime ?? r.simTime, completed: r.completed, gpu: '' }));
  }
  return rows;
}
export function summariseAgreement(rows) {
  return [...new Set(rows.map(r => r.scene))].map(scene => {
    const g = rows.filter(r => r.scene === scene && r.backend === 'webgpu').map(r => r.evacuation_time_s);
    const c = rows.filter(r => r.scene === scene && r.backend === 'web_cpu').map(r => r.evacuation_time_s);
    const diff = Math.abs(mean(g) - mean(c)) / mean(c) * 100;
    return { scene, gpuMean: mean(g), gpuSd: sd(g), cpuMean: mean(c), cpuSd: sd(c), diffPct: diff, pass: diff < 5, n: g.length };
  });
}

/** O7: toggle exit 0 repeatedly, time the route update on the CPU and with GPU relaxation. */
export async function runFlowLatency({ scenes = ['A', 'B', 'C', 'CXL'], reps = 5, onProgress = () => {} }) {
  const rows = [];
  for (const [k, id] of scenes.entries()) {
    onProgress({ done: k + 1, total: scenes.length, label: `route latency scene ${id}` });
    await tick();
    const sim = new Simulation({ scene: id, agents: 64, seed: 1, variant: 'sorted' });
    const g = await WebGpuSim.create(sim, {});
    try {
      const cpu = [], gpu = [], iters = [];
      for (let r = 0; r < reps; r++) {
        cpu.push(sim.setExit(0, false)); cpu.push(sim.setExit(0, true));
        sim.exitOpen[0] = false; sim.nav.buildSdf(sim.exitOpen);
        const a = await g.computeFlowGPU(); gpu.push(a.ms); iters.push(a.iterations);
        sim.exitOpen[0] = true; sim.nav.buildSdf(sim.exitOpen); sim.rebuildRoutes();
      }
      rows.push({ scene: id, nav_cells: sim.nav.n, cpu_route_ms: mean(cpu), cpu_route_sd: sd(cpu), gpu_relax_ms: mean(gpu), gpu_relax_sd: sd(gpu), gpu_iterations: mean(iters), target_ms: 500, gpu: gpuLabel(g) });
    } finally { g.destroy(); }
  }
  return rows;
}

/** Largest N whose real-time frame cost fits the budget (interpolated on log-log axes). */
export function maxAgentsAt(rows, budgetMs, fps) {
  const out = {};
  for (const v of [...new Set(rows.map(r => r.variant))]) for (const d of [...new Set(rows.map(r => r.density))]) {
    const pts = [...new Set(rows.filter(r => r.variant === v && r.density === d).map(r => r.agents))].sort((a, b) => a - b)
      .map(n => [n, mean(rows.filter(r => r.variant === v && r.density === d && r.agents === n).map(r => r.mean_step_ms)) * (1 / DEFAULT_PARAMS.dt) / fps]);
    let best = null;
    for (let i = 0; i < pts.length; i++) {
      if (pts[i][1] <= budgetMs) best = pts[i][0];
      else if (i > 0 && pts[i - 1][1] <= budgetMs) { const [n0, t0] = pts[i - 1], [n1, t1] = pts[i]; const f = (Math.log(budgetMs) - Math.log(t0)) / (Math.log(t1) - Math.log(t0)); best = Math.round(Math.exp(Math.log(n0) + f * (Math.log(n1) - Math.log(n0)))); break; }
      else break;
    }
    out[`${v}|${d}`] = { variant: v, density: d, maxN: best, measuredUpTo: pts.at(-1)?.[0], fitsAll: best === pts.at(-1)?.[0] };
  }
  return Object.values(out);
}
