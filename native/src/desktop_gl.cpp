#include "evac/simulation.hpp"

#if defined(EVAC_DESKTOP_HAS_CUDA)
#include "interop.cuh"
#include "pipeline.cuh"
#endif

#include "evac/gl_platform.hpp"
#include <GLFW/glfw3.h>
#include <glm/gtc/type_ptr.hpp>
#include <glm/gtc/matrix_transform.hpp>
#include <glm/mat4x4.hpp>
#include <glm/vec2.hpp>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <fstream>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

const char* kVertexShader = EVAC_GLSL_HEADER R"GLSL(layout(location = 0) in vec2 position;
uniform mat4 view;
uniform float size;
void main() {
  gl_Position = view * vec4(position, 0.0, 1.0);
  gl_PointSize = size;
}
)GLSL";

const char* kAgentVertexShader = EVAC_GLSL_HEADER R"GLSL(layout(location = 0) in vec2 unit;
layout(location = 1) in vec2 instancePosition;
uniform mat4 view;
uniform float size;
void main() {
  gl_Position = view * vec4(instancePosition + unit * size, 0.0, 1.0);
}
)GLSL";

const char* kFragmentShader = EVAC_GLSL_HEADER R"GLSL(uniform vec4 colour;
out vec4 outputColour;
void main() { outputColour = colour; }
)GLSL";

GLuint compileShader(GLenum type, const char* source) {
  const GLuint shader = glCreateShader(type);
  glShaderSource(shader, 1, &source, nullptr);
  glCompileShader(shader);
  GLint success = GL_FALSE;
  glGetShaderiv(shader, GL_COMPILE_STATUS, &success);
  if (!success) {
    GLint length = 0;
    glGetShaderiv(shader, GL_INFO_LOG_LENGTH, &length);
    std::string message(static_cast<std::size_t>(std::max(1, length)), '\0');
    glGetShaderInfoLog(shader, length, nullptr, message.data());
    glDeleteShader(shader);
    throw std::runtime_error("OpenGL shader compilation failed: " + message);
  }
  return shader;
}

GLuint makeProgram(const char* vertexSource) {
  const GLuint vertex = compileShader(GL_VERTEX_SHADER, vertexSource);
  const GLuint fragment = compileShader(GL_FRAGMENT_SHADER, kFragmentShader);
  const GLuint program = glCreateProgram();
  glAttachShader(program, vertex);
  glAttachShader(program, fragment);
  glLinkProgram(program);
  glDeleteShader(vertex);
  glDeleteShader(fragment);
  GLint success = GL_FALSE;
  glGetProgramiv(program, GL_LINK_STATUS, &success);
  if (!success) {
    GLint length = 0;
    glGetProgramiv(program, GL_INFO_LOG_LENGTH, &length);
    std::string message(static_cast<std::size_t>(std::max(1, length)), '\0');
    glGetProgramInfoLog(program, length, nullptr, message.data());
    glDeleteProgram(program);
    throw std::runtime_error("OpenGL program link failed: " + message);
  }
  return program;
}

void checkGl(const char* operation) {
  const GLenum error = glGetError();
  if (error != GL_NO_ERROR) throw std::runtime_error(std::string(operation) + " failed with OpenGL error " + std::to_string(error));
}

struct PointBuffer {
  GLuint vao = 0;
  GLuint vbo = 0;
  std::vector<glm::vec2> points;

  void create() {
    glGenVertexArrays(1, &vao);
    glGenBuffers(1, &vbo);
    glBindVertexArray(vao);
    glBindBuffer(GL_ARRAY_BUFFER, vbo);
    glBufferData(GL_ARRAY_BUFFER, 0, nullptr, GL_DYNAMIC_DRAW);
    glEnableVertexAttribArray(0);
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, sizeof(glm::vec2), nullptr);
    glBindVertexArray(0);
  }

  void upload() {
    glBindBuffer(GL_ARRAY_BUFFER, vbo);
    glBufferData(GL_ARRAY_BUFFER, static_cast<GLsizeiptr>(points.size() * sizeof(glm::vec2)), points.data(), GL_DYNAMIC_DRAW);
  }

  void destroy() {
    if (vbo) glDeleteBuffers(1, &vbo);
    if (vao) glDeleteVertexArrays(1, &vao);
  }
};

