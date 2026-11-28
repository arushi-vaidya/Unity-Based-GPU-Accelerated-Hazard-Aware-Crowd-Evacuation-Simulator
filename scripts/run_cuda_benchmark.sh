#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RESULT_DIR="${ROOT_DIR}/experiments/results"
mkdir -p "${RESULT_DIR}"
"${ROOT_DIR}/scripts/build_native_cuda.sh"
python3 "${ROOT_DIR}/tools/run_experiment.py" \
  "${ROOT_DIR}/experiments/configs/cuda_force_smoke.json" \
  --executable "${ROOT_DIR}/native/build/cuda/evac_cuda_benchmark" \
  --output "${RESULT_DIR}/cuda_benchmark.csv"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${RESULT_DIR}/cuda_benchmark.csv"
