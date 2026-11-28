#include "pipeline.cuh"

#include "kernels.cuh"

#include <cuda_runtime.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <limits>
#include <stdexcept>
#include <string>
#include <utility>

#include <thrust/copy.h>
#include <thrust/device_vector.h>
#include <thrust/fill.h>
#include <thrust/host_vector.h>
#include <thrust/scan.h>
#include <thrust/sequence.h>
#include <thrust/sort.h>

namespace evac_cuda {
namespace {

void check(cudaError_t status, const char* operation) {
  if (status != cudaSuccess)
    throw std::runtime_error(std::string(operation) + ": " + cudaGetErrorString(status));
}

void checkLaunch(const char* operation) {
  check(cudaGetLastError(), operation);
}

constexpr float kInf = 1.0e20f;

}  // namespace

struct DeviceSimulation::Impl {
  explicit Impl(std::size_t cells)
      : flow(cells), wallDistance(cells), wallNormals(cells), walls(cells),
        hazard(cells), nextHazard(cells), cost(cells), distance(cells),
        nextDistance(cells), changed(1), keys(), indices(), sortedIndices(),
        cellCounts(cells), localRanks(), cellOffsets(cells), cellStart(cells),
        cellEnd(cells), cellIds(cells + 1), cellBounds(cells + 1), exits() {
    thrust::sequence(cellIds.begin(), cellIds.end());
  }