struct AgentBuffer {
  GLuint vao = 0;
  GLuint unitVbo = 0;
  GLuint instanceVbo = 0;
  std::vector<glm::vec2> positions;

  void create() {
    const glm::vec2 unit[] = {{-0.5f, -0.5f}, {0.5f, -0.5f}, {0.5f, 0.5f},
                              {-0.5f, -0.5f}, {0.5f, 0.5f}, {-0.5f, 0.5f}};
    glGenVertexArrays(1, &vao);
    glGenBuffers(1, &unitVbo);
    glGenBuffers(1, &instanceVbo);
    glBindVertexArray(vao);
    glBindBuffer(GL_ARRAY_BUFFER, unitVbo);
    glBufferData(GL_ARRAY_BUFFER, sizeof(unit), unit, GL_STATIC_DRAW);
    glEnableVertexAttribArray(0);
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, sizeof(glm::vec2), nullptr);
    glBindBuffer(GL_ARRAY_BUFFER, instanceVbo);
    glBufferData(GL_ARRAY_BUFFER, 0, nullptr, GL_STREAM_DRAW);
    glEnableVertexAttribArray(1);
    glVertexAttribPointer(1, 2, GL_FLOAT, GL_FALSE, sizeof(glm::vec2), nullptr);
    glVertexAttribDivisor(1, 1);
    glBindVertexArray(0);
  }

  void reserveInstances(std::size_t count) {
    glBindBuffer(GL_ARRAY_BUFFER, instanceVbo);
    glBufferData(GL_ARRAY_BUFFER, static_cast<GLsizeiptr>(count * sizeof(glm::vec2)), nullptr, GL_STREAM_DRAW);
  }

  void upload(const evac::Simulation& simulation, bool lowDetail) {
    positions.clear();
    positions.reserve(simulation.agents().size());
    std::size_t index = 0;
    for (const evac::Agent& agent : simulation.agents()) {
      if (lowDetail && (index++ % 2U) != 0U) continue;
      if (agent.alive) positions.emplace_back(agent.position.x, agent.position.y);
    }
    glBindBuffer(GL_ARRAY_BUFFER, instanceVbo);
    glBufferData(GL_ARRAY_BUFFER, static_cast<GLsizeiptr>(positions.size() * sizeof(glm::vec2)), positions.data(), GL_STREAM_DRAW);
  }

  void upload(const std::vector<evac::Agent>& source, bool lowDetail) {
    positions.clear();
    positions.reserve(source.size());
    std::size_t index = 0;
    for (const evac::Agent& agent : source) {
      if (lowDetail && (index++ % 2U) != 0U) continue;
      if (agent.alive) positions.emplace_back(agent.position.x, agent.position.y);
    }
    glBindBuffer(GL_ARRAY_BUFFER, instanceVbo);
    glBufferSubData(GL_ARRAY_BUFFER, 0, static_cast<GLsizeiptr>(positions.size() * sizeof(glm::vec2)), positions.data());
  }

  void destroy() {
    if (instanceVbo) glDeleteBuffers(1, &instanceVbo);
    if (unitVbo) glDeleteBuffers(1, &unitVbo);
    if (vao) glDeleteVertexArrays(1, &vao);
  }
};

#if defined(EVAC_DESKTOP_HAS_CUDA)
struct CudaAgentInterop {
  cudaGraphicsResource* resource = nullptr;

  ~CudaAgentInterop() { destroy(); }

