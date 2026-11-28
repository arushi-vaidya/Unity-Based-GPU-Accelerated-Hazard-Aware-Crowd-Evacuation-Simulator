#include "common.cuh"

namespace evac_cuda {

__global__ void integrateAgents(DeviceAgent* agents, const float2* forces, const DeviceParams params) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= params.count || !agents[i].alive) return;
  DeviceAgent agent = agents[i];
  agent.velocity = add(agent.velocity, mul(forces[i], params.dt / params.mass));
  const float speed = norm(agent.velocity);
  const float maxSpeed = params.maxSpeedFactor * agent.preferredSpeed;
  if (speed > maxSpeed) agent.velocity = mul(agent.velocity, maxSpeed / speed);
  const float2 next = add(agent.position, mul(agent.velocity, params.dt));
  const int cx = static_cast<int>(next.x / params.cellSize);
  const int cy = static_cast<int>(next.y / params.cellSize);
  const bool inside = cx >= 0 && cy >= 0 && cx < params.width && cy < params.height;
  const bool blocked = !inside || (params.walls != nullptr && params.walls[cy * params.width + cx] != 0) ||
                       (params.hazard != nullptr && params.hazard[cy * params.width + cx] == 1);
  if (blocked) {
    agent.velocity = mul(agent.velocity, 0.2f);
  } else {
    agent.position = next;
    if (consumeExitCapacity(agent.position.x, agent.position.y, params)) {
      agent.alive = 0;
      agent.velocity = make_float2(0.0f, 0.0f);
    }
  }
  agents[i] = agent;
}

}  // namespace evac_cuda
