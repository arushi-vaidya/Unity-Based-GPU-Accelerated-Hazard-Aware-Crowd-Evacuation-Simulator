#include <openxr/openxr.h>

#if defined(XR_MND_headless)
#define EVAC_HAS_XR_HEADLESS 1
#endif

#include <algorithm>
#include <cstddef>
#include <cstring>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

void check(XrResult result, const char* operation) {
  if (result != XR_SUCCESS) throw std::runtime_error(std::string(operation) + " failed with OpenXR result " + std::to_string(result));
}

bool hasExtension(const std::vector<XrExtensionProperties>& extensions, const char* name) {
  return std::any_of(extensions.begin(), extensions.end(), [&](const auto& extension) {
    return std::strcmp(extension.extensionName, name) == 0;
  });
}

class OpenXRSession {
 public:
  ~OpenXRSession() { destroy(); }

  bool create() {
    uint32_t extensionCount = 0;
    check(xrEnumerateInstanceExtensionProperties(nullptr, 0, &extensionCount, nullptr), "enumerate extensions");
    std::vector<XrExtensionProperties> extensions(extensionCount, {XR_TYPE_EXTENSION_PROPERTIES});
    check(xrEnumerateInstanceExtensionProperties(nullptr, extensionCount, &extensionCount, extensions.data()), "enumerate extension details");
    headlessAvailable_ =
#if defined(EVAC_HAS_XR_HEADLESS)
        hasExtension(extensions, XR_MND_HEADLESS_EXTENSION_NAME);
#else
        false;
#endif

    std::vector<const char*> enabled;
#if defined(EVAC_HAS_XR_HEADLESS)
    if (headlessAvailable_) enabled.push_back(XR_MND_HEADLESS_EXTENSION_NAME);
#endif
    XrInstanceCreateInfo instanceInfo{XR_TYPE_INSTANCE_CREATE_INFO};
    std::strncpy(instanceInfo.applicationInfo.applicationName, "HazardAwareEvacuationLifecycle", XR_MAX_APPLICATION_NAME_SIZE - 1);
    std::strncpy(instanceInfo.applicationInfo.engineName, "evac_native", XR_MAX_ENGINE_NAME_SIZE - 1);
    instanceInfo.applicationInfo.apiVersion = XR_CURRENT_API_VERSION;
    instanceInfo.enabledExtensionCount = static_cast<uint32_t>(enabled.size());
    instanceInfo.enabledExtensionNames = enabled.data();
    check(xrCreateInstance(&instanceInfo, &instance_), "create instance");

    XrSystemGetInfo systemInfo{XR_TYPE_SYSTEM_GET_INFO};
    systemInfo.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    check(xrGetSystem(instance_, &systemInfo, &system_), "get HMD system");
#if !defined(EVAC_HAS_XR_HEADLESS)
    return false;
#else
    if (!headlessAvailable_) return false;
    XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
    XrGraphicsBindingHeadlessMND binding{XR_TYPE_GRAPHICS_BINDING_HEADLESS_MND};
    sessionInfo.next = &binding;
    check(xrCreateSession(instance_, &sessionInfo, &session_), "create headless session");
    createReferenceSpace();
    createActions();
    return true;
#endif
  }

