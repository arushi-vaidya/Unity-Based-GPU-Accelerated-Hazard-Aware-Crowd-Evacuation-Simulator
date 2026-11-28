#include "evac/simulation.hpp"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <fstream>
#include <limits>
#include <numeric>
#include <queue>
#include <random>
#include <sstream>
#include <stdexcept>

namespace evac {
namespace {

constexpr float kInf = std::numeric_limits<float>::infinity();
constexpr float kEpsilon = 1.0e-6f;

std::uint32_t hashSeed(std::uint32_t value) {
  value ^= value >> 16;
  value *= 0x7feb352dU;
  value ^= value >> 15;
  value *= 0x846ca68bU;
  return value ^ (value >> 16);
}

}  // namespace

Vec2 operator+(Vec2 a, Vec2 b) { return {a.x + b.x, a.y + b.y}; }
Vec2 operator-(Vec2 a, Vec2 b) { return {a.x - b.x, a.y - b.y}; }
Vec2 operator*(Vec2 a, float s) { return {a.x * s, a.y * s}; }
float dot(Vec2 a, Vec2 b) { return a.x * b.x + a.y * b.y; }
float length(Vec2 a) { return std::sqrt(dot(a, a)); }
Vec2 normalized(Vec2 a) {
  const float n = length(a);
  return n > kEpsilon ? a * (1.0f / n) : Vec2{};
}

const char* variantName(SearchVariant variant) {
  switch (variant) {
    case SearchVariant::Brute: return "brute";
    case SearchVariant::SortedGrid: return "sorted_grid";
    case SearchVariant::CountingGrid: return "counting_grid";
  }
  return "unknown";
}

std::size_t Scene::index(int x, int y) const { return static_cast<std::size_t>(y * width + x); }
bool Scene::inBounds(int x, int y) const { return x >= 0 && y >= 0 && x < width && y < height; }
bool Scene::walkable(int x, int y) const {
  return inBounds(x, y) && walls[index(x, y)] == 0 && hazard[index(x, y)] != 1;
}
bool Scene::exitCell(int x, int y, const Exit& exit) const {
  if (exit.x <= 1 || exit.x >= width - 2) {
    return std::abs(y - exit.y) <= exit.halfWidth && std::abs(x - exit.x) <= 1;
  }
  return std::abs(x - exit.x) <= exit.halfWidth && std::abs(y - exit.y) <= 1;
}
bool Scene::openExitCell(int x, int y) const {
  for (const Exit& exit : exits) if (exit.open && exitCell(x, y, exit)) return true;
  return false;
}

Scene makeScene(const std::string& id) {
  Scene scene;
  scene.cellSize = 0.4f;
  if (id == "room") {
    scene.name = "Scene A - single exit room";
    scene.width = 50; scene.height = 50;
    scene.exits = {{25, 0, 3, true, 1.5f, 0.0f}};
    scene.fireX = 37; scene.fireY = 24;
  } else if (id == "block") {
    scene.name = "Scene B - multi-exit block";
    scene.width = 75; scene.height = 50;
    scene.exits = {{0, 10, 3, true, 1.5f, 0.0f}, {74, 38, 3, true, 1.5f, 0.0f}, {37, 0, 3, true, 1.5f, 0.0f}};
    scene.fireX = 36; scene.fireY = 25;
  } else if (id == "hall") {
    scene.name = "Scene C - obstacle hall";
    scene.width = 125; scene.height = 80;
    scene.exits = {{8, 0, 4, true, 2.0f, 0.0f}, {62, 0, 4, true, 2.0f, 0.0f}, {116, 79, 4, true, 2.0f, 0.0f}};
    scene.fireX = 92; scene.fireY = 38;
  } else {
    throw std::invalid_argument("unknown scene: " + id);
  }
  scene.walls.assign(static_cast<std::size_t>(scene.width * scene.height), 0);
  scene.hazard.assign(scene.walls.size(), 0);
  for (int y = 0; y < scene.height; ++y) {
    for (int x = 0; x < scene.width; ++x) {
      if (x == 0 || y == 0 || x == scene.width - 1 || y == scene.height - 1) scene.walls[scene.index(x, y)] = 1;
    }
  }
  for (const Exit& exit : scene.exits) {
    for (int y = 0; y < scene.height; ++y) for (int x = 0; x < scene.width; ++x)
      if (scene.exitCell(x, y, exit)) scene.walls[scene.index(x, y)] = 0;
  }
  if (id == "block") {
    for (int y = 5; y < 36; ++y) for (int x = 18; x < 22; ++x) scene.walls[scene.index(x, y)] = 1;
    for (int y = 14; y < 46; ++y) for (int x = 52; x < 56; ++x) scene.walls[scene.index(x, y)] = 1;
    for (int y = 20; y < 24; ++y) for (int x = 28; x < 48; ++x) scene.walls[scene.index(x, y)] = 1;
  } else if (id == "hall") {
    for (int y = 12; y < 68; y += 18) for (int x = 25; x < 29; ++x) scene.walls[scene.index(x, y)] = 1;
    for (int y = 12; y < 68; y += 18) for (int x = 72; x < 76; ++x) scene.walls[scene.index(x, y)] = 1;
    for (int y = 12; y < 68; y += 18) for (int x = 100; x < 104; ++x) scene.walls[scene.index(x, y)] = 1;
  }
  if (scene.inBounds(scene.fireX, scene.fireY) && scene.walls[scene.index(scene.fireX, scene.fireY)] == 0)
    scene.hazard[scene.index(scene.fireX, scene.fireY)] = 1;
  return scene;
}

Simulation::Simulation(Scene scene, Parameters params, SearchVariant variant, std::uint32_t seed)
    : scene_(std::move(scene)), params_(params), variant_(variant), seed_(seed) {
  reset();
}

void Simulation::reset() {
  elapsed_ = 0.0f;
  agents_.clear();
  metrics_ = {};
  telemetry_.clear();
  routeUpdates_ = 0;
  hazardUpdates_ = 0;
  for (Exit& exit : scene_.exits) exit.tokens = 0.0f;
  buildWallSdf();
  buildFlowField();
}

void Simulation::spawn(std::size_t count, bool packed) {
  agents_.clear();
  telemetry_.clear();
  std::vector<Vec2> candidates;
  for (int y = 2; y < scene_.height - 2; ++y) for (int x = 2; x < scene_.width - 2; ++x)
    if (scene_.walkable(x, y) && !scene_.openExitCell(x, y)) candidates.push_back({(x + 0.5f) * scene_.cellSize, (y + 0.5f) * scene_.cellSize});
  std::mt19937 rng(seed_);
  if (packed) {
    std::stable_sort(candidates.begin(), candidates.end(), [&](Vec2 a, Vec2 b) {
      const auto nearest = [&](Vec2 p) { float best = kInf; for (const Exit& e : scene_.exits) best = std::min(best, std::hypot(p.x - e.x * scene_.cellSize, p.y - e.y * scene_.cellSize)); return best; };
      return nearest(a) < nearest(b);
    });
  } else std::shuffle(candidates.begin(), candidates.end(), rng);
  const std::size_t target = std::min(count, candidates.size());
  agents_.reserve(target);
  std::uniform_real_distribution<float> speed(1.15f, 1.45f);
  for (std::size_t i = 0; i < target; ++i) {
    Vec2 p = candidates[packed ? i % std::max<std::size_t>(1, candidates.size() / 3) : i];
    agents_.push_back({p, {}, 0.30f, speed(rng), true, -1.0f, static_cast<std::uint32_t>(i)});
  }
  metrics_.totalAgents = agents_.size();
  metrics_.aliveAgents = agents_.size();
}

void Simulation::buildWallSdf() {
  const std::size_t n = scene_.walls.size();
  wallDistance_.assign(n, kInf);
  wallNormals_.assign(n, {});
  std::vector<std::pair<int, int>> wallCells;
  for (int y = 0; y < scene_.height; ++y) for (int x = 0; x < scene_.width; ++x)
    if (scene_.walls[scene_.index(x, y)]) wallCells.emplace_back(x, y);
  for (int y = 0; y < scene_.height; ++y) for (int x = 0; x < scene_.width; ++x) {
    if (scene_.walls[scene_.index(x, y)]) continue;
    float best = kInf; Vec2 away{};
    for (auto [wx, wy] : wallCells) {
      Vec2 delta{static_cast<float>(x - wx), static_cast<float>(y - wy)};
      float d = length(delta);
      if (d < best) { best = d; away = delta; }
    }
    wallDistance_[scene_.index(x, y)] = best * scene_.cellSize;
    wallNormals_[scene_.index(x, y)] = normalized(away);
  }
}

void Simulation::buildFlowField() {
  const std::size_t n = scene_.walls.size();
  distance_.assign(n, kInf);
  flow_.assign(n, {});
  using Node = std::pair<float, std::size_t>;
  std::priority_queue<Node, std::vector<Node>, std::greater<Node>> queue;
  for (int y = 0; y < scene_.height; ++y) for (int x = 0; x < scene_.width; ++x)
    if (scene_.openExitCell(x, y)) { distance_[scene_.index(x, y)] = 0.0f; queue.emplace(0.0f, scene_.index(x, y)); }
  const int dirs[8][2] = {{1,0},{-1,0},{0,1},{0,-1},{1,1},{-1,-1},{1,-1},{-1,1}};
  while (!queue.empty()) {
    const auto [current, id] = queue.top(); queue.pop();
    if (current > distance_[id]) continue;
    const int x = static_cast<int>(id % scene_.width), y = static_cast<int>(id / scene_.width);
    for (const auto& dir : dirs) {
      const int nx = x + dir[0], ny = y + dir[1];
      if (!scene_.inBounds(nx, ny) || !scene_.walkable(nx, ny)) continue;
      const float stepCost = (dir[0] != 0 && dir[1] != 0 ? 1.41421356f : 1.0f) * scene_.cellSize;
      const std::size_t nextId = scene_.index(nx, ny);
      const float hazardCost = scene_.hazard[nextId] == 2 ? 4.0f : 1.0f;
      const float next = current + stepCost * hazardCost;
      if (next < distance_[nextId]) { distance_[nextId] = next; queue.emplace(next, nextId); }
    }
  }
  for (int y = 1; y < scene_.height - 1; ++y) for (int x = 1; x < scene_.width - 1; ++x) {
    const std::size_t id = scene_.index(x, y); float best = distance_[id]; Vec2 direction{};
    for (const auto& dir : dirs) {
      const int nx = x + dir[0], ny = y + dir[1]; if (!scene_.inBounds(nx, ny)) continue;
      const float candidate = distance_[scene_.index(nx, ny)];
      if (candidate < best) { best = candidate; direction = {static_cast<float>(dir[0]), static_cast<float>(dir[1])}; }
    }
    flow_[id] = normalized(direction);
  }
  ++routeUpdates_;
  metrics_.routeUpdates = routeUpdates_;
}

std::size_t Simulation::cellId(float x, float y) const {
  const int cx = std::max(0, std::min(scene_.width - 1, static_cast<int>(x / scene_.cellSize)));
  const int cy = std::max(0, std::min(scene_.height - 1, static_cast<int>(y / scene_.cellSize)));
  return scene_.index(cx, cy);
}

void Simulation::buildSpatialIndex() {
  const std::size_t cells = scene_.walls.size();
  sortedIndices_.clear(); sortedIndices_.reserve(agents_.size());
  cellRanges_.assign(cells, {}); cellCounts_.assign(cells, 0);
  if (variant_ == SearchVariant::Brute) return;
  if (variant_ == SearchVariant::SortedGrid) {
    std::vector<std::pair<std::size_t, std::uint32_t>> keys;
    keys.reserve(agents_.size());
    for (std::size_t i = 0; i < agents_.size(); ++i) if (agents_[i].alive) keys.emplace_back(cellId(agents_[i].position.x, agents_[i].position.y), static_cast<std::uint32_t>(i));
    std::stable_sort(keys.begin(), keys.end());
    for (std::size_t k = 0; k < keys.size(); ++k) { sortedIndices_.push_back(keys[k].second); ++cellCounts_[keys[k].first]; }
  } else {
    for (const Agent& agent : agents_) if (agent.alive) ++cellCounts_[cellId(agent.position.x, agent.position.y)];
    sortedIndices_.resize(std::accumulate(cellCounts_.begin(), cellCounts_.end(), std::size_t{0}));
    std::vector<std::size_t> cursor(cells, 0); std::size_t offset = 0;
    for (std::size_t cell = 0; cell < cells; ++cell) { cursor[cell] = offset; offset += cellCounts_[cell]; }
    for (std::size_t i = 0; i < agents_.size(); ++i) if (agents_[i].alive) { const std::size_t cell = cellId(agents_[i].position.x, agents_[i].position.y); sortedIndices_[cursor[cell]++] = static_cast<std::uint32_t>(i); }
  }
  std::size_t offset = 0;
  for (std::size_t cell = 0; cell < cells; ++cell) { cellRanges_[cell] = {static_cast<std::uint32_t>(offset), static_cast<std::uint32_t>(offset + cellCounts_[cell])}; offset += cellCounts_[cell]; }
}

std::vector<std::uint32_t> Simulation::bruteNeighbours(std::size_t agentIndex) const {
  std::vector<std::uint32_t> result; if (agentIndex >= agents_.size() || !agents_[agentIndex].alive) return result;
  const Agent& agent = agents_[agentIndex];
  for (std::size_t j = 0; j < agents_.size(); ++j) if (j != agentIndex && agents_[j].alive && length(agent.position - agents_[j].position) <= params_.interactionCutoff) result.push_back(static_cast<std::uint32_t>(j));
  return result;
}

std::vector<std::uint32_t> Simulation::gridNeighbours(std::size_t agentIndex) const {
  std::vector<std::uint32_t> result; if (agentIndex >= agents_.size() || !agents_[agentIndex].alive) return result;
  const Agent& agent = agents_[agentIndex]; const int cx = static_cast<int>(agent.position.x / scene_.cellSize), cy = static_cast<int>(agent.position.y / scene_.cellSize);
  const int radius = std::max(1, static_cast<int>(std::ceil(params_.interactionCutoff / scene_.cellSize)));
  for (int dy = -radius; dy <= radius; ++dy) for (int dx = -radius; dx <= radius; ++dx) {
    const int x = cx + dx, y = cy + dy; if (!scene_.inBounds(x, y)) continue; const auto range = cellRanges_[scene_.index(x, y)];
    for (std::uint32_t k = range.begin; k < range.end; ++k) { const std::uint32_t j = sortedIndices_[k]; if (j != agentIndex && agents_[j].alive && length(agent.position - agents_[j].position) <= params_.interactionCutoff) result.push_back(j); }
  }
  std::sort(result.begin(), result.end()); return result;
}

std::vector<std::uint32_t> Simulation::neighboursFor(std::size_t agentIndex) const {
  return variant_ == SearchVariant::Brute ? bruteNeighbours(agentIndex) : gridNeighbours(agentIndex);
}

Vec2 Simulation::flowAt(const Agent& agent) const {
  const std::size_t id = cellId(agent.position.x, agent.position.y);
  return id < flow_.size() ? flow_[id] : Vec2{};
}

Vec2 Simulation::wallForce(const Agent& agent) const {
  const std::size_t id = cellId(agent.position.x, agent.position.y);
  if (id >= wallDistance_.size() || !std::isfinite(wallDistance_[id])) return {};
  const float distanceToWall = wallDistance_[id]; const float desired = agent.radius;
  if (distanceToWall >= desired + params_.repulsionB) return {};
  const float overlap = std::max(0.0f, desired - distanceToWall);
  const float magnitude = params_.repulsionA * std::exp((desired - distanceToWall) / params_.repulsionB) + params_.bodyForce * overlap;
  return wallNormals_[id] * magnitude;
}

Vec2 Simulation::computeForce(std::size_t agentIndex) const {
  const Agent& agent = agents_.at(agentIndex); if (!agent.alive) return {};
  const Vec2 goal = flowAt(agent); Vec2 force = (goal * agent.preferredSpeed - agent.velocity) * (params_.mass / params_.relaxation);
  for (std::uint32_t j : neighboursFor(agentIndex)) {
    const Agent& other = agents_[j]; Vec2 delta = agent.position - other.position; float d = std::max(kEpsilon, length(delta)); Vec2 normal = delta * (1.0f / d); float overlap = agent.radius + other.radius - d;
    float magnitude = params_.repulsionA * std::exp((agent.radius + other.radius - d) / params_.repulsionB) + params_.bodyForce * std::max(0.0f, overlap);
    Vec2 tangent{-normal.y, normal.x}; force += normal * magnitude + tangent * (params_.friction * std::max(0.0f, overlap) * dot(other.velocity - agent.velocity, tangent));
  }
  return force + wallForce(agent);
}

void Simulation::refillExitTokens() {
  for (Exit& exit : scene_.exits) if (exit.open) exit.tokens = std::min(exit.capacityPerSecond * 2.0f, exit.tokens + exit.capacityPerSecond * params_.dt);
}

bool Simulation::consumeExitCapacity(float x, float y) {
  for (Exit& exit : scene_.exits) if (exit.open && scene_.exitCell(static_cast<int>(x / scene_.cellSize), static_cast<int>(y / scene_.cellSize), exit) && exit.tokens >= 1.0f) { exit.tokens -= 1.0f; return true; }
  return false;
}

bool Simulation::isExitCell(float x, float y) const {
  return scene_.openExitCell(static_cast<int>(x / scene_.cellSize), static_cast<int>(y / scene_.cellSize));
}

void Simulation::integrateAgent(Agent& agent, Vec2 force) {
  if (!agent.alive) return;
  Vec2 acceleration = force * (1.0f / params_.mass); agent.velocity += acceleration * params_.dt;
  const float maxSpeed = params_.maxSpeedFactor * agent.preferredSpeed; const float speed = length(agent.velocity); if (speed > maxSpeed) agent.velocity = agent.velocity * (maxSpeed / speed);
  const Vec2 next = agent.position + agent.velocity * params_.dt; const int nx = static_cast<int>(next.x / scene_.cellSize), ny = static_cast<int>(next.y / scene_.cellSize);
  if (scene_.walkable(nx, ny) || isExitCell(next.x, next.y)) agent.position = next; else agent.velocity = agent.velocity * 0.2f;
  if (isExitCell(agent.position.x, agent.position.y) && consumeExitCapacity(agent.position.x, agent.position.y)) { agent.alive = false; agent.exitTime = elapsed_; }
}

void Simulation::stepHazard() {
  if (scene_.fireX < 0 || scene_.fireY < 0) return;
  std::vector<std::uint8_t> next = scene_.hazard; bool changed = false; std::uint32_t state = hashSeed(seed_ ^ static_cast<std::uint32_t>(elapsed_ * 1000.0f));
  for (int y = 1; y < scene_.height - 1; ++y) for (int x = 1; x < scene_.width - 1; ++x) {
    const std::size_t id = scene_.index(x, y); if (scene_.walls[id]) continue;
    if (scene_.hazard[id] == 1) { next[id] = 2; changed = true; continue; }
    if (scene_.hazard[id] != 0) continue;
    int burning = 0; for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx) if (scene_.hazard[scene_.index(x + dx, y + dy)] == 1) ++burning;
    state = state * 1664525U + 1013904223U; const float random = static_cast<float>(state & 0x00ffffffU) / static_cast<float>(0x01000000U);
    if (burning > 0 && random < 1.0f - std::pow(1.0f - params_.hazardSpreadProbability, static_cast<float>(burning))) { next[id] = 1; changed = true; }
  }
  if (changed) { scene_.hazard = std::move(next); ++hazardUpdates_; buildFlowField(); }
}

