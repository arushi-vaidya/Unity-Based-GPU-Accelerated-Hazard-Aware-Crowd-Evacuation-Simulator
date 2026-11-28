#!/usr/bin/env python3
"""Compare matching CPU/CUDA benchmark rows without inventing missing GPU data."""

import argparse
import csv
from pathlib import Path


KEYS = ("scene", "variant", "density", "agents", "seed")


def read(path: Path, backend: str):
    with path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    selected = [row for row in rows if row.get("backend") == backend]
    if not selected:
        raise SystemExit(f"{path} has no backend={backend} rows")
    return {tuple(row[key] for key in KEYS): row for row in selected}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("cpu_csv", type=Path)
    parser.add_argument("cuda_csv", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    cpu = read(args.cpu_csv, "cpu_reference")
    cuda = read(args.cuda_csv, "cuda")
    keys = sorted(set(cpu) & set(cuda))
    if not keys:
        raise SystemExit("CPU and CUDA files have no matching experiment keys")
    lines = [
        "# E2 CPU/CUDA comparison",
        "",
        f"CPU source: `{args.cpu_csv}`",
        f"CUDA source: `{args.cuda_csv}`",
        "",
        "| Scene | Variant | Density | Agents | Seed | CPU ms | CUDA ms | Speedup | CUDA indexing |",
        "| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | --- |",
    ]
    for key in keys:
        c = cpu[key]
        g = cuda[key]
        if c.get("warmup") != g.get("warmup") or c.get("samples") != g.get("samples"):
            raise SystemExit(f"CPU/CUDA warmup or sample mismatch for key={key}")
        if c.get("indexing_valid", "true").lower() != "true" or g.get("indexing_valid", "").lower() != "true":
            raise SystemExit(f"spatial-index validation failed for key={key}")
        cpu_ms = float(c["mean_step_ms"])
        cuda_ms = float(g["mean_step_ms"])
        if cpu_ms < 0.0 or cuda_ms < 0.0:
            raise SystemExit(f"negative timing for key={key}")
        speedup = cpu_ms / cuda_ms if cuda_ms > 0 else 0.0
        lines.append(f"| {key[0]} | {key[1]} | {key[2]} | {key[3]} | {key[4]} | {cpu_ms:.6f} | {cuda_ms:.6f} | {speedup:.3f}x | {g['indexing_valid']} |")
    lines += ["", "Rows are reported only when both backends provide the same scene, variant, density, agent count, and seed."]
    args.output.write_text("\n".join(lines) + "\n")
    print(f"e2_analysis={args.output} rows={len(keys)} status=validated")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
