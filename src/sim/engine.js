// Social-force crowd simulator (Helbing & Molnar 1995; Helbing, Farkas & Vicsek 2000).
// CPU reference implementation. The WebGPU backend (src/gpu/webgpuSim.js) implements the same
// equations; both share scenes, fields, parameters and the fire CA in this folder.
//
//  F_goal = m (v0 e - v) / tau
//  F_ij   = [A exp((r_ij - d)/B) + k g(r_ij - d)] n_ij + kappa g(r_ij - d) (dv_t) t_ij
//  F_wall = [A exp((r_i - d_w)/B) + k g(r_i - d_w)] n_w - kappa g(r_i - d_w) (v_i . t_w) t_w
//  g(x) = max(x, 0). Semi-implicit Euler: v += dt F/m, clamp |v|, x += dt v.

import { buildScene } from './scenes.js';
import { NavGrid, Hazard, INF, inRect } from './fields.js';

export const DEFAULT_PARAMS = Object.freeze({
  mass: 80, tau: 0.5, A: 2000, B: 0.08, k: 1.2e5, kappa: 2.4e5,
  radiusMin: 0.25, radiusMax: 0.35, v0: 1.3, v0Spread: 0.1,
  cutoff: 1.0, dt: 0.005, speedClampFactor: 2.0,
  // environment
  routeClearance: 0.2, dangerRadius: 2.0, dangerCost: 6, smokeCost: 4,
  hazardInterval: 0.25, flowInterval: 0.5,
  fireSpreadP: 0.03, fireLifetime: 40, // p = 0.03 per 0.25 s hazard step: a classroom burns through in about a minute
  smokeDiffusion: 0.25, smokeEmission: 0.8, smokeDecay: 0.02, smokeSpeedFloor: 0.2,
  maxStepsPerFrame: 8,
});

export const VARIANTS = { brute: 'A: brute force', sorted: 'B: uniform grid + sort', counting: 'C: counting-sort grid' };

export function mulberry32(seed) {
  let t = seed >>> 0;
  return () => { t = (t + 0x6D2B79F5) | 0; let r = Math.imul(t ^ (t >>> 15), 1 | t); r = (r + Math.imul(r ^ (r >>> 7), 61 | r)) ^ r; return ((r ^ (r >>> 14)) >>> 0) / 4294967296; };
}

export class Simulation {
  /**
   * @param {object} o  scene, sceneOptions, agents, variant, density ('uniform'|'packed'),
   *                    seed, fire (bool), smoke (bool), params (overrides)
   */
  constructor(o = {}) {
    this.opts = { scene: 'A', sceneOptions: {}, agents: 400, variant: 'sorted', density: 'uniform', seed: 1, fire: false, smoke: false, ...o };
    this.p = { ...DEFAULT_PARAMS, ...(o.params || {}) };
    this.listeners = new Set();
    this.reset();
  }

  reset() {
    const o = this.opts, p = this.p;
    this.scene = buildScene(o.scene, o.sceneOptions);
    this.nav = new NavGrid(this.scene);
    this.exitOpen = this.scene.exits.map(() => true);
    if (o.exitOpen) o.exitOpen.forEach((v, i) => { if (i < this.exitOpen.length) this.exitOpen[i] = v; });
    this.nav.buildSdf(this.exitOpen);
    this.hazard = new Hazard(this.scene, this.nav, p, o.seed);
    this.time = 0; this.steps = 0; this.accumulator = 0;
    this.hazardClock = 0; this.flowClock = 0; this.flowDirty = false;
    this.routeUpdates = 0; this.hazardUpdates = 0; this.lastRouteMs = 0;
    this.exitCounts = this.scene.exits.map(() => 0);
    this.exitLog = []; // [time, exitId]
    this.events = [];
    this.timing = { neighbour: 0, force: 0, integrate: 0, hazard: 0, flow: 0, step: 0 };
    this.occupancy = { max: 0, mean: 0 };
    this.user = null; // VR participant as a static obstacle {x, y, r}
    this.fireOn = false;
    this.rebuildRoutes();
    this.spawn(o.agents, o.density, o.seed);
    if (o.fire) this.setFire(true);
    this.allocNeighbourStructures();
    this.buildWallLists();
    this.emit('reset');
  }

  on(fn) { this.listeners.add(fn); return () => this.listeners.delete(fn); }
  emit(type, data) { for (const fn of this.listeners) fn(type, data); }

