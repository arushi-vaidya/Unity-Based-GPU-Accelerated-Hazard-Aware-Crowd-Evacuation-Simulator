#include "evac/simulation.hpp"
#include "kernels.cuh"

#include <cuda_runtime.h>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iostream>
#include <numeric>
#include <stdexcept>
#include <sstream>
#include <string>
#include <vector>

#include <thrust/device_vector.h>
#include <thrust/binary_search.h>
#include <thrust/copy.h>
#include <thrust/device_ptr.h>
#include <thrust/fill.h>
#include <thrust/scan.h>
#include <thrust/sort.h>
#include <thrust/sequence.h>
#include <thrust/host_vector.h>

namespace {

void check(cudaError_t status, const char* operation) {
  if (status != cudaSuccess) {
    throw std::runtime_error(std::string(operation) + ": " + cudaGetErrorString(status));
  }
}

struct Options {
  std::string scene = "room";
  std::string csv;
  std::size_t agents = 400;
  std::size_t warmup = 100;
  std::size_t samples = 200;
  std::string variant = "all";
  std::vector<std::uint32_t> seeds = {101U, 203U, 307U};
};

evac::SearchVariant parseVariant(const std::string& value) {
  if (value == "brute") return evac::SearchVariant::Brute;
  if (value == "sorted_grid" || value == "grid") return evac::SearchVariant::SortedGrid;
  if (value == "counting_grid" || value == "counting") return evac::SearchVariant::CountingGrid;
  throw std::invalid_argument("unknown variant: " + value);
}

Options parseOptions(int argc, char** argv) {
  Options options;
  for (int i = 1; i < argc; ++i) {
    const std::string arg = argv[i];
    auto next = [&]() -> std::string {
      if (i + 1 >= argc) throw std::invalid_argument("missing value for " + arg);
      return argv[++i];
    };
    if (arg == "--scene") options.scene = next();
    else if (arg == "--agents") options.agents = std::stoul(next());
    else if (arg == "--warmup") options.warmup = std::stoul(next());
    else if (arg == "--samples") options.samples = std::stoul(next());
    else if (arg == "--variant") options.variant = next();
    else if (arg == "--csv") options.csv = next();
    else if (arg == "--seeds") {
      options.seeds.clear();
      std::stringstream stream(next());
      std::string token;
      while (std::getline(stream, token, ',')) {
        if (token.empty()) throw std::invalid_argument("empty CUDA benchmark seed");
        options.seeds.push_back(static_cast<std::uint32_t>(std::stoul(token)));
      }
    }
    else throw std::invalid_argument("unknown option: " + arg);
  }
  if (options.samples == 0) throw std::invalid_argument("--samples must be positive");
  if (options.seeds.empty()) throw std::invalid_argument("--seeds must not be empty");
  return options;
}

struct DeviceBuffers {
  thrust::device_vector<evac_cuda::DeviceAgent> agents;
  thrust::device_vector<float2> forces;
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
  thrust::device_vector<float2> flow;
  thrust::device_vector<float> wallDistance;
  thrust::device_vector<float2> wallNormals;