  thrust::device_vector<DeviceAgent> agents;
  thrust::device_vector<float2> forces;
  thrust::device_vector<float2> flow;
  thrust::device_vector<float> wallDistance;
  thrust::device_vector<float2> wallNormals;
  thrust::device_vector<unsigned char> walls;
  thrust::device_vector<unsigned char> hazard;
  thrust::device_vector<unsigned char> nextHazard;
  thrust::device_vector<float> cost;
  thrust::device_vector<float> distance;
  thrust::device_vector<float> nextDistance;
  thrust::device_vector<int> changed;
  thrust::device_vector<int> keys;
  thrust::device_vector<int> indices;
  thrust::device_vector<int> sortedIndices;
  thrust::device_vector<int> cellCounts;
  thrust::device_vector<int> localRanks;
  thrust::device_vector<int> cellOffsets;
  thrust::device_vector<int> cellStart;
  thrust::device_vector<int> cellEnd;
  thrust::device_vector<int> cellIds;
  thrust::device_vector<int> cellBounds;
  thrust::device_vector<DeviceExit> exits;
};

DeviceSimulation::DeviceSimulation(evac::Scene scene, evac::Parameters params,
                                   evac::SearchVariant variant, std::uint32_t seed)
    : scene_(std::move(scene)), params_(params), variant_(variant), seed_(seed),
      impl_(nullptr) {
  if (scene_.width <= 0 || scene_.height <= 0 || scene_.cellSize <= 0.0f)
    throw std::invalid_argument("CUDA simulation scene dimensions and cellSize must be positive");
  const std::size_t expectedCells = static_cast<std::size_t>(scene_.width) * static_cast<std::size_t>(scene_.height);
  if (scene_.walls.size() != expectedCells || scene_.hazard.size() != expectedCells)
    throw std::invalid_argument("CUDA simulation scene wall/hazard buffers do not match dimensions");
  if (!std::isfinite(params_.dt) || params_.dt <= 0.0f || !std::isfinite(params_.mass) || params_.mass <= 0.0f ||
      !std::isfinite(params_.relaxation) || params_.relaxation <= 0.0f || !std::isfinite(params_.repulsionB) ||
      params_.repulsionB <= 0.0f || !std::isfinite(params_.interactionCutoff) || params_.interactionCutoff <= 0.0f)
    throw std::invalid_argument("CUDA simulation parameters are non-finite or non-positive");
  impl_ = new Impl(expectedCells);
}

DeviceSimulation::~DeviceSimulation() { delete impl_; }

DeviceParams DeviceSimulation::gpuParams() const {
  DeviceParams p{};
  p.count = static_cast<int>(impl_->agents.size());
  p.width = scene_.width;
  p.height = scene_.height;
  p.cellSize = scene_.cellSize;
  p.dt = params_.dt;
  p.mass = params_.mass;
  p.relaxation = params_.relaxation;
  p.repulsionA = params_.repulsionA;
  p.repulsionB = params_.repulsionB;
  p.bodyForce = params_.bodyForce;
  p.friction = params_.friction;
  p.interactionCutoff = params_.interactionCutoff;
  p.maxSpeedFactor = params_.maxSpeedFactor;
  p.flow = thrust::raw_pointer_cast(impl_->flow.data());
  p.wallDistance = thrust::raw_pointer_cast(impl_->wallDistance.data());
  p.wallNormals = thrust::raw_pointer_cast(impl_->wallNormals.data());
  p.walls = thrust::raw_pointer_cast(impl_->walls.data());
  p.exits = thrust::raw_pointer_cast(impl_->exits.data());
  p.exitCount = static_cast<int>(impl_->exits.size());
  p.hazard = thrust::raw_pointer_cast(impl_->hazard.data());
  return p;
}

void DeviceSimulation::initialize(const std::vector<evac::Agent>& agents) {
  if (agents.size() > static_cast<std::size_t>(std::numeric_limits<int>::max()))
    throw std::invalid_argument("CUDA simulation agent count exceeds the supported int index range");
  impl_->agents.resize(agents.size());
  impl_->forces.resize(agents.size());
  impl_->keys.resize(agents.size());
  impl_->indices.resize(agents.size());
  impl_->sortedIndices.resize(agents.size());
  impl_->localRanks.resize(agents.size());
  std::vector<DeviceAgent> deviceAgents;
  deviceAgents.reserve(agents.size());
  for (const auto& agent : agents)
    deviceAgents.push_back({make_float2(agent.position.x, agent.position.y),
                            make_float2(agent.velocity.x, agent.velocity.y),
                            agent.radius, agent.preferredSpeed,
                            static_cast<unsigned char>(agent.alive)});
  thrust::copy(deviceAgents.begin(), deviceAgents.end(), impl_->agents.begin());
  thrust::copy(scene_.walls.begin(), scene_.walls.end(), impl_->walls.begin());
  thrust::copy(scene_.hazard.begin(), scene_.hazard.end(), impl_->hazard.begin());
  thrust::fill(impl_->nextHazard.begin(), impl_->nextHazard.end(), 0);
  thrust::copy(scene_.hazard.begin(), scene_.hazard.end(), impl_->nextHazard.begin());
  std::vector<float2> hostFlow(scene_.walls.size());
  std::vector<float> hostWallDistance(scene_.walls.size());
  std::vector<float2> hostWallNormals(scene_.walls.size());
  evac::Simulation reference(scene_, params_, evac::SearchVariant::Brute, seed_);
  reference.spawn(0, false);
  for (std::size_t i = 0; i < hostFlow.size(); ++i) {
    hostFlow[i] = make_float2(reference.flow()[i].x, reference.flow()[i].y);
    hostWallDistance[i] = reference.wallDistanceField()[i];
    hostWallNormals[i] = make_float2(reference.wallNormals()[i].x, reference.wallNormals()[i].y);
  }
  thrust::copy(hostFlow.begin(), hostFlow.end(), impl_->flow.begin());
  thrust::copy(hostWallDistance.begin(), hostWallDistance.end(), impl_->wallDistance.begin());
  thrust::copy(hostWallNormals.begin(), hostWallNormals.end(), impl_->wallNormals.begin());
  std::vector<DeviceExit> exits;
  for (const auto& exit : scene_.exits)
    exits.push_back({exit.x, exit.y, exit.halfWidth, static_cast<unsigned char>(exit.open),
                     exit.capacityPerSecond, exit.tokens});
  impl_->exits.resize(exits.size());
  thrust::copy(exits.begin(), exits.end(), impl_->exits.begin());
  elapsed_ = 0.0f;
  stepNumber_ = 0;
  routeUpdates_ = 0;
  hazardUpdates_ = 0;
  telemetry_.clear();
  rebuildFlowField();
}

void DeviceSimulation::rebuildFlowField() {
  const dim3 block(16, 16);
  const dim3 grid((scene_.width + block.x - 1) / block.x,
                  (scene_.height + block.y - 1) / block.y);
  buildFlowCost<<<grid, block>>>(thrust::raw_pointer_cast(impl_->hazard.data()),
                                 thrust::raw_pointer_cast(impl_->walls.data()),
                                 thrust::raw_pointer_cast(impl_->cost.data()), scene_.width, scene_.height);
  checkLaunch("buildFlowCost launch");
  initializeDistance<<<grid, block>>>(thrust::raw_pointer_cast(impl_->walls.data()),
                                      thrust::raw_pointer_cast(impl_->exits.data()),
                                      static_cast<int>(impl_->exits.size()),
                                      thrust::raw_pointer_cast(impl_->distance.data()), scene_.width, scene_.height);
  checkLaunch("initializeDistance launch");
  for (std::size_t iteration = 0; iteration < scene_.walls.size() + 1; ++iteration) {
    check(cudaMemset(thrust::raw_pointer_cast(impl_->changed.data()), 0, sizeof(int)), "clear flow changed");
    relaxDistance<<<grid, block>>>(thrust::raw_pointer_cast(impl_->cost.data()),
                                   thrust::raw_pointer_cast(impl_->walls.data()),
                                   thrust::raw_pointer_cast(impl_->distance.data()),
                                   thrust::raw_pointer_cast(impl_->nextDistance.data()),
                                   scene_.width, scene_.height,
                                   thrust::raw_pointer_cast(impl_->changed.data()));
    checkLaunch("relaxDistance launch");
    impl_->distance.swap(impl_->nextDistance);
    int changed = 0;
    thrust::copy(impl_->changed.begin(), impl_->changed.end(), &changed);
    if (changed == 0) break;
    if (iteration == scene_.walls.size()) throw std::runtime_error("flow-field relaxation did not converge");
  }
  flowDirection<<<grid, block>>>(thrust::raw_pointer_cast(impl_->distance.data()),
                                 thrust::raw_pointer_cast(impl_->walls.data()),
                                 thrust::raw_pointer_cast(impl_->flow.data()), scene_.width, scene_.height);
  checkLaunch("flowDirection launch");
  check(cudaDeviceSynchronize(), "flow-field synchronization");
  ++routeUpdates_;
}

void DeviceSimulation::buildIndex() {
  const auto p = gpuParams();
  if (variant_ == evac::SearchVariant::Brute) return;
  const int threads = 256;
  const int blocks = (p.count + threads - 1) / threads;
  if (variant_ == evac::SearchVariant::SortedGrid) {
    computeCellKeys<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                          thrust::raw_pointer_cast(impl_->keys.data()),
                                          thrust::raw_pointer_cast(impl_->indices.data()), p);
    checkLaunch("computeCellKeys launch");
    thrust::sort_by_key(impl_->keys.begin(), impl_->keys.end(), impl_->indices.begin());
    thrust::lower_bound(impl_->keys.begin(), impl_->keys.end(), impl_->cellIds.begin(),
                        impl_->cellIds.end(), impl_->cellBounds.begin());
    thrust::copy(impl_->cellBounds.begin(), impl_->cellBounds.end() - 1, impl_->cellStart.begin());
    thrust::copy(impl_->cellBounds.begin() + 1, impl_->cellBounds.end(), impl_->cellEnd.begin());
    thrust::copy(impl_->indices.begin(), impl_->indices.end(), impl_->sortedIndices.begin());
  } else {
    thrust::fill(impl_->cellCounts.begin(), impl_->cellCounts.end(), 0);
    countCells<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                    thrust::raw_pointer_cast(impl_->cellCounts.data()),
                                    thrust::raw_pointer_cast(impl_->localRanks.data()), p);
    checkLaunch("countCells launch");
    thrust::exclusive_scan(impl_->cellCounts.begin(), impl_->cellCounts.end(), impl_->cellOffsets.begin());
    thrust::host_vector<int> counts = impl_->cellCounts;
    thrust::host_vector<int> offsets = impl_->cellOffsets;
    thrust::host_vector<int> ends(offsets.size());
    for (std::size_t i = 0; i < ends.size(); ++i) ends[i] = offsets[i] + counts[i];
    thrust::copy(offsets.begin(), offsets.end(), impl_->cellStart.begin());
    thrust::copy(ends.begin(), ends.end(), impl_->cellEnd.begin());
    scatterCellIndices<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                            thrust::raw_pointer_cast(impl_->cellOffsets.data()),
                                            thrust::raw_pointer_cast(impl_->localRanks.data()),
                                            thrust::raw_pointer_cast(impl_->sortedIndices.data()), p);
    checkLaunch("scatterCellIndices launch");
  }
}

