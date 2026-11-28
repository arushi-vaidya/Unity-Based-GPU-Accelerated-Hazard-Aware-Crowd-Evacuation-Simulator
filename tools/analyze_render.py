#!/usr/bin/env python3
"""Validate and summarize native OpenGL frame captures for E5."""

import argparse
import csv
from pathlib import Path


REQUIRED = {"frame", "wall_ms", "simulation_step_ms", "alive_agents", "evacuated_agents", "scene", "variant", "lod"}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("csv_path", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    with args.csv_path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    if not rows or set(rows[0]) != REQUIRED:
        raise SystemExit("render CSV is empty or has an unexpected schema")
    for row in rows:
        if float(row["wall_ms"]) < 0 or float(row["simulation_step_ms"]) < 0:
            raise SystemExit("render CSV contains negative timing")
    wall = [float(row["wall_ms"]) for row in rows]
    simulation = [float(row["simulation_step_ms"]) for row in rows]
    lines = [
        "# E5 rendering analysis",
        "",
        f"Source: `{args.csv_path}`",
        "",
        f"- Frames: {len(rows)}",
        f"- Scene: {rows[0]['scene']}",
        f"- Variant: {rows[0]['variant']}",
        f"- LODs observed: {', '.join(sorted({row['lod'] for row in rows}))}",
        f"- Mean wall frame time: {sum(wall) / len(wall):.6f} ms",
        f"- Mean simulation step time: {sum(simulation) / len(simulation):.6f} ms",
        "",
        "This is a renderer capture only when produced by the native OpenGL executable on a configured display host.",
    ]
    args.output.write_text("\n".join(lines) + "\n")
    print(f"render_analysis={args.output} frames={len(rows)} status=validated")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
