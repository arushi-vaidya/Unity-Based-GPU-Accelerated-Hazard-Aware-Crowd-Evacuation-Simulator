#include "common.cuh"

namespace evac_cuda {

__global__ void countCells(const DeviceAgent* agents, int* cellCounts, int* localRanks, const DeviceParams params) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= params.count) return;
  const int cx = max(0, min(params.width - 1, static_cast<int>(agents[i].position.x / params.cellSize)));
  const int cy = max(0, min(params.height - 1, static_cast<int>(agents[i].position.y / params.cellSize)));
  const int cell = cy * params.width + cx;
  localRanks[i] = agents[i].alive ? atomicAdd(&cellCounts[cell], 1) : 0;
}

__global__ void scatterCellIndices(const DeviceAgent* agents, const int* cellOffsets, const int* localRanks, int* sortedIndices, const DeviceParams params) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= params.count || !agents[i].alive) return;
  const int cx = max(0, min(params.width - 1, static_cast<int>(agents[i].position.x / params.cellSize)));
  const int cy = max(0, min(params.height - 1, static_cast<int>(agents[i].position.y / params.cellSize)));
  sortedIndices[cellOffsets[cy * params.width + cx] + localRanks[i]] = i;
}

__global__ void forceCountingGrid(const DeviceAgent* agents, const int* sortedIndices, const int* cellStart, const int* cellEnd, float2* forces, const DeviceParams params) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= params.count || !agents[i].alive) return;
  const DeviceAgent agent = agents[i]; float2 force = baseForce(agent, params);
  const int cx = static_cast<int>(agent.position.x / params.cellSize), cy = static_cast<int>(agent.position.y / params.cellSize);
  const int cellRadius = max(1, static_cast<int>(ceilf(params.interactionCutoff / params.cellSize)));
  for (int dy = -cellRadius; dy <= cellRadius; ++dy) for (int dx = -cellRadius; dx <= cellRadius; ++dx) {
    const int nx = cx + dx, ny = cy + dy; if (nx < 0 || ny < 0 || nx >= params.width || ny >= params.height) continue;
    const int cell = ny * params.width + nx;
    for (int k = cellStart[cell]; k < cellEnd[cell]; ++k) { const int j = sortedIndices[k]; if (j != i && agents[j].alive && norm(sub(agent.position, agents[j].position)) <= params.interactionCutoff) force = add(force, pairForce(agent, agents[j], params)); }
  }
  forces[i] = force;
}

}  // namespace evac_cuda
