// Scene definitions in metres. x grows right, y grows "down" on the floor plan
// (rendered as +z in 3D). Walls are axis-aligned rectangles. Each exit is a gap in
// a wall: when the exit is closed its `door` rectangle becomes a wall, and agents
// that reach its `sink` rectangle (just outside the building) count as evacuated.

const T = 0.2; // wall thickness

function hWall(y, x0, x1, gaps = []) {
  return splitSpan(x0, x1, gaps).map(([a, b]) => ({ x0: a, y0: y, x1: b, y1: y + T }));
}
function vWall(x, y0, y1, gaps = []) {
  return splitSpan(y0, y1, gaps).map(([a, b]) => ({ x0: x, y0: a, x1: x + T, y1: b }));
}
function splitSpan(a, b, gaps) {
  const out = [];
  let cursor = a;
  for (const [g0, g1] of [...gaps].sort((p, q) => p[0] - q[0])) {
    if (g0 > cursor) out.push([cursor, g0]);
    cursor = Math.max(cursor, g1);
  }
  if (cursor < b) out.push([cursor, b]);
  return out;
}

// Exit on a vertical wall at x (door spans y in [c - w/2, c + w/2]); side = +1 sink to the right, -1 to the left.
function vExit(id, name, x, c, w, side, margin) {
  const y0 = c - w / 2, y1 = c + w / 2;
  const sx0 = side > 0 ? x + T + 0.3 : x - margin, sx1 = side > 0 ? x + T + margin : x - 0.3;
  return { id, name, door: { x0: x, y0, x1: x + T, y1 }, sink: { x0: Math.min(sx0, sx1), y0: y0 - 1.5, x1: Math.max(sx0, sx1), y1: y1 + 1.5 }, width: w, gap: [y0, y1], axis: 'v', wallPos: x };
}
function hExit(id, name, y, c, w, side, margin) {
  const x0 = c - w / 2, x1 = c + w / 2;
  const sy0 = side > 0 ? y + T + 0.3 : y - margin, sy1 = side > 0 ? y + T + margin : y - 0.3;
  return { id, name, door: { x0, y0: y, x1, y1: y + T }, sink: { x0: x0 - 1.5, y0: Math.min(sy0, sy1), x1: x1 + 1.5, y1: Math.max(sy0, sy1) }, width: w, gap: [x0, x1], axis: 'h', wallPos: y };
}

/** Scene A: 20 m x 20 m validation room with one exit of configurable width. */
export function sceneA({ doorWidth = 1.2 } = {}) {
  const m = 2; // outside margin
  const exit = vExit(0, 'E1', m + 20, m + 10, doorWidth, +1, m);
  const walls = [
    ...hWall(m - T, m - T, m + 20 + T),
    ...hWall(m + 20, m - T, m + 20 + T),
    ...vWall(m - T, m, m + 20),
    ...vWall(m + 20, m, m + 20, [exit.gap]),
  ];
  return {
    id: 'A', name: 'Scene A - validation room', description: `20 m x 20 m room, one ${doorWidth.toFixed(1)} m exit`,
    width: 24, height: 24, cell: 0.1, walls, exits: [exit],
    interior: [{ x0: m, y0: m, x1: m + 20, y1: m + 20 }],
    fireOrigin: { x: m + 4, y: m + 4 }, recommendedAgents: 400, maxAgents: 1200,
  };
}

/** Scene B: college block with a central corridor, 9 rooms and 4 exits. */
export function sceneB() {
  const m = 2, W = 40, H = 26, x0 = m, y0 = m, x1 = m + W, y1 = m + H;
  const cy0 = y0 + 11, cy1 = y0 + 15; // corridor band (4 m)
  const exits = [
    vExit(0, 'E1 west', x0 - T, (cy0 + cy1) / 2, 2.4, -1, m),
    vExit(1, 'E2 east', x1, (cy0 + cy1) / 2, 2.4, +1, m),
    hExit(2, 'E3 north', y0 - T, x0 + 22, 1.8, -1, m),
    hExit(3, 'E4 south', y1, x0 + 36, 1.8, +1, m),
  ];
  const topSplits = [8, 16, 24, 32].map(v => x0 + v); // 5 rooms on the north side
  const botSplits = [10, 20, 30].map(v => x0 + v);     // 4 rooms on the south side
  const topDoors = [4, 12, 20, 28, 36].map(v => [x0 + v - 0.6, x0 + v + 0.6]);
  const botDoors = [5, 15, 25, 35].map(v => [x0 + v - 0.6, x0 + v + 0.6]);
  const walls = [
    ...hWall(y0 - T, x0 - T, x1 + T, [exits[2].gap]),
    ...hWall(y1, x0 - T, x1 + T, [exits[3].gap]),
    ...vWall(x0 - T, y0, y1, [exits[0].gap]),
    ...vWall(x1, y0, y1, [exits[1].gap]),
    ...hWall(cy0 - T, x0, x1, topDoors),
    ...hWall(cy1, x0, x1, botDoors),
    ...topSplits.flatMap(x => vWall(x, y0, cy0 - T)),
    ...botSplits.flatMap(x => vWall(x, cy1 + T, y1)),
  ];
  return {
    id: 'B', name: 'Scene B - college block', description: 'Corridor, 9 rooms, 4 exits',
    width: W + 2 * m, height: H + 2 * m, cell: 0.2, walls, exits,
    interior: [{ x0, y0, x1, y1 }],
    fireOrigin: { x: x0 + 12, y: y0 + 4 }, recommendedAgents: 800, maxAgents: 3000, // fire starts inside the second north classroom
  };
}

