// Static and dynamic grid fields shared by the CPU reference and the WebGPU backend.
//  - NavGrid: wall SDF (signed distance, metres), cost grid, distance-to-exit and flow direction.
//  - Hazard: fire cellular automaton (unburned / burning / burnt) and an optional smoke scalar field.
// All grids are flat row-major typed arrays, one value per cell.

export const INF = 1e9;
const SDF_CLAMP = 3.0;

export function rectDistance(px, py, r) {
  const dx = Math.max(r.x0 - px, 0, px - r.x1);
  const dy = Math.max(r.y0 - py, 0, py - r.y1);
  if (dx === 0 && dy === 0) return -Math.min(px - r.x0, r.x1 - px, py - r.y0, r.y1 - py); // inside: negative
  return Math.hypot(dx, dy);
}
export const inRect = (x, y, r) => x >= r.x0 && x <= r.x1 && y >= r.y0 && y <= r.y1;

// Deterministic integer hash -> [0, 1). Used for the fire CA so every backend draws the same numbers.
export function hash01(a, b, c) {
  let h = (a * 374761393 + b * 668265263 + c * 2147483647) | 0;
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

export class NavGrid {
  constructor(scene) {
    this.scene = scene;
    this.cell = scene.cell;
    this.w = Math.ceil(scene.width / this.cell);
    this.h = Math.ceil(scene.height / this.cell);
    this.n = this.w * this.h;
    this.sdf = new Float32Array(this.n);
    this.cost = new Float32Array(this.n);
    this.dist = new Float32Array(this.n);
    this.dirX = new Float32Array(this.n);
    this.dirY = new Float32Array(this.n);
    this.sinkId = new Int8Array(this.n).fill(-1);
    this.interior = new Uint8Array(this.n);
    for (let y = 0; y < this.h; y++) for (let x = 0; x < this.w; x++) {
      const cx = (x + 0.5) * this.cell, cy = (y + 0.5) * this.cell, id = y * this.w + x;
      if (scene.interior.some(r => inRect(cx, cy, r))) this.interior[id] = 1;
      scene.exits.forEach(e => { if (inRect(cx, cy, e.sink)) this.sinkId[id] = e.id; });
    }
  }

  /** Recompute the wall SDF for the given set of closed exits (closed doors behave as walls). */
  buildSdf(exitOpen) {
    const rects = [...this.scene.walls, ...this.scene.exits.filter(e => !exitOpen[e.id]).map(e => e.door)];
    this.sdf.fill(SDF_CLAMP);
    const { cell, w, h } = this;
    for (const r of rects) {
      const gx0 = Math.max(0, Math.floor((r.x0 - SDF_CLAMP) / cell)), gx1 = Math.min(w - 1, Math.ceil((r.x1 + SDF_CLAMP) / cell));
      const gy0 = Math.max(0, Math.floor((r.y0 - SDF_CLAMP) / cell)), gy1 = Math.min(h - 1, Math.ceil((r.y1 + SDF_CLAMP) / cell));
      for (let y = gy0; y <= gy1; y++) for (let x = gx0; x <= gx1; x++) {
        const d = rectDistance((x + 0.5) * cell, (y + 0.5) * cell, r), id = y * w + x;
        if (d < this.sdf[id]) this.sdf[id] = d;
      }
    }
    // Domain boundary acts as a wall too.
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const cx = (x + 0.5) * cell, cy = (y + 0.5) * cell, id = y * w + x;
      const b = Math.min(cx, cy, this.scene.width - cx, this.scene.height - cy);
      if (b < this.sdf[id]) this.sdf[id] = b;
    }
  }

  /** Bilinear sample of a cell-centred field. */
  sample(field, px, py) {
    const fx = px / this.cell - 0.5, fy = py / this.cell - 0.5;
    let x0 = Math.floor(fx), y0 = Math.floor(fy);
    const tx = fx - x0, ty = fy - y0;
    const w = this.w, h = this.h;
    const cx0 = x0 < 0 ? 0 : x0 >= w ? w - 1 : x0, cx1 = x0 + 1 < 0 ? 0 : x0 + 1 >= w ? w - 1 : x0 + 1;
    const cy0 = y0 < 0 ? 0 : y0 >= h ? h - 1 : y0, cy1 = y0 + 1 < 0 ? 0 : y0 + 1 >= h ? h - 1 : y0 + 1;
    const a = field[cy0 * w + cx0], b = field[cy0 * w + cx1], c = field[cy1 * w + cx0], d = field[cy1 * w + cx1];
    return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
  }
  cellOf(px, py) {
    const x = Math.min(this.w - 1, Math.max(0, Math.floor(px / this.cell)));
    const y = Math.min(this.h - 1, Math.max(0, Math.floor(py / this.cell)));
    return y * this.w + x;
  }

  /**
   * Cost grid: walls and closed exits are impassable, burning cells are impassable,
   * cells within the danger radius of fire and smoky cells get extra cost, and a small
   * wall-proximity penalty keeps routes off the walls.
   */
  buildCost(hazard, params) {
    const { w, h, cell } = this;
    const clearance = params.routeClearance;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const id = y * w + x, s = this.sdf[id];
      if (s < clearance) { this.cost[id] = INF; continue; }
      let c = 1 + 1.5 * Math.max(0, 0.6 - s);
      if (hazard) {
        const hid = hazard.cellAt((x + 0.5) * cell, (y + 0.5) * cell);
        if (hazard.state[hid] === 1) { this.cost[id] = INF; continue; }
        c += hazard.danger[hid] * params.dangerCost + hazard.smoke[hid] * params.smokeCost;
      }
      this.cost[id] = c;
    }
  }

  /** Distance-to-exit by Dijkstra (8-neighbour) on the CPU, then the direction field. */
  buildDistance(exitOpen) {
    const { w, h, n, cost } = this;
    if (!this.dist64 || this.dist64.length !== n) this.dist64 = new Float64Array(n);
    const dist = this.dist64; // float64 working copy: float32 rounding breaks the stale-entry test
    dist.fill(INF);
    const heap = new MinHeap(n);
    for (let id = 0; id < n; id++) {
      const s = this.sinkId[id];
      if (s >= 0 && exitOpen[s] && cost[id] < INF) { dist[id] = 0; heap.push(id, 0); }
    }
    const D = [[1, 0, 1], [-1, 0, 1], [0, 1, 1], [0, -1, 1], [1, 1, Math.SQRT2], [-1, 1, Math.SQRT2], [1, -1, Math.SQRT2], [-1, -1, Math.SQRT2]];
    while (heap.size) {
      const id = heap.pop(); const d0 = dist[id];
      if (heap.lastKey > d0) continue; // stale entry
      const x = id % w, y = (id / w) | 0;
      for (const [dx, dy, step] of D) {
        const nx = x + dx, ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
        const nid = ny * w + nx;
        if (cost[nid] >= INF) continue;
        if (dx && dy && (cost[y * w + nx] >= INF || cost[ny * w + x] >= INF)) continue; // no corner cutting
        const nd = d0 + step * this.cell * 0.5 * (cost[id] + cost[nid]);
        if (nd < dist[nid]) { dist[nid] = nd; heap.push(nid, nd); }
      }
    }
    this.dist.set(dist);
    this.buildDirections();
  }

  /** Desired direction e = -grad(d), normalised. Unreachable cells get e = 0. */
  buildDirections() {
    const { w, h, dist, dirX, dirY } = this;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const id = y * w + x, d = dist[id];
      if (d >= INF) { dirX[id] = 0; dirY[id] = 0; continue; }
      // steepest-descent over the 8 neighbours, blended with a central-difference gradient
      let gx = 0, gy = 0;
      const l = x > 0 ? dist[id - 1] : INF, r = x < w - 1 ? dist[id + 1] : INF;
      const u = y > 0 ? dist[id - w] : INF, b = y < h - 1 ? dist[id + w] : INF;
      gx = (r < INF ? r : d) - (l < INF ? l : d);
      gy = (b < INF ? b : d) - (u < INF ? u : d);
      if (r >= INF && l >= INF) gx = 0;
      if (u >= INF && b >= INF) gy = 0;
      let len = Math.hypot(gx, gy);
      if (len < 1e-6) {
        let best = d, bx = 0, by = 0;
        for (let dy = -1; dy <= 1; dy++) for (let dx = -1; dx <= 1; dx++) {
          const nx = x + dx, ny = y + dy;
          if ((!dx && !dy) || nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
          const v = dist[ny * w + nx];
          if (v < best) { best = v; bx = dx; by = dy; }
        }
        gx = -bx; gy = -by; len = Math.hypot(gx, gy);
        if (len < 1e-6) {
          // sink cells: point outward (away from the building interior) so agents keep walking out
          dirX[id] = 0; dirY[id] = 0; continue;
        }
      }
      dirX[id] = -gx / len; dirY[id] = -gy / len;
    }
  }
}

