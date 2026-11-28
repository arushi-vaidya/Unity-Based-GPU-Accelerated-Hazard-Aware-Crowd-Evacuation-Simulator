#include "pipeline.cuh"

#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>

namespace {

evac::SearchVariant parseVariant(const std::string& value) {
  if (value == "brute") return evac::SearchVariant::Brute;
  if (value == "sorted_grid" || value == "grid") return evac::SearchVariant::SortedGrid;
  if (value == "counting_grid" || value == "counting") return evac::SearchVariant::CountingGrid;
  throw std::invalid_argument("unknown variant: " + value);
}

void writeTelemetry(const std::string& path, const evac_cuda::DeviceSimulation& simulation) {
  std::ofstream out(path);
  if (!out) throw std::runtime_error("cannot write CUDA telemetry: " + path);
  out << "simulated_seconds,step_ms,total_agents,alive_agents,evacuated_agents,unreachable_agents,hazard_exposed_agents,route_updates,hazard_updates,hazard_exposure_seconds,average_speed,max_speed\n";
  for (const auto& row : simulation.telemetry())
    out << row.simulatedSeconds << ',' << row.stepMilliseconds << ',' << row.totalAgents << ','
        << row.aliveAgents << ',' << row.evacuatedAgents << ',' << row.unreachableAgents << ','
        << row.hazardExposedAgents << ',' << row.routeUpdates << ',' << row.hazardUpdates << ','
        << row.hazardExposureSeconds << ',' << row.averageSpeed << ',' << row.maxSpeed << '\n';
}

}  // namespace

int main(int argc, char** argv) {
  std::string sceneId = "block";
  std::string telemetryPath;
  std::size_t agents = 400;
  std::size_t steps = 400;
  std::uint32_t seed = 3103;
  evac::SearchVariant variant = evac::SearchVariant::CountingGrid;
  try {
    for (int i = 1; i < argc; ++i) {
      const std::string arg = argv[i];
      auto next = [&]() -> std::string {
        if (i + 1 >= argc) throw std::invalid_argument("missing value for " + arg);
        return argv[++i];
      };
      if (arg == "--scene") sceneId = next();
      else if (arg == "--agents") agents = std::stoul(next());
      else if (arg == "--steps") steps = std::stoul(next());
      else if (arg == "--seed") seed = static_cast<std::uint32_t>(std::stoul(next()));
      else if (arg == "--variant") variant = parseVariant(next());
      else if (arg == "--telemetry") telemetryPath = next();
      else throw std::invalid_argument("unknown option: " + arg);
    }
    if (steps == 0) throw std::invalid_argument("--steps must be positive");
    evac::Simulation reference(evac::makeScene(sceneId), {}, variant, seed);
    reference.spawn(agents, false);
    evac_cuda::DeviceSimulation simulation(evac::makeScene(sceneId), {}, variant, seed);
    simulation.initialize(reference.agents());
    simulation.runSteps(steps);
    std::string error;
    if (!simulation.validateFinite(&error)) throw std::runtime_error(error);
    if (!telemetryPath.empty()) writeTelemetry(telemetryPath, simulation);
    const auto& last = simulation.telemetry().back();
    std::cout << "backend=cuda_full_loop scene=" << sceneId << " variant=" << evac::variantName(variant)
              << " agents=" << last.totalAgents << " steps=" << steps
              << " simulated_s=" << last.simulatedSeconds << " evacuated=" << last.evacuatedAgents
              << " hazard_updates=" << last.hazardUpdates << " route_updates=" << last.routeUpdates
              << " indexing_valid=true\n";
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "evac_cuda_pipeline: FAIL " << error.what() << '\n';
    return 1;
  }
}
