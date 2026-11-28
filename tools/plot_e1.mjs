#!/usr/bin/env node
// Regenerate the E1 figure + "max agents at 60/90 FPS" table from a benchmark CSV (shared schema).
//   node tools/plot_e1.mjs experiments/results/web_e1_scaling_webgpu.csv
import { readFile, writeFile } from 'node:fs/promises';
import { linePlot } from './lib/svgplot.mjs';
import { maxAgentsAt } from '../src/experiments/gpuExperiments.js';

const file = process.argv[2] || 'experiments/results/web_e1_scaling_webgpu.csv';
const [h, ...lines] = (await readFile(file, 'utf8')).trim().split('\n');
const cols = h.split(',');
const rows = lines.map(l => { const o = Object.fromEntries(l.split(',').map((v, i) => [cols[i], v])); o.agents = +o.agents; o.mean_step_ms = +o.mean_step_ms; return o; });
const mean = a => a.reduce((x, y) => x + y, 0) / a.length;
const keys = [...new Set(rows.map(r => `${r.variant} ${r.density}`))];
const series = keys.map(k => ({ name: k, points: [...new Set(rows.filter(r => `${r.variant} ${r.density}` === k).map(r => r.agents))].sort((a, b) => a - b).map(n => [n, mean(rows.filter(r => `${r.variant} ${r.density}` === k && r.agents === n).map(r => r.mean_step_ms))]) }));
const backend = rows[0].backend, gpu = rows[0].gpu || '';
await writeFile(file.replace(/\.csv$/, '.svg'), linePlot(series, { title: `E1 step time vs agents - ${backend}${gpu ? ` (${gpu})` : ''}`, xLabel: 'agents N', yLabel: 'step time (ms)', logX: true, logY: true, hlines: [{ y: 16.7, label: '16.7 ms (60 FPS)' }, { y: 11.1, label: '11.1 ms (90 FPS)' }], note: 'dt = 5 ms: real time needs 200 steps/s (2.2 steps per 90 Hz frame, 3.3 per 60 Hz frame)' }));
const md = [`# E1 summary - ${file.split('/').pop()}`, '', `Backend: ${backend}${gpu ? `, ${gpu}` : ''}. Criterion: step time x steps-per-frame <= frame budget (real time at dt = 5 ms).`, '', '| Variant | Density | max N real time @60 FPS | max N real time @90 FPS | measured up to |', '|---|---|---|---|---|'];
md.splice(md.length, 0);
const a60 = maxAgentsAt(rows, 16.7, 60), a90 = maxAgentsAt(rows, 11.1, 90);
for (const r of a60) { const r90 = a90.find(x => x.variant === r.variant && x.density === r.density); md.push(`| ${r.variant} | ${r.density} | ${r.maxN ?? '-'}${r.fitsAll ? ' (all measured N fit)' : ''} | ${r90.maxN ?? '-'}${r90.fitsAll ? ' (all measured N fit)' : ''} | ${r.measuredUpTo} |`); }
md.push('', 'Crossover vs brute force (step time):');
for (const d of ['uniform', 'packed']) for (const v of ['sorted_grid', 'counting_grid']) {
  const b = series.find(x => x.name === `brute ${d}`), g = series.find(x => x.name === `${v} ${d}`); if (!b || !g) continue;
  const pts = b.points.filter(([n]) => g.points.some(p => p[0] === n)).map(([n, ms]) => [n, ms, g.points.find(p => p[0] === n)[1]]);
  const k = pts.findIndex(([, bm, gm]) => gm < bm);
  md.push(k < 0 ? `- ${v} (${d}): never faster than brute force in the measured range.` : k === 0 ? `- ${v} (${d}): faster than brute force at every measured N; the crossover is below N = ${pts[0][0]}.` : `- ${v} (${d}): crossover between N = ${pts[k - 1][0]} and N = ${pts[k][0]}.`);
}
await writeFile(file.replace(/\.csv$/, '_summary.md'), md.join('\n') + '\n');
console.log(md.join('\n'));