  // ---------------------------------------------------------------- spawning
  spawn(count, density, seed) {
    const { nav, p } = this, rand = mulberry32(seed * 7919 + 17);
    const spacing = 2 * p.radiusMax + 0.04;
    const cand = [];
    for (const r of this.scene.interior)
      for (let y = r.y0 + spacing / 2; y < r.y1; y += spacing)
        for (let x = r.x0 + spacing / 2; x < r.x1; x += spacing) {
          const jx = x + (rand() - 0.5) * 0.02, jy = y + (rand() - 0.5) * 0.02;
          if (nav.sample(nav.sdf, jx, jy) > p.radiusMax + 0.05 && nav.dist[nav.cellOf(jx, jy)] < INF && nav.sinkId[nav.cellOf(jx, jy)] < 0) cand.push([jx, jy]);
        }
    // Fisher-Yates shuffle with the seeded RNG (uniform), or nearest-to-exit first (packed)
    for (let i = cand.length - 1; i > 0; i--) { const j = Math.floor(rand() * (i + 1)); [cand[i], cand[j]] = [cand[j], cand[i]]; }
    if (density === 'packed') cand.sort((a, b) => nav.dist[nav.cellOf(a[0], a[1])] - nav.dist[nav.cellOf(b[0], b[1])]);
    const n = Math.min(count, cand.length);
    this.requested = count; this.n = n;
    this.px = new Float32Array(n); this.py = new Float32Array(n);
    this.vx = new Float32Array(n); this.vy = new Float32Array(n);
    this.rad = new Float32Array(n); this.v0 = new Float32Array(n);
    this.alive = new Uint8Array(n); this.exitTime = new Float32Array(n).fill(-1);
    this.casualty = new Uint8Array(n); this.exposure = new Float32Array(n);
    this.fx = new Float32Array(n); this.fy = new Float32Array(n);
    for (let i = 0; i < n; i++) {
      this.px[i] = cand[i][0]; this.py[i] = cand[i][1];
      this.rad[i] = p.radiusMin + rand() * (p.radiusMax - p.radiusMin);
      this.v0[i] = p.v0 * (1 + (rand() * 2 - 1) * p.v0Spread);
      this.alive[i] = 1;
    }
    this.aliveCount = n; this.evacuated = 0; this.casualties = 0; this.evacuationTime = null;
  }

  // ---------------------------------------------------------------- environment events
  setFire(on) {
    this.fireOn = on;
    if (on) { for (const f of this.scene.fireOrigins || [this.scene.fireOrigin]) this.hazard.ignite(f.x, f.y); }
    else this.hazard.clear();
    this.events.push({ t: this.time, type: on ? 'fire-on' : 'fire-off' });
    this.rebuildRoutes();
  }
  igniteAt(x, y) { this.fireOn = true; this.hazard.ignite(x, y); this.rebuildRoutes(); }
  setSmoke(on) { this.opts.smoke = on; if (!on) this.hazard.smoke.fill(0); }

  setExit(id, open) {
    if (this.exitOpen[id] === open) return this.lastRouteMs;
    this.exitOpen[id] = open;
    this.nav.buildSdf(this.exitOpen);
    this.hazard.rebuildLinks();
    this.buildWallLists();
    const ms = this.rebuildRoutes();
    this.events.push({ t: this.time, type: open ? 'exit-open' : 'exit-close', exit: id, routeMs: ms });
    this.emit('exit', { id, open, routeMs: ms });
    return ms;
  }
  toggleExit(id) { return this.setExit(id, !this.exitOpen[id]); }

  /** Rebuild cost grid + distance field + directions. Returns wall-clock milliseconds. */
  rebuildRoutes() {
    const t0 = now();
    this.nav.buildCost(this.fireOn ? this.hazard : null, this.p);
    if (this.flowBackend) this.flowBackend(this.nav, this.exitOpen);
    else this.nav.buildDistance(this.exitOpen);
    this.lastRouteMs = now() - t0;
    this.routeUpdates++;
    this.flowDirty = false;
    this.noRoute = !this.exitOpen.some(Boolean);
    this.emit('routes');
    return this.lastRouteMs;
  }