void Simulation::step() {
  const auto start = std::chrono::steady_clock::now(); buildSpatialIndex(); refillExitTokens();
  std::vector<Vec2> forces(agents_.size());
#ifdef EVAC_HAS_OPENMP
#pragma omp parallel for schedule(static)
#endif
  for (std::int64_t i = 0; i < static_cast<std::int64_t>(agents_.size()); ++i) forces[static_cast<std::size_t>(i)] = computeForce(static_cast<std::size_t>(i));
  for (std::size_t i = 0; i < agents_.size(); ++i) integrateAgent(agents_[i], forces[i]);
  elapsed_ += params_.dt;
  if (params_.hazardUpdateEverySteps > 0 && static_cast<std::size_t>(std::round(elapsed_ / params_.dt)) % static_cast<std::size_t>(params_.hazardUpdateEverySteps) == 0) stepHazard();
  std::size_t alive = 0, unreachable = 0, hazardExposed = 0; float speedSum = 0.0f, maxSpeed = 0.0f;
  for (const Agent& agent : agents_) if (agent.alive) {
    ++alive;
    const std::size_t id = cellId(agent.position.x, agent.position.y);
    if (id >= distance_.size() || !std::isfinite(distance_[id])) ++unreachable;
    if (id < scene_.hazard.size() && scene_.hazard[id] != 0) ++hazardExposed;
    const float s = length(agent.velocity); speedSum += s; maxSpeed = std::max(maxSpeed, s);
  }
  metrics_.stepMilliseconds = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count(); metrics_.simulatedSeconds = elapsed_; metrics_.totalAgents = agents_.size(); metrics_.aliveAgents = alive; metrics_.evacuatedAgents = agents_.size() - alive; metrics_.unreachableAgents = unreachable; metrics_.hazardExposedAgents = hazardExposed; metrics_.routeUpdates = routeUpdates_; metrics_.hazardUpdates = hazardUpdates_; metrics_.hazardExposureSeconds += static_cast<double>(hazardExposed) * params_.dt; metrics_.averageSpeed = alive ? speedSum / static_cast<float>(alive) : 0.0f; metrics_.maxSpeed = maxSpeed;
  telemetry_.push_back({metrics_.simulatedSeconds, metrics_.stepMilliseconds, metrics_.totalAgents, metrics_.aliveAgents, metrics_.evacuatedAgents, metrics_.unreachableAgents, metrics_.hazardExposedAgents, metrics_.routeUpdates, metrics_.hazardUpdates, metrics_.hazardExposureSeconds, metrics_.averageSpeed, metrics_.maxSpeed});
}

