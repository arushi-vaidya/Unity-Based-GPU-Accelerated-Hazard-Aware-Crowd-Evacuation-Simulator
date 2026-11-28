# E3 density analysis

Source: `/Users/animesh/EL 7/experiments/results/cpu_configured.csv`

| Density | Variant | Agents | Repetitions | Mean step (ms) |
| --- | --- | ---: | ---: | ---: |
| packed | brute | 100 | 3 | 0.047113 |
| packed | brute | 40 | 3 | 0.012779 |
| packed | brute | 400 | 3 | 0.387229 |
| packed | counting_grid | 100 | 3 | 0.054716 |
| packed | counting_grid | 40 | 3 | 0.019390 |
| packed | counting_grid | 400 | 3 | 0.220751 |
| packed | sorted_grid | 100 | 3 | 0.053366 |
| packed | sorted_grid | 40 | 3 | 0.018020 |
| packed | sorted_grid | 400 | 3 | 0.226114 |
| uniform | brute | 100 | 3 | 0.018828 |
| uniform | brute | 40 | 3 | 0.004945 |
| uniform | brute | 400 | 3 | 0.291513 |
| uniform | counting_grid | 100 | 3 | 0.017202 |
| uniform | counting_grid | 40 | 3 | 0.008828 |
| uniform | counting_grid | 400 | 3 | 0.113533 |
| uniform | sorted_grid | 100 | 3 | 0.016545 |
| uniform | sorted_grid | 40 | 3 | 0.007257 |
| uniform | sorted_grid | 400 | 3 | 0.120262 |

Uniform and packed rows are kept separate; this report does not infer physical occupancy beyond the configured density regimes.
