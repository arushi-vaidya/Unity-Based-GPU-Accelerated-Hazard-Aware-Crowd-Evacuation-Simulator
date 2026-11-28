#!/usr/bin/env node
// E2 speedup: WebGPU step time vs native C++ (1 OpenMP thread, N threads) and the JS CPU reference,
// per variant at matching agent counts. Inputs are measured CSVs in experiments/results; output is
// web_e2_speedup.csv/.md/.svg. Different implementations of the same equations: the comparison is
// indicative (same model and parameters, not the same binary).
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { linePlot } from './lib/svgplot.mjs';

const OUT = resolve(dirname(fileURLToPath(import.meta.url)), '../experiments/results');
const threads = process.argv[2] || 'N';
const load = async f => { try { const [h, ...l] = (await readFile(resolve(OUT, f), 'utf8')).trim().split('\n'); const c = h.split(','); return l.map(x => Object.fromEntries(x.split(',').map((v, i) => [c[i], v]))); } catch { return []; } };
const src = { webgpu: await load('web_e1_scaling_webgpu.csv'), omp1: await load('native_e2_omp1.csv'), ompN: await load('native_e2_ompN.csv'), js: await load('web_e1_scaling_cpu.csv') };
const mean = a => a.reduce((x, y) => x + y, 0) / a.length;
const at = (rows, v, n) => { const r = rows.filter(x => x.variant === v && x.density === 'uniform' && Math.abs(+x.agents - n) / n < 0.12); return r.length ? mean(r.map(x => +x.mean_step_ms)) : null; };
const Ns = [...new Set(src.omp1.map(r => +r.agents))].sort((a, b) => a - b);
const rows = [];
for (const v of ['brute', 'sorted_grid', 'counting_grid']) for (const n of Ns) {
  const g = at(src.webgpu, v, n), a = at(src.omp1, v, n), b = at(src.ompN, v, n), j = at(src.js, v, n);
  if (g === null || a === null) continue;
  rows.push({ variant: v, agents: n, webgpu_ms: g, native_1thread_ms: a, [`native_${threads}threads_ms`]: b, js_1thread_ms: j, speedup_vs_1thread: a / g, [`speedup_vs_${threads}threads`]: b ? b / g : null, openmp_scaling: b ? a / b : null });
}
if (!rows.length) { console.log('analyze_e2_web: missing inputs (need web_e1_scaling_webgpu.csv and native_e2_omp1.csv)'); process.exit(0); }
const cols = Object.keys(rows[0]);
await writeFile(resolve(OUT, 'web_e2_speedup.csv'), [cols.join(','), ...rows.map(r => cols.map(c => (typeof r[c] === 'number' ? r[c].toPrecision(5) : r[c] ?? '')).join(','))].join('\n') + '\n');
const md = ['# E2 speedup on this host', '', `WebGPU (browser, Apple GPU) vs native C++ CPU reference with 1 and ${threads} OpenMP threads (Homebrew libomp), uniform density. Native agent counts are matched to the nearest WebGPU count within 12%; the scenes differ in size (native hall vs web Scene C), so treat ratios as indicative.`, '', '| Variant | N | WebGPU ms | C++ 1T ms | C++ ' + threads + 'T ms | GPU vs 1T | GPU vs ' + threads + 'T | OpenMP scaling |', '|---|---|---|---|---|---|---|---|',
  ...rows.map(r => `| ${r.variant} | ${r.agents} | ${r.webgpu_ms.toFixed(3)} | ${r.native_1thread_ms.toFixed(3)} | ${r[`native_${threads}threads_ms`]?.toFixed(3) ?? '-'} | ${r.speedup_vs_1thread.toFixed(1)}x | ${r[`speedup_vs_${threads}threads`]?.toFixed(1) ?? '-'}x | ${r.openmp_scaling?.toFixed(2) ?? '-'}x |`)];
await writeFile(resolve(OUT, 'web_e2_speedup.md'), md.join('\n') + '\n');
await writeFile(resolve(OUT, 'web_e2_speedup.svg'), linePlot(['brute', 'sorted_grid', 'counting_grid'].filter(v => rows.some(r => r.variant === v)).flatMap(v => [{ name: `${v} vs 1 thread`, points: rows.filter(r => r.variant === v).map(r => [r.agents, r.speedup_vs_1thread]) }, { name: `${v} vs ${threads} threads`, points: rows.filter(r => r.variant === v && r[`speedup_vs_${threads}threads`]).map(r => [r.agents, r[`speedup_vs_${threads}threads`]]) }]), { title: 'E2 WebGPU speedup over the native CPU reference', xLabel: 'agents N', yLabel: 'speedup (x)', logX: true, hlines: [{ y: 1, label: 'parity' }] }));
console.log(md.join('\n'));
