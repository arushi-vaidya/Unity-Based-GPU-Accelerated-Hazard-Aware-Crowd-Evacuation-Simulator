#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RESULT_DIR="${ROOT_DIR}/experiments/results"
CPU_CSV="${RESULT_DIR}/e2_cpu.csv"
CUDA_CSV="${RESULT_DIR}/e2_cuda.csv"
mkdir -p "${RESULT_DIR}"

"${ROOT_DIR}/scripts/build_native_cpu.sh"
if ! command -v cmake >/dev/null 2>&1 || ! command -v nvcc >/dev/null 2>&1; then
  echo "E2 unavailable: cmake and nvcc are both required; no CPU result is promoted to CUDA" >&2
  exit 2
fi
"${ROOT_DIR}/scripts/build_native_cuda.sh"
"${ROOT_DIR}/native/build/cpu-manual/evac_cli" --benchmark --scene room --agents 400 \
  --warmup 100 --samples 200 --csv "${CPU_CSV}"
"${ROOT_DIR}/native/build/cuda/evac_cuda_benchmark" --scene room --agents 400 \
  --warmup 100 --samples 200 --csv "${CUDA_CSV}"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${CPU_CSV}"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${CUDA_CSV}"
python3 "${ROOT_DIR}/tools/analyze_e2.py" "${CPU_CSV}" "${CUDA_CSV}" \
  --output "${RESULT_DIR}/e2_cpu_cuda.md"
echo "e2_comparison=${RESULT_DIR}/e2_cpu_cuda.md status=measured"