  DeviceBuffers(std::size_t count, std::size_t cells)
      : agents(count), forces(count), keys(count), indices(count), sortedIndices(count),
        cellCounts(cells), localRanks(count), cellOffsets(cells), cellStart(cells),
        cellEnd(cells), cellIds(cells + 1), cellBounds(cells + 1), flow(cells),
        wallDistance(cells), wallNormals(cells) {
    thrust::sequence(cellIds.begin(), cellIds.end());
  }
};

struct Timing {
  double meanMs = 0.0;
  double stdMs = 0.0;
};

evac_cuda::DeviceParams makeParams(const evac::Scene& scene, std::size_t count) {
  const evac::Parameters p{};
  evac_cuda::DeviceParams result{};
  result.count = static_cast<int>(count);
  result.width = scene.width;
  result.height = scene.height;
  result.cellSize = scene.cellSize;
  result.dt = p.dt;
  result.mass = p.mass;
  result.relaxation = p.relaxation;
  result.repulsionA = p.repulsionA;
  result.repulsionB = p.repulsionB;
  result.bodyForce = p.bodyForce;
  result.friction = p.friction;
  result.interactionCutoff = p.interactionCutoff;
  result.maxSpeedFactor = p.maxSpeedFactor;
  return result;
}

std::vector<evac_cuda::DeviceAgent> makeAgents(const evac::Simulation& simulation) {
  std::vector<evac_cuda::DeviceAgent> result;
  result.reserve(simulation.agents().size());
  for (const evac::Agent& agent : simulation.agents()) {
    result.push_back({make_float2(agent.position.x, agent.position.y),
                      make_float2(agent.velocity.x, agent.velocity.y), agent.radius,
                      agent.preferredSpeed, static_cast<unsigned char>(agent.alive)});
  }
  return result;
}

void launchForce(evac::SearchVariant variant, DeviceBuffers& buffers,
                 const evac_cuda::DeviceParams& params) {
  constexpr int threads = 256;
  const int blocks = (params.count + threads - 1) / threads;
  const auto agents = thrust::raw_pointer_cast(buffers.agents.data());
  const auto forces = thrust::raw_pointer_cast(buffers.forces.data());
  if (variant != evac::SearchVariant::Brute) throw std::invalid_argument("invalid brute-force dispatch");
  evac_cuda::forceBrute<<<blocks, threads>>>(agents, forces, params);
}

void launchSortedForce(DeviceBuffers& buffers, const evac_cuda::DeviceParams& params) {
  constexpr int threads = 256;
  const int blocks = (params.count + threads - 1) / threads;
  evac_cuda::forceSortedGrid<<<blocks, threads>>>(
      thrust::raw_pointer_cast(buffers.agents.data()),
      thrust::raw_pointer_cast(buffers.sortedIndices.data()),
      thrust::raw_pointer_cast(buffers.cellStart.data()),
      thrust::raw_pointer_cast(buffers.cellEnd.data()),
      thrust::raw_pointer_cast(buffers.forces.data()), params);
}

void launchCountingForce(DeviceBuffers& buffers, const evac_cuda::DeviceParams& params) {
  constexpr int threads = 256;
  const int blocks = (params.count + threads - 1) / threads;
  evac_cuda::forceCountingGrid<<<blocks, threads>>>(
      thrust::raw_pointer_cast(buffers.agents.data()),
      thrust::raw_pointer_cast(buffers.sortedIndices.data()),
      thrust::raw_pointer_cast(buffers.cellStart.data()),
      thrust::raw_pointer_cast(buffers.cellEnd.data()),
      thrust::raw_pointer_cast(buffers.forces.data()), params);
}

void buildSortedIndex(DeviceBuffers& buffers, const evac_cuda::DeviceParams& params) {
  constexpr int threads = 256;
  const int blocks = (params.count + threads - 1) / threads;
  evac_cuda::computeCellKeys<<<blocks, threads>>>(
      thrust::raw_pointer_cast(buffers.agents.data()),
      thrust::raw_pointer_cast(buffers.keys.data()),
      thrust::raw_pointer_cast(buffers.indices.data()), params);
  check(cudaGetLastError(), "computeCellKeys launch");
  thrust::sort_by_key(buffers.keys.begin(), buffers.keys.end(), buffers.indices.begin());
  thrust::lower_bound(buffers.keys.begin(), buffers.keys.end(), buffers.cellIds.begin(),
                      buffers.cellIds.end(), buffers.cellBounds.begin());
  thrust::copy(buffers.cellBounds.begin(), buffers.cellBounds.end() - 1, buffers.cellStart.begin());
  thrust::copy(buffers.cellBounds.begin() + 1, buffers.cellBounds.end(), buffers.cellEnd.begin());
  thrust::copy(buffers.indices.begin(), buffers.indices.end(), buffers.sortedIndices.begin());
}

void buildCountingIndex(DeviceBuffers& buffers, const evac_cuda::DeviceParams& params) {
  constexpr int threads = 256;
  const int blocks = (params.count + threads - 1) / threads;
  thrust::fill(buffers.cellCounts.begin(), buffers.cellCounts.end(), 0);
  evac_cuda::countCells<<<blocks, threads>>>(
      thrust::raw_pointer_cast(buffers.agents.data()),
      thrust::raw_pointer_cast(buffers.cellCounts.data()),
      thrust::raw_pointer_cast(buffers.localRanks.data()), params);
  check(cudaGetLastError(), "countCells launch");
  thrust::exclusive_scan(buffers.cellCounts.begin(), buffers.cellCounts.end(), buffers.cellOffsets.begin());
  thrust::host_vector<int> counts = buffers.cellCounts;
  thrust::host_vector<int> offsets = buffers.cellOffsets;
  thrust::host_vector<int> ends(offsets.size());
  for (std::size_t i = 0; i < ends.size(); ++i) ends[i] = offsets[i] + counts[i];
  thrust::copy(offsets.begin(), offsets.end(), buffers.cellStart.begin());
  thrust::copy(ends.begin(), ends.end(), buffers.cellEnd.begin());
  evac_cuda::scatterCellIndices<<<blocks, threads>>>(
      thrust::raw_pointer_cast(buffers.agents.data()),
      thrust::raw_pointer_cast(buffers.cellOffsets.data()),
      thrust::raw_pointer_cast(buffers.localRanks.data()),
      thrust::raw_pointer_cast(buffers.sortedIndices.data()), params);
  check(cudaGetLastError(), "scatterCellIndices launch");
}

bool validateIndices(const DeviceBuffers& buffers, std::size_t count) {
  thrust::host_vector<int> indices = buffers.sortedIndices;
  std::vector<unsigned char> seen(count, 0);
  for (int index : indices) {
    if (index < 0 || static_cast<std::size_t>(index) >= count || seen[static_cast<std::size_t>(index)]) return false;
    seen[static_cast<std::size_t>(index)] = 1;
  }
  return std::all_of(seen.begin(), seen.end(), [](unsigned char value) { return value != 0; });
}

Timing measureVariant(const evac::Simulation& simulation, const std::vector<evac_cuda::DeviceAgent>& hostAgents,
                      evac::SearchVariant variant, std::size_t warmup, std::size_t samples,
                      bool* indexingValid) {
  const evac::Scene& scene = simulation.scene();
  DeviceBuffers buffers(hostAgents.size(), scene.walls.size());
  thrust::copy(hostAgents.begin(), hostAgents.end(), buffers.agents.begin());
  auto params = makeParams(scene, hostAgents.size());
  thrust::host_vector<float2> hostFlow(simulation.flow().size());
  for (std::size_t i = 0; i < simulation.flow().size(); ++i) {
    hostFlow[i] = make_float2(simulation.flow()[i].x, simulation.flow()[i].y);
  }
  thrust::copy(hostFlow.begin(), hostFlow.end(), buffers.flow.begin());
  thrust::copy(simulation.wallDistanceField().begin(), simulation.wallDistanceField().end(), buffers.wallDistance.begin());
  thrust::host_vector<float2> hostWallNormals(simulation.wallNormals().size());
  for (std::size_t i = 0; i < simulation.wallNormals().size(); ++i) {
    hostWallNormals[i] = make_float2(simulation.wallNormals()[i].x, simulation.wallNormals()[i].y);
  }
  thrust::copy(hostWallNormals.begin(), hostWallNormals.end(), buffers.wallNormals.begin());
  params.flow = thrust::raw_pointer_cast(buffers.flow.data());
  params.wallDistance = thrust::raw_pointer_cast(buffers.wallDistance.data());
  params.wallNormals = thrust::raw_pointer_cast(buffers.wallNormals.data());
  cudaEvent_t start = nullptr, stop = nullptr;
  check(cudaEventCreate(&start), "cudaEventCreate start");
  check(cudaEventCreate(&stop), "cudaEventCreate stop");
  auto oneStep = [&]() {
    if (variant == evac::SearchVariant::SortedGrid) {
      buildSortedIndex(buffers, params);
      launchSortedForce(buffers, params);
    } else if (variant == evac::SearchVariant::CountingGrid) {
      buildCountingIndex(buffers, params);
      launchCountingForce(buffers, params);
    } else {
      launchForce(variant, buffers, params);
    }
    check(cudaGetLastError(), "force kernel launch");
  };
  for (std::size_t i = 0; i < warmup; ++i) { oneStep(); check(cudaDeviceSynchronize(), "warmup synchronize"); }
  double total = 0.0, totalSquared = 0.0;
  for (std::size_t i = 0; i < samples; ++i) {
    check(cudaEventRecord(start), "cudaEventRecord start");
    oneStep();
    check(cudaEventRecord(stop), "cudaEventRecord stop");
    check(cudaEventSynchronize(stop), "cudaEventSynchronize stop");
    float elapsed = 0.0f;
    check(cudaEventElapsedTime(&elapsed, start, stop), "cudaEventElapsedTime");
    total += elapsed;
    totalSquared += static_cast<double>(elapsed) * static_cast<double>(elapsed);
  }
  thrust::host_vector<float2> hostForces = buffers.forces;
  const bool finiteForces = std::all_of(hostForces.begin(), hostForces.end(), [](float2 force) {
    return std::isfinite(force.x) && std::isfinite(force.y);
  });
  const bool indexValid = variant == evac::SearchVariant::Brute || validateIndices(buffers, hostAgents.size());
  if (indexingValid) *indexingValid = finiteForces && indexValid;
  check(cudaEventDestroy(start), "cudaEventDestroy start");
  check(cudaEventDestroy(stop), "cudaEventDestroy stop");
  const double mean = total / static_cast<double>(samples);
  const double variance = samples > 1 ? std::max(0.0, (totalSquared - total * total / static_cast<double>(samples)) / static_cast<double>(samples - 1)) : 0.0;
  return {mean, std::sqrt(variance)};
}

void writeCsv(const std::string& path, const std::vector<evac::BenchmarkRow>& rows) {
  std::ofstream out(path);
  if (!out) throw std::runtime_error("cannot write benchmark CSV: " + path);
  out << "backend,scene,variant,density,agents,seed,warmup,samples,mean_step_ms,std_step_ms,evacuated,indexing_valid\n";
  for (const auto& row : rows) {
    out << row.backend << ',' << row.scene << ',' << row.variant << ',' << row.density << ','
        << row.agents << ',' << row.seed << ',' << row.warmup << ',' << row.samples << ','
        << row.meanStepMs << ',' << row.stdStepMs << ',' << row.evacuated << ','
        << (row.indexingValid ? "true" : "false") << '\n';
  }
}

}  // namespace

