#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
"${ROOT_DIR}/scripts/build_native_cpu.sh"
"${ROOT_DIR}/native/build/cpu-manual/evac_smoke"
