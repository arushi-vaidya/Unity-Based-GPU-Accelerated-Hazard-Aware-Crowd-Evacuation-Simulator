#include "kernels.cuh"
#include "pipeline.cuh"

#include <cmath>
#include <algorithm>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
void check(cudaError_t status, const char* operation) {
  if (status != cudaSuccess) throw std::runtime_error(std::string(operation) + ": " + cudaGetErrorString(status));
}
}

int main() {
  try {
    evac_cuda::DeviceAgent hostAgents[2] = {
      {{0.0f, 0.0f}, {0.0f, 0.0f}, 0.30f, 1.30f, 1},
      {{0.5f, 0.0f}, {0.0f, 0.0f}, 0.30f, 1.30f, 1},
    };
    std::vector<float2> hostFlow(64, make_float2(1.0f, 0.0f));
    std::vector<float> hostWallDistance(64, 10.0f);
    std::vector<float2> hostWallNormals(64, make_float2(0.0f, 0.0f));
    evac_cuda::DeviceParams params{};
    params.count = 2;
    params.width = 8;
    params.height = 8;
    params.cellSize = 1.0f;
    params.dt = 0.005f;
    params.mass = 80.0f;
    params.relaxation = 0.5f;
    params.repulsionA = 2000.0f;
    params.repulsionB = 0.08f;
    params.bodyForce = 120000.0f;
    params.friction = 240000.0f;
    params.interactionCutoff = 1.0f;
    params.maxSpeedFactor = 2.0f;
    evac_cuda::DeviceAgent* deviceAgents = nullptr; float2* deviceForces = nullptr;
    float2* deviceFlow = nullptr; float* deviceWallDistance = nullptr; float2* deviceWallNormals = nullptr; unsigned char* deviceWalls = nullptr;
    float2 hostForces[2]{};
    check(cudaMalloc(&deviceAgents, sizeof(hostAgents)), "cudaMalloc agents");
    check(cudaMalloc(&deviceForces, sizeof(hostForces)), "cudaMalloc forces");
    check(cudaMalloc(&deviceFlow, hostFlow.size() * sizeof(float2)), "cudaMalloc flow");
    check(cudaMalloc(&deviceWallDistance, hostWallDistance.size() * sizeof(float)), "cudaMalloc wall distance");
    check(cudaMalloc(&deviceWallNormals, hostWallNormals.size() * sizeof(float2)), "cudaMalloc wall normals");
    std::vector<unsigned char> hostWalkableWalls(64, 0);
    hostWalkableWalls[0] = 1;
    check(cudaMalloc(&deviceWalls, hostWalkableWalls.size()), "cudaMalloc walls");
    check(cudaMemcpy(deviceAgents, hostAgents, sizeof(hostAgents), cudaMemcpyHostToDevice), "copy agents");
    check(cudaMemcpy(deviceFlow, hostFlow.data(), hostFlow.size() * sizeof(float2), cudaMemcpyHostToDevice), "copy flow");
    check(cudaMemcpy(deviceWallDistance, hostWallDistance.data(), hostWallDistance.size() * sizeof(float), cudaMemcpyHostToDevice), "copy wall distance");
    check(cudaMemcpy(deviceWallNormals, hostWallNormals.data(), hostWallNormals.size() * sizeof(float2), cudaMemcpyHostToDevice), "copy wall normals");
    check(cudaMemcpy(deviceWalls, hostWalkableWalls.data(), hostWalkableWalls.size(), cudaMemcpyHostToDevice), "copy integration walls");
    params.flow = deviceFlow; params.wallDistance = deviceWallDistance; params.wallNormals = deviceWallNormals; params.walls = deviceWalls;
    evac_cuda::forceBrute<<<1, 32>>>(deviceAgents, deviceForces, params);
    check(cudaGetLastError(), "forceBrute launch");
    check(cudaDeviceSynchronize(), "forceBrute synchronize");
    evac_cuda::integrateAgents<<<1, 32>>>(deviceAgents, deviceForces, params);
    check(cudaGetLastError(), "integrateAgents launch");
    check(cudaDeviceSynchronize(), "integrateAgents synchronize");
    check(cudaMemcpy(hostAgents, deviceAgents, sizeof(hostAgents), cudaMemcpyDeviceToHost), "copy integrated agents");
    check(cudaMemcpy(hostForces, deviceForces, sizeof(hostForces), cudaMemcpyDeviceToHost), "copy forces");
    check(cudaFree(deviceAgents), "free agents");
    check(cudaFree(deviceForces), "free forces");
    check(cudaFree(deviceFlow), "free flow");
    check(cudaFree(deviceWallDistance), "free wall distance");
    check(cudaFree(deviceWallNormals), "free wall normals");
    check(cudaFree(deviceWalls), "free integration walls");
    if (!std::isfinite(hostForces[0].x) || !std::isfinite(hostForces[1].x)) throw std::runtime_error("non-finite force");

    std::vector<unsigned char> hostHazard(64, 0), hostWalls(64, 0), hostNextHazard(64, 0);
    hostHazard[3 * 8 + 3] = 1;
    unsigned char* deviceHazard = nullptr; unsigned char* deviceNextHazard = nullptr; unsigned char* deviceHazardWalls = nullptr;
    check(cudaMalloc(&deviceHazard, hostHazard.size()), "cudaMalloc hazard");
    check(cudaMalloc(&deviceNextHazard, hostNextHazard.size()), "cudaMalloc next hazard");
    check(cudaMalloc(&deviceHazardWalls, hostWalls.size()), "cudaMalloc walls");
    check(cudaMemcpy(deviceHazard, hostHazard.data(), hostHazard.size(), cudaMemcpyHostToDevice), "copy hazard");
    check(cudaMemcpy(deviceHazardWalls, hostWalls.data(), hostWalls.size(), cudaMemcpyHostToDevice), "copy walls");
    evac_cuda::fireStep<<<dim3(1, 1), dim3(8, 8)>>>(deviceHazard, deviceNextHazard, deviceHazardWalls, 8, 8, 1.0f, 17U);
    check(cudaGetLastError(), "fireStep launch");
    check(cudaDeviceSynchronize(), "fireStep synchronize");
    check(cudaMemcpy(hostNextHazard.data(), deviceNextHazard, hostNextHazard.size(), cudaMemcpyDeviceToHost), "copy next hazard");
    if (hostNextHazard[3 * 8 + 3] != 2) throw std::runtime_error("fire kernel did not advance source");
    check(cudaFree(deviceHazard), "free hazard");
    check(cudaFree(deviceNextHazard), "free next hazard");
    check(cudaFree(deviceHazardWalls), "free walls");

    std::vector<float> hostCost(64, 1.0f), hostDistance(64, 1.0e20f), hostNextDistance(64, 1.0e20f);
    std::vector<float2> hostDirection(64);
    hostDistance[3 * 8 + 3] = 0.0f;
    float* deviceCost = nullptr; float* deviceDistance = nullptr; float* deviceNextDistance = nullptr;
    float2* deviceDirection = nullptr; int* deviceChanged = nullptr;
    check(cudaMalloc(&deviceCost, hostCost.size() * sizeof(float)), "cudaMalloc cost");
    check(cudaMalloc(&deviceDistance, hostDistance.size() * sizeof(float)), "cudaMalloc distance");
    check(cudaMalloc(&deviceNextDistance, hostNextDistance.size() * sizeof(float)), "cudaMalloc next distance");
    check(cudaMalloc(&deviceDirection, hostDirection.size() * sizeof(float2)), "cudaMalloc direction");
    check(cudaMalloc(&deviceChanged, sizeof(int)), "cudaMalloc changed");
    check(cudaMemcpy(deviceCost, hostCost.data(), hostCost.size() * sizeof(float), cudaMemcpyHostToDevice), "copy cost");
    check(cudaMemcpy(deviceDistance, hostDistance.data(), hostDistance.size() * sizeof(float), cudaMemcpyHostToDevice), "copy distance");
    check(cudaMemset(deviceChanged, 0, sizeof(int)), "clear changed");
    evac_cuda::relaxDistance<<<dim3(1, 1), dim3(8, 8)>>>(deviceCost, deviceHazardWalls, deviceDistance, deviceNextDistance, 8, 8, deviceChanged);
    check(cudaGetLastError(), "relaxDistance launch");
    evac_cuda::flowDirection<<<dim3(1, 1), dim3(8, 8)>>>(deviceNextDistance, deviceHazardWalls, deviceDirection, 8, 8);
    check(cudaGetLastError(), "flowDirection launch");
    check(cudaDeviceSynchronize(), "flow kernels synchronize");
    check(cudaMemcpy(hostNextDistance.data(), deviceNextDistance, hostNextDistance.size() * sizeof(float), cudaMemcpyDeviceToHost), "copy next distance");
    check(cudaMemcpy(hostDirection.data(), deviceDirection, hostDirection.size() * sizeof(float2), cudaMemcpyDeviceToHost), "copy direction");
    if (!std::isfinite(hostNextDistance[3 * 8 + 2]) || !std::isfinite(hostDirection[3 * 8 + 2].x)) throw std::runtime_error("flow kernel produced non-finite output");
    check(cudaFree(deviceCost), "free cost");
    check(cudaFree(deviceDistance), "free distance");
    check(cudaFree(deviceNextDistance), "free next distance");
    check(cudaFree(deviceDirection), "free direction");
    check(cudaFree(deviceChanged), "free changed");

    {
      evac_cuda::DeviceSimulation empty(evac::makeScene("room"), {}, evac::SearchVariant::CountingGrid, 17U);
      empty.initialize({});
      empty.runSteps(1);
      if (empty.telemetry().size() != 1) throw std::runtime_error("empty CUDA pipeline telemetry mismatch");
      std::string emptyError;
      if (!empty.validateFinite(&emptyError)) throw std::runtime_error(emptyError);
    }
    {
      evac::Simulation edgeCpu(evac::makeScene("block"), {}, evac::SearchVariant::Brute, 29U);
      edgeCpu.spawn(24, true);
      evac_cuda::DeviceSimulation edgeGpu(evac::makeScene("block"), {}, evac::SearchVariant::CountingGrid, 29U);
      edgeGpu.initialize(edgeCpu.agents());
      for (std::size_t exit = 0; exit < edgeGpu.scene().exits.size(); ++exit) edgeGpu.toggleExit(exit, false);
      edgeGpu.runSteps(2);
      std::string edgeError;
      if (!edgeGpu.validateFinite(&edgeError)) throw std::runtime_error(edgeError);
    }

    for (evac::SearchVariant variant : {evac::SearchVariant::Brute,
                                        evac::SearchVariant::SortedGrid,
                                        evac::SearchVariant::CountingGrid}) {
      evac::Simulation cpu(evac::makeScene("block"), {}, variant, 901U);
      cpu.spawn(24, false);
      cpu.setVariant(evac::SearchVariant::Brute);
      const std::vector<evac::Vec2> cpuForces = [&]() {
        std::vector<evac::Vec2> result;
        result.reserve(cpu.agents().size());
        for (std::size_t i = 0; i < cpu.agents().size(); ++i) result.push_back(cpu.computeForce(i));
        return result;
      }();
      evac_cuda::DeviceSimulation gpu(evac::makeScene("block"), {}, variant, 901U);
      gpu.initialize(cpu.agents());
      // Reinitialization must replace all persistent buffers and counters rather
      // than retaining state from a prior run.
      gpu.initialize(cpu.agents());
      cpu.runSteps(1);
      gpu.runSteps(1);
      const auto gpuForces = gpu.downloadForces();
      if (gpuForces.size() != cpuForces.size()) throw std::runtime_error("GPU/CPU force count mismatch");
      for (std::size_t i = 0; i < gpuForces.size(); ++i) {
        const float tolerance = 1.0e-2f + 0.05f * std::max(1.0f, evac::length(cpuForces[i]));
        if (evac::length(gpuForces[i] - cpuForces[i]) > tolerance)
          throw std::runtime_error(std::string("GPU/CPU force mismatch for variant ") + evac::variantName(variant));
      }
      cpu.runSteps(4);
      gpu.runSteps(4);
      std::string stateError;
      if (!gpu.validateFinite(&stateError)) throw std::runtime_error(stateError);
      const auto gpuAgents = gpu.downloadAgents();
      if (gpuAgents.size() != cpu.agents().size()) throw std::runtime_error("GPU/CPU agent count mismatch");
      for (std::size_t i = 0; i < gpuAgents.size(); ++i) {
        const float positionError = evac::length(gpuAgents[i].position - cpu.agents()[i].position);
        const float velocityError = evac::length(gpuAgents[i].velocity - cpu.agents()[i].velocity);
        if (!std::isfinite(positionError) || !std::isfinite(velocityError) || positionError > 0.75f || velocityError > 2.5f)
          throw std::runtime_error(std::string("GPU/CPU state mismatch for variant ") + evac::variantName(variant));
      }
      if (gpu.telemetry().size() != 5) throw std::runtime_error("GPU telemetry length mismatch");
    }
    std::cout << "evac_cuda_smoke: PASS backend=cuda variant=brute\n";
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "evac_cuda_smoke: FAIL " << error.what() << '\n';
    return 1;
  }
}
