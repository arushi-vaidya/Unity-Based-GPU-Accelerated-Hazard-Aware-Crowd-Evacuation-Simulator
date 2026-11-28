#!/usr/bin/env node
// Unity bridge: runs the validated social-force engine (src/sim/engine.js) and streams it to a
// Unity client over a WebSocket. Unity renders the building and crowd (desktop or VR) and sends
// interactions back (exit toggles, fire, the VR participant's head position, run/pause/reset).
//
//   node tools/unity_bridge.mjs [--port 8790] [--scene B] [--agents 800]
//
// Protocol (all little-endian):
//  server -> client  JSON   {type:'scene', ...}     geometry; sent on connect and after every reset
//                    binary 'EVS1' state frame      30 Hz: header + per-agent (x, y, vx, vy) + status bytes
//                                                   [+ hazard grid: state byte + smoke byte per cell]
//                    JSON   {type:'metrics', ...}   2 Hz
//                    JSON   {type:'event', text}    exit toggles, fire, errors
//  client -> server  JSON   {type:'run'|'pause'|'reset'|'step'}
//                           {type:'config', scene, agents, seed, variant, density, doorWidth, fire, smoke}
//                           {type:'toggleExit', id} {type:'setExit', id, open}
//                           {type:'fire', on} {type:'smoke', on} {type:'ignite', x, y}
//                           {type:'user', x, y} | {type:'user', clear: true}
//                           {type:'frameStats', ...}   appended to experiments/results/unity_e5_frames.csv
//                           {type:'speed', value}      simulation time scale (0.1-4), for slow-motion demos
//  server -> client  binary 'EVF1' route field         after every route rebuild (max 4 Hz): the navigation field
//                                                   that steers the agents, sampled on the hazard grid
// Floor-plan (x, y) maps to Unity (x, 0, y).

import { WebSocketServer } from 'ws';
import { appendFile, mkdir, stat, writeFile } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { readdirSync, readFileSync } from 'node:fs';
import { Simulation, DEFAULT_PARAMS } from '../src/sim/engine.js';
import { registerScene } from '../src/sim/scenes.js';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const arg = (k, d) => { const i = process.argv.indexOf(`--${k}`); return i > 0 ? process.argv[i + 1] : d; };
const PORT = Number(arg('port', process.env.EVAC_BRIDGE_PORT || 8790));
const STATE_HZ = 30, METRICS_HZ = 2, SIM_HZ = 120;

// floor plans exported from Unity (Evacuation > Add Bridge Driver / Export Building Layout)
const SCENE_DIR = resolve(ROOT, 'data/scenes');
const loaded = [];
try { for (const f of readdirSync(SCENE_DIR)) if (f.endsWith('.json')) { const s = registerScene(JSON.parse(readFileSync(resolve(SCENE_DIR, f), 'utf8'))); loaded.push(`${s.id} (${f})`); } } catch { /* no exported scenes */ }

const hasUnity = loaded.some(l => l.startsWith('UNITY '));
let config = { scene: arg('scene', hasUnity ? 'UNITY' : 'B'), agents: Number(arg('agents', hasUnity ? 40 : 800)), seed: 1, variant: 'counting', density: 'uniform', doorWidth: 1.2, fire: false, smoke: false };
let sim, running = false, speed = 1, fieldDirty = true, hazardVersion = 0, sentHazardVersion = new WeakMap(), lastWall = performance.now();
const clients = new Set();

function build() {
  sim = new Simulation({ scene: config.scene, sceneOptions: config.scene === 'A' ? { doorWidth: config.doorWidth } : {}, agents: config.agents, seed: config.seed, variant: config.variant, density: config.density, fire: config.fire, smoke: config.smoke });
  sim.on(type => { if (type === 'exit' || type === 'routes') { hazardVersion++; fieldDirty = true; } });
  hazardVersion++;
  running = false;
  for (const ws of clients) sendScene(ws);
}

function sceneMessage() {
  const sc = sim.scene, hz = sim.hazard;
  return {
    type: 'scene', id: sc.id, name: sc.name, description: sc.description, width: sc.width, height: sc.height,
    walls: sc.walls.flatMap(w => [w.x0, w.y0, w.x1, w.y1]),
    interior: sc.interior.flatMap(r => [r.x0, r.y0, r.x1, r.y1]),
    exits: sc.exits.map(e => ({ id: e.id, name: e.name, door: [e.door.x0, e.door.y0, e.door.x1, e.door.y1], open: sim.exitOpen[e.id] })),
    hazardW: hz.w, hazardH: hz.h, hazardCell: hz.cell, agents: sim.n, fireOrigin: [sc.fireOrigin.x, sc.fireOrigin.y],
    config, dt: DEFAULT_PARAMS.dt,
  };
}
function send(ws, obj) { if (ws.readyState === 1) ws.send(typeof obj === 'string' || Buffer.isBuffer(obj) ? obj : JSON.stringify(obj)); }
function sendScene(ws) { send(ws, sceneMessage()); sentHazardVersion.set(ws, -1); }
function broadcast(obj) { for (const ws of clients) send(ws, obj); }