  void initialize(GLuint buffer) {
    int device = -1;
    cudaError_t status = evac_cuda::selectCurrentOpenGlDevice(&device);
    if (status != cudaSuccess)
      throw std::runtime_error(std::string("CUDA/OpenGL device selection failed: ") + cudaGetErrorString(status));
    status = evac_cuda::registerOpenGlBuffer(&resource, buffer);
    if (status != cudaSuccess)
      throw std::runtime_error(std::string("CUDA/OpenGL buffer registration failed: ") + cudaGetErrorString(status));
  }

  void update(const evac_cuda::DeviceSimulation& simulation) {
    cudaError_t status = evac_cuda::updateOpenGlAgentBuffer(resource, nullptr,
                                                             simulation.deviceAgents(), simulation.deviceAgentCount());
    if (status != cudaSuccess)
      throw std::runtime_error(std::string("CUDA/OpenGL agent update failed: ") + cudaGetErrorString(status));
  }

  void destroy() {
    if (resource) {
      cudaError_t status = evac_cuda::unregisterOpenGlBuffer(resource);
      if (status != cudaSuccess) std::cerr << "CUDA/OpenGL unregister failed: " << cudaGetErrorString(status) << '\n';
      resource = nullptr;
    }
  }
};
#endif

void uploadFlow(const evac::Scene& scene, const std::vector<evac::Vec2>& flow, PointBuffer& output) {
  output.points.clear();
  for (int y = 1; y < scene.height - 1; y += 2) {
    for (int x = 1; x < scene.width - 1; x += 2) {
      const std::size_t id = scene.index(x, y);
      if (id < flow.size() && std::hypot(flow[id].x, flow[id].y) > 0.01f)
        output.points.emplace_back((x + 0.5f) * scene.cellSize, (y + 0.5f) * scene.cellSize);
    }
  }
}

void uploadStaticScene(const evac::Scene& scene, PointBuffer& walls, PointBuffer& exits) {
  walls.points.clear();
  for (int y = 0; y < scene.height; ++y) for (int x = 0; x < scene.width; ++x) {
    if (scene.walls[scene.index(x, y)]) walls.points.emplace_back((x + 0.5f) * scene.cellSize, (y + 0.5f) * scene.cellSize);
  }
  exits.points.clear();
  for (const evac::Exit& exit : scene.exits) {
    if (exit.x <= 1 || exit.x >= scene.width - 2) {
      for (int y = exit.y - exit.halfWidth; y <= exit.y + exit.halfWidth; ++y) exits.points.emplace_back((exit.x + 0.5f) * scene.cellSize, (y + 0.5f) * scene.cellSize);
    } else {
      for (int x = exit.x - exit.halfWidth; x <= exit.x + exit.halfWidth; ++x) exits.points.emplace_back((x + 0.5f) * scene.cellSize, (exit.y + 0.5f) * scene.cellSize);
    }
  }
}

void uploadHazards(const evac::Scene& scene, PointBuffer& hazards) {
  hazards.points.clear();
  for (int y = 0; y < scene.height; ++y) for (int x = 0; x < scene.width; ++x) {
    if (scene.hazard[scene.index(x, y)] != 0) hazards.points.emplace_back((x + 0.5f) * scene.cellSize, (y + 0.5f) * scene.cellSize);
  }
}

void drawPoints(const PointBuffer& buffer, GLuint program, const glm::mat4& view, float size, const glm::vec4& colour) {
  glUseProgram(program);
  glUniformMatrix4fv(glGetUniformLocation(program, "view"), 1, GL_FALSE, glm::value_ptr(view));
  glUniform1f(glGetUniformLocation(program, "size"), size);
  glUniform4fv(glGetUniformLocation(program, "colour"), 1, glm::value_ptr(colour));
  glBindVertexArray(buffer.vao);
  glDrawArrays(GL_POINTS, 0, static_cast<GLsizei>(buffer.points.size()));
}

evac::SearchVariant parseVariant(const std::string& value) {
  if (value == "brute") return evac::SearchVariant::Brute;
  if (value == "sorted_grid" || value == "grid") return evac::SearchVariant::SortedGrid;
  if (value == "counting_grid" || value == "counting") return evac::SearchVariant::CountingGrid;
  throw std::invalid_argument("unknown renderer variant: " + value);
}

}  // namespace

