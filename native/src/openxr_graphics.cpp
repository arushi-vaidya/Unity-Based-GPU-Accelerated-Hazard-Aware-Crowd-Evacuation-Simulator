// OpenXR graphics path for runtimes that expose the Khronos OpenGL binding.
// The target is intentionally separate from the headless lifecycle harness:
// a successful loader probe must never be mistaken for stereo rendering.
#if defined(_WIN32)
#define XR_USE_PLATFORM_WIN32
#define GLFW_EXPOSE_NATIVE_WIN32
#elif defined(__linux__)
#define XR_USE_PLATFORM_XLIB
#define GLFW_EXPOSE_NATIVE_X11
#else
#error "evac_openxr_gl requires an OpenXR OpenGL platform binding (Windows or X11 Linux)"
#endif

#if defined(_WIN32)
#include <windows.h>
#endif

#include "evac/simulation.hpp"

#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include <glad/gl.h>
#include <GLFW/glfw3.h>
#include <GLFW/glfw3native.h>
#include <glm/gtc/matrix_transform.hpp>
#include <glm/gtc/quaternion.hpp>
#include <glm/gtc/type_ptr.hpp>
#include <glm/mat4x4.hpp>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <iostream>
#include <iterator>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

void xrCheck(XrResult result, const char* operation) {
  if (result != XR_SUCCESS)
    throw std::runtime_error(std::string(operation) + " failed with OpenXR result " + std::to_string(result));
}

void glCheck(const char* operation) {
  const GLenum error = glGetError();
  if (error != GL_NO_ERROR)
    throw std::runtime_error(std::string(operation) + " failed with OpenGL error " + std::to_string(error));
}

bool hasExtension(const std::vector<XrExtensionProperties>& extensions, const char* name) {
  return std::any_of(extensions.begin(), extensions.end(), [&](const auto& item) {
    return std::strcmp(item.extensionName, name) == 0;
  });
}

GLuint makeProgram() {
  constexpr const char* vertexSource = R"GLSL(#version 450 core
layout(location = 0) in vec2 position;
uniform mat4 viewProjection;
uniform vec2 worldOffset;
uniform float worldScale;
void main() {
  vec3 world = vec3(position.x * worldScale + worldOffset.x, 0.0,
                    -position.y * worldScale + worldOffset.y);
  gl_Position = viewProjection * vec4(world, 1.0);
  gl_PointSize = 7.0;
}
)GLSL";
  constexpr const char* fragmentSource = R"GLSL(#version 450 core
uniform vec4 colour;
out vec4 outputColour;
void main() { outputColour = colour; }
)GLSL";
  auto compile = [](GLenum type, const char* source) {
    const GLuint shader = glCreateShader(type);
    glShaderSource(shader, 1, &source, nullptr);
    glCompileShader(shader);
    GLint ok = GL_FALSE;
    glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
    if (!ok) {
      GLint length = 0;
      glGetShaderiv(shader, GL_INFO_LOG_LENGTH, &length);
      std::string log(static_cast<std::size_t>(std::max(1, length)), '\0');
      glGetShaderInfoLog(shader, length, nullptr, log.data());
      glDeleteShader(shader);
      throw std::runtime_error("OpenXR crowd shader compilation failed: " + log);
    }
    return shader;
  };
  const GLuint vertex = compile(GL_VERTEX_SHADER, vertexSource);
  const GLuint fragment = compile(GL_FRAGMENT_SHADER, fragmentSource);
  const GLuint program = glCreateProgram();
  glAttachShader(program, vertex);
  glAttachShader(program, fragment);
  glLinkProgram(program);
  glDeleteShader(vertex);
  glDeleteShader(fragment);
  GLint ok = GL_FALSE;
  glGetProgramiv(program, GL_LINK_STATUS, &ok);
  if (!ok) {
    GLint length = 0;
    glGetProgramiv(program, GL_INFO_LOG_LENGTH, &length);
    std::string log(static_cast<std::size_t>(std::max(1, length)), '\0');
    glGetProgramInfoLog(program, length, nullptr, log.data());
    glDeleteProgram(program);
    throw std::runtime_error("OpenXR crowd shader link failed: " + log);
  }
  return program;
}

glm::mat4 projectionForFov(const XrFovf& fov, float nearPlane, float farPlane) {
  const float left = std::tan(fov.angleLeft) * nearPlane;
  const float right = std::tan(fov.angleRight) * nearPlane;
  const float bottom = std::tan(fov.angleDown) * nearPlane;
  const float top = std::tan(fov.angleUp) * nearPlane;
  return glm::frustum(left, right, bottom, top, nearPlane, farPlane);
}

glm::mat4 viewForPose(const XrPosef& pose) {
  const glm::quat orientation(pose.orientation.w, pose.orientation.x,
                              pose.orientation.y, pose.orientation.z);
  const glm::vec3 position(pose.position.x, pose.position.y, pose.position.z);
  return glm::inverse(glm::translate(glm::mat4(1.0f), position) * glm::mat4_cast(orientation));
}

