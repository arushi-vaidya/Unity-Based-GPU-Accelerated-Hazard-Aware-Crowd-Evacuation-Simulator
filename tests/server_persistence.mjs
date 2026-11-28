import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const temp = await mkdtemp(join(tmpdir(), 'evac-api-'));
process.env.EVAC_DATA_FILE = join(temp, 'runs.json');
process.env.EVAC_STUDY_FILE = join(temp, 'study.json');
process.env.EVAC_RESULTS_DIR = join(temp, 'results');
const { saveRun, validateRun, validateBench, saveBench, validateStudy, saveStudy, readStudy, listResults } = await import('../server/index.mjs');
const expectThrow = (fn, what) => { try { fn(); } catch { return; } throw new Error(`expected rejection: ${what}`); };

try {
  const payload = validateRun({ scene: 'room', agents: 100, type: 'neighbor-search', results: [{ variant: 'brute', ms: 1, relative: 1 }, { variant: 'grid', ms: 0.5, relative: 0.5 }, { variant: 'counting', ms: 0.4, relative: 0.4 }] });
  await saveRun({ id: 'test-run', createdAt: '2026-10-24T00:00:00.000Z', ...payload });
  const saved = JSON.parse(await readFile(process.env.EVAC_DATA_FILE, 'utf8'));
  if (saved.length !== 1 || saved[0].results.length !== 3) throw new Error('benchmark was not persisted');

  // benchmark rows are written in the shared CSV schema
  const bench = validateBench({ name: 'web_test', rows: [{ backend: 'webgpu', scene: 'C', variant: 'counting_grid', density: 'uniform', agents: 1000, seed: 1, warmup: 5, samples: 10, mean_step_ms: 0.2, std_step_ms: 0.01, evacuated: 0, indexing_valid: true }] });
  await saveBench(bench);
  const csv = await readFile(join(process.env.EVAC_RESULTS_DIR, 'web_test.csv'), 'utf8');
  if (!csv.startsWith('backend,scene,variant,density,agents,seed,warmup,samples,mean_step_ms,std_step_ms,evacuated,indexing_valid')) throw new Error('bench CSV header does not match the shared schema');
  expectThrow(() => validateBench({ rows: [{ backend: 'cuda', variant: 'brute', density: 'uniform', agents: 1, mean_step_ms: 1 }] }), 'browser cannot write cuda rows');
  if (!(await listResults()).some(f => f.name === 'web_test.csv' && f.origin === 'web')) throw new Error('results listing missing file');

  // study: consent and anonymous code required, Likert bounded
  const rec = validateStudy({ participant: 'P-AB12', consent: true, achievedTime: 80.5, defaultTime: 95.2, edits: 3, likert: { use_easy: 4 }, discomfort: 1, name: 'should be dropped' });
  if ('name' in rec) throw new Error('unexpected field kept');
  await saveStudy(rec);
  if ((await readStudy()).length !== 1) throw new Error('study record not saved');
  expectThrow(() => validateStudy({ ...rec, consent: false }), 'no consent');
  expectThrow(() => validateStudy({ ...rec, participant: 'Alice' }), 'non-anonymous id');
  expectThrow(() => validateStudy({ ...rec, likert: { x: 9 } }), 'likert out of range');

  const source = await readFile(new URL('../src/main.jsx', import.meta.url), 'utf8');
  if (source.includes('fetch(TPL')) throw new Error('undefined TPL benchmark regression remains');
  console.log('server_persistence: PASS');
} finally {
  await rm(temp, { recursive: true, force: true });
}