class MinHeap {
  constructor(cap) { this.ids = new Int32Array(cap * 4 + 16); this.keys = new Float64Array(cap * 4 + 16); this.size = 0; this.lastKey = 0; }
  push(id, key) {
    if (this.size >= this.ids.length) { const ni = new Int32Array(this.ids.length * 2); ni.set(this.ids); this.ids = ni; const nk = new Float64Array(this.keys.length * 2); nk.set(this.keys); this.keys = nk; }
    let i = this.size++; const ids = this.ids, keys = this.keys;
    while (i > 0) { const p = (i - 1) >> 1; if (keys[p] <= key) break; ids[i] = ids[p]; keys[i] = keys[p]; i = p; }
    ids[i] = id; keys[i] = key;
  }
  pop() {
    const ids = this.ids, keys = this.keys, top = ids[0]; this.lastKey = keys[0];
    const id = ids[--this.size], key = keys[this.size];
    let i = 0;
    for (;;) {
      let c = 2 * i + 1; if (c >= this.size) break;
      if (c + 1 < this.size && keys[c + 1] < keys[c]) c++;
      if (keys[c] >= key) break;
      ids[i] = ids[c]; keys[i] = keys[c]; i = c;
    }
    ids[i] = id; keys[i] = key;
    return top;
  }
}