class OpenXRGraphicsSession {
 public:
  explicit OpenXRGraphicsSession(GLFWwindow* window) : window_(window) {}
  ~OpenXRGraphicsSession() { destroy(); }

  OpenXRGraphicsSession(const OpenXRGraphicsSession&) = delete;
  OpenXRGraphicsSession& operator=(const OpenXRGraphicsSession&) = delete;

  void create() {
    enumerateExtensions();
    if (!hasExtension(extensions_, XR_KHR_OPENGL_ENABLE_EXTENSION_NAME))
      throw std::runtime_error("OpenXR runtime does not advertise XR_KHR_opengl_enable");

    const char* enabled[] = {XR_KHR_OPENGL_ENABLE_EXTENSION_NAME};
    XrInstanceCreateInfo instanceInfo{XR_TYPE_INSTANCE_CREATE_INFO};
    std::strncpy(instanceInfo.applicationInfo.applicationName, "HazardAwareEvacuationVR", XR_MAX_APPLICATION_NAME_SIZE - 1);
    std::strncpy(instanceInfo.applicationInfo.engineName, "evac_native", XR_MAX_ENGINE_NAME_SIZE - 1);
    instanceInfo.applicationInfo.apiVersion = XR_CURRENT_API_VERSION;
    instanceInfo.enabledExtensionCount = 1;
    instanceInfo.enabledExtensionNames = enabled;
    xrCheck(xrCreateInstance(&instanceInfo, &instance_), "create OpenXR instance");

    XrSystemGetInfo systemInfo{XR_TYPE_SYSTEM_GET_INFO};
    systemInfo.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    xrCheck(xrGetSystem(instance_, &systemInfo, &system_), "get OpenXR HMD system");

    PFN_xrVoidFunction rawFunction = nullptr;
    xrCheck(xrGetInstanceProcAddr(instance_, "xrGetOpenGLGraphicsRequirementsKHR", &rawFunction),
            "load OpenGL graphics requirements function");
    auto getRequirements = reinterpret_cast<PFN_xrGetOpenGLGraphicsRequirementsKHR>(rawFunction);
    XrGraphicsRequirementsOpenGLKHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_OPENGL_KHR};
    xrCheck(getRequirements(instance_, system_, &requirements), "get OpenGL graphics requirements");
    const XrVersion runtimeVersion = XR_MAKE_VERSION(4, 5, 0);
    if (runtimeVersion < requirements.minApiVersionSupported || runtimeVersion > requirements.maxApiVersionSupported)
      throw std::runtime_error("current OpenGL context is outside the OpenXR runtime graphics version range");

    XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
#if defined(_WIN32)
    XrGraphicsBindingOpenGLWin32KHR binding{XR_TYPE_GRAPHICS_BINDING_OPENGL_WIN32_KHR};
    binding.hDC = glfwGetWin32Window(window_) ? GetDC(glfwGetWin32Window(window_)) : nullptr;
    binding.hGLRC = glfwGetWGLContext(window_);
    if (!binding.hDC || !binding.hGLRC) throw std::runtime_error("GLFW did not expose a Win32 OpenGL context");
#else
    XrGraphicsBindingOpenGLXlibKHR binding{XR_TYPE_GRAPHICS_BINDING_OPENGL_XLIB_KHR};
    binding.xDisplay = glfwGetX11Display();
    binding.glxDrawable = glfwGetGLXWindow(window_);
    binding.glxContext = glfwGetGLXContext(window_);
    if (!binding.xDisplay || !binding.glxDrawable || !binding.glxContext)
      throw std::runtime_error("GLFW did not expose an X11/GLX OpenGL context");
#endif
    sessionInfo.next = &binding;
    xrCheck(xrCreateSession(instance_, &sessionInfo, &session_), "create OpenXR OpenGL session");
    createReferenceSpace();
    createActions();
    enumerateViewsAndSwapchains();
    createCrowdResources();
  }

  void run(std::size_t frameLimit) {
    bool running = false;
    bool previousSelect = false;
    bool previousTeleport = false;
    bool previousReset = false;
    bool previousPause = false;
    bool previousRelocate = false;
    std::size_t rendered = 0;
    std::size_t polls = 0;
    const std::size_t pollLimit = std::max<std::size_t>(1000, frameLimit * 1000);
    while (!glfwWindowShouldClose(window_) && rendered < frameLimit) {
      pollEvents(running);
      if (!running) {
        if (++polls >= pollLimit)
          throw std::runtime_error("OpenXR session did not reach READY before the graphics lifecycle timeout");
        continue;
      }
      polls = 0;

      XrFrameWaitInfo waitInfo{XR_TYPE_FRAME_WAIT_INFO};
      XrFrameState frameState{XR_TYPE_FRAME_STATE};
      xrCheck(xrWaitFrame(session_, &waitInfo, &frameState), "wait OpenXR frame");
      predictedDisplayTime_ = frameState.predictedDisplayTime;
      XrFrameBeginInfo beginInfo{XR_TYPE_FRAME_BEGIN_INFO};
      xrCheck(xrBeginFrame(session_, &beginInfo), "begin OpenXR frame");
      syncActions();
      const bool select = readBoolean(selectAction_);
      const bool teleport = readBoolean(teleportAction_);
      const bool reset = readBoolean(resetAction_);
      const bool pause = readBoolean(pauseAction_);
      const bool relocate = readBoolean(relocateAction_);
      if (select && !previousSelect) selectExit();
      if (teleport && !previousTeleport) teleportToAim();
      if (reset && !previousReset) resetSimulation();
      if (pause && !previousPause) paused_ = !paused_;
      if (relocate && !previousRelocate) relocateSelectedExit();
      previousSelect = select;
      previousTeleport = teleport;
      previousReset = reset;
      previousPause = pause;
      previousRelocate = relocate;
      if (!paused_) simulation_.step();

      std::array<XrView, 2> views{{XrView{XR_TYPE_VIEW}, XrView{XR_TYPE_VIEW}}};
      XrViewState viewState{XR_TYPE_VIEW_STATE};
      XrViewLocateInfo locateInfo{XR_TYPE_VIEW_LOCATE_INFO};
      locateInfo.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
      locateInfo.displayTime = frameState.predictedDisplayTime;
      locateInfo.space = viewSpace_;
      uint32_t viewCount = 0;
      xrCheck(xrLocateViews(session_, &locateInfo, &viewState, 2, &viewCount, views.data()), "locate stereo views");
      if (viewCount != views_.size()) throw std::runtime_error("OpenXR runtime did not return two stereo views");

      std::array<XrCompositionLayerProjectionView, 2> projectionViews{};
      for (std::size_t eye = 0; eye < views_.size(); ++eye) {
        renderEye(eye, views[eye], projectionViews[eye]);
      }
      XrCompositionLayerProjection layer{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
      layer.space = viewSpace_;
      layer.viewCount = static_cast<uint32_t>(projectionViews.size());
      layer.views = projectionViews.data();
      const XrCompositionLayerBaseHeader* layers[] = {
          reinterpret_cast<const XrCompositionLayerBaseHeader*>(&layer)};
      XrFrameEndInfo endInfo{XR_TYPE_FRAME_END_INFO};
      endInfo.displayTime = frameState.predictedDisplayTime;
      endInfo.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
      endInfo.layerCount = 1;
      endInfo.layers = layers;
      xrCheck(xrEndFrame(session_, &endInfo), "submit stereo OpenXR frame");
      ++rendered;
    }
    if (rendered < frameLimit) throw std::runtime_error("OpenXR session exited before requested frames were rendered");
  }

 private:
  void enumerateExtensions() {
    uint32_t count = 0;
    xrCheck(xrEnumerateInstanceExtensionProperties(nullptr, 0, &count, nullptr), "enumerate OpenXR extensions");
    extensions_.assign(count, {XR_TYPE_EXTENSION_PROPERTIES});
    xrCheck(xrEnumerateInstanceExtensionProperties(nullptr, count, &count, extensions_.data()), "read OpenXR extensions");
  }

  void createReferenceSpace() {
    XrReferenceSpaceCreateInfo info{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    info.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    info.poseInReferenceSpace.orientation.w = 1.0f;
    xrCheck(xrCreateReferenceSpace(session_, &info, &viewSpace_), "create local OpenXR reference space");
  }

  void createActions() {
    XrActionSetCreateInfo setInfo{XR_TYPE_ACTION_SET_CREATE_INFO};
    std::strncpy(setInfo.actionSetName, "evacuation", XR_MAX_ACTION_SET_NAME_SIZE - 1);
    std::strncpy(setInfo.localizedActionSetName, "Evacuation", XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE - 1);
    setInfo.priority = 0;
    xrCheck(xrCreateActionSet(instance_, &setInfo, &actionSet_), "create evacuation action set");
    XrPath left = XR_NULL_PATH, right = XR_NULL_PATH;
    xrCheck(xrStringToPath(instance_, "/user/hand/left", &left), "left hand path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right", &right), "right hand path");
    const XrPath hands[] = {left, right};
    handPaths_ = {left, right};
    auto createBoolean = [&](const char* name, const char* localized, XrAction* target) {
      XrActionCreateInfo info{XR_TYPE_ACTION_CREATE_INFO};
      std::strncpy(info.actionName, name, XR_MAX_ACTION_NAME_SIZE - 1);
      std::strncpy(info.localizedActionName, localized, XR_MAX_LOCALIZED_ACTION_NAME_SIZE - 1);
      info.actionType = XR_ACTION_TYPE_BOOLEAN_INPUT;
      info.countSubactionPaths = 2;
      info.subactionPaths = hands;
      xrCheck(xrCreateAction(actionSet_, &info, target), name);
    };
    createBoolean("select", "Select exit", &selectAction_);
    createBoolean("teleport", "Teleport", &teleportAction_);
    createBoolean("reset", "Reset", &resetAction_);
    createBoolean("pause", "Pause", &pauseAction_);
    createBoolean("relocate", "Relocate exit", &relocateAction_);
    XrActionCreateInfo poseInfo{XR_TYPE_ACTION_CREATE_INFO};
    std::strncpy(poseInfo.actionName, "aim_pose", XR_MAX_ACTION_NAME_SIZE - 1);
    std::strncpy(poseInfo.localizedActionName, "Aim Pose", XR_MAX_LOCALIZED_ACTION_NAME_SIZE - 1);
    poseInfo.actionType = XR_ACTION_TYPE_POSE_INPUT;
    poseInfo.countSubactionPaths = 2;
    poseInfo.subactionPaths = hands;
    xrCheck(xrCreateAction(actionSet_, &poseInfo, &aimAction_), "create aim action");

    XrPath simpleProfile = XR_NULL_PATH;
    XrPath leftSelect = XR_NULL_PATH, rightSelect = XR_NULL_PATH;
    XrPath leftMenu = XR_NULL_PATH, rightMenu = XR_NULL_PATH;
    XrPath leftAim = XR_NULL_PATH, rightAim = XR_NULL_PATH;
    xrCheck(xrStringToPath(instance_, "/interaction_profiles/khr/simple_controller", &simpleProfile), "simple-controller profile");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/select/click", &leftSelect), "left select path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/select/click", &rightSelect), "right select path");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/menu/click", &leftMenu), "left menu path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/menu/click", &rightMenu), "right menu path");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/grip/pose", &leftAim), "left aim path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/grip/pose", &rightAim), "right aim path");
    XrActionSuggestedBinding simpleBindings[] = {
        {selectAction_, leftSelect}, {selectAction_, rightSelect},
        {teleportAction_, leftMenu}, {pauseAction_, rightMenu},
        {aimAction_, leftAim}, {aimAction_, rightAim}};
    XrInteractionProfileSuggestedBinding suggested{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
    suggested.interactionProfile = simpleProfile;
    suggested.suggestedBindings = simpleBindings;
    suggested.countSuggestedBindings = static_cast<uint32_t>(std::size(simpleBindings));
    xrCheck(xrSuggestInteractionProfileBindings(instance_, &suggested), "suggest simple-controller bindings");

    // Touch-style controllers expose enough independent controls for reset and
    // exit relocation. This suggestion is optional so a runtime supporting only
    // the Khronos simple-controller profile can still use select/teleport/pause.
    XrPath touchProfile = XR_NULL_PATH;
    XrPath leftX = XR_NULL_PATH, rightA = XR_NULL_PATH, leftStick = XR_NULL_PATH;
    XrPath rightStick = XR_NULL_PATH, leftMenuTouch = XR_NULL_PATH, rightMenuTouch = XR_NULL_PATH;
    XrPath rightSqueeze = XR_NULL_PATH, leftGrip = XR_NULL_PATH, rightGrip = XR_NULL_PATH;
    xrCheck(xrStringToPath(instance_, "/interaction_profiles/oculus/touch_controller", &touchProfile), "touch-controller profile");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/x/click", &leftX), "left X path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/a/click", &rightA), "right A path");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/thumbstick/click", &leftStick), "left stick path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/thumbstick/click", &rightStick), "right stick path");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/menu/click", &leftMenuTouch), "left touch menu path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/menu/click", &rightMenuTouch), "right touch menu path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/squeeze/click", &rightSqueeze), "right squeeze path");
    xrCheck(xrStringToPath(instance_, "/user/hand/left/input/grip/pose", &leftGrip), "left touch grip path");
    xrCheck(xrStringToPath(instance_, "/user/hand/right/input/grip/pose", &rightGrip), "right touch grip path");
    XrActionSuggestedBinding touchBindings[] = {
        {selectAction_, leftX}, {selectAction_, rightA},
        {teleportAction_, leftStick}, {teleportAction_, rightStick},
        {resetAction_, leftMenuTouch}, {pauseAction_, rightMenuTouch},
        {relocateAction_, rightSqueeze}, {aimAction_, leftGrip}, {aimAction_, rightGrip}};
    suggested.interactionProfile = touchProfile;
    suggested.suggestedBindings = touchBindings;
    suggested.countSuggestedBindings = static_cast<uint32_t>(std::size(touchBindings));
    const XrResult touchResult = xrSuggestInteractionProfileBindings(instance_, &suggested);
    if (touchResult != XR_SUCCESS) std::cerr << "OpenXR touch-controller bindings unavailable: " << touchResult << '\n';
    activeActionSet_ = {actionSet_, XR_NULL_PATH};
    XrSessionActionSetsAttachInfo attach{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO};
    attach.countActionSets = 1;
    attach.actionSets = &actionSet_;
    xrCheck(xrAttachSessionActionSets(session_, &attach), "attach evacuation action set");
    for (XrPath hand : hands) {
      XrActionSpaceCreateInfo spaceInfo{XR_TYPE_ACTION_SPACE_CREATE_INFO};
      spaceInfo.action = aimAction_;
      spaceInfo.subactionPath = hand;
      spaceInfo.poseInActionSpace.orientation.w = 1.0f;
      XrSpace space = XR_NULL_HANDLE;
      xrCheck(xrCreateActionSpace(session_, &spaceInfo, &space), "create aim action space");
      aimSpaces_.push_back(space);
    }
  }

  void enumerateViewsAndSwapchains() {
    uint32_t count = 0;
    xrCheck(xrEnumerateViewConfigurationViews(instance_, system_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 0, &count, nullptr), "count stereo views");
    if (count != 2) throw std::runtime_error("OpenXR runtime does not expose exactly two primary stereo views");
    std::vector<XrViewConfigurationView> configuration(count, {XR_TYPE_VIEW_CONFIGURATION_VIEW});
    xrCheck(xrEnumerateViewConfigurationViews(instance_, system_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, count, &count, configuration.data()), "read stereo view configuration");
    std::vector<int64_t> formats;
    uint32_t formatCount = 0;
    xrCheck(xrEnumerateSwapchainFormats(session_, 0, &formatCount, nullptr), "count OpenXR swapchain formats");
    formats.resize(formatCount);
    xrCheck(xrEnumerateSwapchainFormats(session_, formatCount, &formatCount, formats.data()), "read OpenXR swapchain formats");
    const int64_t format = std::find(formats.begin(), formats.end(), static_cast<int64_t>(GL_SRGB8_ALPHA8)) != formats.end()
                               ? static_cast<int64_t>(GL_SRGB8_ALPHA8) : static_cast<int64_t>(GL_RGBA8);
    for (const auto& view : configuration) {
      XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
      info.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT;
      info.format = format;
      info.sampleCount = std::max(1u, view.recommendedSwapchainSampleCount);
      info.width = view.recommendedImageRectWidth;
      info.height = view.recommendedImageRectHeight;
      info.faceCount = 1;
      info.arraySize = 1;
      info.mipCount = 1;
      XrSwapchain swapchain = XR_NULL_HANDLE;
      xrCheck(xrCreateSwapchain(session_, &info, &swapchain), "create stereo swapchain");
      uint32_t imageCount = 0;
      xrCheck(xrEnumerateSwapchainImages(swapchain, 0, &imageCount, nullptr), "count swapchain images");
      std::vector<XrSwapchainImageOpenGLKHR> images(imageCount, {XR_TYPE_SWAPCHAIN_IMAGE_OPENGL_KHR});
      xrCheck(xrEnumerateSwapchainImages(swapchain, imageCount, &imageCount, reinterpret_cast<XrSwapchainImageBaseHeader*>(images.data())), "read swapchain images");
      Swapchain target;
      target.handle = swapchain;
      target.width = static_cast<int>(info.width);
      target.height = static_cast<int>(info.height);
      for (const auto& image : images) {
        GLuint framebuffer = 0;
        glGenFramebuffers(1, &framebuffer);
        glBindFramebuffer(GL_FRAMEBUFFER, framebuffer);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, image.image, 0);
        if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
          throw std::runtime_error("OpenXR swapchain image framebuffer is incomplete");
        target.images.push_back({image.image, framebuffer});
      }
      glBindFramebuffer(GL_FRAMEBUFFER, 0);
      swapchains_.push_back(std::move(target));
    }
    views_.resize(2);
  }

  void createCrowdResources() {
    simulation_ = std::make_unique<evac::Simulation>(evac::makeScene("block"), evac::Parameters{}, evac::SearchVariant::CountingGrid, 3103);
    simulation_->spawn(400, false);
    program_ = makeProgram();
    glGenVertexArrays(1, &vao_);
    glGenVertexArrays(1, &telemetryVao_);
    glGenBuffers(1, &positionBuffer_);
    glGenBuffers(1, &telemetryBuffer_);
    glBindVertexArray(vao_);
    glBindBuffer(GL_ARRAY_BUFFER, positionBuffer_);
    glBufferData(GL_ARRAY_BUFFER, 10000 * sizeof(glm::vec2), nullptr, GL_DYNAMIC_DRAW);
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, sizeof(glm::vec2), nullptr);
    glEnableVertexAttribArray(0);
    glBindVertexArray(telemetryVao_);
    glBindBuffer(GL_ARRAY_BUFFER, telemetryBuffer_);
    glBufferData(GL_ARRAY_BUFFER, 300 * sizeof(glm::vec2), nullptr, GL_DYNAMIC_DRAW);
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, sizeof(glm::vec2), nullptr);
    glEnableVertexAttribArray(0);
    glBindVertexArray(0);
  }

  void pollEvents(bool& running) {
    XrEventDataBuffer event{XR_TYPE_EVENT_DATA_BUFFER};
    while (xrPollEvent(instance_, &event) == XR_SUCCESS) {
      if (event.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
        const auto* changed = reinterpret_cast<const XrEventDataSessionStateChanged*>(&event);
        if (changed->state == XR_SESSION_STATE_READY && !running) {
          XrSessionBeginInfo begin{XR_TYPE_SESSION_BEGIN_INFO};
          begin.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
          xrCheck(xrBeginSession(session_, &begin), "begin stereo OpenXR session");
          running = true;
        } else if (changed->state == XR_SESSION_STATE_STOPPING && running) {
          xrCheck(xrEndSession(session_), "end stereo OpenXR session");
          running = false;
        } else if (changed->state == XR_SESSION_STATE_EXITING || changed->state == XR_SESSION_STATE_LOSS_PENDING) {
          glfwSetWindowShouldClose(window_, GLFW_TRUE);
        }
      }
      event = {XR_TYPE_EVENT_DATA_BUFFER};
    }
  }

  void syncActions() {
    XrActionsSyncInfo sync{XR_TYPE_ACTIONS_SYNC_INFO};
    sync.countActiveActionSets = 1;
    sync.activeActionSets = &activeActionSet_;
    xrCheck(xrSyncActions(session_, &sync), "sync OpenXR actions");
  }

  bool readBoolean(XrAction action) const {
    for (XrPath hand : handPaths_) {
      XrActionStateGetInfo info{XR_TYPE_ACTION_STATE_GET_INFO};
      info.action = action;
      info.subactionPath = hand;
      XrActionStateBoolean state{XR_TYPE_ACTION_STATE_BOOLEAN};
      xrCheck(xrGetActionStateBoolean(session_, &info, &state), "read OpenXR boolean action");
      if (state.isActive && state.currentState) return true;
    }
    return false;
  }

  bool locateAim(XrSpaceLocation& location) const {
    for (XrSpace space : aimSpaces_) {
      location = {XR_TYPE_SPACE_LOCATION};
      const XrResult result = xrLocateSpace(space, viewSpace_, predictedDisplayTime_, &location);
      if (result == XR_SUCCESS && (location.locationFlags & XR_SPACE_LOCATION_POSITION_VALID_BIT) != 0) return true;
    }
    return false;
  }

  glm::vec2 aimPoint() const {
    XrSpaceLocation location{XR_TYPE_SPACE_LOCATION};
    if (!locateAim(location)) return {};
    const glm::quat orientation(location.pose.orientation.w, location.pose.orientation.x,
                                location.pose.orientation.y, location.pose.orientation.z);
    const glm::vec3 origin(location.pose.position.x, location.pose.position.y, location.pose.position.z);
    const glm::vec3 forward = orientation * glm::vec3(0.0f, 0.0f, -1.0f);
    if (std::abs(forward.y) < 1.0e-5f) return {};
    const float distance = -origin.y / forward.y;
    if (distance < 0.0f) return {};
    const glm::vec3 hit = origin + distance * forward;
    return {hit.x / worldScale_ + worldOffset_.x, -hit.z / worldScale_ + worldOffset_.y};
  }

  void selectExit() {
    const glm::vec2 point = aimPoint();
    const auto& exits = simulation_->scene().exits;
    std::size_t best = exits.size();
    float distance = 0.75f;
    for (std::size_t i = 0; i < exits.size(); ++i) {
      const float dx = point.x - exits[i].x * simulation_->scene().cellSize;
      const float dy = point.y - exits[i].y * simulation_->scene().cellSize;
      const float candidate = std::hypot(dx, dy);
      if (candidate < distance) { distance = candidate; best = i; }
    }
    if (best < exits.size()) simulation_->toggleExit(best, !exits[best].open);
  }

  void relocateSelectedExit() {
    const glm::vec2 point = aimPoint();
    const auto& scene = simulation_->scene();
    const int cellX = std::clamp(static_cast<int>(point.x / scene.cellSize), 0, scene.width - 1);
    const int cellY = std::clamp(static_cast<int>(point.y / scene.cellSize), 0, scene.height - 1);
    int x = cellX, y = cellY;
    const int top = cellY;
    const int bottom = scene.height - 1 - cellY;
    const int left = cellX;
    const int right = scene.width - 1 - cellX;
    const int nearest = std::min({top, bottom, left, right});
    if (nearest == top) y = 0;
    else if (nearest == bottom) y = scene.height - 1;
    else if (nearest == left) x = 0;
    else x = scene.width - 1;
    try { simulation_->relocateExit(0, x, y); } catch (const std::exception&) { /* invalid ray hit: leave state unchanged */ }
  }

  void teleportToAim() {
    const glm::vec2 point = aimPoint();
    worldOffset_.x = -point.x * worldScale_;
    worldOffset_.y = point.y * worldScale_;
  }

  void resetSimulation() {
    simulation_->reset();
    simulation_->spawn(400, false);
    paused_ = false;
  }

  void renderEye(std::size_t eye, const XrView& view, XrCompositionLayerProjectionView& projection) {
    Swapchain& target = swapchains_[eye];
    uint32_t imageIndex = 0;
    XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    xrCheck(xrAcquireSwapchainImage(target.handle, &acquire, &imageIndex), "acquire OpenXR eye image");
    XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
    wait.timeout = XR_INFINITE_DURATION;
    xrCheck(xrWaitSwapchainImage(target.handle, &wait), "wait OpenXR eye image");
    const auto& image = target.images.at(imageIndex);
    glBindFramebuffer(GL_FRAMEBUFFER, image.framebuffer);
    glViewport(0, 0, target.width, target.height);
    glDisable(GL_DEPTH_TEST);
    glClearColor(0.02f, 0.025f, 0.04f, 1.0f);
    glClear(GL_COLOR_BUFFER_BIT);
    uploadPositions();
    const glm::mat4 viewProjection = projectionForFov(view.fov, 0.05f, 100.0f) * viewForPose(view.pose);
    glUseProgram(program_);
    glUniformMatrix4fv(glGetUniformLocation(program_, "viewProjection"), 1, GL_FALSE, glm::value_ptr(viewProjection));
    glUniform2fv(glGetUniformLocation(program_, "worldOffset"), 1, glm::value_ptr(worldOffset_));
    glUniform1f(glGetUniformLocation(program_, "worldScale"), worldScale_);
    glUniform4f(glGetUniformLocation(program_, "colour"), 0.15f, 0.72f, 1.0f, 1.0f);
    glBindVertexArray(vao_);
    glDrawArrays(GL_POINTS, 0, static_cast<GLsizei>(alivePositions_));
    glBindVertexArray(0);
    drawTelemetry(viewProjection);
    glCheck("render OpenXR eye");
    XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    xrCheck(xrReleaseSwapchainImage(target.handle, &release), "release OpenXR eye image");
    projection = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW};
    projection.pose = view.pose;
    projection.fov = view.fov;
    projection.subImage.swapchain = target.handle;
    projection.subImage.imageRect.offset = {0, 0};
    projection.subImage.imageRect.extent = {target.width, target.height};
  }

  void uploadPositions() {
    std::vector<glm::vec2> positions;
    positions.reserve(simulation_->agents().size());
    for (const auto& agent : simulation_->agents()) if (agent.alive) positions.emplace_back(agent.position.x, agent.position.y);
    alivePositions_ = positions.size();
    glBindBuffer(GL_ARRAY_BUFFER, positionBuffer_);
    glBufferSubData(GL_ARRAY_BUFFER, 0, static_cast<GLsizeiptr>(positions.size() * sizeof(glm::vec2)), positions.data());
  }

  void drawTelemetry(const glm::mat4& viewProjection) {
    const auto& metrics = simulation_->metrics();
    const float total = static_cast<float>(std::max<std::size_t>(1, metrics.totalAgents));
    const float values[] = {
        static_cast<float>(metrics.aliveAgents) / total,
        static_cast<float>(metrics.evacuatedAgents) / total,
        std::min(1.0f, static_cast<float>(metrics.hazardExposureSeconds) / 10.0f)};
    const glm::vec4 colours[] = {
        {0.15f, 0.85f, 0.35f, 1.0f}, {0.2f, 0.65f, 1.0f, 1.0f}, {1.0f, 0.2f, 0.05f, 1.0f}};
    std::vector<glm::vec2> bars;
    std::array<std::size_t, 3> counts{};
    for (int bar = 0; bar < 3; ++bar) {
      counts[static_cast<std::size_t>(bar)] = static_cast<std::size_t>(std::round(std::clamp(values[bar], 0.0f, 1.0f) * 100.0f));
      for (std::size_t i = 0; i < counts[static_cast<std::size_t>(bar)]; ++i)
        bars.emplace_back(2.0f + static_cast<float>(i) * 0.1f, simulation_->scene().height - 3.0f - static_cast<float>(bar));
    }
    glBindBuffer(GL_ARRAY_BUFFER, telemetryBuffer_);
    glBufferSubData(GL_ARRAY_BUFFER, 0, static_cast<GLsizeiptr>(bars.size() * sizeof(glm::vec2)), bars.data());
    glUseProgram(program_);
    glUniformMatrix4fv(glGetUniformLocation(program_, "viewProjection"), 1, GL_FALSE, glm::value_ptr(viewProjection));
    glUniform2fv(glGetUniformLocation(program_, "worldOffset"), 1, glm::value_ptr(worldOffset_));
    glUniform1f(glGetUniformLocation(program_, "worldScale"), worldScale_);
    glBindVertexArray(telemetryVao_);
    GLsizei offset = 0;
    for (int bar = 0; bar < 3; ++bar) {
      glUniform4fv(glGetUniformLocation(program_, "colour"), 1, glm::value_ptr(colours[bar]));
      glDrawArrays(GL_POINTS, offset, static_cast<GLsizei>(counts[static_cast<std::size_t>(bar)]));
      offset += static_cast<GLsizei>(counts[static_cast<std::size_t>(bar)]);
    }
    glBindVertexArray(0);
  }

  void destroy() {
    for (auto& swapchain : swapchains_) {
      for (const auto& image : swapchain.images) if (image.framebuffer) glDeleteFramebuffers(1, &image.framebuffer);
      if (swapchain.handle) xrDestroySwapchain(swapchain.handle);
    }
    swapchains_.clear();
    if (program_) glDeleteProgram(program_);
    if (positionBuffer_) glDeleteBuffers(1, &positionBuffer_);
    if (telemetryBuffer_) glDeleteBuffers(1, &telemetryBuffer_);
    if (vao_) glDeleteVertexArrays(1, &vao_);
    if (telemetryVao_) glDeleteVertexArrays(1, &telemetryVao_);
    for (XrSpace space : aimSpaces_) if (space) xrDestroySpace(space);
    if (viewSpace_) xrDestroySpace(viewSpace_);
    if (selectAction_) xrDestroyAction(selectAction_);
    if (teleportAction_) xrDestroyAction(teleportAction_);
    if (resetAction_) xrDestroyAction(resetAction_);
    if (pauseAction_) xrDestroyAction(pauseAction_);
    if (relocateAction_) xrDestroyAction(relocateAction_);
    if (aimAction_) xrDestroyAction(aimAction_);
    if (actionSet_) xrDestroyActionSet(actionSet_);
    if (session_) xrDestroySession(session_);
    if (instance_) xrDestroyInstance(instance_);
    session_ = XR_NULL_HANDLE;
    instance_ = XR_NULL_HANDLE;
  }

  struct Image { GLuint texture = 0; GLuint framebuffer = 0; };
  struct Swapchain { XrSwapchain handle = XR_NULL_HANDLE; int width = 0; int height = 0; std::vector<Image> images; };
  GLFWwindow* window_ = nullptr;
  std::vector<XrExtensionProperties> extensions_;
  XrInstance instance_ = XR_NULL_HANDLE;
  XrSystemId system_ = XR_NULL_SYSTEM_ID;
  XrSession session_ = XR_NULL_HANDLE;
  XrSpace viewSpace_ = XR_NULL_HANDLE;
  XrActionSet actionSet_ = XR_NULL_HANDLE;
  XrAction selectAction_ = XR_NULL_HANDLE;
  XrAction teleportAction_ = XR_NULL_HANDLE;
  XrAction resetAction_ = XR_NULL_HANDLE;
  XrAction pauseAction_ = XR_NULL_HANDLE;
  XrAction relocateAction_ = XR_NULL_HANDLE;
  XrAction aimAction_ = XR_NULL_HANDLE;
  XrActiveActionSet activeActionSet_{};
  std::vector<XrSpace> aimSpaces_;
  std::array<XrPath, 2> handPaths_{};
  std::vector<Swapchain> swapchains_;
  std::vector<XrView> views_;
  std::unique_ptr<evac::Simulation> simulation_;
  GLuint program_ = 0;
  GLuint vao_ = 0;
  GLuint positionBuffer_ = 0;
  GLuint telemetryBuffer_ = 0;
  GLuint telemetryVao_ = 0;
  std::size_t alivePositions_ = 0;
  XrTime predictedDisplayTime_ = 0;
  bool paused_ = false;
  float worldScale_ = 1.0f;
  glm::vec2 worldOffset_{-15.0f, 10.0f};
};

}  // namespace

