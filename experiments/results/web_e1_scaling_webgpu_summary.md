# E1 summary - web_e1_scaling_webgpu.csv

Backend: webgpu, apple metal-3. Criterion: step time x steps-per-frame <= frame budget (real time at dt = 5 ms).

| Variant | Density | max N real time @60 FPS | max N real time @90 FPS | measured up to |
|---|---|---|---|---|
| brute | uniform | 8664 | 8651 | 20000 |
| brute | packed | 8162 | 8150 | 20000 |
| sorted_grid | uniform | 100000 (all measured N fit) | 100000 (all measured N fit) | 100000 |
| sorted_grid | packed | 100000 (all measured N fit) | 100000 (all measured N fit) | 100000 |
| counting_grid | uniform | 100000 (all measured N fit) | 100000 (all measured N fit) | 100000 |
| counting_grid | packed | 100000 (all measured N fit) | 100000 (all measured N fit) | 100000 |

Crossover vs brute force (step time):
- sorted_grid (uniform): faster than brute force at every measured N; the crossover is below N = 1000.
- counting_grid (uniform): faster than brute force at every measured N; the crossover is below N = 1000.
- sorted_grid (packed): faster than brute force at every measured N; the crossover is below N = 1000.
- counting_grid (packed): faster than brute force at every measured N; the crossover is below N = 1000.
