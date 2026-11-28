#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
EXECUTABLE="${ROOT_DIR}/native/build/desktop-gl/evac_desktop_gl"
FULL_OUTPUT="${ROOT_DIR}/experiments/results/e5_render_full.csv"
HALF_OUTPUT="${ROOT_DIR}/experiments/results/e5_render_half.csv"
if [ ! -x "${EXECUTABLE}" ]; then
  echo "E5 rendering capture unavailable: ${EXECUTABLE} is not built" >&2
  exit 2
fi
mkdir -p "${ROOT_DIR}/experiments/results"
"${EXECUTABLE}" --backend cpu --scene block --agents 400 --variant counting_grid --lod full \
  --frames 600 --frame-csv "${FULL_OUTPUT}"
"${EXECUTABLE}" --backend cpu --scene block --agents 400 --variant counting_grid --lod half \
  --frames 600 --frame-csv "${HALF_OUTPUT}"
test -s "${FULL_OUTPUT}"
test -s "${HALF_OUTPUT}"
python3 "${ROOT_DIR}/tools/analyze_render.py" "${FULL_OUTPUT}" \
  --output "${ROOT_DIR}/experiments/results/e5_render_full.md"
python3 "${ROOT_DIR}/tools/analyze_render.py" "${HALF_OUTPUT}" \
  --output "${ROOT_DIR}/experiments/results/e5_render_half.md"
python3 "${ROOT_DIR}/tools/write_experiment_metadata.py" \
  --config "${ROOT_DIR}/experiments/configs/e5_render_cpu.json" \
  --executable "${EXECUTABLE}" --output "${FULL_OUTPUT}" --status measured
python3 "${ROOT_DIR}/tools/write_experiment_metadata.py" \
  --config "${ROOT_DIR}/experiments/configs/e5_render_cpu.json" \
  --executable "${EXECUTABLE}" --output "${HALF_OUTPUT}" --status measured
echo "render_csv=${FULL_OUTPUT},${HALF_OUTPUT} status=measured"
