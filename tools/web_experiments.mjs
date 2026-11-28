#!/usr/bin/env node
// Headless validation and experiments for the JS social-force engine (the same engine the web app
// and the WebGPU backend share). Results go to experiments/results/web_* as CSV + SVG + Markdown.
//
//   node tools/web_experiments.mjs [validation|e1|e3|e6|e7|e8|latency|all] [--quick]
//
// Phase 9 validation: door flow vs width, arching snapshot, faster-is-slower, dt sensitivity, maze.
// Phase 10 experiments on CPU: E1 scaling (web_cpu backend), E3 density regimes, E6 hazard,
// E7 exit configurations (exhaustive search), E8 hazard + flow overhead, O7 route-update latency.
// GPU experiments (WebGPU E1/E4/O1) run in the browser: Experiments tab of the web app.

import { writeFile, mkdir } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { cpus, platform, arch, release } from 'node:os';
import { execFileSync } from 'node:child_process';
import { createPool } from './lib/pool.mjs';
import { linePlot, floorPlot } from './lib/svgplot.mjs';
import { buildScene } from '../src/sim/scenes.js';
import { DEFAULT_PARAMS } from '../src/sim/engine.js';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const OUT = resolve(ROOT, 'experiments/results');
const args = process.argv.slice(2), quick = args.includes('--quick');
const which = args.find(a => !a.startsWith('--')) || 'all';
const SEEDS = quick ? [1, 2] : [1, 2, 3, 4, 5];
const pool = createPool();