  // ---------------------------------------------------------------- neighbour search
  allocNeighbourStructures() {
    const p = this.p;
    this.gcell = p.cutoff;
    this.gw = Math.ceil(this.scene.width / this.gcell);
    this.gh = Math.ceil(this.scene.height / this.gcell);
    this.gn = this.gw * this.gh;
    const n = this.n;
    this.cellOfAgent = new Int32Array(n);
    this.cellStart = new Int32Array(this.gn + 1);
    this.cellEnd = new Int32Array(this.gn);
    this.cellCount = new Int32Array(this.gn);
    this.sortKeys = new Float64Array(n);
    this.sortedIdx = new Int32Array(n);
    this.rank = new Int32Array(n);
    // variant C reordered copies
    this.sx = new Float32Array(n); this.sy = new Float32Array(n); this.svx = new Float32Array(n); this.svy = new Float32Array(n); this.srad = new Float32Array(n); this.sid = new Int32Array(n);
  }
  /** Per neighbour-grid cell, the wall rectangles (walls + closed doors) within the cutoff (CSR). */
  buildWallLists() {
    const rects = [...this.scene.walls, ...this.scene.exits.filter(e => !this.exitOpen[e.id]).map(e => e.door)];
    this.wallRects = new Float32Array(rects.length * 4);
    rects.forEach((r, i) => this.wallRects.set([r.x0, r.y0, r.x1, r.y1], i * 4));
    const lists = Array.from({ length: this.gn }, () => []), cut = this.p.cutoff, gc = this.gcell;
    rects.forEach((r, i) => {
      const cx0 = Math.max(0, Math.floor((r.x0 - cut) / gc)), cx1 = Math.min(this.gw - 1, Math.floor((r.x1 + cut) / gc));
      const cy0 = Math.max(0, Math.floor((r.y0 - cut) / gc)), cy1 = Math.min(this.gh - 1, Math.floor((r.y1 + cut) / gc));
      for (let y = cy0; y <= cy1; y++) for (let x = cx0; x <= cx1; x++) lists[y * this.gw + x].push(i);
    });
    this.wallStart = new Int32Array(this.gn + 1);
    for (let c = 0; c < this.gn; c++) this.wallStart[c + 1] = this.wallStart[c] + lists[c].length;
    this.wallIdx = new Int32Array(this.wallStart[this.gn]);
    lists.forEach((l, c) => this.wallIdx.set(l, this.wallStart[c]));
    this.wallsVersion = (this.wallsVersion || 0) + 1;
  }

  gridCell(x, y) {
    let cx = Math.floor(x / this.gcell), cy = Math.floor(y / this.gcell);
    cx = cx < 0 ? 0 : cx >= this.gw ? this.gw - 1 : cx; cy = cy < 0 ? 0 : cy >= this.gh ? this.gh - 1 : cy;
    return cy * this.gw + cx;
  }

  /** Variant B: key = cell id, sort (key, index) pairs, then find cell start/end. */
  buildSorted() {
    const n = this.n, keys = this.sortKeys, SENT = this.gn;
    for (let i = 0; i < n; i++) { const c = this.alive[i] ? this.gridCell(this.px[i], this.py[i]) : SENT; keys[i] = c * 262144 + i; }
    keys.sort();
    this.cellStart.fill(0); this.cellEnd.fill(0);
    let live = 0;
    for (let k = 0; k < n; k++) {
      const c = Math.floor(keys[k] / 262144), i = keys[k] - c * 262144;
      this.sortedIdx[k] = i;
      if (c === SENT) continue;
      live = k + 1;
      if (k === 0 || Math.floor(keys[k - 1] / 262144) !== c) this.cellStart[c] = k;
      if (k === n - 1 || Math.floor(keys[k + 1] / 262144) !== c) this.cellEnd[c] = k + 1;
    }
    this.liveSorted = live;
  }

  /** Variant C: histogram with per-agent rank, exclusive scan, scatter agent data into sorted arrays. */
  buildCounting() {
    const n = this.n, cnt = this.cellCount, start = this.cellStart;
    cnt.fill(0);
    let m = 0;
    for (let i = 0; i < n; i++) {
      if (!this.alive[i]) { this.cellOfAgent[i] = -1; continue; }
      const c = this.gridCell(this.px[i], this.py[i]);
      this.cellOfAgent[i] = c; this.rank[i] = cnt[c]++; m++;
    }
    start[0] = 0;
    let maxOcc = 0, occupied = 0;
    for (let c = 0; c < this.gn; c++) { start[c + 1] = start[c] + cnt[c]; if (cnt[c] > maxOcc) maxOcc = cnt[c]; if (cnt[c]) occupied++; }
    for (let i = 0; i < n; i++) {
      const c = this.cellOfAgent[i]; if (c < 0) continue;
      const dst = start[c] + this.rank[i];
      this.sx[dst] = this.px[i]; this.sy[dst] = this.py[i]; this.svx[dst] = this.vx[i]; this.svy[dst] = this.vy[i]; this.srad[dst] = this.rad[i]; this.sid[dst] = i;
    }
    this.occupancy = { max: maxOcc, mean: occupied ? m / occupied : 0 };
  }

