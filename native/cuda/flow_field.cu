#include "common.cuh"

namespace evac_cuda {

__global__ void refillExitTokens(DeviceExit* exits, int exitCount, float dt) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= exitCount || !exits[i].open) return;
  exits[i].tokens = fminf(exits[i].capacityPerSecond * 2.0f,
                          exits[i].tokens + exits[i].capacityPerSecond * dt);
}

__global__ void buildFlowCost(const unsigned char* hazard, const unsigned char* walls, float* cost, int width, int height) {
  const int x = blockIdx.x * blockDim.x + threadIdx.x;
  const int y = blockIdx.y * blockDim.y + threadIdx.y;
  if (x >= width || y >= height) return;
  const int id = y * width + x;
  // Hazard type 1 is actively burning and is not walkable in the CPU
  // reference (Scene::walkable). Keep the device route field identical.
  if (walls[id] || hazard[id] == 1) cost[id] = 1.0e20f;
  else cost[id] = hazard[id] == 2 ? 4.0f : 1.0f;
}

__device__ inline bool exitCellGrid(int x, int y, const DeviceExit& exit, int width) {
  if (exit.x <= 1 || exit.x >= width - 2)
    return abs(y - exit.y) <= exit.halfWidth && abs(x - exit.x) <= 1;
  return abs(x - exit.x) <= exit.halfWidth && abs(y - exit.y) <= 1;
}

__global__ void initializeDistance(const unsigned char* walls, const DeviceExit* exits, int exitCount, float* distance, int width, int height) {
  const int x = blockIdx.x * blockDim.x + threadIdx.x;
  const int y = blockIdx.y * blockDim.y + threadIdx.y;
  if (x >= width || y >= height) return;
  const int id = y * width + x;
  bool isExit = false;
  for (int i = 0; i < exitCount; ++i) {
    if (exits[i].open && exitCellGrid(x, y, exits[i], width)) {
      isExit = true;
      break;
    }
  }
  distance[id] = (!walls[id] && isExit) ? 0.0f : 1.0e20f;
}

__global__ void relaxDistance(const float* cost, const unsigned char* walls, const float* input, float* output, int width, int height, int* changed) {
  const int x = blockIdx.x * blockDim.x + threadIdx.x, y = blockIdx.y * blockDim.y + threadIdx.y;
  if (x >= width || y >= height) return;
  const int id = y * width + x;
  if (walls[id]) { output[id] = 1.0e20f; return; }
  float best = input[id];
  if (cost[id] < 1.0e20f) {
    for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx) {
      if (!dx && !dy) continue;
      const int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= width || ny >= height || walls[ny * width + nx]) continue;
      const float step = (dx && dy) ? 1.41421356f : 1.0f;
      best = fminf(best, input[ny * width + nx] + step * cost[id]);
    }
  }
  output[id] = best;
  if (best + 1.0e-5f < input[id]) atomicExch(changed, 1);
}

__global__ void flowDirection(const float* distance, const unsigned char* walls, float2* direction, int width, int height) {
  const int x = blockIdx.x * blockDim.x + threadIdx.x, y = blockIdx.y * blockDim.y + threadIdx.y;
  if (x >= width || y >= height) return;
  const int id = y * width + x;
  if (walls[id] || distance[id] >= 5.0e19f) {
    direction[id] = make_float2(0.0f, 0.0f);
    return;
  }
  float best = distance[id];
  float2 result = make_float2(0.0f, 0.0f);
  for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx) {
    const int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= width || ny >= height || walls[ny * width + nx]) continue;
    const float candidate = distance[ny * width + nx];
    if (candidate < best) {
      best = candidate;
      result = make_float2(static_cast<float>(dx), static_cast<float>(dy));
    }
  }
  direction[id] = normalizeSafe(result);
}

}  // namespace evac_cuda
