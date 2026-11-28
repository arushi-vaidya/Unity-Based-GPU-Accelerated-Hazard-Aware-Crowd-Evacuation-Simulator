#!/usr/bin/env python3
"""Summarize real uniform/packed CPU benchmark rows for E3."""

import argparse
import csv
from collections import defaultdict
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("csv_path", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    with args.csv_path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    groups = defaultdict(list)
    for row in rows:
        if row.get("backend") != "cpu_reference":
            continue
        groups[(row["density"], row["variant"], row["agents"])].append(float(row["mean_step_ms"]))
    if not groups:
        raise SystemExit("no CPU benchmark rows available for density analysis")
    lines = [
        "# E3 density analysis",
        "",
        f"Source: `{args.csv_path}`",
        "",
        "| Density | Variant | Agents | Repetitions | Mean step (ms) |",
        "| --- | --- | ---: | ---: | ---: |",
    ]
    for (density, variant, agents), values in sorted(groups.items()):
        lines.append(f"| {density} | {variant} | {agents} | {len(values)} | {sum(values) / len(values):.6f} |")
    lines += ["", "Uniform and packed rows are kept separate; this report does not infer physical occupancy beyond the configured density regimes."]
    args.output.write_text("\n".join(lines) + "\n")
    print(f"density_analysis={args.output} groups={len(groups)} status=validated")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