const mean = a => a.reduce((x, y) => x + y, 0) / a.length;
const sd = a => { if (a.length < 2) return 0; const m = mean(a); return Math.sqrt(a.reduce((x, y) => x + (y - m) ** 2, 0) / (a.length - 1)); };
const ci95 = a => 1.96 * sd(a) / Math.sqrt(a.length);
const csv = rows => { const cols = [...new Set(rows.flatMap(r => Object.keys(r)))]; return [cols.join(','), ...rows.map(r => cols.map(c => { const v = r[c]; const s = v === null || v === undefined ? '' : typeof v === 'number' ? (Number.isInteger(v) ? String(v) : v.toPrecision(6)) : String(v); return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; }).join(','))].join('\n') + '\n'; };
const gitCommit = () => { try { return execFileSync('git', ['rev-parse', 'HEAD'], { cwd: ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim(); } catch { return null; } };
const host = { platform: platform(), arch: arch(), os_release: release(), cpu: cpus()[0]?.model, cores: cpus().length, node: process.version };
async function save(name, rows, extra = {}) {
  await mkdir(OUT, { recursive: true });
  await writeFile(resolve(OUT, `${name}.csv`), csv(rows));
  await writeFile(resolve(OUT, `${name}.metadata.json`), JSON.stringify({ name, status: 'measured', backend: 'web_cpu (Node.js, src/sim/engine.js)', recorded_at: new Date().toISOString(), git_commit: gitCommit(), quick, seeds: SEEDS, host, params: DEFAULT_PARAMS, rows: rows.length, ...extra }, null, 2));
  console.log(`  wrote experiments/results/${name}.csv (${rows.length} rows)`);
}
const svg = (name, content) => writeFile(resolve(OUT, `${name}.svg`), content).then(() => console.log(`  wrote experiments/results/${name}.svg`));
const report = [];
const section = (title, lines) => report.push(`## ${title}\n\n${lines.join('\n')}\n`);
const spearman = (x, y) => { const rk = a => { const s = a.map((v, i) => [v, i]).sort((p, q) => p[0] - q[0]); const r = Array(a.length); s.forEach(([, i], k) => { r[i] = k; }); return r; }; const rx = rk(x), ry = rk(y), n = x.length; return 1 - 6 * rx.reduce((a, v, i) => a + (v - ry[i]) ** 2, 0) / (n * (n * n - 1)); };

// ------------------------------------------------------------------ Phase 9 validation
async function validation() {
  console.log('Validation: door flow vs width');
  const widths = [0.8, 1.0, 1.2, 1.6, 2.0], N = quick ? 150 : 250;
  const door = await Promise.all(widths.flatMap(w => SEEDS.map(seed => pool.run({ opts: { scene: 'A', sceneOptions: { doorWidth: w }, agents: N, seed, variant: 'sorted' }, maxTime: 900, snapshotAt: w === 0.8 && seed === 1 ? 25 : null }).then(r => ({ w, seed, r })))));
  const doorRows = door.map(({ w, seed, r }) => ({ door_width_m: w, seed, agents: r.agents, evacuation_time_s: r.evacuationTime, completed: r.completed, flow_pps: r.flow, specific_flow_ppms: r.flow / w }));
  await save('web_validation_doorflow', doorRows);
  const flowBy = widths.map(w => doorRows.filter(r => r.door_width_m === w).map(r => r.flow_pps));
  await svg('web_validation_doorflow', linePlot([{ name: 'simulated flow', points: widths.map((w, i) => [w, mean(flowBy[i]), ci95(flowBy[i])]) }, { name: 'ref. 1.3 p/(m s)', points: widths.map(w => [w, 1.3 * w]) }, { name: 'ref. 1.9 p/(m s)', points: widths.map(w => [w, 1.9 * w]) }], { title: 'Door flow vs door width (Scene A)', xLabel: 'door width (m)', yLabel: 'flow (persons / s)', note: `N=${N}, ${SEEDS.length} seeds, mean +/- 95% CI; reference lines: range of specific flows in the literature (assumption, see Seyfried et al.)` }));
  const rho = spearman(widths, flowBy.map(mean));
  const arch = door.find(d => d.w === 0.8 && d.seed === 1)?.r.snapshot;
  if (arch) { const sc = buildScene('A', { doorWidth: 0.8 }); await svg('web_validation_arching', floorPlot(sc, arch.x, arch.y, { title: `Arching at a 0.8 m door, t = ${arch.t.toFixed(1)} s`, crop: { x0: 14, y0: 6, x1: 24, y1: 18 } })); }

  console.log('Validation: faster-is-slower');
  const v0s = [0.8, 1.3, 2.0, 3.0, 4.0, 5.0];
  const fis = await Promise.all(v0s.flatMap(v0 => SEEDS.map(seed => pool.run({ opts: { scene: 'A', sceneOptions: { doorWidth: 1.0 }, agents: N, seed, variant: 'sorted', params: { v0 } }, maxTime: 900 }).then(r => ({ v0, seed, r })))));
  const fisRows = fis.map(({ v0, seed, r }) => ({ desired_speed_mps: v0, seed, agents: r.agents, evacuation_time_s: r.evacuationTime ?? r.simTime, completed: r.completed, flow_pps: r.flow }));
  await save('web_validation_faster_is_slower', fisRows);
  const fisBy = v0s.map(v => fisRows.filter(r => r.desired_speed_mps === v).map(r => r.evacuation_time_s));
  await svg('web_validation_faster_is_slower', linePlot([{ name: 'evacuation time', points: v0s.map((v, i) => [v, mean(fisBy[i]), ci95(fisBy[i])]) }], { title: 'Faster-is-slower test (Scene A, 1.0 m door)', xLabel: 'desired speed v0 (m/s)', yLabel: 'evacuation time (s)', note: `N=${N}, ${SEEDS.length} seeds, mean +/- 95% CI` }));
  const fisMeans = fisBy.map(mean), best = fisMeans.indexOf(Math.min(...fisMeans));
  const fisDone = v0s.map(v => fisRows.filter(r => r.desired_speed_mps === v && r.completed).length);

  console.log('Validation: time-step sensitivity');
  const dts = [0.01, 0.005, 0.0025];
  const dtr = await Promise.all(dts.flatMap(dt => SEEDS.map(seed => pool.run({ opts: { scene: 'A', sceneOptions: { doorWidth: 1.2 }, agents: N, seed, variant: 'sorted', params: { dt } }, maxTime: 900 }).then(r => ({ dt, seed, r })))));
  const dtRows = dtr.map(({ dt, seed, r }) => ({ dt_s: dt, seed, agents: r.agents, evacuation_time_s: r.evacuationTime, completed: r.completed, flow_pps: r.flow }));
  await save('web_validation_dt', dtRows);
  const dtBy = dts.map(d => mean(dtRows.filter(r => r.dt_s === d).map(r => r.evacuation_time_s)));
  await svg('web_validation_dt', linePlot([{ name: 'mean evacuation time', points: dts.map((d, i) => [d * 1000, dtBy[i]]) }], { title: 'Time-step sensitivity (Scene A, 1.2 m door)', xLabel: 'dt (ms)', yLabel: 'evacuation time (s)' }));
  const dtDiff = Math.abs(dtBy[1] - dtBy[2]) / dtBy[2] * 100;

  console.log('Validation: maze flow-field test');
  const maze = await Promise.all(SEEDS.map(seed => pool.run({ opts: { scene: 'MAZE', agents: 120, seed, variant: 'sorted' }, maxTime: 600 })));
  await save('web_validation_maze', maze.map((r, i) => ({ seed: SEEDS[i], agents: r.agents, evacuation_time_s: r.evacuationTime, completed: r.completed, remaining: r.remaining })));

  section('Phase 9 validation (O2)', [
    `| Check | Result | Criterion | Status |`, `|---|---|---|---|`,
    `| Door flow rises with width | flows ${flowBy.map(f => mean(f).toFixed(2)).join(', ')} p/s for widths ${widths.join(', ')} m; Spearman rho = ${rho.toFixed(2)} | rho > 0.9 | ${rho > 0.9 ? 'PASS' : 'FAIL'} |`,
    `| Specific flow in literature range | ${widths.map((w, i) => (mean(flowBy[i]) / w).toFixed(2)).join(', ')} p/(m s) | roughly 1.0-2.0 p/(m s) (assumed range) | ${widths.every((w, i) => mean(flowBy[i]) / w > 0.8 && mean(flowBy[i]) / w < 2.5) ? 'PASS' : 'CHECK'} |`,
    `| Arching at narrow door | see web_validation_arching.svg | visible arch | inspect figure |`,
    `| Faster-is-slower | mean evac ${fisMeans.map(v => v.toFixed(1)).join(', ')} s for v0 ${v0s.join(', ')} m/s (runs finished within 900 s: ${fisDone.map(c => `${c}/${SEEDS.length}`).join(', ')}); minimum at v0 = ${v0s[best]} | evacuation time stops improving / rises at high v0 | ${best > 0 && best < v0s.length - 1 ? 'PASS (qualitative)' : 'FAIL'} |`,
    `| dt convergence | ${dtBy.map(v => v.toFixed(1)).join(', ')} s for dt ${dts.join(', ')} s; 5 ms vs 2.5 ms differ ${dtDiff.toFixed(1)}% | < 5% | ${dtDiff < 5 ? 'PASS' : 'FAIL'} |`,
    `| Note | unfinished runs count as 900 s. At v0 = 0.8 m/s the summed repulsion of both door jambs on the largest agents (r = 0.35 m, about 131 N) exceeds their goal force (128 N), so some runs clog permanently at a 1.0 m door: a property of the A/B wall parameters, reported rather than tuned away | | |`,
    `| Maze routing | ${maze.filter(r => r.completed).length}/${maze.length} runs fully evacuated, mean ${mean(maze.map(r => r.evacuationTime ?? 600)).toFixed(1)} s | all complete | ${maze.every(r => r.completed) ? 'PASS' : 'FAIL'} |`,
  ]);
}

// ------------------------------------------------------------------ E1 / E3 scaling and density (CPU)
async function e1() {
  console.log('E1/E3: CPU scaling (web_cpu)');
  const Ns = quick ? [500, 1000, 2000, 5000] : [500, 1000, 2000, 5000, 10000, 20000];
  const seeds = quick ? [101] : [101, 203, 307];
  const rows = [];
  // timing runs are sequential (one at a time) so cores do not compete; correctness checks in the same job
  const single = createPool(1);
  for (const density of ['uniform', 'packed']) for (const seed of seeds) for (const N of Ns) for (const variant of ['brute', 'sorted', 'counting']) {
    if (variant === 'brute' && N > 5000) continue;
    const r = await single.run({ opts: { scene: 'C', agents: N, density, seed, variant }, timing: { warmup: 20, samples: N >= 10000 ? 40 : 100 }, checkIndex: N <= 5000 });
    const stepsPerFrame90 = (1 / DEFAULT_PARAMS.dt) / 90;
    rows.push({ backend: 'web_cpu', scene: 'C', variant: { brute: 'brute', sorted: 'sorted_grid', counting: 'counting_grid' }[variant], density, agents: r.agents, seed, warmup: 20, samples: N >= 10000 ? 40 : 100, mean_step_ms: r.meanStepMs, std_step_ms: r.stdStepMs, evacuated: r.evacuated, indexing_valid: r.indexingValid ?? true, neighbour_ms: r.timing.neighbour, force_ms: r.timing.force, integrate_ms: r.timing.integrate, realtime_frame_ms_90: r.meanStepMs * stepsPerFrame90, max_cell_occupancy: r.occupancy.max, mean_cell_occupancy: r.occupancy.mean, host: host.cpu });
    process.stdout.write(`  ${density} s${seed} ${variant} N=${r.agents}: ${r.meanStepMs.toFixed(3)} ms\n`);
  }
  single.close();
  await save('web_e1_scaling_cpu', rows);
  const series = [];
  for (const v of ['brute', 'sorted_grid', 'counting_grid']) for (const d of ['uniform', 'packed']) {
    const pts = [...new Set(rows.filter(r => r.variant === v && r.density === d).map(r => r.agents))].map(n => { const s = rows.filter(r => r.variant === v && r.density === d && r.agents === n).map(r => r.mean_step_ms); return [n, mean(s), sd(s)]; });
    if (pts.length) series.push({ name: `${v} ${d}`, points: pts });
  }
  await svg('web_e1_scaling_cpu', linePlot(series, { title: 'E1 step time vs agents - JS CPU reference (single thread)', xLabel: 'agents N', yLabel: 'step time (ms)', logX: true, logY: true, hlines: [{ y: 16.7, label: '16.7 ms (60 FPS)' }, { y: 11.1, label: '11.1 ms (90 FPS)' }], note: `${host.cpu}; dt = ${DEFAULT_PARAMS.dt} s so real time needs ${1 / DEFAULT_PARAMS.dt} steps/s` }));
  // max N at 60 / 90 FPS under the real-time criterion (step cost x steps per frame <= frame budget)
  const lines = ['| Variant | Density | max N, step <= 11.1 ms | max N, real time at 90 FPS (2.2 steps/frame) | max N, real time at 60 FPS |', '|---|---|---|---|---|'];
  for (const v of ['brute', 'sorted_grid', 'counting_grid']) for (const d of ['uniform', 'packed']) {
    const pts = series.find(s => s.name === `${v} ${d}`)?.points || [];
    const maxN = budget => { let best = 0; for (const [n, ms] of pts) if (ms <= budget) best = Math.max(best, n); return best || '<' + (pts[0]?.[0] ?? '-'); };
    lines.push(`| ${v} | ${d} | ${maxN(11.1)} | ${maxN(11.1 / ((1 / DEFAULT_PARAMS.dt) / 90))} | ${maxN(16.7 / ((1 / DEFAULT_PARAMS.dt) / 60))} |`);
  }
  const occ = ['uniform', 'packed'].map(d => { const r = rows.filter(x => x.density === d && x.variant === 'counting_grid'); return `${d}: max cell occupancy up to ${Math.max(...r.map(x => x.max_cell_occupancy))}, mean of occupied cells ${mean(r.map(x => x.mean_cell_occupancy)).toFixed(2)}`; });
  section('E1 scaling and E3 density on the CPU reference (web_cpu)', [...lines, '', `Measured N values: ${Ns.join(', ')} (actual placed counts in the CSV). Brute force is only run up to 5,000 agents.`, `Query-equivalence (grid forces vs brute force within 0.1%): ${rows.every(r => r.indexing_valid) ? 'PASS for every checked row' : 'FAIL in some rows'}.`, '', 'E3 occupancy (counting-grid runs): ' + occ.join('; ') + '.']);
}

// ------------------------------------------------------------------ E6 hazard conditions
async function e6() {
  console.log('E6: hazard conditions (Scene B)');
  const N = quick ? 400 : 700;
  const conds = [{ name: 'no hazard', fire: false, smoke: false }, { name: 'fire', fire: true, smoke: false }, { name: 'fire + smoke', fire: true, smoke: true }];
  const res = await Promise.all(conds.flatMap(c => SEEDS.map(seed => pool.run({ opts: { scene: 'B', agents: N, seed, variant: 'sorted', fire: c.fire, smoke: c.smoke }, maxTime: 600 }).then(r => ({ c, seed, r })))));
  const sc = buildScene('B');
  const rows = res.map(({ c, seed, r }) => ({ condition: c.name, seed, agents: r.agents, evacuation_time_s: r.evacuationTime ?? r.simTime, completed: r.completed, evacuated: r.evacuated, casualty_flags: r.casualties, mean_exposure_s: r.meanExposure, t50_s: r.t50, ...Object.fromEntries(sc.exits.map((e, i) => [`exit_${i + 1}_count`, r.exitCounts[i]])), busiest_exit: sc.exits[r.exitCounts.indexOf(Math.max(...r.exitCounts))].name, hazard_updates: r.hazardUpdates, route_updates: r.routeUpdates }));
  await save('web_e6_hazard', rows);
  section('E6 hazard (Scene B)', ['| Condition | Last evacuee (s), mean +/- sd | Evacuated (mean) | Casualty flags (mean) | Mean exposure (s) | Busiest exit (mode) |', '|---|---|---|---|---|---|', ...conds.map(c => { const r = rows.filter(x => x.condition === c.name); const busiest = r.map(x => x.busiest_exit).sort((a, b) => r.filter(x => x.busiest_exit === b).length - r.filter(x => x.busiest_exit === a).length)[0]; return `| ${c.name} | ${mean(r.map(x => x.evacuation_time_s)).toFixed(1)} +/- ${sd(r.map(x => x.evacuation_time_s)).toFixed(1)} | ${mean(r.map(x => x.evacuated)).toFixed(1)} / ${r[0].agents} | ${mean(r.map(x => x.casualty_flags)).toFixed(1)} | ${mean(r.map(x => x.mean_exposure_s)).toFixed(2)} | ${busiest} |`; }), '', 'Fire starts inside a north classroom. "Last evacuee" excludes agents flagged as casualties, so compare it together with the evacuated count. Casualty flags and exposure are model assumptions (agent inside a burning cell / within half the danger radius), not predictions of harm.']);
}

// ------------------------------------------------------------------ E7 exit configurations
async function e7() {
  console.log('E7: exit configurations (Scene B with fire)');
  const N = quick ? 400 : 700, sc = buildScene('B'), E = sc.exits.length;
  const seeds = quick ? [1, 2] : [1, 2, 3];
  const configs = [];
  for (let mask = 1; mask < (1 << E); mask++) configs.push(Array.from({ length: E }, (_, i) => !!(mask & (1 << i))));
  const res = await Promise.all(configs.flatMap(cfg => seeds.map(seed => pool.run({ opts: { scene: 'B', agents: N, seed, variant: 'sorted', fire: true, exitOpen: cfg }, maxTime: 600 }).then(r => ({ cfg, seed, r })))));
  const label = cfg => cfg.map((o, i) => (o ? sc.exits[i].name.split(' ')[0] : null)).filter(Boolean).join('+');
  const rows = res.map(({ cfg, seed, r }) => ({ open_exits: label(cfg), n_open: cfg.filter(Boolean).length, seed, agents: r.agents, evacuation_time_s: r.evacuationTime ?? r.simTime, completed: r.completed, casualty_flags: r.casualties }));
  // a live edit: close E1 at t = 10 s (the exit nearest the fire) in the default configuration
  const live = await Promise.all(seeds.map(seed => pool.run({ opts: { scene: 'B', agents: N, seed, variant: 'sorted', fire: true }, events: [[10, 'close', 0]], maxTime: 600 })));
  live.forEach((r, k) => rows.push({ open_exits: 'all, E1 closed at t=10 s', n_open: E - 1, seed: seeds[k], agents: r.agents, evacuation_time_s: r.evacuationTime ?? r.simTime, completed: r.completed, casualty_flags: r.casualties, route_ms: r.routeMsMean }));
  await save('web_e7_exit_configs', rows);
  const staticRows = rows.filter(r => !r.open_exits.startsWith('all,'));
  const liveRows = rows.filter(r => r.open_exits.startsWith('all,'));
  const byCfg = [...new Set(staticRows.map(r => r.open_exits))].map(k => { const r = staticRows.filter(x => x.open_exits === k); return { k, t: mean(r.map(x => x.evacuation_time_s)), s: sd(r.map(x => x.evacuation_time_s)), done: r.every(x => x.completed), cas: mean(r.map(x => x.casualty_flags)) }; }).sort((a, b) => a.t - b.t);
  const def = byCfg.find(c => c.k === label(Array(E).fill(true)));
  section('E7 exit configurations (Scene B, fire on)', [`Default (all exits open): ${def.t.toFixed(1)} +/- ${def.s.toFixed(1)} s. Best configuration: ${byCfg[0].k} at ${byCfg[0].t.toFixed(1)} s. Worst static set: ${byCfg.at(-1).k} at ${byCfg.at(-1).t.toFixed(1)} s${byCfg.at(-1).done ? '' : ' (did not finish in 600 s)'}. Live edit (default, then E1 closed at t = 10 s): ${mean(liveRows.map(r => r.evacuation_time_s)).toFixed(1)} +/- ${sd(liveRows.map(r => r.evacuation_time_s)).toFixed(1)} s.`, '', '| Open exits | Evacuation time (s) | Casualty flags | All runs complete |', '|---|---|---|---|', ...byCfg.map(c => `| ${c.k} | ${c.t.toFixed(1)} +/- ${c.s.toFixed(1)} | ${c.cas.toFixed(1)} | ${c.done ? 'yes' : 'no'} |`)]);
}

// ------------------------------------------------------------------ E8 hazard + flow overhead and O7 latency
async function e8() {
  console.log('E8: hazard + flow overhead; O7 route-update latency');
  const single = createPool(1);
  const rows = [];
  for (const scene of ['B', 'C']) for (const cond of [{ name: 'no hazard', fire: false, smoke: false }, { name: 'fire', fire: true, smoke: false }, { name: 'fire + smoke', fire: true, smoke: true }]) for (const seed of quick ? [1] : [1, 2, 3]) {
    const r = await single.run({ opts: { scene, agents: scene === 'B' ? 800 : 5000, seed, variant: 'counting', fire: cond.fire, smoke: cond.smoke }, timing: { warmup: 400, samples: 2000 } });
    const t = r.timing, envMs = t.hazard + t.flow;
    rows.push({ scene, condition: cond.name, seed, agents: r.agents, step_ms: r.meanStepMs, neighbour_ms: t.neighbour, force_ms: t.force, integrate_ms: t.integrate, hazard_ms: t.hazard, flow_ms: t.flow, env_share_pct: envMs / r.meanStepMs * 100 });
  }
  await save('web_e8_overhead', rows);
  const lat = [];
  for (const scene of ['A', 'B', 'C', 'CXL']) {
    const r = await single.run({ opts: { scene, agents: 50, seed: 1, variant: 'sorted' }, events: [[0.05, 'close', 0], [0.1, 'open', 0], [0.15, 'close', 0], [0.2, 'open', 0], [0.25, 'close', 0], [0.3, 'open', 0]], maxTime: 0.4 });
    const sc = buildScene(scene); lat.push({ scene, nav_cells: Math.ceil(sc.width / sc.cell) * Math.ceil(sc.height / sc.cell), cell_m: sc.cell, route_update_ms_mean: r.routeMsMean, budget_ms: 500 });
  }
  single.close();
  await save('web_o7_route_latency', lat);
  section('E8 hazard and flow-field overhead (counting grid, CPU)', ['| Scene | Condition | Step (ms) | Hazard (ms/step) | Flow (ms/step) | Env share |', '|---|---|---|---|---|---|', ...[...new Set(rows.map(r => r.scene + '|' + r.condition))].map(k => { const r = rows.filter(x => x.scene + '|' + x.condition === k); return `| ${r[0].scene} | ${r[0].condition} | ${mean(r.map(x => x.step_ms)).toFixed(3)} | ${mean(r.map(x => x.hazard_ms)).toFixed(4)} | ${mean(r.map(x => x.flow_ms)).toFixed(4)} | ${mean(r.map(x => x.env_share_pct)).toFixed(1)}% |`; }), '', `O5 criterion (hazard + flow overhead below 10% of step time): ${rows.filter(r => r.condition !== 'no hazard').every(r => r.env_share_pct < 10) ? 'PASS' : 'FAIL on the CPU engine'}. The cost is dominated by the full Dijkstra recompute every 0.5 s of simulated time (amortised over 100 steps); the GPU relaxation (O7 GPU table) or a coarser routing grid are the mitigations.`, '', '### O7 exit-toggle route update (CPU Dijkstra + SDF rebuild, no frame hitch measured here)', '', '| Scene | Nav cells | Route update (ms) | Target |', '|---|---|---|---|', ...lat.map(l => `| ${l.scene} | ${l.nav_cells} | ${l.route_update_ms_mean.toFixed(1)} | < 500 ms: ${l.route_update_ms_mean < 500 ? 'PASS' : 'FAIL'} |`)]);
}

const tasks = { validation, e1, e3: e1, e6, e7, e8, latency: e8 };
const order = which === 'all' ? ['validation', 'e1', 'e6', 'e7', 'e8'] : [which];
const t0 = Date.now();
try {
  for (const k of order) { if (!tasks[k]) throw new Error(`unknown task ${k}`); await tasks[k](); }
  const name = which === 'all' ? 'web_experiments' : `web_experiments_${which}`;
  await writeFile(resolve(OUT, `${name}.md`), `# Web engine experiments (${which}${quick ? ', quick' : ''})\n\nGenerated by \`node tools/web_experiments.mjs ${args.join(' ')}\` on ${new Date().toISOString()}.\nHost: ${host.cpu}, ${host.cores} cores, ${host.platform}/${host.arch}, Node ${host.node}. Backend: JS CPU reference (src/sim/engine.js); WebGPU results come from the browser Experiments tab.\nSeeds: ${SEEDS.join(', ')}. Parameters: m=${DEFAULT_PARAMS.mass} kg, tau=${DEFAULT_PARAMS.tau} s, A=${DEFAULT_PARAMS.A} N, B=${DEFAULT_PARAMS.B} m, k=${DEFAULT_PARAMS.k}, kappa=${DEFAULT_PARAMS.kappa}, dt=${DEFAULT_PARAMS.dt} s, v0=${DEFAULT_PARAMS.v0} m/s.\n\n${report.join('\n')}\nRuntime: ${((Date.now() - t0) / 1000).toFixed(0)} s.\n`);
  console.log(`wrote experiments/results/${name}.md in ${((Date.now() - t0) / 1000).toFixed(0)} s`);
} finally { pool.close(); }