void DeviceSimulation::step() {
  const auto start = std::chrono::steady_clock::now();
  const auto p = gpuParams();
  const int threads = 256;
  if (p.count < 0) throw std::runtime_error("CUDA simulation agent count overflow");
  if (p.count > 0) {
    const int blocks = (p.count + threads - 1) / threads;
    const int exitBlocks = (p.exitCount + threads - 1) / threads;
    if (p.exitCount > 0) {
      refillExitTokens<<<exitBlocks, threads>>>(p.exits, p.exitCount, p.dt);
      checkLaunch("refillExitTokens launch");
    }
    buildIndex();
    if (variant_ == evac::SearchVariant::Brute)
      forceBrute<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                      thrust::raw_pointer_cast(impl_->forces.data()), p);
    else if (variant_ == evac::SearchVariant::SortedGrid)
      forceSortedGrid<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                           thrust::raw_pointer_cast(impl_->sortedIndices.data()),
                                           thrust::raw_pointer_cast(impl_->cellStart.data()),
                                           thrust::raw_pointer_cast(impl_->cellEnd.data()),
                                           thrust::raw_pointer_cast(impl_->forces.data()), p);
    else
      forceCountingGrid<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                             thrust::raw_pointer_cast(impl_->sortedIndices.data()),
                                             thrust::raw_pointer_cast(impl_->cellStart.data()),
                                             thrust::raw_pointer_cast(impl_->cellEnd.data()),
                                             thrust::raw_pointer_cast(impl_->forces.data()), p);
    checkLaunch("force launch");
    integrateAgents<<<blocks, threads>>>(thrust::raw_pointer_cast(impl_->agents.data()),
                                         thrust::raw_pointer_cast(impl_->forces.data()), p);
    checkLaunch("integrateAgents launch");
  }
  ++stepNumber_;
  elapsed_ += params_.dt;
  if (params_.hazardUpdateEverySteps > 0 && stepNumber_ % static_cast<std::size_t>(params_.hazardUpdateEverySteps) == 0) {
    const dim3 block(16, 16);
    const dim3 grid((scene_.width + block.x - 1) / block.x,
                    (scene_.height + block.y - 1) / block.y);
    fireStep<<<grid, block>>>(thrust::raw_pointer_cast(impl_->hazard.data()),
                              thrust::raw_pointer_cast(impl_->nextHazard.data()),
                              thrust::raw_pointer_cast(impl_->walls.data()), scene_.width, scene_.height,
                              params_.hazardSpreadProbability,
                              seed_ ^ static_cast<std::uint32_t>(stepNumber_));
    checkLaunch("fireStep launch");
    impl_->hazard.swap(impl_->nextHazard);
    ++hazardUpdates_;
    rebuildFlowField();
  }
  check(cudaDeviceSynchronize(), "simulation step synchronization");
  appendTelemetry(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
}