void Simulation::runSteps(std::size_t steps) { for (std::size_t i = 0; i < steps; ++i) step(); }
void Simulation::toggleExit(std::size_t exitIndex, bool open) { if (exitIndex >= scene_.exits.size()) throw std::out_of_range("exit index"); scene_.exits[exitIndex].open = open; buildFlowField(); }
void Simulation::relocateExit(std::size_t exitIndex, int x, int y) {
  if (exitIndex >= scene_.exits.size()) throw std::out_of_range("exit index");
  if (!scene_.inBounds(x, y)) throw std::out_of_range("exit position");
  if (x > 1 && x < scene_.width - 2 && y > 1 && y < scene_.height - 2)
    throw std::invalid_argument("exit relocation must stay on the scene perimeter");
  scene_.exits[exitIndex].x = x;
  scene_.exits[exitIndex].y = y;
  // Exit relocation is intentionally constrained to the existing scene
  // perimeter. Rebuild only perimeter cells so interior obstacle geometry is
  // preserved, then carve every configured exit using the same rule as
  // makeScene().
  for (int yy = 0; yy < scene_.height; ++yy) {
    for (int xx = 0; xx < scene_.width; ++xx) {
      if (xx == 0 || yy == 0 || xx == scene_.width - 1 || yy == scene_.height - 1)
        scene_.walls[scene_.index(xx, yy)] = 1;
    }
  }
  for (const Exit& exit : scene_.exits) {
    for (int yy = 0; yy < scene_.height; ++yy) {
      for (int xx = 0; xx < scene_.width; ++xx) {
        if (scene_.exitCell(xx, yy, exit)) scene_.walls[scene_.index(xx, yy)] = 0;
      }
    }
  }
  buildWallSdf();
  buildFlowField();
}
void Simulation::setFireEnabled(bool enabled) { if (!enabled) std::fill(scene_.hazard.begin(), scene_.hazard.end(), 0); else if (scene_.fireX >= 0 && scene_.fireY >= 0) scene_.hazard[scene_.index(scene_.fireX, scene_.fireY)] = 1; buildFlowField(); }
void Simulation::setVariant(SearchVariant variant) { variant_ = variant; }

