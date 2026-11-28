#include "common.cuh"

namespace evac_cuda {

__global__ void forceBrute(const DeviceAgent* agents, float2* forces, const DeviceParams params) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= params.count || !agents[i].alive) return;
  const DeviceAgent agent = agents[i];
  float2 force = baseForce(agent, params);
  for (int j = 0; j < params.count; ++j) {
    if (j == i || !agents[j].alive) continue;
    const float2 delta = sub(agent.position, agents[j].position);
    if (norm(delta) <= params.interactionCutoff) force = add(force, pairForce(agent, agents[j], params));
  }
  forces[i] = force;
}

}  // namespace evac_cuda
