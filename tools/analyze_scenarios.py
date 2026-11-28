#!/usr/bin/env python3
"""Validate and summarize native E6-E8 scenario rows without external packages."""

import argparse
import csv
from pathlib import Path


REQUIRED = {
    "experiment", "case", "scene", "variant", "agents", "steps", "event_step", "event",
    "mean_step_ms", "evacuated", "alive", "unreachable", "hazard_exposed_agents",
    "hazard_updates", "route_updates", "hazard_exposure_seconds", "route_latency_steps",
    "route_updates_before_event", "route_updates_after_event", "baseline_step_ms",
    "hazard_step_ms", "overhead_step_ms", "overhead_fraction",
}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("csv_path", type=Path)
    parser.add_argument("--markdown-output", type=Path)
    args = parser.parse_args()

    with args.csv_path.open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    if not rows:
        raise SystemExit("scenario CSV is empty")
    missing = REQUIRED - set(rows[0])
    if missing:
        raise SystemExit("scenario CSV missing columns: " + ", ".join(sorted(missing)))
    experiments = {row["experiment"] for row in rows}
    if not {"E6", "E7", "E8"}.issubset(experiments):
        raise SystemExit("scenario CSV must contain E6, E7, and E8 rows")
    for row in rows:
        for key in ("hazard_exposure_seconds",):
            if float(row[key]) < 0:
                raise SystemExit(f"{key} must be non-negative")
        if row["experiment"] != "E8" and float(row["mean_step_ms"]) < 0:
            raise SystemExit("mean step time must be non-negative for measured cases")
        for key in ("baseline_step_ms", "hazard_step_ms"):
            if float(row[key]) < 0:
                raise SystemExit(f"{key} must be non-negative")
        if int(row["route_updates_after_event"]) < int(row["route_updates_before_event"]):
            raise SystemExit("route updates decreased across an exit event")
    by_case = {row["case"]: row for row in rows}
    if not {"fire_off", "fire_on", "close_exit_0", "fire_flow_overhead"}.issubset(by_case):
        raise SystemExit("scenario CSV must contain fire_off, fire_on, close_exit_0, and fire_flow_overhead cases")
    exit_row = by_case["close_exit_0"]
    overhead_row = by_case["fire_flow_overhead"]
    baseline_ms = float(overhead_row["baseline_step_ms"])
    hazard_ms = float(overhead_row["hazard_step_ms"])
    overhead_ms = float(overhead_row["overhead_step_ms"])
    reported_fraction = float(overhead_row["overhead_fraction"])
    if baseline_ms <= 0.0:
        raise SystemExit("E8 baseline step time must be positive")
    if abs((hazard_ms - baseline_ms) - overhead_ms) > 1.0e-6:
        raise SystemExit("E8 overhead denominator fields are inconsistent")
    if abs(reported_fraction - overhead_ms / baseline_ms) > 1.0e-6:
        raise SystemExit("E8 overhead fraction is inconsistent with its baseline")
    if int(exit_row["route_latency_steps"]) < 0:
        raise SystemExit("exit edit did not produce a route update")

    fire_off = by_case["fire_off"]
    fire_on = by_case["fire_on"]
    lines = [
        "# Native scenario analysis",
        "",
        f"Source: `{args.csv_path}`",
        "",
        "| Experiment | Case | Mean step (ms) | Evacuated | Alive | Hazard updates | Exposure (s) | Route updates | Route latency (steps) |",
        "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for row in rows:
        lines.append(
            f"| {row['experiment']} | {row['case']} | {float(row['mean_step_ms']):.6f} | "
            f"{row['evacuated']} | {row['alive']} | {row['hazard_updates']} | "
            f"{float(row['hazard_exposure_seconds']):.6f} | {row['route_updates']} | {row['route_latency_steps']} |"
        )
    lines += [
        "",
        "## Pairwise interpretation",
        "",
        f"- E6 fire-on versus fire-off exposure delta: {float(fire_on['hazard_exposure_seconds']) - float(fire_off['hazard_exposure_seconds']):.6f} s.",
        f"- E6 fire-on hazard updates: {fire_on['hazard_updates']}; fire-off hazard updates: {fire_off['hazard_updates']}.",
        f"- E7 close-exit route latency: {exit_row['route_latency_steps']} fixed step(s); route updates {exit_row['route_updates_before_event']} -> {exit_row['route_updates_after_event']}.",
        f"- E8 fire/flow step-cost delta: {overhead_ms:.6f} ms per step ({reported_fraction * 100.0:.3f}% of the {baseline_ms:.6f} ms fire-off denominator); hazard updates delta: {overhead_row['hazard_updates']}.",
        "",
        "These are CPU reference measurements for scenario plumbing, not CUDA, OpenGL, VR, or research acceptance results.",
    ]
    output = args.markdown_output or args.csv_path.with_suffix(".md")
    output.write_text("\n".join(lines) + "\n")
    print(f"scenario_analysis={output} rows={len(rows)} status=validated")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
