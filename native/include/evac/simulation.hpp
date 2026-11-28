#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace evac {

struct Vec2 {
  float x = 0.0f;
  float y = 0.0f;
  Vec2& operator+=(Vec2 rhs) { x += rhs.x; y += rhs.y; return *this; }
};

Vec2 operator+(Vec2 a, Vec2 b);
Vec2 operator-(Vec2 a, Vec2 b);
Vec2 operator*(Vec2 a, float s);
float dot(Vec2 a, Vec2 b);
float length(Vec2 a);
Vec2 normalized(Vec2 a);

enum class SearchVariant { Brute, SortedGrid, CountingGrid };
const char* variantName(SearchVariant variant);

struct Agent {
  Vec2 position{};
  Vec2 velocity{};
  float radius = 0.30f;
  float preferredSpeed = 1.30f;
  bool alive = true;
  float exitTime = -1.0f;
  std::uint32_t id = 0;
};

struct Exit {
  int x = 0;
  int y = 0;
  int halfWidth = 2;
  bool open = true;
  float capacityPerSecond = 1.5f;
  float tokens = 0.0f;
};

struct Scene {
  int width = 0;
  int height = 0;
  float cellSize = 0.4f;
  std::vector<std::uint8_t> walls;
  std::vector<std::uint8_t> hazard;
  std::vector<Exit> exits;
  int fireX = -1;
  int fireY = -1;
  std::string name;

  std::size_t index(int x, int y) const;
  bool inBounds(int x, int y) const;
  bool walkable(int x, int y) const;
  bool exitCell(int x, int y, const Exit& exit) const;
  bool openExitCell(int x, int y) const;
};

Scene makeScene(const std::string& id);

struct Parameters {
  float dt = 0.005f;
  float mass = 80.0f;
  float relaxation = 0.5f;
  float repulsionA = 2000.0f;
  float repulsionB = 0.08f;
  float bodyForce = 120000.0f;
  float friction = 240000.0f;
  float interactionCutoff = 1.0f;
  float maxSpeedFactor = 2.0f;
  float hazardSpreadProbability = 0.12f;
  int hazardUpdateEverySteps = 20;
};

struct Metrics {
  double stepMilliseconds = 0.0;
  float simulatedSeconds = 0.0f;
  std::size_t totalAgents = 0;
  std::size_t evacuatedAgents = 0;
  std::size_t aliveAgents = 0;
  std::size_t unreachableAgents = 0;
  std::size_t hazardExposedAgents = 0;
  std::size_t routeUpdates = 0;
  std::size_t hazardUpdates = 0;
  double hazardExposureSeconds = 0.0;
  float averageSpeed = 0.0f;
  float maxSpeed = 0.0f;
};

struct TelemetrySample {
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

class Simulation {
 public:
  Simulation(Scene scene, Parameters params, SearchVariant variant, std::uint32_t seed);

  void spawn(std::size_t count, bool packed);
  void reset();
  void step();
  void runSteps(std::size_t steps);
  void toggleExit(std::size_t exitIndex, bool open);
  void relocateExit(std::size_t exitIndex, int x, int y);
  void setFireEnabled(bool enabled);
  void setVariant(SearchVariant variant);

  const Scene& scene() const { return scene_; }
  const std::vector<Agent>& agents() const { return agents_; }
  const Metrics& metrics() const { return metrics_; }
  const std::vector<Vec2>& flow() const { return flow_; }
  const std::vector<float>& distanceField() const { return distance_; }
  const std::vector<Vec2>& wallNormals() const { return wallNormals_; }
  const std::vector<float>& wallDistanceField() const { return wallDistance_; }
  const std::vector<TelemetrySample>& telemetry() const { return telemetry_; }

  std::vector<std::uint32_t> neighboursFor(std::size_t agentIndex) const;
  Vec2 computeForce(std::size_t agentIndex) const;
  bool validateNeighbourIndexing(std::string* error) const;
  bool validateNeighbourQueries(std::string* error) const;
  bool validateForceEquivalence(float tolerance, std::string* error) const;

 private:
  struct CellRange { std::uint32_t begin = 0; std::uint32_t end = 0; };

  Scene scene_;
  Parameters params_;
  SearchVariant variant_;
  std::uint32_t seed_;
  float elapsed_ = 0.0f;
  std::vector<Agent> agents_;
  std::vector<Vec2> wallNormals_;
  std::vector<float> wallDistance_;
  std::vector<float> distance_;
  std::vector<Vec2> flow_;
  std::vector<std::uint32_t> sortedIndices_;
  std::vector<CellRange> cellRanges_;
  std::vector<std::uint32_t> cellCounts_;
  std::vector<TelemetrySample> telemetry_;
  Metrics metrics_;
  std::size_t routeUpdates_ = 0;
  std::size_t hazardUpdates_ = 0;

  void buildWallSdf();
  void buildFlowField();
  void buildSpatialIndex();
  void stepHazard();
  void refillExitTokens();
  void integrateAgent(Agent& agent, Vec2 force);
  Vec2 wallForce(const Agent& agent) const;
  bool isExitCell(float x, float y) const;
  bool consumeExitCapacity(float x, float y);
  std::vector<std::uint32_t> bruteNeighbours(std::size_t agentIndex) const;
  std::vector<std::uint32_t> gridNeighbours(std::size_t agentIndex) const;
  std::size_t cellId(float x, float y) const;
  Vec2 flowAt(const Agent& agent) const;
};

struct BenchmarkRow {
  std::string backend = "cpu_reference";
  std::string scene;
  std::string variant;
  std::string density;
  std::size_t agents = 0;
  std::uint32_t seed = 0;
  std::size_t warmup = 0;
  std::size_t samples = 0;
  double meanStepMs = 0.0;
  double stdStepMs = 0.0;
  std::size_t evacuated = 0;
  bool indexingValid = false;
};

std::vector<BenchmarkRow> runCpuBenchmark(const std::string& sceneId, std::size_t agentCount,
                                          std::size_t warmup, std::size_t samples,
                                          const std::vector<std::uint32_t>& seeds = {101U, 203U, 307U});
void writeBenchmarkCsv(const std::string& path, const std::vector<BenchmarkRow>& rows);
void writeTelemetryCsv(const std::string& path, const Simulation& simulation);

}  // namespace evac