/**
 * Fire cellular automaton on a 0.5 m hazard grid plus an optional smoke field.
 * States: 0 = unburned, 1 = burning, 2 = burnt. Double-buffered updates; ignition uses
 * independent chances per burning 8-neighbour: P = 1 - (1 - p)^nb. Fire cannot cross
 * walls: neighbour links that pass through a wall are removed at construction time.
 * These are modelling simplifications, not fire physics.
 */
export class Hazard {
  constructor(scene, nav, params, seed) {
    this.cell = 0.5;
    this.w = Math.ceil(scene.width / this.cell);
    this.h = Math.ceil(scene.height / this.cell);
    this.n = this.w * this.h;
    this.state = new Uint8Array(this.n);
    this.next = new Uint8Array(this.n);
    this.burnTime = new Float32Array(this.n);
    this.smoke = new Float32Array(this.n);
    this.smokeNext = new Float32Array(this.n);
    this.danger = new Float32Array(this.n);
    this.blocked = new Uint8Array(this.n);
    this.links = new Uint8Array(this.n); // bit k set = neighbour k reachable (no wall in between)
    this.params = params; this.seed = seed; this.stepIndex = 0;
    this.nav = nav;
    this.rebuildLinks();
  }
  cellAt(px, py) {
    const x = Math.min(this.w - 1, Math.max(0, Math.floor(px / this.cell)));
    const y = Math.min(this.h - 1, Math.max(0, Math.floor(py / this.cell)));
    return y * this.w + x;
  }
  static OFFS = [[-1, -1], [0, -1], [1, -1], [-1, 0], [1, 0], [-1, 1], [0, 1], [1, 1]];
  rebuildLinks() {
    const { w, h, cell, nav } = this;
    const freeAt = (x, y) => nav.sample(nav.sdf, x, y) > 0.02;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const id = y * w + x, cx = (x + 0.5) * cell, cy = (y + 0.5) * cell;
      this.blocked[id] = freeAt(cx, cy) ? 0 : 1;
      let mask = 0;
      Hazard.OFFS.forEach(([dx, dy], k) => {
        const nx = x + dx, ny = y + dy;
        if (nx < 0 || ny < 0 || nx >= w || ny >= h) return;
        let ok = true;
        for (const t of [0.25, 0.5, 0.75]) if (!freeAt(cx + dx * cell * t, cy + dy * cell * t)) { ok = false; break; }
        if (ok) mask |= 1 << k;
      });
      this.links[id] = mask;
    }
  }
  ignite(px, py) {
    const id = this.cellAt(px, py);
    if (!this.blocked[id]) { this.state[id] = 1; this.burnTime[id] = 0; }
    this.updateDanger();
  }
  clear() { this.state.fill(0); this.burnTime.fill(0); this.smoke.fill(0); this.danger.fill(0); this.stepIndex = 0; }
  burningCount() { let c = 0; for (let i = 0; i < this.n; i++) if (this.state[i] === 1) c++; return c; }

  /** One hazard step of length dtH seconds. Returns true if the fire front changed. */
  step(dtH, smokeOn) {
    const { w, h, state, next, burnTime, params } = this;
    let changed = false;
    const p = params.fireSpreadP, life = params.fireLifetime;
    this.stepIndex++;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const id = y * w + x, s = state[id];
      if (this.blocked[id]) { next[id] = s; continue; }
      if (s === 1) {
        burnTime[id] += dtH;
        next[id] = burnTime[id] > life ? 2 : 1;
        if (next[id] === 2) changed = true;
      } else if (s === 0) {
        let nb = 0; const mask = this.links[id];
        for (let k = 0; k < 8; k++) if (mask & (1 << k)) { const [dx, dy] = Hazard.OFFS[k]; if (state[(y + dy) * w + x + dx] === 1) nb++; }
        if (nb) {
          const noIgnite = Math.pow(1 - p, nb);
          if (hash01(id, this.stepIndex, this.seed) > noIgnite) { next[id] = 1; burnTime[id] = 0; changed = true; } else next[id] = 0;
        } else next[id] = 0;
      } else next[id] = 2;
    }
    this.state.set(next);
    if (smokeOn) this.stepSmoke(dtH);
    else if (this.smoke[0] !== 0 || this.anySmoke) { this.smoke.fill(0); this.anySmoke = false; }
    if (changed) this.updateDanger();
    return changed;
  }
  /** Explicit diffusion with emission at burning cells and slow decay; s clamped to [0, 1]. */
  stepSmoke(dtH) {
    const { w, h, smoke, smokeNext, state, params } = this;
    const D = params.smokeDiffusion, emit = params.smokeEmission, decay = params.smokeDecay;
    const alpha = Math.min(0.2, D * dtH / (this.cell * this.cell));
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const id = y * w + x;
      if (this.blocked[id]) { smokeNext[id] = 0; continue; }
      const mask = this.links[id]; let sum = 0, cnt = 0;
      // 4-neighbour Laplacian via link bits 1 (up), 3 (left), 4 (right), 6 (down)
      if (mask & 2) { sum += smoke[id - w]; cnt++; }
      if (mask & 8) { sum += smoke[id - 1]; cnt++; }
      if (mask & 16) { sum += smoke[id + 1]; cnt++; }
      if (mask & 64) { sum += smoke[id + w]; cnt++; }
      let s = smoke[id] + alpha * (sum - cnt * smoke[id]);
      if (state[id] === 1) s += emit * dtH;
      s *= 1 - decay * dtH;
      smokeNext[id] = s < 0 ? 0 : s > 1 ? 1 : s;
    }
    smoke.set(smokeNext); this.anySmoke = true;
  }
  /** danger in [0, 1]: 1 at the fire front, falling linearly to 0 at the danger radius. */
  updateDanger() {
    const { w, h, state, danger, cell } = this;
    const R = this.params.dangerRadius, rc = Math.ceil(R / cell);
    danger.fill(0);
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      if (state[y * w + x] !== 1) continue;
      for (let dy = -rc; dy <= rc; dy++) for (let dx = -rc; dx <= rc; dx++) {
        const nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
        const v = 1 - Math.hypot(dx, dy) * cell / R; const nid = ny * w + nx;
        if (v > danger[nid]) danger[nid] = v;
      }
    }
  }
}
