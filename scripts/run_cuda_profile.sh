#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
EXECUTABLE="${ROOT_DIR}/native/build/cuda/evac_cuda_benchmark"
OUTPUT="${ROOT_DIR}/experiments/results/e4_ncu_counting_grid.csv"
if ! command -v ncu >/dev/null 2>&1; then
  echo "E4 profiling unavailable: ncu is not installed" >&2
  exit 2
fi
if [ ! -x "${EXECUTABLE}" ]; then
  echo "E4 profiling unavailable: ${EXECUTABLE} is not built" >&2
  exit 2
fi
mkdir -p "${ROOT_DIR}/experiments/results"
set +e
ncu --csv --log-file "${OUTPUT}" \
  --metrics sm__throughput.avg.pct_of_peak_sustained_elapsed,smsp__sass_average_branch_targets_threads_uniform.pct,dram__throughput.avg.pct_of_peak_sustained_elapsed \
  "${EXECUTABLE}" --scene room --agents 400 --warmup 100 --samples 200 --variant counting_grid
profile_status=$?
set -e
if [ "${profile_status}" -ne 0 ] || [ ! -s "${OUTPUT}" ]; then
  if [ "${profile_status}" -eq 0 ]; then profile_status=1; fi
  python3 "${ROOT_DIR}/tools/write_experiment_metadata.py" \
    --config "${ROOT_DIR}/experiments/configs/e4_cuda_profile.json" \
    --executable "${EXECUTABLE}" --output "${OUTPUT}" --status failed
  echo "profile_csv=${OUTPUT} status=failed exit=${profile_status}" >&2
  exit "${profile_status:-1}"
fi
python3 "${ROOT_DIR}/tools/write_experiment_metadata.py" \
  --config "${ROOT_DIR}/experiments/configs/e4_cuda_profile.json" \
  --executable "${EXECUTABLE}" --output "${OUTPUT}" --status measured
echo "profile_csv=${OUTPUT} status=measured"
