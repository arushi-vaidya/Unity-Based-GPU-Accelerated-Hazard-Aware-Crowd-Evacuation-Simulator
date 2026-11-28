// Evacuation Lab API: run log, experiment results (native + web, one shared folder),
// browser benchmark persistence (CSV in the shared benchmark schema) and user-study records.
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile, readdir, stat, appendFile } from 'node:fs/promises';
import { dirname, resolve, basename, extname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';

const root = dirname(fileURLToPath(import.meta.url));
const dataFile = resolve(root, process.env.EVAC_DATA_FILE || '../data/runs.json');
const studyFile = resolve(root, process.env.EVAC_STUDY_FILE || '../data/study.json');
const resultsDir = resolve(root, process.env.EVAC_RESULTS_DIR || '../experiments/results');
const distDir = resolve(root, '../dist');
const scenesDir = resolve(root, process.env.EVAC_SCENES_DIR || '../data/scenes');
const port = Number(process.env.API_PORT || 8787);
let writeQueue = Promise.resolve();
const enqueue = fn => (writeQueue = writeQueue.then(fn, fn));

export const SCENES = ['A', 'B', 'C', 'CXL', 'MAZE', 'room', 'block', 'hall'];
const VARIANTS = ['brute', 'grid', 'sorted', 'counting'];

// ------------------------------------------------------------------ run log (neighbour-search quick runs)
export async function readRuns() { try { return JSON.parse(await readFile(dataFile, 'utf8')); } catch { return []; } }
export async function saveRun(run) { await mkdir(dirname(dataFile), { recursive: true }); const runs = await readRuns(); runs.unshift(run); await writeFile(dataFile, JSON.stringify(runs.slice(0, 200), null, 2)); return run; }
export function validateRun(payload) {
  if (!payload || typeof payload !== 'object') throw new Error('Request body must be an object');
  if (!SCENES.includes(payload.scene)) throw new Error('Unknown scene');
  if (!Number.isInteger(payload.agents) || payload.agents < 1 || payload.agents > 200000) throw new Error('agents must be an integer between 1 and 200000');
  if (payload.type !== 'neighbor-search') throw new Error('Unsupported run type');
  if (!Array.isArray(payload.results) || payload.results.length !== 3) throw new Error('results must contain three benchmark rows');
  for (const row of payload.results) {
    if (!VARIANTS.includes(row?.variant) || !Number.isFinite(row?.ms) || row.ms < 0 || !Number.isFinite(row?.relative)) throw new Error('Invalid benchmark row');
  }
  return { scene: payload.scene, agents: payload.agents, type: payload.type, backend: payload.backend || 'web_cpu', results: payload.results };
}

// ------------------------------------------------------------------ benchmark CSV (shared schema)
const BENCH_COLUMNS = ['backend', 'scene', 'variant', 'density', 'agents', 'seed', 'warmup', 'samples', 'mean_step_ms', 'std_step_ms', 'evacuated', 'indexing_valid',
  'workgroup', 'neighbour_ms', 'force_ms', 'realtime_frame_ms_90', 'gpu', 'host', 'recorded_at'];
export function validateBench(payload) {
  if (!payload || !Array.isArray(payload.rows) || !payload.rows.length) throw new Error('rows must be a non-empty array');
  const name = String(payload.name || 'web_benchmark').replace(/[^a-z0-9_-]/gi, '_').slice(0, 60);
  for (const r of payload.rows) {
    if (!['webgpu', 'web_cpu'].includes(r.backend)) throw new Error('backend must be webgpu or web_cpu');
    if (!['brute', 'sorted_grid', 'counting_grid'].includes(r.variant)) throw new Error('invalid variant');
    if (!['uniform', 'packed'].includes(r.density)) throw new Error('invalid density');
    if (!Number.isInteger(r.agents) || r.agents < 1) throw new Error('invalid agents');
    if (!Number.isFinite(r.mean_step_ms) || r.mean_step_ms < 0) throw new Error('invalid mean_step_ms');
  }
  return { name, rows: payload.rows, meta: payload.meta || {} };
}
const csvCell = v => { const s = v === undefined || v === null ? '' : String(v); return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
export async function saveBench({ name, rows, meta }, { append = false } = {}) {
  await mkdir(resultsDir, { recursive: true });
  const file = resolve(resultsDir, `${name}.csv`);
  let exists = false; try { await stat(file); exists = true; } catch { /* new */ }
  const lines = rows.map(r => BENCH_COLUMNS.map(c => csvCell(r[c])).join(','));
  if (append && exists) await appendFile(file, lines.join('\n') + '\n');
  else await writeFile(file, [BENCH_COLUMNS.join(','), ...lines].join('\n') + '\n');
  const metaFile = resolve(resultsDir, `${name}.metadata.json`);
  await writeFile(metaFile, JSON.stringify({ name, status: 'measured', recorded_at: new Date().toISOString(), rows: rows.length, git_commit: gitCommit(), ...meta }, null, 2));
  return { file: basename(file), rows: rows.length };
}
/** Generic experiment table (non-benchmark CSV, e.g. agreement / flow latency). */
export async function saveTable(name, rows, meta = {}) {
  await mkdir(resultsDir, { recursive: true });
  const safe = String(name).replace(/[^a-z0-9_-]/gi, '_').slice(0, 60);
  const cols = [...new Set(rows.flatMap(r => Object.keys(r)))];
  await writeFile(resolve(resultsDir, `${safe}.csv`), [cols.join(','), ...rows.map(r => cols.map(c => csvCell(r[c])).join(','))].join('\n') + '\n');
  await writeFile(resolve(resultsDir, `${safe}.metadata.json`), JSON.stringify({ name: safe, status: 'measured', recorded_at: new Date().toISOString(), rows: rows.length, git_commit: gitCommit(), ...meta }, null, 2));
  return { file: `${safe}.csv`, rows: rows.length };
}
function gitCommit() { try { return execFileSync('git', ['rev-parse', 'HEAD'], { cwd: root, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim(); } catch { return null; } }

// ------------------------------------------------------------------ user study
export async function readStudy() { try { return JSON.parse(await readFile(studyFile, 'utf8')); } catch { return []; } }
export function validateStudy(p) {
  if (!p || typeof p !== 'object') throw new Error('Request body must be an object');
  if (!/^P-[A-Z0-9]{4,8}$/.test(p.participant || '')) throw new Error('participant must be an anonymous code like P-1A2B');
  if (p.consent !== true) throw new Error('consent is required');
  const num = (v, lo, hi) => Number.isFinite(v) && v >= lo && v <= hi;
  if (!num(p.achievedTime, 0, 3600) || !num(p.defaultTime, 0, 3600)) throw new Error('times must be seconds in [0, 3600]');
  if (!Number.isInteger(p.edits) || p.edits < 0) throw new Error('edits must be a non-negative integer');
  const lik = p.likert || {};
  for (const [k, v] of Object.entries(lik)) if (!Number.isInteger(v) || v < 1 || v > 5) throw new Error(`likert ${k} must be 1-5`);
  if (!num(p.discomfort, 0, 10)) throw new Error('discomfort must be 0-10');
  const allowed = ['participant', 'consent', 'priorVR', 'mode', 'scene', 'agents', 'seed', 'achievedTime', 'defaultTime', 'completed', 'remaining', 'edits', 'editLog', 'finalExits', 'likert', 'discomfort', 'comments', 'frameStats'];
  const out = {}; for (const k of allowed) if (p[k] !== undefined) out[k] = p[k];
  if (typeof out.comments === 'string') out.comments = out.comments.slice(0, 1000);
  return out;
}
export async function saveStudy(rec) { await mkdir(dirname(studyFile), { recursive: true }); const all = await readStudy(); all.push(rec); await writeFile(studyFile, JSON.stringify(all, null, 2)); return rec; }

// ------------------------------------------------------------------ results browser
const RESULT_TYPES = { '.csv': 'text/csv', '.md': 'text/markdown', '.json': 'application/json', '.svg': 'image/svg+xml', '.txt': 'text/plain' };
export async function listResults() {
  const files = [];
  try {
    for (const f of await readdir(resultsDir)) {
      const ext = extname(f); if (!RESULT_TYPES[ext]) continue;
      const st = await stat(resolve(resultsDir, f));
      files.push({ name: f, size: st.size, modified: st.mtime.toISOString(), origin: f.startsWith('web') ? 'web' : 'native' });
    }
  } catch { /* none yet */ }
  return files.sort((a, b) => b.modified.localeCompare(a.modified));
}

function json(res, status, body) { res.writeHead(status, { 'content-type': 'application/json', 'access-control-allow-origin': '*' }); res.end(JSON.stringify(body)); }
async function body(req) { let raw = ''; for await (const chunk of req) { raw += chunk; if (raw.length > 20e6) throw new Error('body too large'); } return raw ? JSON.parse(raw) : {}; }

const server = createServer(async (req, res) => {
  const url = new URL(req.url, 'http://localhost'), path = url.pathname;
  try {
    if (req.method === 'OPTIONS') { res.writeHead(204, { 'access-control-allow-origin': '*', 'access-control-allow-methods': 'GET,POST,OPTIONS', 'access-control-allow-headers': 'content-type' }); return res.end(); }
    if (path === '/api/health') return json(res, 200, { ok: true, service: 'evacuation-lab-api', version: '2.0.0', timestamp: new Date().toISOString() });
    if (path === '/api/runs' && req.method === 'GET') return json(res, 200, { runs: await readRuns() });
    if (path === '/api/runs' && req.method === 'POST') {
      const payload = validateRun(await body(req)); const run = { id: crypto.randomUUID(), createdAt: new Date().toISOString(), ...payload };
      return json(res, 201, { run: await enqueue(() => saveRun(run)) });
    }
    if (path === '/api/bench' && req.method === 'POST') { const b = validateBench(await body(req)); return json(res, 201, await enqueue(() => saveBench(b, { append: url.searchParams.get('append') === '1' }))); }
    if (path === '/api/table' && req.method === 'POST') { const b = await body(req); if (!Array.isArray(b.rows) || !b.rows.length) throw new Error('rows required'); return json(res, 201, await enqueue(() => saveTable(b.name || 'web_table', b.rows, b.meta))); }
    if (path === '/api/study' && req.method === 'GET') return json(res, 200, { records: await readStudy() });
    if (path === '/api/study' && req.method === 'POST') { const rec = { id: crypto.randomUUID(), createdAt: new Date().toISOString(), ...validateStudy(await body(req)) }; return json(res, 201, { record: await enqueue(() => saveStudy(rec)) }); }
    if (path === '/api/scenes/custom' && req.method === 'GET') {
      const out = [];
      try { for (const f of await readdir(scenesDir)) if (f.endsWith('.json')) out.push(JSON.parse(await readFile(resolve(scenesDir, f), 'utf8'))); } catch { /* none exported */ }
      return json(res, 200, { scenes: out });
    }
    if (path === '/api/results' && req.method === 'GET') return json(res, 200, { files: await listResults() });
    if (path.startsWith('/api/results/') && req.method === 'GET') {
      const name = basename(decodeURIComponent(path.slice('/api/results/'.length)));
      const type = RESULT_TYPES[extname(name)]; if (!type) return json(res, 404, { error: 'Not found' });
      const content = await readFile(resolve(resultsDir, name));
      res.writeHead(200, { 'content-type': type, 'access-control-allow-origin': '*' }); return res.end(content);
    }
    // production: serve the built web app (npm run build) so one process runs everything
    if (req.method === 'GET' && !path.startsWith('/api/')) {
      const file = resolve(distDir, '.' + (path === '/' ? '/index.html' : path));
      if (!file.startsWith(distDir)) return json(res, 403, { error: 'Forbidden' });
      try {
        const content = await readFile(file);
        const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.png': 'image/png', '.wasm': 'application/wasm' };
        res.writeHead(200, { 'content-type': types[extname(file)] || 'application/octet-stream' }); return res.end(content);
      } catch { if (!extname(path)) { res.writeHead(200, { 'content-type': 'text/html' }); return res.end(await readFile(resolve(distDir, 'index.html'))); } }
    }
    return json(res, 404, { error: 'Route not found' });
  } catch (error) { return json(res, 400, { error: error.message }); }
});
if (process.argv[1] === fileURLToPath(import.meta.url)) server.listen(port, '0.0.0.0', () => console.log(`Evacuation Lab API listening on http://localhost:${port}`));