/** Scene C: large open hall with pillars and 6 exits, for scaling runs. */
export function sceneC({ size = 100 } = {}) {
  const m = 2, x0 = m, y0 = m, x1 = m + size, y1 = m + size;
  const w = 3;
  const exits = [
    hExit(0, 'E1 north-west', y0 - T, x0 + size * 0.25, w, -1, m),
    hExit(1, 'E2 north-east', y0 - T, x0 + size * 0.75, w, -1, m),
    hExit(2, 'E3 south-west', y1, x0 + size * 0.25, w, +1, m),
    hExit(3, 'E4 south-east', y1, x0 + size * 0.75, w, +1, m),
    vExit(4, 'E5 west', x0 - T, y0 + size * 0.5, w, -1, m),
    vExit(5, 'E6 east', x1, y0 + size * 0.5, w, +1, m),
  ];
  const walls = [
    ...hWall(y0 - T, x0 - T, x1 + T, [exits[0].gap, exits[1].gap]),
    ...hWall(y1, x0 - T, x1 + T, [exits[2].gap, exits[3].gap]),
    ...vWall(x0 - T, y0, y1, [exits[4].gap]),
    ...vWall(x1, y0, y1, [exits[5].gap]),
  ];
  const pitch = 16;
  for (let px = x0 + pitch / 2; px < x1 - 2; px += pitch)
    for (let py = y0 + pitch / 2; py < y1 - 2; py += pitch) walls.push({ x0: px - 0.6, y0: py - 0.6, x1: px + 0.6, y1: py + 0.6 });
  return {
    id: size > 100 ? 'CXL' : 'C', name: size > 100 ? `Scene C-XL - ${size} m hall` : 'Scene C - open hall', description: `${size} m x ${size} m hall, pillars, 6 exits`,
    width: size + 2 * m, height: size + 2 * m, cell: size > 100 ? 0.5 : 0.25, walls, exits,
    interior: [{ x0, y0, x1, y1 }],
    fireOrigin: { x: x0 + size * 0.5, y: y0 + size * 0.4 }, recommendedAgents: 5000, maxAgents: size > 100 ? 120000 : 20000,
  };
}

/** Maze scene used by the flow-field test (Phase 5 "done when"). */
export function sceneMaze() {
  const m = 2, S = 20, x0 = m, y0 = m, x1 = m + S, y1 = m + S;
  const exit = vExit(0, 'E1', x1, y1 - 2, 1.6, +1, m);
  const walls = [
    ...hWall(y0 - T, x0 - T, x1 + T), ...hWall(y1, x0 - T, x1 + T),
    ...vWall(x0 - T, y0, y1), ...vWall(x1, y0, y1, [exit.gap]),
    ...vWall(x0 + 5, y0, y1 - 3), ...vWall(x0 + 10, y0 + 3, y1), ...vWall(x0 + 15, y0, y1 - 3),
  ];
  return {
    id: 'MAZE', name: 'Maze - flow-field test', description: 'Serpentine corridors, one exit',
    width: S + 2 * m, height: S + 2 * m, cell: 0.1, walls, exits: [exit],
    interior: [{ x0, y0, x1: x0 + 5, y1 }], fireOrigin: { x: x0 + 12, y: y0 + 10 }, recommendedAgents: 150, maxAgents: 400,
  };
}

export const SCENE_IDS = ['A', 'B', 'C', 'CXL', 'MAZE'];

// Scenes loaded from JSON (e.g. the Unity building exported by EvacSceneExporter).
const CUSTOM = {};
/** Register a floor plan: { id, name, width, height, cell, walls[], exits[{id,name,door,sink,width}], interior[], fireOrigins[] | fireOrigin }. */
export function registerScene(def) {
  const s = { ...def };
  if (!s.fireOrigin) s.fireOrigin = s.fireOrigins?.[0] || { x: s.width / 2, y: s.height / 2 };
  s.exits = s.exits.map((e, i) => ({ ...e, id: i, axis: e.axis || 'v' }));
  CUSTOM[s.id] = s;
  return s;
}
export function buildScene(id, opts = {}) {
  switch (id) {
    case 'A': return sceneA(opts);
    case 'B': return sceneB(opts);
    case 'C': return sceneC({ size: 100 });
    case 'CXL': return sceneC({ size: opts.size || 300 });
    case 'MAZE': return sceneMaze();
    default: if (CUSTOM[id]) return structuredClone(CUSTOM[id]); throw new Error(`Unknown scene ${id}`);
  }
}
export const SCENE_LIST = [
  { id: 'A', label: 'Scene A - validation room (20 m, 1 exit)' },
  { id: 'B', label: 'Scene B - college block (4 exits)' },
  { id: 'C', label: 'Scene C - open hall (100 m, 6 exits)' },
  { id: 'CXL', label: 'Scene C-XL - 300 m hall (scaling)' },
  { id: 'MAZE', label: 'Maze - flow-field test' },
];