/** Binary state frame. Header 40 bytes, then n * 16 bytes of agent floats, n status bytes (padded to 4), optional hazard. */
function stateFrame(withHazard) {
  const n = sim.n, hz = sim.hazard, pad = (n + 3) & ~3;
  const hazBytes = withHazard ? hz.n * 2 : 0;
  const buf = Buffer.alloc(40 + n * 16 + pad + hazBytes);
  buf.write('EVS1', 0, 'ascii');
  buf.writeUInt32LE(n, 4); buf.writeFloatLE(sim.time, 8);
  buf.writeUInt32LE(sim.evacuated, 12); buf.writeUInt32LE(sim.casualties, 16);
  buf.writeUInt32LE((running ? 1 : 0) | (sim.noRoute ? 2 : 0) | (sim.fireOn ? 4 : 0) | (sim.opts.smoke ? 8 : 0) | (sim.capHit ? 16 : 0), 20);
  buf.writeUInt32LE(sim.exitOpen.reduce((m, o, i) => m | (o ? 1 << i : 0), 0), 24);
  buf.writeUInt32LE(withHazard ? 1 : 0, 28);
  buf.writeUInt32LE(sim.aliveCount, 32); buf.writeFloatLE(sim.evacuationTime ?? -1, 36);
  const f = new Float32Array(buf.buffer, buf.byteOffset + 40, n * 4);
  for (let i = 0; i < n; i++) { f[i * 4] = sim.px[i]; f[i * 4 + 1] = sim.py[i]; f[i * 4 + 2] = sim.vx[i]; f[i * 4 + 3] = sim.vy[i]; }
  const st = 40 + n * 16;
  for (let i = 0; i < n; i++) buf[st + i] = sim.alive[i] ? 1 : sim.casualty[i] ? 2 : 0;
  if (withHazard) { const o = st + pad; for (let c = 0; c < hz.n; c++) { buf[o + c * 2] = hz.state[c]; buf[o + c * 2 + 1] = Math.round(hz.smoke[c] * 255); } }
  return buf;
}

/** Binary route field: per hazard cell the flow direction of the navigation field, its cost class and reachability. */
function fieldFrame() {
  const hz = sim.hazard, nav = sim.nav, n = hz.w * hz.h;
  const buf = Buffer.alloc(20 + n * 4);
  buf.write('EVF1', 0, 'ascii');
  buf.writeUInt32LE(hz.w, 4); buf.writeUInt32LE(hz.h, 8); buf.writeFloatLE(hz.cell, 12); buf.writeUInt32LE(sim.fireOn ? 1 : 0, 16);
  for (let y = 0; y < hz.h; y++) for (let x = 0; x < hz.w; x++) {
    const c = y * hz.w + x, px = (x + 0.5) * hz.cell, py = (y + 0.5) * hz.cell;
    const nx = Math.min(nav.w - 1, Math.floor(px / nav.cell)), ny = Math.min(nav.h - 1, Math.floor(py / nav.cell)), id = ny * nav.w + nx;
    const reach = nav.dist[id] < 1e8 && nav.cost[id] < 1e8;
    const o = 20 + c * 4;
    buf.writeInt8(Math.round(Math.max(-1, Math.min(1, nav.dirX[id])) * 127), o);
    buf.writeInt8(Math.round(Math.max(-1, Math.min(1, nav.dirY[id])) * 127), o + 1);
    buf[o + 2] = hz.state[c] === 1 || (nav.cost[id] >= 1e8 && !hz.blocked[c]) ? 2 : (hz.danger[c] > 0.15 || hz.smoke[c] > 0.15 ? 1 : 0);
    buf[o + 3] = reach ? 1 : 0;
  }
  return buf;
}

function metrics() {
  const m = sim.metrics();
  return { type: 'metrics', time: m.time, agents: m.agents, alive: m.alive, evacuated: m.evacuated, casualties: m.casualties, evacuationTime: m.evacuationTime ?? -1, exitCounts: m.exitCounts, exitOpen: m.exitOpen, routeUpdates: m.routeUpdates, lastRouteMs: m.lastRouteMs, burning: m.burning, noRoute: m.noRoute, unreachable: sim.unreachable(), running, capHit: m.capHit, stepMs: sim.timing.step / Math.max(1, sim.steps), variant: sim.opts.variant };
}