int main(int argc, char** argv) {
  std::size_t frames = 300;
  for (int i = 1; i < argc; ++i) {
    if (std::string(argv[i]) == "--frames" && i + 1 < argc) frames = std::stoul(argv[++i]);
    else { std::cerr << "usage: evac_openxr_gl [--frames N]\n"; return 2; }
  }
  if (frames == 0) { std::cerr << "evac_openxr_gl: --frames must be positive\n"; return 2; }
  if (!glfwInit()) { std::cerr << "evac_openxr_gl: GLFW initialization failed\n"; return 1; }
  glfwWindowHint(GLFW_VISIBLE, GLFW_FALSE);
  glfwWindowHint(GLFW_CONTEXT_VERSION_MAJOR, 4);
  glfwWindowHint(GLFW_CONTEXT_VERSION_MINOR, 5);
  glfwWindowHint(GLFW_OPENGL_PROFILE, GLFW_OPENGL_CORE_PROFILE);
  GLFWwindow* window = glfwCreateWindow(1280, 800, "Hazard-Aware OpenXR", nullptr, nullptr);
  if (!window) { glfwTerminate(); std::cerr << "evac_openxr_gl: OpenGL context creation failed\n"; return 1; }
  glfwMakeContextCurrent(window);
  if (gladLoadGL(reinterpret_cast<GLADloadfunc>(glfwGetProcAddress)) == 0) {
    glfwDestroyWindow(window); glfwTerminate(); std::cerr << "evac_openxr_gl: GLAD initialization failed\n"; return 1;
  }
  try {
    OpenXRGraphicsSession session(window);
    session.create();
    session.run(frames);
    std::cout << "evac_openxr_gl: PASS frames=" << frames << " stereo=2 input=select,teleport,reset,pause,relocate\n";
  } catch (const std::exception& error) {
    std::cerr << "evac_openxr_gl: FAIL " << error.what() << '\n';
    glfwDestroyWindow(window);
    glfwTerminate();
    return 1;
  }
  glfwDestroyWindow(window);
  glfwTerminate();
  return 0;
}
