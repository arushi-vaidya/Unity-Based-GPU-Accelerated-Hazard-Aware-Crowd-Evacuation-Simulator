#pragma once

#include "common.cuh"

namespace evac_cuda {

__global__ void forceBrute(const DeviceAgent* agents, float2* forces, DeviceParams params);
__global__ void computeCellKeys(const DeviceAgent* agents, int* keys, int* indices, DeviceParams params);
__global__ void forceSortedGrid(const DeviceAgent* agents, const int* sortedIndices, const int* cellStart, const int* cellEnd, float2* forces, DeviceParams params);
__global__ void countCells(const DeviceAgent* agents, int* cellCounts, int* localRanks, DeviceParams params);
__global__ void scatterCellIndices(const DeviceAgent* agents, const int* cellOffsets, const int* localRanks, int* sortedIndices, DeviceParams params);
__global__ void forceCountingGrid(const DeviceAgent* agents, const int* sortedIndices, const int* cellStart, const int* cellEnd, float2* forces, DeviceParams params);
__global__ void fireStep(const unsigned char* input, unsigned char* output, const unsigned char* walls, int width, int height, float probability, unsigned int seed);
__global__ void refillExitTokens(DeviceExit* exits, int exitCount, float dt);
__global__ void buildFlowCost(const unsigned char* hazard, const unsigned char* walls, float* cost, int width, int height);
__global__ void initializeDistance(const unsigned char* walls, const DeviceExit* exits, int exitCount, float* distance, int width, int height);
__global__ void relaxDistance(const float* cost, const unsigned char* walls, const float* input, float* output, int width, int height, int* changed);
__global__ void flowDirection(const float* distance, const unsigned char* walls, float2* direction, int width, int height);
__global__ void integrateAgents(DeviceAgent* agents, const float2* forces, DeviceParams params);

}  // namespace evac_cuda
