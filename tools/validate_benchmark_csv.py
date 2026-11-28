#!/usr/bin/env python3
"""Validate benchmark shape and status without treating CPU data as GPU evidence."""

import csv
import sys
from pathlib import Path

REQUIRED = {
    "backend", "scene", "variant", "density", "agents", "seed", "warmup", "samples",
    "mean_step_ms", "std_step_ms", "evacuated", "indexing_valid"
}
VARIANTS = {"brute", "sorted_grid", "counting_grid"}
DENSITIES = {"uniform", "packed"}


def main() -> int:
    if len(sys.argv) != 2:
        print("usage: validate_benchmark_csv.py RESULTS.csv", file=sys.stderr)
        return 2
    path = Path(sys.argv[1])
    with path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    if not rows:
        raise SystemExit("benchmark CSV is empty")
    missing = REQUIRED - set(rows[0])
    if missing:
        raise SystemExit(f"missing columns: {sorted(missing)}")
    groups = {(row["density"], row["seed"]) for row in rows}
    for row in rows:
        if row["backend"] not in {"cpu_reference", "cuda", "web_cpu", "webgpu"}:
            raise SystemExit(f"invalid backend: {row['backend']}")
        if row["variant"] not in VARIANTS:
            raise SystemExit(f"invalid variant: {row['variant']}")
        if row["density"] not in DENSITIES:
            raise SystemExit(f"invalid density: {row['density']}")
        if float(row["mean_step_ms"]) < 0:
            raise SystemExit("negative step time")
        if float(row["std_step_ms"]) < 0:
            raise SystemExit("negative step-time standard deviation")
        if row["indexing_valid"].lower() != "true":
            raise SystemExit("spatial-index validation failed")
    for density, seed in groups:
        seen = {row["variant"] for row in rows if row["density"] == density and row["seed"] == seed}
        if seen != VARIANTS:
            raise SystemExit(f"incomplete variant group for density={density}, seed={seed}")
    backends = sorted({row["backend"] for row in rows})
    print(f"benchmark_csv: PASS rows={len(rows)} groups={len(groups)} backend={','.join(backends)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
