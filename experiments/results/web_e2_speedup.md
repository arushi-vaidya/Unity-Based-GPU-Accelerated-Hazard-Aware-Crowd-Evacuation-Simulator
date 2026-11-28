# E2 speedup on this host

WebGPU (browser, Apple GPU) vs native C++ CPU reference with 1 and 8 OpenMP threads (Homebrew libomp), uniform density. Native agent counts are matched to the nearest WebGPU count within 12%; the scenes differ in size (native hall vs web Scene C), so treat ratios as indicative.

| Variant | N | WebGPU ms | C++ 1T ms | C++ 8T ms | GPU vs 1T | GPU vs 8T | OpenMP scaling |
|---|---|---|---|---|---|---|---|
| brute | 1000 | 0.181 | 1.800 | 0.430 | 9.9x | 2.4x | 4.19x |
| brute | 2000 | 0.349 | 6.910 | 1.585 | 19.8x | 4.5x | 4.36x |
| brute | 5000 | 1.700 | 45.217 | 8.970 | 26.6x | 5.3x | 5.04x |
| brute | 9000 | 6.642 | 137.780 | 61.584 | 20.7x | 9.3x | 2.24x |
| sorted_grid | 1000 | 0.119 | 0.459 | 0.228 | 3.9x | 1.9x | 2.02x |
| sorted_grid | 2000 | 0.138 | 1.255 | 0.515 | 9.1x | 3.7x | 2.43x |
| sorted_grid | 5000 | 0.207 | 6.066 | 1.675 | 29.2x | 8.1x | 3.62x |
| sorted_grid | 9000 | 0.307 | 9.099 | 3.257 | 29.6x | 10.6x | 2.79x |
| counting_grid | 1000 | 0.066 | 0.382 | 0.198 | 5.8x | 3.0x | 1.93x |
| counting_grid | 2000 | 0.077 | 1.153 | 0.408 | 15.0x | 5.3x | 2.82x |
| counting_grid | 5000 | 0.070 | 5.836 | 1.339 | 83.2x | 19.1x | 4.36x |
| counting_grid | 9000 | 0.090 | 8.423 | 2.370 | 93.7x | 26.4x | 3.55x |