  // ---------------------------------------------------------------- forces
  /** Goal + wall force for agent i into (this._fx, this._fy). */
  selfForces(i) {
    const p = this.p, nav = this.nav;
    const x = this.px[i], y = this.py[i], vx = this.vx[i], vy = this.vy[i], r = this.rad[i];
    let ex = nav.sample(nav.dirX, x, y), ey = nav.sample(nav.dirY, x, y);
    const el = Math.hypot(ex, ey);
    if (el > 1e-6) { ex /= el; ey /= el; } else { ex = 0; ey = 0; }
    let v0 = this.v0[i];
    if (this.opts.smoke) { const s = this.hazard.smoke[this.hazard.cellAt(x, y)]; v0 *= Math.max(p.smokeSpeedFloor, 1 - s); }
    let fx = p.mass * (v0 * ex - vx) / p.tau, fy = p.mass * (v0 * ey - vy) / p.tau;
    // wall force: summed over every wall rectangle near the agent (Helbing). Each wall contributes
    // along its own normal from the closest point. A single SDF distance + gradient was tried first and
    // rejected: in front of a door gap the two jambs merge into one normal pointing straight back
    // (about 375 N against a 208 N goal force), so agents could not enter a 1 m door.
    const c = this.gridCell(x, y), ws = this.wallStart, wi = this.wallIdx, wr = this.wallRects;
    for (let q = ws[c], e = ws[c + 1]; q < e; q++) {
      const o = wi[q] * 4, x0 = wr[o], y0 = wr[o + 1], x1 = wr[o + 2], y1 = wr[o + 3];
      const cx = x < x0 ? x0 : x > x1 ? x1 : x, cy = y < y0 ? y0 : y > y1 ? y1 : y;
      let dx = x - cx, dy = y - cy, d = Math.hypot(dx, dy), nx, ny;
      if (d < 1e-9) { // centre inside the wall rectangle: push out through the nearest face
        const l = x - x0, rr = x1 - x, t = y - y0, b = y1 - y, m = Math.min(l, rr, t, b);
        nx = m === l ? -1 : m === rr ? 1 : 0; ny = m === t ? -1 : m === b ? 1 : 0; if (nx && ny) ny = 0; d = -m;
      } else { if (d >= p.cutoff) continue; nx = dx / d; ny = dy / d; }
      const over = r - d, g = over > 0 ? over : 0;
      const mag = p.A * Math.exp(over / p.B) + p.k * g;
      fx += mag * nx; fy += mag * ny;
      if (g > 0) { const tx = -ny, ty = nx, vt = vx * tx + vy * ty; fx -= p.kappa * g * vt * tx; fy -= p.kappa * g * vt * ty; }
    }
    // VR participant as a static agent
    const u = this.user;
    if (u) {
      const dx = x - u.x, dy = y - u.y, dd = Math.hypot(dx, dy);
      if (dd < p.cutoff && dd > 1e-6) {
        const nx = dx / dd, ny = dy / dd, over = r + u.r - dd, g = over > 0 ? over : 0;
        const mag = p.A * Math.exp(over / p.B) + p.k * g;
        fx += mag * nx; fy += mag * ny;
        if (g > 0) { const tx = -ny, ty = nx, dvt = -(vx * tx + vy * ty); fx += p.kappa * g * dvt * tx; fy += p.kappa * g * dvt * ty; }
      }
    }
    this._fx = fx; this._fy = fy;
  }