int main(int argc, char** argv) {
  try {
    std::string sceneId = "room";
    std::string frameCsv;
    std::string backend = "cpu";
    std::string lod = "full";
    std::size_t agentCount = 400;
    std::size_t maxFrames = 0;
    evac::SearchVariant variant = evac::SearchVariant::SortedGrid;
    bool packed = false;
    for (int i = 1; i < argc; ++i) {
      const std::string arg = argv[i];
      auto next = [&]() -> std::string {
        if (i + 1 >= argc) throw std::invalid_argument("missing value for " + arg);
        return argv[++i];
      };
      if (arg == "--scene") sceneId = next();
      else if (arg == "--agents") agentCount = std::stoul(next());
      else if (arg == "--variant") variant = parseVariant(next());
      else if (arg == "--backend") backend = next();
      else if (arg == "--frame-csv") frameCsv = next();
      else if (arg == "--frames") maxFrames = std::stoul(next());
      else if (arg == "--lod") lod = next();
      else if (arg == "--packed") packed = true;
      else throw std::invalid_argument("unknown option: " + arg);
    }
    if (backend != "cpu" && backend != "cuda") throw std::invalid_argument("backend must be cpu or cuda");
    if (lod != "full" && lod != "half") throw std::invalid_argument("lod must be full or half");
#if !defined(EVAC_DESKTOP_HAS_CUDA)
    if (backend == "cuda") throw std::runtime_error("CUDA backend was not compiled; rebuild with EVAC_ENABLE_CUDA=ON and EVAC_ENABLE_OPENGL=ON");
#endif
    if (!glfwInit()) throw std::runtime_error("GLFW initialization failed");
    glfwWindowHint(GLFW_CONTEXT_VERSION_MAJOR, EVAC_GL_MAJOR);
    glfwWindowHint(GLFW_CONTEXT_VERSION_MINOR, EVAC_GL_MINOR);
    glfwWindowHint(GLFW_OPENGL_PROFILE, GLFW_OPENGL_CORE_PROFILE);
#if defined(__APPLE__)
    glfwWindowHint(GLFW_OPENGL_FORWARD_COMPAT, GLFW_TRUE);
#endif
    GLFWwindow* window = glfwCreateWindow(1280, 800, "Hazard-Aware Evacuation - CPU desktop fallback", nullptr, nullptr);
    if (!window) { glfwTerminate(); throw std::runtime_error("GLFW window creation failed"); }
    glfwMakeContextCurrent(window);
    if (gladLoadGL(reinterpret_cast<GLADloadfunc>(glfwGetProcAddress)) == 0) {
      glfwDestroyWindow(window); glfwTerminate(); throw std::runtime_error("GLAD initialization failed");
    }
    glfwSwapInterval(1);
    glEnable(GL_PROGRAM_POINT_SIZE); // gl_PointSize is ignored in core profiles without this

    evac::Simulation simulation(evac::makeScene(sceneId), {}, variant, 3103);
    simulation.spawn(agentCount, packed);
    bool fireEnabled = true;
#if defined(EVAC_DESKTOP_HAS_CUDA)
    std::unique_ptr<evac_cuda::DeviceSimulation> cudaSimulation;
    CudaAgentInterop cudaInterop;
    if (backend == "cuda") {
      cudaSimulation = std::make_unique<evac_cuda::DeviceSimulation>(evac::makeScene(sceneId), evac::Parameters{}, variant, 3103);
      cudaSimulation->initialize(simulation.agents());
    }
#endif
    std::ofstream frameOut;
    if (!frameCsv.empty()) {
      frameOut.open(frameCsv);
      if (!frameOut) throw std::runtime_error("cannot write renderer frame CSV: " + frameCsv);
      frameOut << "frame,wall_ms,simulation_step_ms,alive_agents,evacuated_agents,scene,variant,lod\n";
    }
    PointBuffer walls, exits, hazards, flow, trails;
    walls.create(); exits.create(); hazards.create(); flow.create(); trails.create();
    AgentBuffer agents; agents.create(); agents.reserveInstances(std::max<std::size_t>(10000, agentCount));
#if defined(EVAC_DESKTOP_HAS_CUDA)
    if (cudaSimulation) cudaInterop.initialize(agents.instanceVbo);
#endif
    auto resetSimulation = [&]() {
      simulation = evac::Simulation(evac::makeScene(sceneId), {}, variant, 3103);
      simulation.spawn(agentCount, packed);
      if (!fireEnabled) simulation.setFireEnabled(false);
#if defined(EVAC_DESKTOP_HAS_CUDA)
      if (cudaSimulation) {
        cudaSimulation = std::make_unique<evac_cuda::DeviceSimulation>(evac::makeScene(sceneId), evac::Parameters{}, variant, 3103);
        cudaSimulation->initialize(simulation.agents());
      }
#endif
      uploadStaticScene(simulation.scene(), walls, exits);
      uploadFlow(simulation.scene(), simulation.flow(), flow);
      walls.upload();
      exits.upload();
      flow.upload();
      trails.points.clear();
    };
    uploadStaticScene(simulation.scene(), walls, exits); walls.upload(); exits.upload();
    uploadFlow(simulation.scene(), simulation.flow(), flow); flow.upload();
    const GLuint pointProgram = makeProgram(kVertexShader);
    const GLuint agentProgram = makeProgram(kAgentVertexShader);
    bool paused = false;
    bool showFlow = false, showTrails = false, lowDetail = lod == "half";
    bool previousSpace = false, previousR = false, previousE = false, previousH = false;
    bool previousF = false, previousT = false, previousL = false, previousV = false;
    bool previous1 = false, previous2 = false, previous3 = false, previousPlus = false, previousMinus = false;
    glm::mat4 view = glm::mat4(1.0f);

    std::size_t frameNumber = 0;
    while (!glfwWindowShouldClose(window)) {
      const auto frameStart = std::chrono::steady_clock::now();
      glfwPollEvents();
      const bool space = glfwGetKey(window, GLFW_KEY_SPACE) == GLFW_PRESS;
      const bool reset = glfwGetKey(window, GLFW_KEY_R) == GLFW_PRESS;
      const bool editExit = glfwGetKey(window, GLFW_KEY_E) == GLFW_PRESS;
      const bool hazard = glfwGetKey(window, GLFW_KEY_H) == GLFW_PRESS;
      const bool flowToggle = glfwGetKey(window, GLFW_KEY_F) == GLFW_PRESS;
      const bool trailsToggle = glfwGetKey(window, GLFW_KEY_T) == GLFW_PRESS;
      const bool lodToggle = glfwGetKey(window, GLFW_KEY_L) == GLFW_PRESS;
      const bool variantToggle = glfwGetKey(window, GLFW_KEY_V) == GLFW_PRESS;
      const bool scene1 = glfwGetKey(window, GLFW_KEY_1) == GLFW_PRESS;
      const bool scene2 = glfwGetKey(window, GLFW_KEY_2) == GLFW_PRESS;
      const bool scene3 = glfwGetKey(window, GLFW_KEY_3) == GLFW_PRESS;
      const bool increaseAgents = glfwGetKey(window, GLFW_KEY_EQUAL) == GLFW_PRESS || glfwGetKey(window, GLFW_KEY_KP_ADD) == GLFW_PRESS;
      const bool decreaseAgents = glfwGetKey(window, GLFW_KEY_MINUS) == GLFW_PRESS || glfwGetKey(window, GLFW_KEY_KP_SUBTRACT) == GLFW_PRESS;
      if (space && !previousSpace) paused = !paused;
      if (reset && !previousR) resetSimulation();
      if (editExit && !previousE) {
        const bool open = !simulation.scene().exits[0].open;
        simulation.toggleExit(0, open);
#if defined(EVAC_DESKTOP_HAS_CUDA)
        if (cudaSimulation) cudaSimulation->toggleExit(0, open);
#endif
      }
      if (hazard && !previousH) {
        fireEnabled = !fireEnabled;
        simulation.setFireEnabled(fireEnabled);
#if defined(EVAC_DESKTOP_HAS_CUDA)
        if (cudaSimulation) cudaSimulation->setFireEnabled(fireEnabled);
#endif
      }
      if (flowToggle && !previousF) showFlow = !showFlow;
      if (trailsToggle && !previousT) showTrails = !showTrails;
      if (lodToggle && !previousL) lowDetail = !lowDetail;
      if (variantToggle && !previousV) {
        variant = variant == evac::SearchVariant::Brute ? evac::SearchVariant::SortedGrid :
                  variant == evac::SearchVariant::SortedGrid ? evac::SearchVariant::CountingGrid : evac::SearchVariant::Brute;
        simulation.setVariant(variant);
#if defined(EVAC_DESKTOP_HAS_CUDA)
        if (cudaSimulation) cudaSimulation->setVariant(variant);
#endif
      }
      if (scene1 && !previous1) { sceneId = "room"; resetSimulation(); }
      if (scene2 && !previous2) { sceneId = "block"; resetSimulation(); }
      if (scene3 && !previous3) { sceneId = "hall"; resetSimulation(); }
      if (increaseAgents && !previousPlus) { agentCount = std::min<std::size_t>(10000, agentCount + 100); resetSimulation(); }
      if (decreaseAgents && !previousMinus) { agentCount = agentCount > 100 ? agentCount - 100 : 100; resetSimulation(); }
      previousSpace = space; previousR = reset; previousE = editExit; previousH = hazard;
      previousF = flowToggle; previousT = trailsToggle; previousL = lodToggle; previousV = variantToggle;
      previous1 = scene1; previous2 = scene2; previous3 = scene3; previousPlus = increaseAgents; previousMinus = decreaseAgents;
      if (!paused) {
#if defined(EVAC_DESKTOP_HAS_CUDA)
        if (cudaSimulation) cudaSimulation->step(); else simulation.step();
#else
        simulation.step();
#endif
      }
#if defined(EVAC_DESKTOP_HAS_CUDA)
      if (cudaSimulation) {
        cudaInterop.update(*cudaSimulation);
        agents.positions.resize(lowDetail ? static_cast<std::size_t>((cudaSimulation->deviceAgentCount() + 1) / 2) :
                                             static_cast<std::size_t>(cudaSimulation->deviceAgentCount()));
      } else {
        agents.upload(simulation, lowDetail);
      }
#else
      agents.upload(simulation, lowDetail);
#endif
      std::vector<evac::Agent> gpuRenderAgents;
#if defined(EVAC_DESKTOP_HAS_CUDA)
      if (cudaSimulation && showTrails) gpuRenderAgents = cudaSimulation->downloadAgents();
#endif
      if (showTrails) {
        const auto& trailSource = gpuRenderAgents.empty() ? simulation.agents() : gpuRenderAgents;
        for (const evac::Agent& agent : trailSource) if (agent.alive) trails.points.emplace_back(agent.position.x, agent.position.y);
        if (trails.points.size() > 20000) trails.points.erase(trails.points.begin(), trails.points.begin() + static_cast<std::ptrdiff_t>(trails.points.size() - 20000));
        trails.upload();
      }
      evac::Scene displayScene = simulation.scene();
      std::vector<evac::Vec2> displayFlow = simulation.flow();
#if defined(EVAC_DESKTOP_HAS_CUDA)
      if (cudaSimulation) {
        displayScene.hazard = cudaSimulation->downloadHazard();
        displayFlow = cudaSimulation->downloadFlow();
      }
#endif
      uploadHazards(displayScene, hazards); hazards.upload();
      uploadFlow(displayScene, displayFlow, flow); flow.upload();
      const float worldWidth = displayScene.width * displayScene.cellSize;
      const float worldHeight = displayScene.height * displayScene.cellSize;
      view = glm::ortho(0.0f, worldWidth, 0.0f, worldHeight);
      std::size_t aliveAgents = 0, evacuatedAgents = 0;
      double simulationStepMs = 0.0;
#if defined(EVAC_DESKTOP_HAS_CUDA)
      if (cudaSimulation && !cudaSimulation->telemetry().empty()) {
        const auto& metrics = cudaSimulation->telemetry().back();
        aliveAgents = metrics.aliveAgents; evacuatedAgents = metrics.evacuatedAgents; simulationStepMs = metrics.stepMilliseconds;
      } else
#endif
      {
        const auto& metrics = simulation.metrics();
        aliveAgents = metrics.aliveAgents; evacuatedAgents = metrics.evacuatedAgents; simulationStepMs = metrics.stepMilliseconds;
      }
      glfwSetWindowTitle(window, ("Hazard-Aware Evacuation | agents=" + std::to_string(aliveAgents) +
                                  " evacuated=" + std::to_string(evacuatedAgents) +
                                  " step_ms=" + std::to_string(simulationStepMs) +
                                  " | " + sceneId + " / " + evac::variantName(variant) +
                                  " [1-3 scene, +/- agents, V variant, Space pause, R reset, E exit, H fire, F flow, T trails, L LOD]").c_str());
      glViewport(0, 0, 1280, 800);
      glClearColor(0.035f, 0.045f, 0.065f, 1.0f);
      glClear(GL_COLOR_BUFFER_BIT);
      drawPoints(walls, pointProgram, view, 3.0f, {0.32f, 0.36f, 0.45f, 1.0f});
      drawPoints(exits, pointProgram, view, 9.0f, {0.2f, 0.95f, 0.45f, 1.0f});
      drawPoints(hazards, pointProgram, view, 8.0f, {1.0f, 0.2f, 0.05f, 1.0f});
      if (showFlow) drawPoints(flow, pointProgram, view, 3.0f, {0.95f, 0.8f, 0.15f, 1.0f});
      if (showTrails) drawPoints(trails, pointProgram, view, 2.0f, {0.25f, 0.45f, 0.95f, 0.55f});
      glUseProgram(agentProgram);
      glUniformMatrix4fv(glGetUniformLocation(agentProgram, "view"), 1, GL_FALSE, glm::value_ptr(view));
      glUniform1f(glGetUniformLocation(agentProgram, "size"), 0.22f);
      glUniform4f(glGetUniformLocation(agentProgram, "colour"), 0.2f, 0.65f, 1.0f, 1.0f);
      glBindVertexArray(agents.vao);
      glDrawArraysInstanced(GL_TRIANGLES, 0, 6, static_cast<GLsizei>(agents.positions.size()));
      checkGl("desktop frame");
      glfwSwapBuffers(window);
      if (frameOut) {
        const double wallMs = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - frameStart).count();
        frameOut << frameNumber << ',' << wallMs << ',' << simulationStepMs << ','
                 << aliveAgents << ',' << evacuatedAgents << ',' << sceneId << ','
                 << evac::variantName(variant) << ',' << (lowDetail ? "half" : "full") << '\n';
      }
      ++frameNumber;
      if (maxFrames > 0 && frameNumber >= maxFrames) glfwSetWindowShouldClose(window, GLFW_TRUE);
    }

#if defined(EVAC_DESKTOP_HAS_CUDA)
    cudaInterop.destroy();
#endif
    agents.destroy(); trails.destroy(); flow.destroy(); hazards.destroy(); exits.destroy(); walls.destroy();
    glDeleteProgram(agentProgram); glDeleteProgram(pointProgram);
    glfwDestroyWindow(window); glfwTerminate();
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "evac_desktop_gl: FAIL " << error.what() << '\n';
    return 1;
  }
}
