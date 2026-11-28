#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
BUILD_DIR="${ROOT_DIR}/native/build/cuda"

if ! command -v cmake >/dev/null 2>&1; then
  echo "CUDA build unavailable: cmake is not installed" >&2
  exit 2
fi
if ! command -v nvcc >/dev/null 2>&1; then
  echo "CUDA build unavailable: nvcc is not installed" >&2
  exit 2
fi

cmake -S "${ROOT_DIR}" -B "${BUILD_DIR}" -DEVAC_ENABLE_CUDA=ON -DEVAC_ENABLE_OPENMP=ON -DEVAC_BUILD_TESTS=ON
cmake --build "${BUILD_DIR}" --parallel