bool Simulation::validateNeighbourIndexing(std::string* error) const {
  if (variant_ == SearchVariant::Brute) return true;
  std::vector<bool> seen(agents_.size(), false); for (std::uint32_t index : sortedIndices_) { if (index >= agents_.size()) { if (error) *error = "spatial index contains out-of-range agent"; return false; } if (seen[index]) { if (error) *error = "spatial index contains duplicate agent"; return false; } seen[index] = true; }
  for (const Agent& agent : agents_) if (agent.alive && !seen[agent.id]) { if (error) *error = "spatial index omitted live agent"; return false; }
  return true;
}

bool Simulation::validateNeighbourQueries(std::string* error) const {
  if (variant_ == SearchVariant::Brute) return true;
  Simulation rebuilt = *this;
  rebuilt.buildSpatialIndex();
  for (std::size_t i = 0; i < agents_.size(); ++i) {
    if (!agents_[i].alive) continue;
    const auto expected = rebuilt.bruteNeighbours(i);
    const auto actual = rebuilt.gridNeighbours(i);
    if (expected != actual) {
      if (error) *error = "grid neighbour query differs from brute force at agent " + std::to_string(i);
      return false;
    }
  }
  return true;
}

bool Simulation::validateForceEquivalence(float tolerance, std::string* error) const {
  if (tolerance < 0.0f) {
    if (error) *error = "force-equivalence tolerance must be non-negative";
    return false;
  }
  Simulation brute = *this;
  Simulation sorted = *this;
  Simulation counting = *this;
  brute.setVariant(SearchVariant::Brute);
  sorted.setVariant(SearchVariant::SortedGrid);
  counting.setVariant(SearchVariant::CountingGrid);
  brute.buildSpatialIndex();
  sorted.buildSpatialIndex();
  counting.buildSpatialIndex();
  for (std::size_t i = 0; i < agents_.size(); ++i) {
    if (!agents_[i].alive) continue;
    const Vec2 reference = brute.computeForce(i);
    for (const Simulation* candidate : {&sorted, &counting}) {
      const Vec2 actual = candidate->computeForce(i);
      if (std::abs(reference.x - actual.x) > tolerance || std::abs(reference.y - actual.y) > tolerance) {
        if (error) *error = "force differs for agent " + std::to_string(i);
        return false;
      }
    }
  }
  return true;
}

