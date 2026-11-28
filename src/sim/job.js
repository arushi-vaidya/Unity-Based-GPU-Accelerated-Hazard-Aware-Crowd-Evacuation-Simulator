// One headless simulation job (used directly or from a worker thread).
import { Simulation } from './engine.js';

/**
 * job: { opts (Simulation options), maxTime, closeAt: [[t, exitId]], timing: {warmup, samples}, snapshotAt }
 * Returns a summary that is safe to post across threads.
 */
export function runJob(job) {
  const sim = new Simulation(job.opts);
  const out = { agents: sim.n, requested: sim.requested };
  if (job.timing) {
    const { warmup, samples } = job.timing;
    for (let i = 0; i < warmup; i++) sim.step();
    sim.resetTiming();
    const per = [];
    for (let i = 0; i < samples; i++) { const t0 = performance.now(); sim.step(); per.push(performance.now() - t0); }
    const mean = per.reduce((a, b) => a + b, 0) / per.length;
    const sd = Math.sqrt(per.reduce((a, b) => a + (b - mean) ** 2, 0) / Math.max(1, per.length - 1));
    Object.assign(out, { meanStepMs: mean, stdStepMs: sd, timing: Object.fromEntries(Object.entries(sim.timing).map(([k, v]) => [k, v / samples])), occupancy: sim.occupancy, evacuated: sim.evacuated });
    if (job.checkIndex) out.indexingValid = checkIndexing(sim);
    return out;
  }
  const events = [...(job.events || [])].sort((a, b) => a[0] - b[0]);
  let snapshot = null;
  const maxTime = job.maxTime ?? 600;
  while (sim.aliveCount > 0 && sim.time < maxTime) {
    while (events.length && sim.time >= events[0][0]) { const [, type, id] = events.shift(); if (type === 'close') sim.setExit(id, false); if (type === 'open') sim.setExit(id, true); }
    if (job.snapshotAt && !snapshot && sim.time >= job.snapshotAt) snapshot = { t: sim.time, x: Array.from(sim.px).filter((_, i) => sim.alive[i]), y: Array.from(sim.py).filter((_, i) => sim.alive[i]) };
    sim.step();
  }
  const times = Array.from(sim.exitTime).filter(t => t >= 0).sort((a, b) => a - b);
  // steady door flow between the 10% and 90% evacuation marks
  let flow = null;
  if (times.length >= 20) { const a = times[Math.floor(times.length * 0.1)], b = times[Math.floor(times.length * 0.9)]; flow = (Math.floor(times.length * 0.9) - Math.floor(times.length * 0.1)) / Math.max(1e-6, b - a); }
  let exposure = 0; for (let i = 0; i < sim.n; i++) exposure += sim.exposure[i];
  Object.assign(out, {
    evacuationTime: sim.evacuationTime, completed: sim.aliveCount === 0, remaining: sim.aliveCount, simTime: sim.time,
    evacuated: sim.evacuated, casualties: sim.casualties, exitCounts: sim.exitCounts, flow, meanExposure: exposure / Math.max(1, sim.n),
    t50: times.length ? times[Math.floor(times.length * 0.5)] : null, routeUpdates: sim.routeUpdates, hazardUpdates: sim.hazardUpdates,
    routeMsMean: sim.events.filter(e => e.routeMs !== undefined).reduce((a, e, _, arr) => a + e.routeMs / arr.length, 0) || null,
    snapshot,
  });
  return out;
}

/** Query-equivalence: grid variants must produce the same forces as the brute-force reference. */
export function checkIndexing(sim) {
  const v = sim.opts.variant;
  sim.computeForces();
  const fx = Float64Array.from(sim.fx), fy = Float64Array.from(sim.fy);
  const refVariant = sim.n <= 3000 ? 'brute' : (v === 'sorted' ? 'counting' : 'sorted');
  if (refVariant === v) return true;
  sim.opts.variant = refVariant; sim.computeForces(); sim.opts.variant = v;
  for (let i = 0; i < sim.n; i++) {
    const s = Math.max(1, Math.hypot(fx[i], fy[i]));
    if (Math.abs(fx[i] - sim.fx[i]) / s > 1e-3 || Math.abs(fy[i] - sim.fy[i]) / s > 1e-3) return false;
  }
  return true;
}
