#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
BUILD_DIR="${ROOT_DIR}/native/build/cpu-manual"
mkdir -p "${BUILD_DIR}"
LOCK_DIR="${BUILD_DIR}/.build.lock"
attempts=0
while ! mkdir "${LOCK_DIR}" 2>/dev/null; do
  attempts=$((attempts + 1))
  if [ "${attempts}" -ge 300 ]; then
    echo "CPU build unavailable: stale or busy build lock at ${LOCK_DIR}" >&2
    exit 2
  fi
  sleep 0.1
done
trap 'rmdir "${LOCK_DIR}"' EXIT
c++ -std=c++17 -O2 -Wall -Wextra -Wpedantic \
  "${ROOT_DIR}/native/src/simulation.cpp" \
  "${ROOT_DIR}/native/src/main.cpp" \
  -I"${ROOT_DIR}/native/include" \
  -o "${BUILD_DIR}/evac_cli"
c++ -std=c++17 -O2 -Wall -Wextra -Wpedantic \
  "${ROOT_DIR}/native/src/simulation.cpp" \
  "${ROOT_DIR}/native/tests/smoke.cpp" \
  -I"${ROOT_DIR}/native/include" \
  -o "${BUILD_DIR}/evac_smoke"
c++ -std=c++17 -O2 -Wall -Wextra -Wpedantic \
  "${ROOT_DIR}/native/src/simulation.cpp" \
  "${ROOT_DIR}/native/src/scenarios.cpp" \
  -I"${ROOT_DIR}/native/include" \
  -o "${BUILD_DIR}/evac_scenarios"
echo "Built ${BUILD_DIR}/evac_cli, ${BUILD_DIR}/evac_smoke, and ${BUILD_DIR}/evac_scenarios"
