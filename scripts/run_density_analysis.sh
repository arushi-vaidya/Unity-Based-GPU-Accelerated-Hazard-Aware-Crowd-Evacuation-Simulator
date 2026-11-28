#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
python3 "${ROOT_DIR}/tools/analyze_density.py" \
  "${ROOT_DIR}/experiments/results/cpu_configured.csv" \
  --output "${ROOT_DIR}/experiments/results/e3_density.md"
