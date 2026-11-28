#!/usr/bin/env python3
"""Generate a dependency-free SVG benchmark plot with explicit CPU labelling."""

import csv
import html
import sys
from collections import defaultdict
from pathlib import Path

COLORS = ["#137f78", "#d8584f", "#536dfe", "#f0a202", "#7b1fa2", "#00838f"]


def main() -> int:
    if len(sys.argv) not in (2, 3):
        print("usage: plot_benchmark.py RESULTS.csv [OUTPUT.svg]", file=sys.stderr)
        return 2
    input_path = Path(sys.argv[1])
    output_path = Path(sys.argv[2]) if len(sys.argv) == 3 else input_path.with_suffix(".svg")
    with input_path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    if not rows:
        raise SystemExit("benchmark CSV is empty")
    series = defaultdict(lambda: defaultdict(list))
    for row in rows:
        series[(row["density"], row["variant"])][int(row["agents"])].append(float(row["mean_step_ms"]))
    values = [(key, sorted((agents, sum(times) / len(times)) for agents, times in points.items())) for key, points in sorted(series.items())]
    max_agents = max(agent for _, points in values for agent, _ in points)
    max_ms = max(ms for _, points in values for _, ms in points) or 1.0
    width, height = 960, 600
    left, right, top, bottom = 90, 30, 55, 90
    plot_w, plot_h = width - left - right, height - top - bottom
    x = lambda agent: left + (agent / max_agents) * plot_w
    y = lambda ms: top + plot_h - (ms / max_ms) * plot_h
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">', '<rect width="100%" height="100%" fill="white"/>']
    backends = sorted({row["backend"] for row in rows})
    title = {"cpu_reference": "Native CPU reference benchmark - not CUDA evidence", "web_cpu": "Browser/Node CPU reference benchmark", "webgpu": "WebGPU benchmark (" + html.escape(rows[0].get("gpu", "GPU")) + ") - not CUDA evidence", "cuda": "CUDA benchmark"}
    label = " + ".join(title.get(b, b) for b in backends)
    out.append(f'<text x="90" y="28" font-family="system-ui" font-size="20" fill="#24353b">{html.escape(label)}</text>')
    out.append(f'<line x1="{left}" y1="{top + plot_h}" x2="{left + plot_w}" y2="{top + plot_h}" stroke="#465a60"/>')
    out.append(f'<line x1="{left}" y1="{top}" x2="{left}" y2="{top + plot_h}" stroke="#465a60"/>')
    for tick in range(5):
        value = max_ms * tick / 4
        yy = y(value)
        out.append(f'<line x1="{left}" y1="{yy:.1f}" x2="{left + plot_w}" y2="{yy:.1f}" stroke="#e1e8e8"/>')
        out.append(f'<text x="{left - 10}" y="{yy + 4:.1f}" text-anchor="end" font-family="system-ui" font-size="12" fill="#53666b">{value:.2f}</text>')
    out.append(f'<text x="{left + plot_w / 2:.1f}" y="{height - 25}" text-anchor="middle" font-family="system-ui" font-size="14">Agents</text>')
    out.append(f'<text x="20" y="{top + plot_h / 2:.1f}" transform="rotate(-90 20 {top + plot_h / 2:.1f})" text-anchor="middle" font-family="system-ui" font-size="14">Mean step time (ms)</text>')
    legend_y = height - 62
    for index, ((density, variant), points) in enumerate(values):
        color = COLORS[index % len(COLORS)]
        coords = " ".join(f"{x(agent):.1f},{y(ms):.1f}" for agent, ms in points)
        out.append(f'<polyline points="{coords}" fill="none" stroke="{color}" stroke-width="2.5"/>')
        for agent, ms in points:
            out.append(f'<circle cx="{x(agent):.1f}" cy="{y(ms):.1f}" r="3.5" fill="{color}"/>')
        lx = left + (index % 3) * 285
        ly = legend_y + (index // 3) * 20
        label = html.escape(f"{variant} / {density}")
        out.append(f'<line x1="{lx}" y1="{ly - 4}" x2="{lx + 22}" y2="{ly - 4}" stroke="{color}" stroke-width="3"/>')
        out.append(f'<text x="{lx + 28}" y="{ly}" font-family="system-ui" font-size="12">{label}</text>')
    out.append("</svg>")
    output_path.write_text("\n".join(out))
    print(f"plot={output_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
