#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
"${ROOT_DIR}/scripts/build_native_cpu.sh"
python3 "${ROOT_DIR}/tools/run_experiment.py" \
  "${ROOT_DIR}/experiments/configs/e1_scaling_cpu.json" \
  --executable "${ROOT_DIR}/native/build/cpu-manual/evac_cli" \
  --output "${ROOT_DIR}/experiments/results/e1_scaling_cpu.csv"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${ROOT_DIR}/experiments/results/e1_scaling_cpu.csv"
python3 "${ROOT_DIR}/tools/plot_benchmark.py" "${ROOT_DIR}/experiments/results/e1_scaling_cpu.csv" "${ROOT_DIR}/experiments/results/e1_scaling_cpu.svg"
