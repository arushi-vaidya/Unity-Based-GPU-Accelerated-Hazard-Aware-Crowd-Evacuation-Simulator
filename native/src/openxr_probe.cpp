#define XR_USE_GRAPHICS_API_OPENGL
#include <openxr/openxr.h>

#include <cstring>
#include <iostream>
#include <string>
#include <vector>

namespace {

const char* resultName(XrResult result) {
  switch (result) {
    case XR_SUCCESS: return "XR_SUCCESS";
    case XR_ERROR_RUNTIME_UNAVAILABLE: return "XR_ERROR_RUNTIME_UNAVAILABLE";
    case XR_ERROR_FORM_FACTOR_UNAVAILABLE: return "XR_ERROR_FORM_FACTOR_UNAVAILABLE";
    case XR_ERROR_EXTENSION_NOT_PRESENT: return "XR_ERROR_EXTENSION_NOT_PRESENT";
    default: return "XR_RESULT_OTHER";
  }
}

bool hasExtension(const std::vector<XrExtensionProperties>& extensions, const char* name) {
  for (const auto& extension : extensions) if (std::strcmp(extension.extensionName, name) == 0) return true;
  return false;
}

}  // namespace

int main() {
  XrInstance instance = XR_NULL_HANDLE;
  XrInstanceCreateInfo createInfo{XR_TYPE_INSTANCE_CREATE_INFO};
  std::strncpy(createInfo.applicationInfo.applicationName, "HazardAwareEvacuation", XR_MAX_APPLICATION_NAME_SIZE - 1);
  std::strncpy(createInfo.applicationInfo.engineName, "evac_native", XR_MAX_ENGINE_NAME_SIZE - 1);
  createInfo.applicationInfo.apiVersion = XR_CURRENT_API_VERSION;
  XrResult result = xrCreateInstance(&createInfo, &instance);
  if (result != XR_SUCCESS) {
    std::cerr << "openxr_probe: SKIPPED create_instance=" << resultName(result) << '\n';
    return result == XR_ERROR_RUNTIME_UNAVAILABLE ? 2 : 1;
  }

  uint32_t extensionCount = 0;
  result = xrEnumerateInstanceExtensionProperties(nullptr, 0, &extensionCount, nullptr);
  if (result != XR_SUCCESS) {
    std::cerr << "openxr_probe: FAIL enumerate_extensions=" << resultName(result) << '\n';
    xrDestroyInstance(instance);
    return 1;
  }
  std::vector<XrExtensionProperties> extensions(extensionCount, {XR_TYPE_EXTENSION_PROPERTIES});
  result = xrEnumerateInstanceExtensionProperties(nullptr, extensionCount, &extensionCount, extensions.data());
  if (result != XR_SUCCESS) {
    std::cerr << "openxr_probe: FAIL enumerate_extensions=" << resultName(result) << '\n';
    xrDestroyInstance(instance);
    return 1;
  }
  const bool hasOpenGL = hasExtension(extensions, XR_KHR_OPENGL_ENABLE_EXTENSION_NAME);
  XrSystemGetInfo systemInfo{XR_TYPE_SYSTEM_GET_INFO};
  systemInfo.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
  XrSystemId system = XR_NULL_SYSTEM_ID;
  result = xrGetSystem(instance, &systemInfo, &system);
  if (result != XR_SUCCESS) {
    std::cout << "openxr_probe: INSTANCE_OK opengl_extension=" << (hasOpenGL ? "true" : "false")
              << " system=" << resultName(result) << '\n';
    xrDestroyInstance(instance);
    return result == XR_ERROR_FORM_FACTOR_UNAVAILABLE ? 2 : 1;
  }
  XrSystemProperties properties{XR_TYPE_SYSTEM_PROPERTIES};
  result = xrGetSystemProperties(instance, system, &properties);
  std::cout << "openxr_probe: INSTANCE_OK opengl_extension=" << (hasOpenGL ? "true" : "false")
            << " system=" << resultName(result);
  if (result == XR_SUCCESS) std::cout << " system_name=\"" << properties.systemName << "\" vendor=" << properties.vendorId;
  std::cout << '\n';
  xrDestroyInstance(instance);
  return result == XR_SUCCESS && hasOpenGL ? 0 : 2;
}