  void run(std::size_t frameLimit) {
    if (session_ == XR_NULL_HANDLE) throw std::runtime_error("OpenXR session is unavailable; a headless or graphics binding is required");
    bool running = false;
    std::size_t frames = 0;
    std::size_t polls = 0;
    const std::size_t pollLimit = std::max<std::size_t>(1000, frameLimit * 1000);
    while (frames < frameLimit && polls++ < pollLimit) {
      XrEventDataBuffer event{XR_TYPE_EVENT_DATA_BUFFER};
      while (xrPollEvent(instance_, &event) == XR_SUCCESS) {
        if (event.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
          const auto* changed = reinterpret_cast<const XrEventDataSessionStateChanged*>(&event);
          if (changed->state == XR_SESSION_STATE_READY && !running) {
            XrSessionBeginInfo beginInfo{XR_TYPE_SESSION_BEGIN_INFO};
            beginInfo.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
            check(xrBeginSession(session_, &beginInfo), "begin session");
            running = true;
          } else if (changed->state == XR_SESSION_STATE_STOPPING && running) {
            check(xrEndSession(session_), "end session");
            running = false;
          } else if (changed->state == XR_SESSION_STATE_EXITING || changed->state == XR_SESSION_STATE_LOSS_PENDING) {
            return;
          }
        }
        event = {XR_TYPE_EVENT_DATA_BUFFER};
      }
      if (!running) continue;
      XrFrameWaitInfo waitInfo{XR_TYPE_FRAME_WAIT_INFO};
      XrFrameState frameState{XR_TYPE_FRAME_STATE};
      check(xrWaitFrame(session_, &waitInfo, &frameState), "wait frame");
      XrFrameBeginInfo beginInfo{XR_TYPE_FRAME_BEGIN_INFO};
      check(xrBeginFrame(session_, &beginInfo), "begin frame");
      XrActionsSyncInfo syncInfo{XR_TYPE_ACTIONS_SYNC_INFO};
      syncInfo.countActiveActionSets = 1;
      syncInfo.activeActionSets = &activeActionSet_;
      check(xrSyncActions(session_, &syncInfo), "sync actions");
      XrActionStateGetInfo stateInfo{XR_TYPE_ACTION_STATE_GET_INFO};
      stateInfo.action = selectAction_;
      XrActionStateBoolean selectState{XR_TYPE_ACTION_STATE_BOOLEAN};
      check(xrGetActionStateBoolean(session_, &stateInfo, &selectState), "read select action");
      for (XrSpace handSpace : handSpaces_) {
        if (handSpace == XR_NULL_HANDLE) continue;
        XrSpaceLocation location{XR_TYPE_SPACE_LOCATION};
        check(xrLocateSpace(handSpace, viewSpace_, frameState.predictedDisplayTime, &location), "locate controller space");
      }
      XrFrameEndInfo endInfo{XR_TYPE_FRAME_END_INFO};
      endInfo.displayTime = frameState.predictedDisplayTime;
      endInfo.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
      check(xrEndFrame(session_, &endInfo), "end frame");
      ++frames;
    }
    if (frames < frameLimit) throw std::runtime_error("OpenXR session did not reach a running state before the lifecycle timeout");
  }

  bool headlessAvailable() const { return headlessAvailable_; }

