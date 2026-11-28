#!/usr/bin/env python3
"""Analyse the exit-editing user study (plan Section 8).

Reads data/study.json (written by the web app's Study tab), and reports:
  - fraction of participants who beat the default (all exits open) configuration
  - Wilcoxon signed-rank test on (achieved, default) evacuation times (exact p for n <= 25)
  - Likert medians / IQR per item and the discomfort rating
Writes experiments/results/study_summary.md and study_records.csv. Never invents data:
with no records it says so and exits 0.
"""
import csv
import itertools
import json
import math
import statistics
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "data" / "study.json"
OUT = ROOT / "experiments" / "results"


def wilcoxon(x, y):
    """Two-sided Wilcoxon signed-rank test. Zero differences dropped (Wilcoxon's method)."""
    d = [a - b for a, b in zip(x, y) if a != b]
    n = len(d)
    if n == 0:
        return None, None, 0
    order = sorted(range(n), key=lambda i: abs(d[i]))
    ranks = [0.0] * n
    i = 0
    while i < n:  # average ranks for ties
        j = i
        while j + 1 < n and abs(d[order[j + 1]]) == abs(d[order[i]]):
            j += 1
        for k in range(i, j + 1):
            ranks[order[k]] = (i + j) / 2 + 1
        i = j + 1
    w_plus = sum(r for r, v in zip(ranks, d) if v > 0)
    w_minus = sum(r for r, v in zip(ranks, d) if v < 0)
    w = min(w_plus, w_minus)
    if n <= 25:
        count = total = 0
        for signs in itertools.product((0, 1), repeat=n):
            s = sum(r for r, sg in zip(ranks, signs) if sg)
            total += 1
            if min(s, sum(ranks) - s) <= w + 1e-9:
                count += 1
        p = count / total
    else:
        mu = n * (n + 1) / 4
        sigma = math.sqrt(n * (n + 1) * (2 * n + 1) / 24)
        z = (w - mu) / sigma
        p = math.erfc(abs(z) / math.sqrt(2))
    return w, min(1.0, p), n


def main() -> int:
    OUT.mkdir(parents=True, exist_ok=True)
    try:
        records = json.loads(SRC.read_text())
    except FileNotFoundError:
        records = []
    if not records:
        (OUT / "study_summary.md").write_text("# User study summary\n\nNo study records yet (data/study.json is empty or missing). Nothing is reported until real sessions are collected.\n")
        print("analyze_study: no records; wrote placeholder summary")
        return 0
    with (OUT / "study_records.csv").open("w", newline="") as f:
        cols = ["participant", "priorVR", "mode", "achievedTime", "defaultTime", "completed", "edits", "discomfort"]
        likert_keys = sorted({k for r in records for k in r.get("likert", {})})
        w = csv.writer(f)
        w.writerow(cols + likert_keys)
        for r in records:
            w.writerow([r.get(c, "") for c in cols] + [r.get("likert", {}).get(k, "") for k in likert_keys])
    ach = [r["achievedTime"] for r in records]
    dfl = [r["defaultTime"] for r in records]
    beat = sum(a < d for a, d in zip(ach, dfl))
    stat, p, n_eff = wilcoxon(ach, dfl)
    lines = [
        "# User study summary", "",
        f"Participants: {len(records)} (modes: {', '.join(sorted({r.get('mode', '?') for r in records}))}).",
        f"Beat the default configuration: {beat}/{len(records)} ({beat / len(records):.0%}).",
        f"Achieved evacuation time: median {statistics.median(ach):.1f} s; default: median {statistics.median(dfl):.1f} s.",
        f"Wilcoxon signed-rank (achieved vs default): W = {stat}, n = {n_eff}, two-sided p = {p:.4f}" if stat is not None else "Wilcoxon: all differences are zero.",
        f"Exit edits: median {statistics.median([r['edits'] for r in records])}.",
        f"Discomfort (0-10): median {statistics.median([r['discomfort'] for r in records])}.",
        "", "| Likert item | median | IQR |", "|---|---|---|",
    ]
    for k in likert_keys:
        vals = sorted(r["likert"][k] for r in records if k in r.get("likert", {}))
        q = statistics.quantiles(vals, n=4) if len(vals) >= 2 else [vals[0], vals[0], vals[0]]
        lines.append(f"| {k} | {statistics.median(vals)} | {q[0]:.1f}-{q[2]:.1f} |")
    lines += ["", "Limitations: small, non-representative sample; desktop and VR sessions may be mixed; no claim about real-world behaviour (Kinateder & Warren 2016)."]
    (OUT / "study_summary.md").write_text("\n".join(lines) + "\n")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
