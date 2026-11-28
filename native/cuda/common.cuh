#pragma once

#include <cuda_runtime.h>

namespace evac_cuda {

struct DeviceAgent {
  float2 position;
  float2 velocity;
  float radius;
  float preferredSpeed;
  unsigned char alive;
};

struct DeviceExit {
  int x;
  int y;
  int halfWidth;
  unsigned char open;
  float capacityPerSecond;
  float tokens;
};

struct DeviceParams {
  int count;
  int width;
  int height;
  float cellSize;
  float dt;
  float mass;
  float relaxation;
  float repulsionA;
  float repulsionB;
  float bodyForce;
  float friction;
  float interactionCutoff;
  float maxSpeedFactor;
  const float2* flow;
  const float* wallDistance;
  const float2* wallNormals;
  const unsigned char* walls;
  DeviceExit* exits;
  int exitCount;
  const unsigned char* hazard;
};

__device__ inline float2 add(float2 a, float2 b) { return make_float2(a.x + b.x, a.y + b.y); }
__device__ inline float2 sub(float2 a, float2 b) { return make_float2(a.x - b.x, a.y - b.y); }
__device__ inline float2 mul(float2 a, float s) { return make_float2(a.x * s, a.y * s); }
__device__ inline float norm(float2 a) { return sqrtf(a.x * a.x + a.y * a.y); }
__device__ inline float2 normalizeSafe(float2 a) { const float n = norm(a); return n > 1.0e-6f ? mul(a, 1.0f / n) : make_float2(0.0f, 0.0f); }

__device__ inline int cellId(const DeviceAgent& agent, const DeviceParams& p) {
  const int cx = max(0, min(p.width - 1, static_cast<int>(agent.position.x / p.cellSize)));
  const int cy = max(0, min(p.height - 1, static_cast<int>(agent.position.y / p.cellSize)));
  return cy * p.width + cx;
}

__device__ inline bool exitCell(int x, int y, const DeviceExit& exit, const DeviceParams& p) {
  if (exit.x <= 1 || exit.x >= p.width - 2)
    return abs(y - exit.y) <= exit.halfWidth && abs(x - exit.x) <= 1;
  return abs(x - exit.x) <= exit.halfWidth && abs(y - exit.y) <= 1;
}

__device__ inline bool consumeExitCapacity(float x, float y, const DeviceParams& p) {
  const int cellX = static_cast<int>(x / p.cellSize);
  const int cellY = static_cast<int>(y / p.cellSize);
  if (p.exits == nullptr) return false;
  for (int i = 0; i < p.exitCount; ++i) {
    DeviceExit& exit = p.exits[i];
    if (!exit.open || !exitCell(cellX, cellY, exit, p)) continue;
    unsigned int observed = __float_as_uint(exit.tokens);
    while (__uint_as_float(observed) >= 1.0f) {
      const unsigned int desired = __float_as_uint(__uint_as_float(observed) - 1.0f);
      const unsigned int previous = atomicCAS(reinterpret_cast<unsigned int*>(&exit.tokens), observed, desired);
      if (previous == observed) return true;
      observed = previous;
    }
  }
  return false;
}

__device__ inline float2 baseForce(const DeviceAgent& agent, const DeviceParams& p) {
  float2 force = make_float2(0.0f, 0.0f);
  const int id = cellId(agent, p);
  if (p.flow != nullptr) {
    const float2 desiredVelocity = mul(p.flow[id], agent.preferredSpeed);
    force = mul(sub(desiredVelocity, agent.velocity), p.mass / p.relaxation);
  }
  if (p.wallDistance != nullptr && p.wallNormals != nullptr) {
    const float distanceToWall = p.wallDistance[id];
    if (isfinite(distanceToWall) && distanceToWall < agent.radius + p.repulsionB) {
      const float overlap = fmaxf(0.0f, agent.radius - distanceToWall);
      const float magnitude = p.repulsionA * expf((agent.radius - distanceToWall) / p.repulsionB) + p.bodyForce * overlap;
      force = add(force, mul(p.wallNormals[id], magnitude));
    }
  }
  return force;
}

__device__ inline float2 pairForce(const DeviceAgent& a, const DeviceAgent& b, const DeviceParams& p) {
  const float2 delta = sub(a.position, b.position);
  const float distance = fmaxf(norm(delta), 1.0e-6f);
  const float2 normal = mul(delta, 1.0f / distance);
  const float overlap = fmaxf(0.0f, a.radius + b.radius - distance);
  const float magnitude = p.repulsionA * expf((a.radius + b.radius - distance) / p.repulsionB) + p.bodyForce * overlap;
  const float2 tangent = make_float2(-normal.y, normal.x);
  const float relativeTangentVelocity = (b.velocity.x - a.velocity.x) * tangent.x +
                                         (b.velocity.y - a.velocity.y) * tangent.y;
  return add(mul(normal, magnitude), mul(tangent, p.friction * overlap * relativeTangentVelocity));
}

}  // namespace evac_cuda