 private:
  void createReferenceSpace() {
    XrReferenceSpaceCreateInfo info{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    info.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    info.poseInReferenceSpace.orientation.w = 1.0f;
    check(xrCreateReferenceSpace(session_, &info, &viewSpace_), "create reference space");
  }

  void createActions() {
    XrActionSetCreateInfo setInfo{XR_TYPE_ACTION_SET_CREATE_INFO};
    std::strncpy(setInfo.actionSetName, "evacuation", XR_MAX_ACTION_SET_NAME_SIZE - 1);
    std::strncpy(setInfo.localizedActionSetName, "Evacuation", XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE - 1);
    setInfo.priority = 0;
    check(xrCreateActionSet(instance_, &setInfo, &actionSet_), "create action set");
    XrPath left = XR_NULL_PATH, right = XR_NULL_PATH;
    check(xrStringToPath(instance_, "/user/hand/left", &left), "left hand path");
    check(xrStringToPath(instance_, "/user/hand/right", &right), "right hand path");
    const XrPath hands[] = {left, right};
    XrActionCreateInfo selectInfo{XR_TYPE_ACTION_CREATE_INFO};
    std::strncpy(selectInfo.actionName, "select", XR_MAX_ACTION_NAME_SIZE - 1);
    std::strncpy(selectInfo.localizedActionName, "Select", XR_MAX_LOCALIZED_ACTION_NAME_SIZE - 1);
    selectInfo.actionType = XR_ACTION_TYPE_BOOLEAN_INPUT;
    selectInfo.countSubactionPaths = 2;
    selectInfo.subactionPaths = hands;
    check(xrCreateAction(actionSet_, &selectInfo, &selectAction_), "create select action");
    XrActionCreateInfo poseInfo{XR_TYPE_ACTION_CREATE_INFO};
    std::strncpy(poseInfo.actionName, "aim_pose", XR_MAX_ACTION_NAME_SIZE - 1);
    std::strncpy(poseInfo.localizedActionName, "Aim Pose", XR_MAX_LOCALIZED_ACTION_NAME_SIZE - 1);
    poseInfo.actionType = XR_ACTION_TYPE_POSE_INPUT;
    poseInfo.countSubactionPaths = 2;
    poseInfo.subactionPaths = hands;
    check(xrCreateAction(actionSet_, &poseInfo, &poseAction_), "create pose action");
    activeActionSet_ = {actionSet_, XR_NULL_PATH};
    XrSessionActionSetsAttachInfo attachInfo{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO};
    attachInfo.countActionSets = 1;
    attachInfo.actionSets = &actionSet_;
    check(xrAttachSessionActionSets(session_, &attachInfo), "attach action sets");
    for (XrPath hand : hands) {
      XrActionSpaceCreateInfo spaceInfo{XR_TYPE_ACTION_SPACE_CREATE_INFO};
      spaceInfo.action = poseAction_;
      spaceInfo.subactionPath = hand;
      spaceInfo.poseInActionSpace.orientation.w = 1.0f;
      XrSpace space = XR_NULL_HANDLE;
      check(xrCreateActionSpace(session_, &spaceInfo, &space), "create controller action space");
      handSpaces_.push_back(space);
    }
  }

  void destroy() {
    for (XrSpace space : handSpaces_) if (space) xrDestroySpace(space);
    handSpaces_.clear();
    if (viewSpace_) xrDestroySpace(viewSpace_);
    if (selectAction_) xrDestroyAction(selectAction_);
    if (poseAction_) xrDestroyAction(poseAction_);
    if (actionSet_) xrDestroyActionSet(actionSet_);
    if (session_) xrDestroySession(session_);
    if (instance_) xrDestroyInstance(instance_);
    viewSpace_ = XR_NULL_HANDLE; selectAction_ = XR_NULL_HANDLE; poseAction_ = XR_NULL_HANDLE;
    actionSet_ = XR_NULL_HANDLE; session_ = XR_NULL_HANDLE; instance_ = XR_NULL_HANDLE;
  }

  XrInstance instance_ = XR_NULL_HANDLE;
  XrSystemId system_ = XR_NULL_SYSTEM_ID;
  XrSession session_ = XR_NULL_HANDLE;
  XrSpace viewSpace_ = XR_NULL_HANDLE;
  XrActionSet actionSet_ = XR_NULL_HANDLE;
  XrAction selectAction_ = XR_NULL_HANDLE;
  XrAction poseAction_ = XR_NULL_HANDLE;
  XrActiveActionSet activeActionSet_{};
  std::vector<XrSpace> handSpaces_;
  bool headlessAvailable_ = false;
};

}  // namespace

int main(int argc, char** argv) {
  std::size_t frames = 120;
  for (int i = 1; i < argc; ++i) {
    if (std::string(argv[i]) == "--frames" && i + 1 < argc) frames = std::stoul(argv[++i]);
    else { std::cerr << "usage: evac_openxr_lifecycle [--frames N]\n"; return 2; }
  }
  try {
    OpenXRSession session;
    if (!session.create()) {
      std::cout << "openxr_lifecycle: SKIPPED headless-session-binding-unavailable\n";
      return 2;
    }
    session.run(frames);
    std::cout << "openxr_lifecycle: PASS frames=" << frames << " input_actions=select,aim_pose\n";
    return 0;
  } catch (const std::exception& error) {
    std::cerr << "openxr_lifecycle: FAIL " << error.what() << '\n';
    return 1;
  }
}
