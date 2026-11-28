#!/bin/sh
# Build the native C++ targets on macOS with CMake: CPU reference (OpenMP via Homebrew libomp),
# smoke test, and the desktop OpenGL renderer (GL 4.1 core; see native/include/evac/gl_platform.hpp).
#   brew install cmake ninja glfw glm libomp
set -eu
ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
BUILD_DIR="${ROOT_DIR}/native/build/desktop-gl-mac"
OMP_PREFIX=$(brew --prefix libomp 2>/dev/null || true)
EXTRA=""
if [ -n "${OMP_PREFIX}" ] && [ -d "${OMP_PREFIX}" ]; then
  EXTRA="-DOpenMP_CXX_FLAGS=-Xpreprocessor\ -fopenmp\ -I${OMP_PREFIX}/include -DOpenMP_CXX_LIB_NAMES=omp -DOpenMP_omp_LIBRARY=${OMP_PREFIX}/lib/libomp.dylib"
fi
# shellcheck disable=SC2086
eval cmake -S "\"${ROOT_DIR}\"" -B "\"${BUILD_DIR}\"" -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DEVAC_ENABLE_OPENGL=ON -DEVAC_ENABLE_OPENMP=ON -DEVAC_BUILD_TESTS=ON ${EXTRA}
cmake --build "${BUILD_DIR}"
ctest --test-dir "${BUILD_DIR}/native" --output-on-failure
echo "Built ${BUILD_DIR}/native/evac_desktop_gl (run: ${BUILD_DIR}/native/evac_desktop_gl --help)"
