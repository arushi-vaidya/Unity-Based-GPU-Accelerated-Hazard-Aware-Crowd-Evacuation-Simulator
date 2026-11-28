// Engine verification tests (Phase 2/3/5/6 "done when" checks that can run headless).
import assert from 'node:assert/strict';
import { Simulation } from '../src/sim/engine.js';
import { INF } from '../src/sim/fields.js';

let failed = 0;
const test = (name, fn) => { const t0 = Date.now(); try { fn(); console.log(`  PASS ${name} (${Date.now() - t0} ms)`); } catch (e) { failed++; console.log(`  FAIL ${name}\n    ${e.message}`); } };
console.log('engine tests');

test('pair force is equal and opposite (Newton 3) and repulsive', () => {
  const s = new Simulation({ scene: 'A', agents: 2, seed: 1, variant: 'brute' });
  s.px.set([10, 10.45]); s.py.set([12, 12.05]); s.vx.set([0.5, -0.3]); s.vy.set([0, 0.1]);
  s.computeForces(); const both = [s.fx[0], s.fy[0], s.fx[1], s.fy[1]];
  s.alive[1] = 0; s.computeForces(); const solo0 = [s.fx[0], s.fy[0]]; s.alive[1] = 1;
  s.alive[0] = 0; s.computeForces(); const solo1 = [s.fx[1], s.fy[1]]; s.alive[0] = 1;
  const p01 = [both[0] - solo0[0], both[1] - solo0[1]], p10 = [both[2] - solo1[0], both[3] - solo1[1]];
  assert.ok(Math.abs(p01[0] + p10[0]) < 1e-6 * Math.abs(p01[0]) + 1e-6, `x not opposite: ${p01[0]} vs ${p10[0]}`);
  assert.ok(Math.abs(p01[1] + p10[1]) < 1e-6 * Math.abs(p01[0]) + 1e-6, `y not opposite: ${p01[1]} vs ${p10[1]}`);
  assert.ok(p01[0] < 0, 'agent 0 should be pushed away (towards -x)');
});

test('three neighbour-search variants give identical forces (Scene B, 600 agents, packed)', () => {
  const s = new Simulation({ scene: 'B', agents: 600, density: 'packed', seed: 4, variant: 'brute' });
  for (let i = 0; i < 200; i++) s.step();
  const forces = {};
  for (const v of ['brute', 'sorted', 'counting']) { s.opts.variant = v; s.computeForces(); forces[v] = [Float64Array.from(s.fx), Float64Array.from(s.fy)]; }
  for (const v of ['sorted', 'counting']) for (let i = 0; i < s.n; i++) {
    const scale = Math.max(1, Math.hypot(forces.brute[0][i], forces.brute[1][i]));
    assert.ok(Math.abs(forces[v][0][i] - forces.brute[0][i]) / scale < 1e-9 && Math.abs(forces[v][1][i] - forces.brute[1][i]) / scale < 1e-9, `${v} differs at agent ${i}`);
  }
});

test('fixed seed is reproducible; agents spawn without overlap', () => {
  const run = () => { const s = new Simulation({ scene: 'A', sceneOptions: { doorWidth: 2.0 }, agents: 120, seed: 9, variant: 'counting' }); return s; };
  const a = run(), b = run();
  for (let i = 0; i < a.n; i++) for (let j = i + 1; j < a.n; j++) assert.ok(Math.hypot(a.px[i] - a.px[j], a.py[i] - a.py[j]) >= a.rad[i] + a.rad[j] - 1e-6, `overlap ${i},${j}`);
  assert.equal(a.runToCompletion(600), b.runToCompletion(600));
  assert.equal(a.evacuated, 120);
});

test('1.0 m door does not jam permanently at normal speed (regression: SDF wall normal)', () => {
  const s = new Simulation({ scene: 'A', sceneOptions: { doorWidth: 1.0 }, agents: 80, seed: 1, variant: 'sorted' });
  s.runToCompletion(400);
  assert.equal(s.aliveCount, 0, `${s.aliveCount} agents still inside after 400 s`);
});

test('closing every exit raises no-route without NaNs', () => {
  const s = new Simulation({ scene: 'B', agents: 300, seed: 2, variant: 'counting' });
  for (let e = 0; e < s.scene.exits.length; e++) s.setExit(e, false);
  assert.ok(s.noRoute);
  for (let i = 0; i < 400; i++) s.step();
  for (let i = 0; i < s.n; i++) assert.ok(Number.isFinite(s.px[i]) && Number.isFinite(s.py[i]), 'NaN position');
  assert.equal(s.evacuated, 0);
  assert.ok(s.unreachable() > 0);
});

test('exit toggle rebuilds routes within 0.5 s and reroutes', () => {
  const s = new Simulation({ scene: 'B', agents: 50, seed: 1 });
  const before = Float32Array.from(s.nav.dist);
  const ms = s.setExit(1, false);
  assert.ok(ms < 500, `route update took ${ms} ms`);
  let changed = 0; for (let i = 0; i < before.length; i++) if (before[i] < INF && Math.abs(before[i] - s.nav.dist[i]) > 1e-3) changed++;
  assert.ok(changed > 1000, 'distance field did not change after closing an exit');
});

test('fire spreads, is blocked by walls, and reroutes agents', () => {
  const s = new Simulation({ scene: 'B', agents: 200, seed: 3, fire: true, params: { fireSpreadP: 0.2 } });
  const r0 = s.routeUpdates;
  for (let i = 0; i < 20 / s.p.dt; i++) s.step();
  assert.ok(s.hazard.burningCount() + s.hazard.state.filter(v => v === 2).length > 10, 'fire did not spread');
  for (let i = 0; i < s.hazard.n; i++) if (s.hazard.blocked[i]) assert.equal(s.hazard.state[i], 0, 'wall cell burned');
  assert.ok(s.routeUpdates > r0, 'fire never triggered a route update');
});

test('maze: agents reach the exit through the corridors', () => {
  const s = new Simulation({ scene: 'MAZE', agents: 60, seed: 1, variant: 'sorted' });
  s.runToCompletion(400);
  assert.equal(s.aliveCount, 0, `${s.aliveCount} agents left in the maze`);
});

test('VR participant is avoided as a static obstacle', () => {
  const s = new Simulation({ scene: 'A', agents: 1, seed: 1, variant: 'brute' });
  s.px[0] = 12; s.py[0] = 12; s.vx[0] = 0; s.vy[0] = 0;
  s.computeForces(); const free = s.fx[0];
  s.user = { x: 12.4, y: 12, r: 0.3 }; s.computeForces();
  assert.ok(s.fx[0] < free - 100, 'user did not repel the agent');
});

test('agent caught in a doorway when the exit closes escapes the new wall', () => {
  const s = new Simulation({ scene: 'A', sceneOptions: { doorWidth: 1.2 }, agents: 1, seed: 1, variant: 'brute' });
  s.px[0] = 22.1; s.py[0] = 12; s.vx[0] = 0; s.vy[0] = 0; // centre of the door slab
  s.setExit(0, false);
  for (let i = 0; i < 400; i++) s.step();
  assert.ok(s.nav.sample(s.nav.sdf, s.px[0], s.py[0]) > 0.1, `agent still inside the wall at x=${s.px[0]}`);
});

if (failed) { console.log(`${failed} test(s) failed`); process.exit(1); }
console.log('engine tests: PASS');