void DeviceSimulation::appendTelemetry(double stepMilliseconds) {
  thrust::host_vector<DeviceAgent> agents = impl_->agents;
  thrust::host_vector<unsigned char> hazard = impl_->hazard;
  thrust::host_vector<float> distance = impl_->distance;
  std::size_t alive = 0;
  std::size_t unreachable = 0;
  std::size_t exposed = 0;
  float speedSum = 0.0f;
  float maxSpeed = 0.0f;
  for (const auto& agent : agents) {
    if (!agent.alive) continue;
    ++alive;
    const int x = std::max(0, std::min(scene_.width - 1, static_cast<int>(agent.position.x / scene_.cellSize)));
    const int y = std::max(0, std::min(scene_.height - 1, static_cast<int>(agent.position.y / scene_.cellSize)));
    const std::size_t id = scene_.index(x, y);
    if (id >= distance.size() || distance[id] >= kInf * 0.5f) ++unreachable;
    if (id < hazard.size() && hazard[id] != 0) ++exposed;
    const float speed = std::hypot(agent.velocity.x, agent.velocity.y);
    speedSum += speed;
    maxSpeed = std::max(maxSpeed, speed);
  }
  const std::size_t total = agents.size();
  telemetry_.push_back({elapsed_, stepMilliseconds, total, alive, total - alive, unreachable, exposed,
                        routeUpdates_, hazardUpdates_, telemetry_.empty() ? 0.0 : telemetry_.back().hazardExposureSeconds + exposed * params_.dt,
                        alive ? speedSum / static_cast<float>(alive) : 0.0f, maxSpeed});
}

