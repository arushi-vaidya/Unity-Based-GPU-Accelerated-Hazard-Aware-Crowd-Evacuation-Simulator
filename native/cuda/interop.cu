#include "interop.cuh"

namespace evac_cuda {

namespace {

__global__ void writeAgentPositions(const DeviceAgent* agents, float2* positions, int count) {
  const int i = blockIdx.x * blockDim.x + threadIdx.x;
  if (i >= count) return;
  positions[i] = agents[i].alive ? agents[i].position : make_float2(-100000.0f, -100000.0f);
}

}  // namespace

cudaError_t registerOpenGlBuffer(cudaGraphicsResource** resource, unsigned int glBuffer) {
  return cudaGraphicsGLRegisterBuffer(resource, glBuffer, cudaGraphicsRegisterFlagsWriteDiscard);
}

cudaError_t mapOpenGlBuffer(cudaGraphicsResource* resource, cudaStream_t stream, void** devicePointer, std::size_t* bytes) {
  if (resource == nullptr || devicePointer == nullptr || bytes == nullptr) return cudaErrorInvalidValue;
  cudaError_t status = cudaGraphicsMapResources(1, &resource, stream);
  if (status != cudaSuccess) return status;
  status = cudaGraphicsResourceGetMappedPointer(devicePointer, bytes, resource);
  if (status != cudaSuccess) {
    const cudaError_t unmapStatus = cudaGraphicsUnmapResources(1, &resource, stream);
    return unmapStatus != cudaSuccess ? unmapStatus : status;
  }
  return cudaSuccess;
}

cudaError_t unmapOpenGlBuffer(cudaGraphicsResource* resource, cudaStream_t stream) {
  return cudaGraphicsUnmapResources(1, &resource, stream);
}

cudaError_t unregisterOpenGlBuffer(cudaGraphicsResource* resource) {
  if (resource == nullptr) return cudaErrorInvalidValue;
  return cudaGraphicsUnregisterResource(resource);
}

cudaError_t selectCurrentOpenGlDevice(int* deviceOrdinal) {
  if (deviceOrdinal == nullptr) return cudaErrorInvalidValue;
  unsigned int count = 0;
  int devices[8] = {};
  cudaError_t status = cudaGLGetDevices(&count, devices, 8, cudaGLDeviceListCurrentFrame);
  if (status != cudaSuccess) return status;
  if (count == 0) return cudaErrorNoDevice;
  *deviceOrdinal = devices[0];
  return cudaSetDevice(*deviceOrdinal);
}

cudaError_t updateOpenGlAgentBuffer(cudaGraphicsResource* resource, cudaStream_t stream,
                                    const DeviceAgent* agents, int count) {
  if (resource == nullptr || agents == nullptr || count < 0) return cudaErrorInvalidValue;
  cudaError_t status = cudaGraphicsMapResources(1, &resource, stream);
  if (status != cudaSuccess) return status;
  void* mapped = nullptr;
  std::size_t bytes = 0;
  status = cudaGraphicsResourceGetMappedPointer(&mapped, &bytes, resource);
  if (status == cudaSuccess && bytes < static_cast<std::size_t>(count) * sizeof(float2)) status = cudaErrorInvalidValue;
  if (status == cudaSuccess && count > 0) {
    const int blocks = (count + 255) / 256;
    writeAgentPositions<<<blocks, 256, 0, stream>>>(agents, static_cast<float2*>(mapped), count);
    status = cudaGetLastError();
  }
  if (status == cudaSuccess) status = cudaStreamSynchronize(stream);
  const cudaError_t unmapStatus = cudaGraphicsUnmapResources(1, &resource, stream);
  return status != cudaSuccess ? status : unmapStatus;
}

}  // namespace evac_cuda
