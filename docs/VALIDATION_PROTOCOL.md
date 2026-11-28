# Validation protocol

## Numerical verification

1. Run the native smoke test for all three variants.
2. Compare neighbour sets against brute force after every spatial-index build.
3. Add two-agent force fixtures for separated, touching, and overlapping agents.
4. Compare CPU/GPU force and next-state values with a pre-declared tolerance.
5. Use multiple seeds for aggregate evacuation statistics because atomics and floating-point order can differ.

## Behaviour validation

- Vary Scene A door width and record flow rate.
- Inspect congestion/arching at a narrow exit.
- Sweep preferred speed and record whether evacuation time exhibits a faster-is-slower region.
- Disable exits and verify unreachable agents are reported.
- Activate fire and verify blocked cells are removed from the flow field.
- Toggle exits during a run and measure route-update latency.
- Repeat all behaviour fixtures with fixed seeds.

The CUDA smoke executable now performs the force comparison after the first device step and compares
five-step positions/velocities and telemetry length for brute-force, sorted-grid, and counting-grid
dispatches. It also fails on non-finite device state. This is a deterministic small-fixture check,
not a replacement for large GPU experiments.

## Acceptance status

The project-plan targets (5% CPU/GPU mean agreement, 11.1 ms VR budget, 10% hazard overhead, and 0.5 s route updates) are proposed criteria. They must not be marked passed until the relevant tests run on the target hardware.
