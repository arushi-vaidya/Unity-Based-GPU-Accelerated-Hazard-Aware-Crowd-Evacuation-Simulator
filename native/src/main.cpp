#include "evac/simulation.hpp"

#include <cstdlib>
#include <iostream>
#include <sstream>
#include <string>
#include <vector>

namespace {
void usage() {
  std::cout << "evac_cli --scene room|block|hall --agents N --steps N [--variant brute|sorted_grid|counting_grid]\n"
               "          [--telemetry PATH] --benchmark --csv PATH [--agents N] [--warmup N] [--samples N] [--seeds a,b,c]\n";
}

evac::SearchVariant parseVariant(const std::string& value) {
  if (value == "brute") return evac::SearchVariant::Brute;
  if (value == "sorted_grid" || value == "grid") return evac::SearchVariant::SortedGrid;
  if (value == "counting_grid" || value == "counting") return evac::SearchVariant::CountingGrid;
  throw std::invalid_argument("unknown variant: " + value);
}
}

int main(int argc, char** argv) {
  std::string sceneId = "room", csvPath, telemetryPath; std::size_t agents = 100, steps = 1000, warmup = 100, samples = 500; evac::SearchVariant variant = evac::SearchVariant::SortedGrid; bool benchmark = false; std::vector<std::uint32_t> benchmarkSeeds = {101U, 203U, 307U};
  try {
    for (int i = 1; i < argc; ++i) {
      const std::string arg = argv[i];
      auto next = [&]() -> std::string { if (i + 1 >= argc) throw std::invalid_argument("missing value for " + arg); return argv[++i]; };
      if (arg == "--scene") sceneId = next(); else if (arg == "--agents") agents = std::stoul(next()); else if (arg == "--steps") steps = std::stoul(next()); else if (arg == "--warmup") warmup = std::stoul(next()); else if (arg == "--samples") samples = std::stoul(next()); else if (arg == "--variant") variant = parseVariant(next()); else if (arg == "--benchmark") benchmark = true; else if (arg == "--csv") csvPath = next(); else if (arg == "--telemetry") telemetryPath = next(); else if (arg == "--seeds") {
        benchmarkSeeds.clear();
        std::stringstream stream(next());
        std::string token;
        while (std::getline(stream, token, ',')) {
          if (token.empty()) throw std::invalid_argument("empty benchmark seed");
          benchmarkSeeds.push_back(static_cast<std::uint32_t>(std::stoul(token)));
        }
      } else { usage(); return 2; }
    }
    if (benchmark) {
      auto rows = evac::runCpuBenchmark(sceneId, agents, warmup, samples, benchmarkSeeds); if (!csvPath.empty()) evac::writeBenchmarkCsv(csvPath, rows);
      std::cout << "benchmark_rows=" << rows.size() << " backend=cpu_reference\n"; if (!csvPath.empty()) std::cout << "csv=" << csvPath << '\n'; return 0;
    }
    evac::Simulation simulation(evac::makeScene(sceneId), {}, variant, 3103); simulation.spawn(agents, false); simulation.runSteps(steps); const auto& m = simulation.metrics(); std::string error;
    if (!telemetryPath.empty()) evac::writeTelemetryCsv(telemetryPath, simulation);
    std::cout << "scene=" << sceneId << " variant=" << evac::variantName(variant) << " agents=" << m.totalAgents << " steps=" << steps << " simulated_s=" << m.simulatedSeconds << " evacuated=" << m.evacuatedAgents << " alive=" << m.aliveAgents << " mean_step_ms=" << m.stepMilliseconds << " hazard_exposure_s=" << m.hazardExposureSeconds << " indexing_valid=" << (simulation.validateNeighbourIndexing(&error) ? "true" : "false") << '\n';
    if (!error.empty()) std::cerr << "indexing_error=" << error << '\n';
    return 0;
  } catch (const std::exception& error) { std::cerr << "error: " << error.what() << '\n'; return 1; }
}