std::vector<BenchmarkRow> runCpuBenchmark(const std::string& sceneId, std::size_t agentCount,
                                          std::size_t warmup, std::size_t samples,
                                          const std::vector<std::uint32_t>& seeds) {
  if (samples == 0) throw std::invalid_argument("benchmark samples must be positive");
  if (seeds.empty()) throw std::invalid_argument("benchmark seeds must not be empty");
  std::vector<BenchmarkRow> rows;
  for (const char* density : {"uniform", "packed"}) for (std::uint32_t seed : seeds) for (SearchVariant variant : {SearchVariant::Brute, SearchVariant::SortedGrid, SearchVariant::CountingGrid}) {
    Simulation simulation(makeScene(sceneId), {}, variant, seed); simulation.spawn(agentCount, std::string(density) == "packed"); simulation.runSteps(warmup);
    double total = 0.0, totalSquared = 0.0;
    for (std::size_t i = 0; i < samples; ++i) { simulation.step(); const double value = simulation.metrics().stepMilliseconds; total += value; totalSquared += value * value; }
    const double mean = total / static_cast<double>(samples);
    const double variance = samples > 1 ? std::max(0.0, (totalSquared - total * total / static_cast<double>(samples)) / static_cast<double>(samples - 1)) : 0.0;
    std::string error; simulation.setVariant(variant); simulation.runSteps(1); const bool valid = simulation.validateNeighbourIndexing(&error) && simulation.validateNeighbourQueries(&error);
    rows.push_back({"cpu_reference", sceneId, variantName(variant), density, simulation.metrics().totalAgents, seed, warmup, samples, mean, std::sqrt(variance), simulation.metrics().evacuatedAgents, valid});
  }
  return rows;
}

