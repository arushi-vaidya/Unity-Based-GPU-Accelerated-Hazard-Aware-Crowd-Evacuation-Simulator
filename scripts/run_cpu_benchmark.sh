#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RESULT_DIR="${ROOT_DIR}/experiments/results"
mkdir -p "${RESULT_DIR}"
"${ROOT_DIR}/scripts/build_native_cpu.sh"
python3 "${ROOT_DIR}/tools/run_experiment.py" \
  "${ROOT_DIR}/experiments/configs/cpu_smoke_single.json" \
  --executable "${ROOT_DIR}/native/build/cpu-manual/evac_cli" \
  --output "${RESULT_DIR}/cpu_smoke_benchmark.csv"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${RESULT_DIR}/cpu_smoke_benchmark.csv"
