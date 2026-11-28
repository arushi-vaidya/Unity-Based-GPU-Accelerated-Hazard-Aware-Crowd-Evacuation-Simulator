#include "evac/simulation.hpp"

#include <cmath>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

struct ScenarioResult {
  std::string experiment;
  std::string caseName;
  std::string scene;
  std::string variant;
  std::size_t agents = 0;
  std::size_t steps = 0;
  std::size_t eventStep = 0;
  std::string event;
  double meanStepMs = 0.0;
  std::size_t evacuated = 0;
  std::size_t alive = 0;
  std::size_t unreachable = 0;
  std::size_t hazardExposed = 0;
  std::size_t hazardUpdates = 0;
  std::size_t routeUpdates = 0;
  double hazardExposureSeconds = 0.0;
  long long routeLatencySteps = -1;
  std::size_t routeUpdatesBeforeEvent = 0;
  std::size_t routeUpdatesAfterEvent = 0;
  double baselineStepMs = 0.0;
  double hazardStepMs = 0.0;
  double overheadStepMs = 0.0;
  double overheadFraction = 0.0;
};

evac::SearchVariant parseVariant(const std::string& value) {
  if (value == "brute") return evac::SearchVariant::Brute;
  if (value == "sorted_grid" || value == "grid") return evac::SearchVariant::SortedGrid;
  if (value == "counting_grid" || value == "counting") return evac::SearchVariant::CountingGrid;
  throw std::invalid_argument("unknown variant: " + value);
}

double meanStepMs(const evac::Simulation& simulation) {
  double total = 0.0;
  for (const auto& sample : simulation.telemetry()) total += sample.stepMilliseconds;
  return simulation.telemetry().empty() ? 0.0 : total / static_cast<double>(simulation.telemetry().size());
}

ScenarioResult finish(const std::string& experiment, const std::string& caseName,
                      const std::string& scene, evac::SearchVariant variant,
                      std::size_t agents, std::size_t steps, std::size_t eventStep,
                      const std::string& event, const evac::Simulation& simulation,
                      long long routeLatencySteps = -1,
                      std::size_t routeUpdatesBeforeEvent = 0,
                      std::size_t routeUpdatesAfterEvent = 0) {
  const auto& metrics = simulation.metrics();
  return {experiment, caseName, scene, evac::variantName(variant), agents, steps, eventStep, event,
          meanStepMs(simulation), metrics.evacuatedAgents, metrics.aliveAgents,
          metrics.unreachableAgents, metrics.hazardExposedAgents, metrics.hazardUpdates,
          metrics.routeUpdates, metrics.hazardExposureSeconds, routeLatencySteps,
          routeUpdatesBeforeEvent, routeUpdatesAfterEvent, meanStepMs(simulation),
          meanStepMs(simulation), 0.0, 0.0};
}

ScenarioResult runHazardCase(const std::string& caseName, bool fireEnabled,
                             const std::string& scene, evac::SearchVariant variant,
                             std::size_t agents, std::size_t steps, std::uint32_t seed) {
  evac::Simulation simulation(evac::makeScene(scene), {}, variant, seed);
  simulation.setFireEnabled(fireEnabled);
  simulation.spawn(agents, false);
  simulation.runSteps(steps);
  return finish("E6", caseName, scene, variant, agents, steps, 0,
                fireEnabled ? "fire_on" : "fire_off", simulation);
}

ScenarioResult runExitEditCase(const std::string& scene, evac::SearchVariant variant,
                               std::size_t agents, std::size_t steps, std::uint32_t seed) {
  evac::Simulation simulation(evac::makeScene(scene), {}, variant, seed);
  simulation.setFireEnabled(false);
  simulation.spawn(agents, false);
  const std::size_t eventStep = steps / 3;
  std::size_t before = 0;
  std::size_t after = 0;
  long long latency = -1;
  for (std::size_t step = 0; step < steps; ++step) {
    simulation.step();
    if (step + 1 == eventStep) {
      before = simulation.metrics().routeUpdates;
      simulation.toggleExit(0, false);
      after = simulation.metrics().routeUpdates;
      latency = after > before ? 0 : -1;
    }
  }
  return finish("E7", "close_exit_0", scene, variant, agents, steps, eventStep,
                "close_exit_0", simulation, latency, before, after);
}

