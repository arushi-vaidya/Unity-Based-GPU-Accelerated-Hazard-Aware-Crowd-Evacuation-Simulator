# Native scenario analysis

Source: `/Users/animesh/EL 7/experiments/results/cpu_scenarios.csv`

| Experiment | Case | Mean step (ms) | Evacuated | Alive | Hazard updates | Exposure (s) | Route updates | Route latency (steps) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| E6 | fire_off | 0.106296 | 6 | 394 | 0 | 0.000000 | 2 | -1 |
| E6 | fire_on | 0.101322 | 6 | 394 | 7 | 2.155000 | 9 | -1 |
| E7 | close_exit_0 | 0.094773 | 4 | 396 | 0 | 0.000000 | 3 | 0 |
| E8 | fire_flow_overhead | 0.006557 | 6 | 394 | 7 | 2.155000 | 7 | -1 |

## Pairwise interpretation

- E6 fire-on versus fire-off exposure delta: 2.155000 s.
- E6 fire-on hazard updates: 7; fire-off hazard updates: 0.
- E7 close-exit route latency: 0 fixed step(s); route updates 2 -> 3.
- E8 fire/flow step-cost delta: 0.006557 ms per step (6.865% of the 0.095517 ms fire-off denominator); hazard updates delta: 7.

These are CPU reference measurements for scenario plumbing, not CUDA, OpenGL, VR, or research acceptance results.