const FRAME_CSV = resolve(ROOT, 'experiments/results/unity_e5_frames.csv');
const FRAME_COLS = ['recorded_at', 'client', 'xr', 'xr_device', 'scene', 'agents', 'alive', 'mean_frame_ms', 'p95_ms', 'p99_ms', 'dropped_frac', 'target_ms', 'frames', 'gpu', 'resolution'];
async function logFrameStats(msg, ws) {
  await mkdir(dirname(FRAME_CSV), { recursive: true });
  let exists = true; try { await stat(FRAME_CSV); } catch { exists = false; }
  const row = { recorded_at: new Date().toISOString(), client: ws.clientName || 'unity', scene: sim.scene.id, agents: sim.n, alive: sim.aliveCount, ...msg };
  const line = FRAME_COLS.map(c => { const v = row[c]; const s = v === undefined || v === null ? '' : String(v); return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; }).join(',');
  if (!exists) await writeFile(FRAME_CSV, FRAME_COLS.join(',') + '\n');
  await appendFile(FRAME_CSV, line + '\n');
}

function handle(ws, raw) {
  let m; try { m = JSON.parse(raw.toString()); } catch { console.error('bad JSON from client:', raw.toString().slice(0, 300)); return send(ws, { type: 'event', text: 'bad JSON' }); }
  if (m.type !== 'user' && m.type !== 'frameStats') console.log(`<- ${ws.clientName || 'client'}: ${JSON.stringify(m).slice(0, 160)}`);
  switch (m.type) {
    case 'hello': ws.clientName = String(m.client || 'unity').slice(0, 60); break;
    case 'run': running = true; lastWall = performance.now(); break;
    case 'pause': running = false; break;
    case 'step': running = false; sim.step(); break;
    case 'reset': build(); break;
    case 'speed': if (Number.isFinite(m.value)) { speed = Math.max(0.1, Math.min(4, m.value)); broadcast({ type: 'event', text: `simulation speed x${speed.toFixed(2)}` }); } break;
    case 'config': config = { ...config, ...pick(m, ['scene', 'agents', 'seed', 'variant', 'density', 'doorWidth', 'fire', 'smoke']) }; build(); break;
    case 'toggleExit': case 'setExit': {
      const id = m.id | 0; if (id < 0 || id >= sim.exitOpen.length) return;
      const ms = m.type === 'toggleExit' ? sim.toggleExit(id) : sim.setExit(id, !!m.open);
      broadcast({ type: 'event', text: `${sim.scene.exits[id].name} ${sim.exitOpen[id] ? 'opened' : 'closed'}; routes rebuilt in ${ms.toFixed(1)} ms` });
      break;
    }
    case 'fire': if (!!m.on !== sim.fireOn) sim.setFire(!!m.on); config.fire = !!m.on; hazardVersion++; break;
    case 'smoke': sim.setSmoke(!!m.on); config.smoke = !!m.on; hazardVersion++; break;
    case 'ignite': if (Number.isFinite(m.x) && Number.isFinite(m.y)) { sim.igniteAt(m.x, m.y); hazardVersion++; broadcast({ type: 'event', text: `fire started at (${m.x.toFixed(1)}, ${m.y.toFixed(1)})` }); } break;
    case 'user': sim.user = m.clear || !Number.isFinite(m.x) ? null : { x: m.x, y: m.y, r: 0.3 }; break;
    case 'frameStats': logFrameStats(m, ws).catch(e => console.error('frameStats', e.message)); break;
    default: send(ws, { type: 'event', text: `unknown message type ${m.type}` });
  }
}
const pick = (o, keys) => Object.fromEntries(keys.filter(k => o[k] !== undefined).map(k => [k, o[k]]));

// ------------------------------------------------------------------ loops
build();
setInterval(() => {
  const now = performance.now(), dt = (now - lastWall) / 1000; lastWall = now;
  if (!running) return;
  const before = sim.hazardUpdates;
  sim.advance(dt * speed);
  if (sim.hazardUpdates !== before) hazardVersion++;
}, 1000 / SIM_HZ);
setInterval(() => {
  for (const ws of clients) {
    const withHaz = sentHazardVersion.get(ws) !== hazardVersion;
    send(ws, stateFrame(withHaz));
    if (withHaz) sentHazardVersion.set(ws, hazardVersion);
  }
}, 1000 / STATE_HZ);
setInterval(() => { if (fieldDirty && clients.size) { fieldDirty = false; broadcast(fieldFrame()); } }, 250);
setInterval(() => { if (clients.size) broadcast(metrics()); }, 1000 / METRICS_HZ);

const wss = new WebSocketServer({ port: PORT, host: '0.0.0.0' });
wss.on('connection', (ws, req) => {
  clients.add(ws);
  console.log(`client connected from ${req.socket.remoteAddress} (${clients.size} total)`);
  sendScene(ws); send(ws, metrics()); fieldDirty = true;
  ws.on('message', raw => handle(ws, raw));
  ws.on('close', () => { clients.delete(ws); if (!clients.size) sim.user = null; console.log(`client left (${clients.size} total)`); });
});
wss.on('listening', () => console.log(`Unity bridge listening on ws://localhost:${PORT}  scene=${config.scene} agents=${sim.n}  exported scenes: ${loaded.join(', ') || 'none'}`));