  computeForces() {
    const n = this.n, p = this.p, A = p.A, B = p.B, K = p.k, KAPPA = p.kappa, cut2 = p.cutoff * p.cutoff;
    const variant = this.opts.variant;
    const t0 = now();
    if (variant === 'sorted') this.buildSorted();
    else if (variant === 'counting') this.buildCounting();
    const t1 = now();
    const PX = variant === 'counting' ? this.sx : this.px, PY = variant === 'counting' ? this.sy : this.py;
    const VX = variant === 'counting' ? this.svx : this.vx, VY = variant === 'counting' ? this.svy : this.vy;
    const R = variant === 'counting' ? this.srad : this.rad;
    const gw = this.gw, gh = this.gh, gc = this.gcell;
    const pairInto = (xi, yi, vxi, vyi, ri, j) => {
      const dx = xi - PX[j], dy = yi - PY[j], d2 = dx * dx + dy * dy;
      if (d2 >= cut2 || d2 < 1e-12) return;
      const d = Math.sqrt(d2), nx = dx / d, ny = dy / d, over = ri + R[j] - d, g = over > 0 ? over : 0;
      const mag = A * Math.exp(over / B) + K * g;
      let fx = mag * nx, fy = mag * ny;
      if (g > 0) { const tx = -ny, ty = nx, dvt = (VX[j] - vxi) * tx + (VY[j] - vyi) * ty; fx += KAPPA * g * dvt * tx; fy += KAPPA * g * dvt * ty; }
      this._fx += fx; this._fy += fy;
    };
    // the force body is identical across variants; only the neighbour iteration differs
    for (let i = 0; i < n; i++) {
      if (!this.alive[i]) { this.fx[i] = 0; this.fy[i] = 0; continue; }
      this.selfForces(i);
      const xi = this.px[i], yi = this.py[i], vxi = this.vx[i], vyi = this.vy[i], ri = this.rad[i];
      if (variant === 'brute') {
        for (let j = 0; j < n; j++) if (j !== i && this.alive[j]) pairInto(xi, yi, vxi, vyi, ri, j);
      } else {
        let cx = Math.floor(xi / gc), cy = Math.floor(yi / gc);
        cx = cx < 0 ? 0 : cx >= gw ? gw - 1 : cx; cy = cy < 0 ? 0 : cy >= gh ? gh - 1 : cy;
        for (let yy = cy - 1; yy <= cy + 1; yy++) {
          if (yy < 0 || yy >= gh) continue;
          for (let xx = cx - 1; xx <= cx + 1; xx++) {
            if (xx < 0 || xx >= gw) continue;
            const c = yy * gw + xx;
            if (variant === 'sorted') {
              const s = this.cellStart[c], e = this.cellEnd[c];
              for (let k = s; k < e; k++) { const j = this.sortedIdx[k]; if (j !== i) pairInto(xi, yi, vxi, vyi, ri, j); }
            } else {
              const s = this.cellStart[c], e = this.cellStart[c + 1];
              for (let k = s; k < e; k++) if (this.sid[k] !== i) pairInto(xi, yi, vxi, vyi, ri, k);
            }
          }
        }
      }
      this.fx[i] = this._fx; this.fy[i] = this._fy;
    }
    const t2 = now();
    this.timing.neighbour += t1 - t0; this.timing.force += t2 - t1;
  }

  integrate(dt) {
    const p = this.p, nav = this.nav, n = this.n, invM = 1 / p.mass;
    const sinkRects = this.scene.exits.map(e => e.sink);
    for (let i = 0; i < n; i++) {
      if (!this.alive[i]) continue;
      let vx = this.vx[i] + dt * this.fx[i] * invM, vy = this.vy[i] + dt * this.fy[i] * invM;
      const vmax = p.speedClampFactor * this.v0[i], sp = Math.hypot(vx, vy);
      if (sp > vmax) { vx *= vmax / sp; vy *= vmax / sp; }
      let x = this.px[i] + dt * vx, y = this.py[i] + dt * vy;
      const sNew = nav.sample(nav.sdf, x, y);
      // never move deeper into a wall; moves that increase the wall distance are allowed, so an agent
      // caught in a doorway when the exit closes can leave the new wall instead of freezing there
      if (sNew < 0.02 && sNew < nav.sample(nav.sdf, this.px[i], this.py[i])) { x = this.px[i]; y = this.py[i]; vx *= 0.1; vy *= 0.1; }
      this.px[i] = x; this.py[i] = y; this.vx[i] = vx; this.vy[i] = vy;
      // exit check
      for (let e = 0; e < sinkRects.length; e++) {
        if (this.exitOpen[e] && inRect(x, y, sinkRects[e])) {
          this.alive[i] = 0; this.exitTime[i] = this.time; this.evacuated++; this.aliveCount--; this.exitCounts[e]++; this.exitLog.push([this.time, e]);
          break;
        }
      }
      // hazard exposure and casualty flag (model assumption, not a prediction of harm)
      if (this.alive[i] && this.fireOn) {
        const hid = this.hazard.cellAt(x, y);
        if (this.hazard.danger[hid] > 0.5) this.exposure[i] += dt;
        if (this.hazard.state[hid] === 1) { this.alive[i] = 0; this.casualty[i] = 1; this.casualties++; this.aliveCount--; }
      }
    }
  }

