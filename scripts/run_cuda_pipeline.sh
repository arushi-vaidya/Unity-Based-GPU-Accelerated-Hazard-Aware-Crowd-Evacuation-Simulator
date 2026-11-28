#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
EXECUTABLE="${ROOT_DIR}/native/build/cuda/evac_cuda_pipeline"

if [ ! -x "${EXECUTABLE}" ]; then
  echo "CUDA full pipeline unavailable: ${EXECUTABLE} is not built" >&2
  echo "Run cmake --preset native-cuda && cmake --build native/build/cuda on a CUDA host." >&2
  exit 2
fi
for variant in brute sorted_grid counting_grid; do
  CONFIG="${ROOT_DIR}/experiments/configs/cuda_full_pipeline.json"
  OUTPUT="${ROOT_DIR}/experiments/results/cuda_full_pipeline_${variant}.csv"
  python3 "${ROOT_DIR}/tools/run_cuda_pipeline.py" "${CONFIG}" --variant "${variant}" \
    --executable "${EXECUTABLE}" --output "${OUTPUT}"
done