ScenarioResult runOverheadCase(const std::string& scene, evac::SearchVariant variant,
                               std::size_t agents, std::size_t steps, std::uint32_t seed) {
  evac::Simulation baseline(evac::makeScene(scene), {}, variant, seed);
  baseline.setFireEnabled(false);
  baseline.spawn(agents, false);
  baseline.runSteps(steps);
  evac::Simulation hazard(evac::makeScene(scene), {}, variant, seed);
  hazard.setFireEnabled(true);
  hazard.spawn(agents, false);
  hazard.runSteps(steps);
  const auto& baseMetrics = baseline.metrics();
  const auto& hazardMetrics = hazard.metrics();
  const double baselineMs = meanStepMs(baseline);
  const double hazardMs = meanStepMs(hazard);
  const double overheadMs = hazardMs - baselineMs;
  return {"E8", "fire_flow_overhead", scene, evac::variantName(variant), agents, steps, 0,
          "fire_on_minus_fire_off", overheadMs,
          hazardMetrics.evacuatedAgents, hazardMetrics.aliveAgents,
          hazardMetrics.unreachableAgents,
          hazardMetrics.hazardExposedAgents,
          hazardMetrics.hazardUpdates - baseMetrics.hazardUpdates,
          hazardMetrics.routeUpdates - baseMetrics.routeUpdates,
          hazardMetrics.hazardExposureSeconds - baseMetrics.hazardExposureSeconds,
          -1, 0, 0, baselineMs, hazardMs, overheadMs,
          baselineMs > 0.0 ? overheadMs / baselineMs : 0.0};
}

}  // namespace

int main(int argc, char** argv) {
  std::string output = "experiments/results/cpu_scenarios.csv";
  std::string scene = "block";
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
      if (arg == "--output") output = next();
      else if (arg == "--scene") scene = next();
      else if (arg == "--agents") agents = std::stoul(next());
      else if (arg == "--steps") steps = std::stoul(next());
      else if (arg == "--seed") seed = static_cast<std::uint32_t>(std::stoul(next()));
      else if (arg == "--variant") variant = parseVariant(next());
      else throw std::invalid_argument("unknown argument: " + arg);
    }
    if (steps == 0 || agents == 0) throw std::invalid_argument("agents and steps must be positive");
    std::vector<ScenarioResult> rows;
    rows.push_back(runHazardCase("fire_off", false, scene, variant, agents, steps, seed));
    rows.push_back(runHazardCase("fire_on", true, scene, variant, agents, steps, seed));
    rows.push_back(runExitEditCase(scene, variant, agents, steps, seed));
    rows.push_back(runOverheadCase(scene, variant, agents, steps, seed));

    std::ofstream out(output);
    if (!out) throw std::runtime_error("cannot write scenario CSV: " + output);
    out << "experiment,case,scene,variant,agents,steps,event_step,event,mean_step_ms,evacuated,alive,unreachable,hazard_exposed_agents,hazard_updates,route_updates,hazard_exposure_seconds,route_latency_steps,route_updates_before_event,route_updates_after_event,baseline_step_ms,hazard_step_ms,overhead_step_ms,overhead_fraction\n";
    for (const auto& row : rows) {
      out << row.experiment << ',' << row.caseName << ',' << row.scene << ',' << row.variant << ','
          << row.agents << ',' << row.steps << ',' << row.eventStep << ',' << row.event << ','
          << row.meanStepMs << ',' << row.evacuated << ',' << row.alive << ',' << row.unreachable
          << ',' << row.hazardExposed << ',' << row.hazardUpdates << ',' << row.routeUpdates << ','
          << row.hazardExposureSeconds << ',' << row.routeLatencySteps << ','
          << row.routeUpdatesBeforeEvent << ',' << row.routeUpdatesAfterEvent << ','
          << row.baselineStepMs << ',' << row.hazardStepMs << ',' << row.overheadStepMs << ','
          << row.overheadFraction << '\n';
    }
    std::cout << "scenario_rows=" << rows.size() << " output=" << output << '\n';
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "evac_scenarios: FAIL " << error.what() << '\n';
    return 1;
  }
}
