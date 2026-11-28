#pragma once

#include "common.cuh"
#include "evac/simulation.hpp"

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace evac_cuda {

struct PipelineTelemetry {
  float simulatedSeconds = 0.0f;
  double stepMilliseconds = 0.0;
  std::size_t totalAgents = 0;
  std::size_t aliveAgents = 0;
  std::size_t evacuatedAgents = 0;
  std::size_t unreachableAgents = 0;
  std::size_t hazardExposedAgents = 0;
  std::size_t routeUpdates = 0;
  std::size_t hazardUpdates = 0;
  double hazardExposureSeconds = 0.0;
  float averageSpeed = 0.0f;
  float maxSpeed = 0.0f;
};

class DeviceSimulation {
 public:
  DeviceSimulation(evac::Scene scene, evac::Parameters params,
                   evac::SearchVariant variant, std::uint32_t seed);
  ~DeviceSimulation();

  DeviceSimulation(const DeviceSimulation&) = delete;
  DeviceSimulation& operator=(const DeviceSimulation&) = delete;

  void initialize(const std::vector<evac::Agent>& agents);
  void step();
  void runSteps(std::size_t steps);
  void setVariant(evac::SearchVariant variant);
  void toggleExit(std::size_t exitIndex, bool open);
  void setFireEnabled(bool enabled);

  const evac::Scene& scene() const { return scene_; }
  const std::vector<PipelineTelemetry>& telemetry() const { return telemetry_; }
  std::vector<evac::Agent> downloadAgents() const;
  std::vector<evac::Vec2> downloadForces() const;
  std::vector<std::uint8_t> downloadHazard() const;
  std::vector<evac::Vec2> downloadFlow() const;
  const DeviceAgent* deviceAgents() const;
  int deviceAgentCount() const;
  bool validateFinite(std::string* error) const;

 private:
  struct Impl;
  evac::Scene scene_;
  evac::Parameters params_;
  evac::SearchVariant variant_;
  std::uint32_t seed_;
  float elapsed_ = 0.0f;
  std::size_t stepNumber_ = 0;
  std::size_t routeUpdates_ = 0;
  std::size_t hazardUpdates_ = 0;
  std::vector<PipelineTelemetry> telemetry_;
  Impl* impl_ = nullptr;

  void rebuildFlowField();
  DeviceParams gpuParams() const;
  void buildIndex();
  void appendTelemetry(double stepMilliseconds);
};

}  // namespace evac_cuda
