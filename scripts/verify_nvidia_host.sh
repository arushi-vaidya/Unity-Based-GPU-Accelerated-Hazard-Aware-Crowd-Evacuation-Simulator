#!/usr/bin/env bash
set -u -o pipefail

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
BUILD_DIR="${ROOT_DIR}/native/build/nvidia-verify"
RESULT_DIR="${ROOT_DIR}/experiments/results"
REPORT="${RESULT_DIR}/nvidia_verification_report.txt"
mkdir -p "${RESULT_DIR}"
: > "${REPORT}"

failed=0
blocked=0

record() {
  printf '%s %s\n' "$1" "$2" | tee -a "${REPORT}"
}

run_stage() {
  local name="$1"
  shift
  if "$@" >>"${REPORT}" 2>&1; then
    record "PASS" "${name}"
  else
    record "FAIL" "${name} (see ${REPORT})"
    failed=1
  fi
}

printf 'Hazard-Aware Evacuation NVIDIA verification\n' >>"${REPORT}"
printf 'root=%s\n' "${ROOT_DIR}" >>"${REPORT}"
printf 'machine=%s\n' "$(hostname)" >>"${REPORT}"
printf 'system=%s\n' "$(uname -a)" >>"${REPORT}"
git_root=$(git -c core.fsmonitor=false --no-optional-locks -C "${ROOT_DIR}" rev-parse --show-toplevel 2>/dev/null || true)
git_commit=$(git -c core.fsmonitor=false --no-optional-locks -C "${ROOT_DIR}" rev-parse HEAD 2>/dev/null || true)
printf 'git_root=%s\ngit_commit=%s\n' "${git_root:-unavailable}" "${git_commit:-unavailable}" >>"${REPORT}"

for command in cmake c++ nvcc nvidia-smi; do
  if command -v "${command}" >/dev/null 2>&1; then
    record "PASS" "dependency ${command}=$(command -v "${command}")"
  else
    record "FAIL" "dependency ${command} is missing"
    blocked=1
  fi
done

if command -v nvidia-smi >/dev/null 2>&1; then
  if nvidia-smi -L >>"${REPORT}" 2>&1; then
    record "PASS" "NVIDIA GPU visibility"
  else
    record "FAIL" "NVIDIA GPU visibility"
    blocked=1
  fi
  nvidia-smi --query-gpu=name,driver_version,memory.total --format=csv,noheader >>"${REPORT}" 2>&1 || true
fi

if [ "${blocked}" -ne 0 ]; then
  record "SKIP" "CUDA configure/build/tests/pipeline (required NVIDIA host dependencies are unavailable)"
  record "SKIP" "GPU/OpenGL interop and headset validation (requires a matching graphics runtime)"
  printf 'verification_exit=2\n' >>"${REPORT}"
  exit 2
fi

run_stage "CUDA configure" cmake -S "${ROOT_DIR}" -B "${BUILD_DIR}" \
  -DEVAC_ENABLE_CUDA=ON -DEVAC_ENABLE_OPENMP=ON -DEVAC_BUILD_TESTS=ON
run_stage "CUDA build" cmake --build "${BUILD_DIR}" --parallel \
  --target evac_cuda_smoke evac_cuda_pipeline evac_cuda_benchmark
run_stage "CUDA CTest" ctest --test-dir "${BUILD_DIR}" --output-on-failure -R evac_cuda_smoke
run_stage "CUDA smoke executable" "${BUILD_DIR}/evac_cuda_smoke"

CUDA_CSV="${RESULT_DIR}/nvidia_verify_cuda.csv"
run_stage "CUDA benchmark" "${BUILD_DIR}/evac_cuda_benchmark" --scene room --agents 400 \
  --warmup 100 --samples 200 --csv "${CUDA_CSV}"
run_stage "CUDA benchmark CSV validation" python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${CUDA_CSV}"

CPU_CSV="${RESULT_DIR}/nvidia_verify_cpu.csv"
run_stage "matching CPU build" "${ROOT_DIR}/scripts/build_native_cpu.sh"
run_stage "matching CPU benchmark" "${ROOT_DIR}/native/build/cpu-manual/evac_cli" --benchmark \
  --scene room --agents 400 --warmup 100 --samples 200 --csv "${CPU_CSV}"
run_stage "CPU benchmark CSV validation" python3 "${ROOT_DIR}/tools/validate_benchmark_csv.py" "${CPU_CSV}"
run_stage "E2 CPU/CUDA comparison" python3 "${ROOT_DIR}/tools/analyze_e2.py" "${CPU_CSV}" "${CUDA_CSV}" \
  --output "${RESULT_DIR}/nvidia_verify_e2.md"

for variant in brute sorted_grid counting_grid; do
  output="${RESULT_DIR}/nvidia_verify_pipeline_${variant}.csv"
  run_stage "full CUDA pipeline ${variant}" python3 "${ROOT_DIR}/tools/run_cuda_pipeline.py" \
    "${ROOT_DIR}/experiments/configs/cuda_full_pipeline.json" --variant "${variant}" \
    --executable "${BUILD_DIR}/evac_cuda_pipeline" --output "${output}"
done

if [ "${failed}" -ne 0 ]; then
  record "FAIL" "verification (one or more required stages failed)"
  printf 'verification_exit=1\n' >>"${REPORT}"
  exit 1
fi
record "PASS" "verification (all required stages completed)"
printf 'verification_exit=0\n' >>"${REPORT}"
exit 0
