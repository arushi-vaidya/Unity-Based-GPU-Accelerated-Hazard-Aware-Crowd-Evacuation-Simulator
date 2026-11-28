// Dependency-free SVG line / scatter plots for experiment figures.
const COLORS = ['#137f78', '#d8584f', '#536dfe', '#f0a202', '#7b1fa2', '#00838f'];
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

/**
 * series: [{ name, points: [[x, y, yErr?], ...] }]
 * opts: { title, xLabel, yLabel, logX, logY, hlines: [{ y, label }] }
 */
export function linePlot(series, opts = {}) {
  const W = 880, H = 540, L = 86, R = 190, T = 56, B = 72, pw = W - L - R, ph = H - T - B;
  const pts = series.flatMap(s => s.points);
  const xs = pts.map(p => p[0]), ys = pts.flatMap(p => [p[1] - (p[2] || 0), p[1] + (p[2] || 0)]).concat((opts.hlines || []).map(h => h.y));
  const tx = v => (opts.logX ? Math.log10(v) : v), ty = v => (opts.logY ? Math.log10(Math.max(v, 1e-6)) : v);
  let x0 = Math.min(...xs.map(tx)), x1 = Math.max(...xs.map(tx)), y0 = opts.logY ? Math.min(...ys.map(ty)) : Math.min(0, ...ys), y1 = Math.max(...ys.map(ty));
  if (x1 === x0) x1 = x0 + 1; if (y1 === y0) y1 = y0 + 1;
  const pad = (y1 - y0) * 0.06; y1 += pad; if (opts.logY) y0 -= pad;
  const X = v => L + ((tx(v) - x0) / (x1 - x0)) * pw, Y = v => T + ph - ((ty(v) - y0) / (y1 - y0)) * ph;
  const o = [`<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" font-family="system-ui, sans-serif">`, `<rect width="100%" height="100%" fill="#fff"/>`];
  o.push(`<text x="${L}" y="30" font-size="18" font-weight="600" fill="#1d2b30">${esc(opts.title || '')}</text>`);
  for (let i = 0; i <= 5; i++) {
    const v = y0 + (y1 - y0) * i / 5, yy = T + ph - ph * i / 5, lab = opts.logY ? fmt(10 ** v) : fmt(v);
    o.push(`<line x1="${L}" x2="${L + pw}" y1="${yy}" y2="${yy}" stroke="#e8eeef"/><text x="${L - 8}" y="${yy + 4}" font-size="12" text-anchor="end" fill="#55656b">${lab}</text>`);
  }
  const xt = opts.logX ? [...new Set(xs)].sort((a, b) => a - b) : Array.from({ length: 6 }, (_, i) => (opts.logX ? 10 ** (x0 + (x1 - x0) * i / 5) : x0 + (x1 - x0) * i / 5));
  for (const v of xt) o.push(`<line x1="${X(v)}" x2="${X(v)}" y1="${T}" y2="${T + ph}" stroke="#f1f4f5"/><text x="${X(v)}" y="${T + ph + 18}" font-size="12" text-anchor="middle" fill="#55656b">${fmt(v)}</text>`);
  o.push(`<rect x="${L}" y="${T}" width="${pw}" height="${ph}" fill="none" stroke="#9aa9ae"/>`);
  for (const h of opts.hlines || []) o.push(`<line x1="${L}" x2="${L + pw}" y1="${Y(h.y)}" y2="${Y(h.y)}" stroke="#c0392b" stroke-dasharray="6 4"/><text x="${L + pw - 4}" y="${Y(h.y) - 5}" font-size="12" text-anchor="end" fill="#c0392b">${esc(h.label)}</text>`);
  series.forEach((s, k) => {
    const c = s.color || COLORS[k % COLORS.length], p = [...s.points].sort((a, b) => a[0] - b[0]);
    if (!opts.scatter) o.push(`<polyline fill="none" stroke="${c}" stroke-width="2.4" points="${p.map(q => `${X(q[0]).toFixed(1)},${Y(q[1]).toFixed(1)}`).join(' ')}"/>`);
    for (const q of p) {
      if (q[2]) o.push(`<line x1="${X(q[0])}" x2="${X(q[0])}" y1="${Y(q[1] - q[2])}" y2="${Y(q[1] + q[2])}" stroke="${c}" stroke-width="1.4"/>`);
      o.push(`<circle cx="${X(q[0]).toFixed(1)}" cy="${Y(q[1]).toFixed(1)}" r="${opts.scatter ? 2 : 3.6}" fill="${c}"/>`);
    }
    o.push(`<rect x="${L + pw + 18}" y="${T + 8 + k * 24}" width="14" height="14" fill="${c}"/><text x="${L + pw + 38}" y="${T + 20 + k * 24}" font-size="13" fill="#24353b">${esc(s.name)}</text>`);
  });
  o.push(`<text x="${L + pw / 2}" y="${H - 22}" font-size="14" text-anchor="middle" fill="#24353b">${esc(opts.xLabel || '')}</text>`);
  o.push(`<text transform="translate(22 ${T + ph / 2}) rotate(-90)" font-size="14" text-anchor="middle" fill="#24353b">${esc(opts.yLabel || '')}</text>`);
  if (opts.note) o.push(`<text x="${L}" y="${H - 4}" font-size="11" fill="#7a8a90">${esc(opts.note)}</text>`);
  o.push('</svg>');
  return o.join('\n');
}

/** Top-down agent snapshot with walls (used for the arching figure). */
export function floorPlot(scene, xs, ys, { title, crop } = {}) {
  const c = crop || { x0: 0, y0: 0, x1: scene.width, y1: scene.height };
  const S = 640 / Math.max(c.x1 - c.x0, c.y1 - c.y0), W = (c.x1 - c.x0) * S, H = (c.y1 - c.y0) * S + 40;
  const P = (x, y) => [(x - c.x0) * S, (y - c.y0) * S + 40];
  const o = [`<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" font-family="system-ui"><rect width="100%" height="100%" fill="#fff"/>`, `<text x="8" y="26" font-size="16" fill="#1d2b30">${esc(title || '')}</text>`];
  for (const w of scene.walls) { const [a, b] = P(w.x0, w.y0); o.push(`<rect x="${a}" y="${b}" width="${(w.x1 - w.x0) * S}" height="${(w.y1 - w.y0) * S}" fill="#33464f"/>`); }
  for (const e of scene.exits) { const [a, b] = P(e.door.x0, e.door.y0); o.push(`<rect x="${a}" y="${b}" width="${Math.max(2, (e.door.x1 - e.door.x0) * S)}" height="${Math.max(2, (e.door.y1 - e.door.y0) * S)}" fill="#2fbf71"/>`); }
  for (let i = 0; i < xs.length; i++) { const [a, b] = P(xs[i], ys[i]); if (a >= 0 && b >= 40 && a <= W && b <= H) o.push(`<circle cx="${a.toFixed(1)}" cy="${b.toFixed(1)}" r="${(0.3 * S).toFixed(1)}" fill="#137f78" fill-opacity="0.75"/>`); }
  o.push('</svg>');
  return o.join('\n');
}

function fmt(v) { const a = Math.abs(v); if (a >= 1000) return v.toFixed(0); if (a >= 100) return v.toFixed(0); if (a >= 10) return v.toFixed(1); if (a >= 1) return v.toFixed(2); if (a === 0) return '0'; return v.toPrecision(2); }