int main(int argc, char** argv) {
  try {
    const Options options = parseOptions(argc, argv);
    std::vector<evac::SearchVariant> variants;
    if (options.variant == "all") {
      variants = {evac::SearchVariant::Brute, evac::SearchVariant::SortedGrid,
                  evac::SearchVariant::CountingGrid};
    } else {
      variants = {parseVariant(options.variant)};
    }
    std::vector<evac::BenchmarkRow> rows;
    for (const char* density : {"uniform", "packed"}) {
      for (std::uint32_t seed : options.seeds) {
        for (evac::SearchVariant variant : variants) {
          evac::Simulation simulation(evac::makeScene(options.scene), {}, variant, seed);
          simulation.spawn(options.agents, std::string(density) == "packed");
          const auto hostAgents = makeAgents(simulation);
          bool valid = false;
          const Timing timing = measureVariant(simulation, hostAgents, variant,
                                               options.warmup, options.samples, &valid);
          rows.push_back({"cuda", options.scene, evac::variantName(variant), density,
                          hostAgents.size(), seed, options.warmup, options.samples, timing.meanMs,
                          timing.stdMs, 0, valid});
          std::cout << "backend=cuda scene=" << options.scene << " variant="
                    << evac::variantName(variant) << " density=" << density
                    << " agents=" << hostAgents.size() << " mean_step_ms=" << timing.meanMs
                    << " std_step_ms=" << timing.stdMs
                    << " indexing_valid=" << (valid ? "true" : "false") << '\n';
        }
      }
    }
    if (!options.csv.empty()) writeCsv(options.csv, rows);
    std::cout << "benchmark_rows=" << rows.size() << " backend=cuda" << '\n';
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "evac_cuda_benchmark: FAIL " << error.what() << '\n';
    return 1;
  }
}