void DeviceSimulation::runSteps(std::size_t steps) { for (std::size_t i = 0; i < steps; ++i) step(); }

void DeviceSimulation::setVariant(evac::SearchVariant variant) { variant_ = variant; }

void DeviceSimulation::toggleExit(std::size_t exitIndex, bool open) {
  if (exitIndex >= scene_.exits.size()) throw std::out_of_range("exit index");
  scene_.exits[exitIndex].open = open;
  thrust::host_vector<DeviceExit> exits = impl_->exits;
  exits[exitIndex].open = static_cast<unsigned char>(open);
  thrust::copy(exits.begin(), exits.end(), impl_->exits.begin());
  rebuildFlowField();
}

void DeviceSimulation::setFireEnabled(bool enabled) {
  std::fill(scene_.hazard.begin(), scene_.hazard.end(), 0);
  if (enabled && scene_.fireX >= 0 && scene_.fireY >= 0)
    scene_.hazard[scene_.index(scene_.fireX, scene_.fireY)] = 1;
  thrust::copy(scene_.hazard.begin(), scene_.hazard.end(), impl_->hazard.begin());
  rebuildFlowField();
}

std::vector<evac::Agent> DeviceSimulation::downloadAgents() const {
  thrust::host_vector<DeviceAgent> agents = impl_->agents;
  std::vector<evac::Agent> result;
  result.reserve(agents.size());
  for (std::size_t i = 0; i < agents.size(); ++i)
    result.push_back({{agents[i].position.x, agents[i].position.y}, {agents[i].velocity.x, agents[i].velocity.y},
                      agents[i].radius, agents[i].preferredSpeed, agents[i].alive != 0, -1.0f,
                      static_cast<std::uint32_t>(i)});
  return result;
}

std::vector<evac::Vec2> DeviceSimulation::downloadForces() const {
  thrust::host_vector<float2> forces = impl_->forces;
  std::vector<evac::Vec2> result;
  result.reserve(forces.size());
  for (const float2 value : forces) result.push_back({value.x, value.y});
  return result;
}

std::vector<std::uint8_t> DeviceSimulation::downloadHazard() const {
  thrust::host_vector<unsigned char> hazard = impl_->hazard;
  return std::vector<std::uint8_t>(hazard.begin(), hazard.end());
}

std::vector<evac::Vec2> DeviceSimulation::downloadFlow() const {
  thrust::host_vector<float2> flow = impl_->flow;
  std::vector<evac::Vec2> result;
  result.reserve(flow.size());
  for (const float2 value : flow) result.push_back({value.x, value.y});
  return result;
}

const DeviceAgent* DeviceSimulation::deviceAgents() const {
  return thrust::raw_pointer_cast(impl_->agents.data());
}

int DeviceSimulation::deviceAgentCount() const {
  return static_cast<int>(impl_->agents.size());
}

bool DeviceSimulation::validateFinite(std::string* error) const {
  thrust::host_vector<DeviceAgent> agents = impl_->agents;
  for (std::size_t i = 0; i < agents.size(); ++i) {
    const auto& agent = agents[i];
    if (!std::isfinite(agent.position.x) || !std::isfinite(agent.position.y) ||
        !std::isfinite(agent.velocity.x) || !std::isfinite(agent.velocity.y)) {
      if (error) *error = "non-finite device agent state at index " + std::to_string(i);
      return false;
    }
  }
  return true;
}

}  // namespace evac_cuda
