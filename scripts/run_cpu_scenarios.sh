#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
BUILD_DIR="${ROOT}/native/build/cpu-manual"
OUTPUT="${ROOT}/experiments/results/cpu_scenarios.csv"

"${ROOT}/scripts/build_native_cpu.sh"

mkdir -p "${ROOT}/experiments/results"
"${BUILD_DIR}/evac_scenarios" --scene block --agents 400 --steps 400 --variant counting_grid --output "${OUTPUT}"
python3 "${ROOT}/tools/analyze_scenarios.py" "${OUTPUT}"
python3 "${ROOT}/tools/write_experiment_metadata.py" \
  --config "${ROOT}/experiments/configs/cpu_scenarios.json" \
  --executable "${BUILD_DIR}/evac_scenarios" --output "${OUTPUT}" --status measured
