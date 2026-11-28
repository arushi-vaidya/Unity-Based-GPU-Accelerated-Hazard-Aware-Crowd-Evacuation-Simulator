# Experiment protocol

Every run must record backend, scene, variant, density, agent count, seed, timestep, warmup, samples, mean step time, standard deviation, machine, GPU/driver/CUDA versions when available, and completion/error status.

`tools/run_experiment.py` writes a CSV plus a matching `.metadata.json` sidecar containing the UTC
timestamp, host, OS, architecture, compiler/CMake/CUDA/NVIDIA discovery results, executable, config,
row count, and detected Git provenance. A missing Git commit is recorded as `null`; it is never guessed.

## CPU smoke workflow

```bash
./scripts/run_cpu_benchmark.sh
python3 tools/plot_benchmark.py experiments/results/cpu_smoke_benchmark.csv experiments/results/cpu_smoke_benchmark.svg
```

The smoke command also writes `experiments/results/cpu_smoke_benchmark.metadata.json`.

For a configured multi-count CPU run:

```bash
python3 tools/run_experiment.py experiments/configs/cpu_smoke.json \
  --executable native/build/cpu-manual/evac_cli \
  --output experiments/results/cpu_configured.csv
python3 tools/validate_benchmark_csv.py experiments/results/cpu_configured.csv
```

The resulting CSV is labelled `cpu_reference`; it must not be combined with GPU or browser measurements without an explicit backend column and separate analysis.

On an NVIDIA host after building the CUDA target, the same orchestrator can run the CUDA force-kernel
configuration:

```bash
python3 tools/run_experiment.py experiments/configs/cuda_force_smoke.json \
  --executable native/build/cuda/evac_cuda_benchmark \
  --output experiments/results/cuda_force_smoke.csv
python3 tools/validate_benchmark_csv.py experiments/results/cuda_force_smoke.csv
```

The CUDA configuration measures device force/index work only. It is not a full GPU evacuation result.

The six-count E1 CPU configuration is provided at `experiments/configs/e1_scaling_cpu.json`. It is
intentionally not included among the checked-in smoke results: run it on the target machine, validate the
CSV, and keep the resulting measurements separate from smoke data.
The current hall scene produced an actual maximum of 9,147 valid agents for the requested 10,000 case;
the raw CSV records actual population, not the requested count.

```bash
./scripts/run_cpu_e1.sh
```

E3 density analysis is kept separate from the benchmark rows:

```bash
./scripts/run_density_analysis.sh
```

For a native scenario run with per-step telemetry:

```bash
native/build/cpu-manual/evac_cli --scene block --agents 400 --steps 2000 \
  --variant counting_grid --telemetry experiments/results/block_telemetry.csv
```

The deterministic E6-E8 CPU scenario runner applies paired fire state and an exit edit inside one
native process, then emits a machine-readable summary and analysis table:

```bash
./scripts/run_cpu_scenarios.sh
cat experiments/results/cpu_scenarios.csv
cat experiments/results/cpu_scenarios.md
cat experiments/results/cpu_scenarios.metadata.json
```

Its route-edit latency is measured in fixed simulation steps. These rows validate scenario plumbing
and CPU behaviour; they are not CUDA, OpenGL, VR, or final research acceptance measurements.

For the full CUDA device-state pipeline on an NVIDIA host (all three variants; one
validated telemetry CSV and metadata sidecar per variant):

```bash
cmake --preset native-cuda
cmake --build native/build/cuda --target evac_cuda_smoke evac_cuda_pipeline
ctest --test-dir native/build/cuda --output-on-failure
./scripts/run_cuda_pipeline.sh
```

The full pipeline command writes one telemetry row per fixed timestep and fails if the executable,
output, columns, row count, or non-negative metrics are invalid. It never substitutes CPU execution.

For E2 comparison after collecting matching CPU and CUDA force/index CSVs:

```bash
python3 tools/analyze_e2.py experiments/results/cpu_configured.csv \
  experiments/results/cuda_force_smoke.csv --output experiments/results/e2_cpu_cuda.md
```

The reproducible paired runner is `./scripts/run_e2_comparison.sh`; it builds both
backends, runs the same room/400-agent/seed/workload configuration, validates both
schemas, and produces the comparison. It exits with code 2 when CUDA dependencies are
unavailable.

For E5 on a configured OpenGL display host:

```bash
native/build/desktop-gl/evac_desktop_gl --scene block --agents 400 \
  --variant counting_grid --frames 600 --frame-csv experiments/results/e5_render.csv
```

For E4 Nsight Compute capture on an NVIDIA host with `ncu`:

```bash
./scripts/run_cuda_profile.sh
```

The script fails with exit code 2 when `ncu` or the CUDA benchmark is unavailable and never emits a
synthetic profile.

## E1-E8 mapping

| ID | Required output |
| --- | --- |
| E1 | Step time and throughput across agent counts, variants, and density regimes |
| E2 | CPU versus CUDA speedup plus correctness comparison |
| E3 | Sparse versus packed cell occupancy and step cost |
| E4 | Kernel timings and Nsight metrics before/after one optimization |
| E5 | Native OpenGL/VR rendering frame times with LOD conditions |
| E6 | Hazard-on/off evacuation and congestion outcomes |
| E7 | Exit-edit action-to-route-update latency and changed behaviour |
| E8 | Hazard/flow-field overhead relative to crowd step time |

Warm up before timing, repeat 5-10 times where feasible, preserve raw rows, and report mean, standard deviation, and sample count. Never synthesize missing GPU rows.
