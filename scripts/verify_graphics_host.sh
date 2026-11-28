#!/usr/bin/env bash
set -u -o pipefail

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RESULT_DIR="${ROOT_DIR}/experiments/results"
REPORT="${RESULT_DIR}/graphics_verification_report.txt"
mkdir -p "${RESULT_DIR}"
: > "${REPORT}"
failed=0

record() { printf '%s %s\n' "$1" "$2" | tee -a "${REPORT}"; }
run_stage() {
  local name="$1"; shift
  if "$@" >>"${REPORT}" 2>&1; then record "PASS" "${name}"; else record "FAIL" "${name} (see ${REPORT})"; failed=1; fi
}

printf 'Hazard-Aware Evacuation graphics verification\nroot=%s\n' "${ROOT_DIR}" >>"${REPORT}"
if ! command -v cmake >/dev/null 2>&1; then
  record "FAIL" "dependency cmake is missing"
  record "SKIP" "desktop OpenGL build, CUDA/OpenGL interop, and OpenXR graphics build"
  printf 'verification_exit=2\n' >>"${REPORT}"
  exit 2
fi
if ! command -v c++ >/dev/null 2>&1; then
  record "FAIL" "dependency c++ is missing"
  record "SKIP" "desktop OpenGL build, CUDA/OpenGL interop, and OpenXR graphics build"
  printf 'verification_exit=2\n' >>"${REPORT}"
  exit 2
fi

CPU_GL_BUILD="${ROOT_DIR}/native/build/graphics-cpu"
run_stage "desktop OpenGL configure" cmake -S "${ROOT_DIR}" -B "${CPU_GL_BUILD}" \
  -DEVAC_ENABLE_OPENGL=ON -DEVAC_ENABLE_CUDA=OFF -DEVAC_ENABLE_OPENXR=OFF -DEVAC_BUILD_TESTS=ON
run_stage "desktop OpenGL build" cmake --build "${CPU_GL_BUILD}" --parallel --target evac_desktop_gl
if [ "${EVAC_GRAPHICS_RUN:-0}" = "1" ]; then
  run_stage "desktop OpenGL bounded capture" "${CPU_GL_BUILD}/evac_desktop_gl" --backend cpu \
    --scene block --agents 400 --variant counting_grid --frames 30 \
    --frame-csv "${RESULT_DIR}/graphics_verify_cpu.csv"
  run_stage "desktop OpenGL capture validation" python3 "${ROOT_DIR}/tools/analyze_render.py" \
    "${RESULT_DIR}/graphics_verify_cpu.csv" --output "${RESULT_DIR}/graphics_verify_cpu.md"
else
  record "SKIP" "desktop OpenGL runtime capture (set EVAC_GRAPHICS_RUN=1 on a display host)"
fi

if command -v nvcc >/dev/null 2>&1 && command -v nvidia-smi >/dev/null 2>&1; then
  CUDA_GL_BUILD="${ROOT_DIR}/native/build/graphics-cuda-gl"
  run_stage "CUDA/OpenGL interop configure" cmake -S "${ROOT_DIR}" -B "${CUDA_GL_BUILD}" \
    -DEVAC_ENABLE_OPENGL=ON -DEVAC_ENABLE_CUDA=ON -DEVAC_ENABLE_OPENXR=OFF -DEVAC_BUILD_TESTS=ON
  run_stage "CUDA/OpenGL interop build" cmake --build "${CUDA_GL_BUILD}" --parallel --target evac_desktop_gl
  if [ "${EVAC_GRAPHICS_RUN:-0}" = "1" ]; then
    run_stage "CUDA/OpenGL interop bounded capture" "${CUDA_GL_BUILD}/evac_desktop_gl" --backend cuda \
      --scene block --agents 400 --variant counting_grid --frames 30 \
      --frame-csv "${RESULT_DIR}/graphics_verify_cuda.csv"
  else
    record "SKIP" "CUDA/OpenGL interop runtime (set EVAC_GRAPHICS_RUN=1 on a matching display/GPU host)"
  fi
else
  record "SKIP" "CUDA/OpenGL interop build (nvcc and nvidia-smi are required)"
fi

if [ "$(uname -s)" = "Darwin" ]; then
  record "SKIP" "OpenXR OpenGL graphics target (this source supports Win32 or X11 GLX bindings; macOS has no selected binding)"
else
  XR_BUILD="${ROOT_DIR}/native/build/openxr-graphics-verify"
  run_stage "OpenXR OpenGL graphics configure" cmake -S "${ROOT_DIR}" -B "${XR_BUILD}" \
    -DEVAC_ENABLE_OPENGL=ON -DEVAC_ENABLE_OPENXR=ON -DEVAC_ENABLE_OPENXR_GRAPHICS=ON -DEVAC_ENABLE_CUDA=OFF
  run_stage "OpenXR OpenGL graphics build" cmake --build "${XR_BUILD}" --parallel --target evac_openxr_gl
  if [ "${EVAC_GRAPHICS_RUN:-0}" = "1" ]; then
    run_stage "OpenXR stereo bounded run" "${XR_BUILD}/evac_openxr_gl" --frames 30
  else
    record "SKIP" "OpenXR runtime/headset execution (set EVAC_GRAPHICS_RUN=1 with a compatible runtime)"
  fi
fi

if [ "${failed}" -ne 0 ]; then
  record "FAIL" "graphics verification"
  printf 'verification_exit=1\n' >>"${REPORT}"
  exit 1
fi
record "PASS" "graphics verification (all attempted stages completed; runtime skips are explicit)"
printf 'verification_exit=0\n' >>"${REPORT}"