void writeBenchmarkCsv(const std::string& path, const std::vector<BenchmarkRow>& rows) {
  std::ofstream out(path); if (!out) throw std::runtime_error("cannot write benchmark CSV: " + path);
  out << "backend,scene,variant,density,agents,seed,warmup,samples,mean_step_ms,std_step_ms,evacuated,indexing_valid\n";
  for (const auto& row : rows) out << row.backend << ',' << row.scene << ',' << row.variant << ',' << row.density << ',' << row.agents << ',' << row.seed << ',' << row.warmup << ',' << row.samples << ',' << row.meanStepMs << ',' << row.stdStepMs << ',' << row.evacuated << ',' << (row.indexingValid ? "true" : "false") << '\n';
}

void writeTelemetryCsv(const std::string& path, const Simulation& simulation) {
  std::ofstream out(path);
  if (!out) throw std::runtime_error("cannot write telemetry CSV: " + path);
  out << "simulated_seconds,step_ms,total_agents,alive_agents,evacuated_agents,unreachable_agents,hazard_exposed_agents,route_updates,hazard_updates,hazard_exposure_seconds,average_speed,max_speed\n";
  for (const auto& sample : simulation.telemetry()) {
    out << sample.simulatedSeconds << ',' << sample.stepMilliseconds << ',' << sample.totalAgents << ','
        << sample.aliveAgents << ',' << sample.evacuatedAgents << ',' << sample.unreachableAgents << ','
        << sample.hazardExposedAgents << ',' << sample.routeUpdates << ',' << sample.hazardUpdates << ','
        << sample.hazardExposureSeconds << ',' << sample.averageSpeed << ',' << sample.maxSpeed << '\n';
  }
}

}  // namespace evac