  /** One fixed time step: hazard / flow (on their own clocks), forces, integration. */
  /** Environment update on its own clocks (the "stream 2" work): fire CA, smoke, flow recompute. */
  envUpdate(dt) {
    const p = this.p;
    let hazardChanged = false, routesChanged = false;
    this.hazardClock += dt; this.flowClock += dt;
    if (this.fireOn && this.hazardClock >= p.hazardInterval) {
      const th = now();
      if (this.hazard.step(this.hazardClock, this.opts.smoke)) this.flowDirty = true;
      if (this.opts.smoke) this.flowDirty = true;
      this.hazardClock = 0; this.hazardUpdates++; hazardChanged = true;
      this.timing.hazard += now() - th;
    }
    if (this.flowDirty && this.flowClock >= p.flowInterval) {
      const tf = now(); this.rebuildRoutes(); this.flowClock = 0; this.timing.flow += now() - tf; routesChanged = true;
    }
    return { hazardChanged, routesChanged };
  }

  step() {
    const p = this.p, dt = p.dt, t0 = now();
    this.envUpdate(dt);
    this.computeForces();
    const ti = now();
    this.integrate(dt);
    this.timing.integrate += now() - ti;
    this.time += dt; this.steps++;
    if (this.evacuationTime === null && this.aliveCount === 0) { this.evacuationTime = this.time; this.emit('done', { time: this.time }); }
    this.timing.step += now() - t0;
  }

  /** Accumulator loop: advance by frameSeconds of wall time without changing physics. */
  advance(frameSeconds) {
    this.accumulator += Math.min(frameSeconds, 0.1);
    let steps = 0;
    const t0 = now(), budget = this.p.frameBudgetMs ?? 12;
    while (this.accumulator >= this.p.dt && steps < this.p.maxStepsPerFrame && (steps === 0 || now() - t0 < budget)) { this.step(); this.accumulator -= this.p.dt; steps++; }
    this.capHit = this.accumulator >= this.p.dt;
    if (this.capHit) this.accumulator = 0; // run slower than real time instead of spiralling
    return steps;
  }

  /** Run headless until everyone is out (or maxTime). */
  runToCompletion(maxTime = 600) { while (this.aliveCount > 0 && this.time < maxTime) this.step(); return this.evacuationTime ?? this.time; }

  resetTiming() { for (const k in this.timing) this.timing[k] = 0; }

  /** Density on 1 m cells with a 3x3 blur (agents / m^2). */
  densityGrid(out) {
    const w = Math.ceil(this.scene.width), h = Math.ceil(this.scene.height);
    const raw = new Float32Array(w * h);
    for (let i = 0; i < this.n; i++) if (this.alive[i]) { const x = Math.min(w - 1, Math.max(0, this.px[i] | 0)), y = Math.min(h - 1, Math.max(0, this.py[i] | 0)); raw[y * w + x]++; }
    const res = out && out.length === w * h ? out : new Float32Array(w * h);
    let max = 0;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      let s = 0, c = 0;
      for (let dy = -1; dy <= 1; dy++) for (let dx = -1; dx <= 1; dx++) { const nx = x + dx, ny = y + dy; if (nx >= 0 && ny >= 0 && nx < w && ny < h) { s += raw[ny * w + nx] * (dx || dy ? 0.5 : 1); c += dx || dy ? 0.5 : 1; } }
      res[y * w + x] = s / c; if (raw[y * w + x] > max) max = raw[y * w + x];
    }
    return { grid: res, w, h, peak: max };
  }

  unreachable() {
    let c = 0; const nav = this.nav;
    for (let i = 0; i < this.n; i++) if (this.alive[i] && nav.dist[nav.cellOf(this.px[i], this.py[i])] >= INF) c++;
    return c;
  }

  metrics() {
    const steps = Math.max(1, this.stepsSinceTiming || this.steps);
    return {
      time: this.time, steps: this.steps, agents: this.n, requested: this.requested, alive: this.aliveCount,
      evacuated: this.evacuated, casualties: this.casualties, evacuationTime: this.evacuationTime,
      exitCounts: [...this.exitCounts], exitOpen: [...this.exitOpen], routeUpdates: this.routeUpdates,
      hazardUpdates: this.hazardUpdates, lastRouteMs: this.lastRouteMs, noRoute: this.noRoute,
      burning: this.fireOn ? this.hazard.burningCount() : 0, occupancy: this.occupancy, capHit: !!this.capHit,
    };
  }
}

const now = typeof performance !== 'undefined' ? () => performance.now() : () => Date.now();
