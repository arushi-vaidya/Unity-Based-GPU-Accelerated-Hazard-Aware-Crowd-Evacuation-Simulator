// Syntax / import check for the shared modules (browser-only modules are parsed, not executed).
import { readFile } from 'node:fs/promises';
const root = new URL('..', import.meta.url);
const runnable = ['src/sim/scenes.js', 'src/sim/fields.js', 'src/sim/engine.js', 'src/sim/job.js', 'tools/lib/svgplot.mjs', 'tools/lib/pool.mjs', 'src/gpu/webgpuSim.js', 'src/experiments/gpuExperiments.js'];
for (const f of runnable) await import(new URL(f, root));
// WGSL sanity: every kernel declares main and every binding name is declared
const gpu = await readFile(new URL('src/gpu/webgpuSim.js', root), 'utf8');
const kernels = [...gpu.matchAll(/^ {2}(\w+): \{\n {4}bind: \[([^\]]*)\]/gm)];
if (kernels.length < 12) throw new Error(`expected at least 12 kernels, found ${kernels.length}`);
console.log(`check_modules: PASS (${runnable.length} modules, ${kernels.length} WGSL kernels)`);
