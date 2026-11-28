#!/bin/sh
# E2 on this host: native C++ CPU baseline with 1 OpenMP thread and all threads, same agent counts
# as the WebGPU E1 run, then the speedup table/figure (tools/analyze_e2_web.mjs).
set -eu
ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
CLI="${ROOT_DIR}/native/build/desktop-gl-mac/native/evac_cli"
OUT="${ROOT_DIR}/experiments/results"
[ -x "${CLI}" ] || "${ROOT_DIR}/scripts/build_native_desktop_mac.sh"
THREADS=$(sysctl -n hw.ncpu 2>/dev/null || nproc)
for N in 1000 2000 5000 9000; do
  OMP_NUM_THREADS=1 "${CLI}" --benchmark --scene hall --agents "${N}" --warmup 20 --samples 100 --seeds 101 --csv "${OUT}/.e2_omp1_${N}.csv" >/dev/null
  OMP_NUM_THREADS="${THREADS}" "${CLI}" --benchmark --scene hall --agents "${N}" --warmup 20 --samples 100 --seeds 101 --csv "${OUT}/.e2_ompN_${N}.csv" >/dev/null
done
for T in omp1 ompN; do
  head -1 "${OUT}/.e2_${T}_1000.csv" > "${OUT}/native_e2_${T}.csv"
  for N in 1000 2000 5000 9000; do tail -n +2 "${OUT}/.e2_${T}_${N}.csv" >> "${OUT}/native_e2_${T}.csv"; rm "${OUT}/.e2_${T}_${N}.csv"; done
done
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${OUT}/native_e2_omp1.csv"
python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${OUT}/native_e2_ompN.csv"
node "${ROOT_DIR}/tools/analyze_e2_web.mjs" "${THREADS}"
