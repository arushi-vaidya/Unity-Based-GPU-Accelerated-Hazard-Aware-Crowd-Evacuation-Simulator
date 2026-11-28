#include "evac/simulation.hpp"

#include <cassert>
#include <cmath>
#include <iostream>
#include <string>

int main() {
  for (evac::SearchVariant variant : {evac::SearchVariant::Brute, evac::SearchVariant::SortedGrid, evac::SearchVariant::CountingGrid}) {
    evac::Simulation simulation(evac::makeScene("room"), {}, variant, 42);
    simulation.spawn(80, false);
    assert(simulation.metrics().totalAgents == 80);
    simulation.runSteps(3);
    assert(std::isfinite(simulation.metrics().stepMilliseconds));
    assert(simulation.telemetry().size() == 3);
    assert(simulation.metrics().hazardExposureSeconds >= 0.0);
    std::string error;
    assert(simulation.validateNeighbourIndexing(&error));
    assert(simulation.validateNeighbourQueries(&error));
    assert(simulation.validateForceEquivalence(1.0e-3f, &error));
    simulation.toggleExit(0, false);
    assert(simulation.metrics().routeUpdates > 0);
    simulation.toggleExit(0, true);
    assert(simulation.metrics().routeUpdates > 1);
    const auto originalExitX = simulation.scene().exits[0].x;
    simulation.relocateExit(0, originalExitX + 1, 0);
    assert(simulation.scene().exits[0].x == originalExitX + 1);
    assert(simulation.metrics().routeUpdates > 2);
    if (variant != evac::SearchVariant::Brute) {
      simulation.setVariant(evac::SearchVariant::Brute);
      const auto brute = simulation.neighboursFor(0);
      simulation.setVariant(variant);
      simulation.runSteps(1);
      const auto grid = simulation.neighboursFor(0);
      assert(brute.size() == grid.size());
    }
  }
  {
    evac::Simulation hazardSimulation(evac::makeScene("block"), {}, evac::SearchVariant::SortedGrid, 77);
    hazardSimulation.spawn(60, false);
    hazardSimulation.runSteps(20);
    assert(hazardSimulation.metrics().hazardUpdates > 0);
    hazardSimulation.toggleExit(0, false);
    hazardSimulation.toggleExit(1, false);
    hazardSimulation.toggleExit(2, false);
    hazardSimulation.runSteps(1);
    assert(hazardSimulation.metrics().unreachableAgents > 0);
  }
  {
    evac::Simulation empty(evac::makeScene("room"), {}, evac::SearchVariant::SortedGrid, 7);
    empty.spawn(0, false);
    empty.runSteps(1);
    std::string error;
    assert(empty.validateNeighbourIndexing(&error));
    assert(empty.validateNeighbourQueries(&error));
    assert(empty.validateForceEquivalence(1.0e-3f, &error));
  }
  {
    // Deliberately duplicate packed candidates so every grid implementation is
    // exercised with dense cells, adjacent cell boundaries, and coincident
    // agents. This is a deterministic CPU fixture for the CUDA comparison too.
    evac::Scene boundary;
    boundary.name = "dense-boundary-fixture";
    boundary.width = 10;
    boundary.height = 10;
    boundary.cellSize = 0.4f;
    boundary.walls.assign(100, 0);
    boundary.hazard.assign(100, 0);
    boundary.exits = {{5, 0, 2, true, 4.0f, 0.0f}};
    for (int y = 0; y < boundary.height; ++y) {
      for (int x = 0; x < boundary.width; ++x) {
        if (x == 0 || y == 0 || x == boundary.width - 1 || y == boundary.height - 1)
          boundary.walls[boundary.index(x, y)] = 1;
      }
    }
    for (int x = 3; x < 7; ++x) boundary.walls[boundary.index(x, 0)] = 0;
    for (evac::SearchVariant variant : {evac::SearchVariant::SortedGrid, evac::SearchVariant::CountingGrid}) {
      evac::Simulation dense(boundary, {}, variant, 1234);
      dense.spawn(80, true);
      std::string error;
      assert(dense.metrics().totalAgents > 0);
      assert(dense.validateNeighbourQueries(&error));
      assert(dense.validateForceEquivalence(1.0e-3f, &error));
      dense.runSteps(8);
      assert(dense.validateNeighbourIndexing(&error));
      for (const auto& agent : dense.agents()) {
        assert(std::isfinite(agent.position.x) && std::isfinite(agent.position.y));
        assert(std::isfinite(agent.velocity.x) && std::isfinite(agent.velocity.y));
        assert(agent.position.x >= 0.0f && agent.position.x <= boundary.width * boundary.cellSize);
        assert(agent.position.y >= 0.0f && agent.position.y <= boundary.height * boundary.cellSize);
      }
    }
  }
  auto rows = evac::runCpuBenchmark("room", 40, 2, 3);
  assert(rows.size() == 18);
  for (const auto& row : rows) assert(row.indexingValid);
  std::cout << "evac_smoke: PASS\n";
  return 0;
}
