#pragma once

#include "common.cuh"

#include <cstddef>
#include <cuda_gl_interop.h>

namespace evac_cuda {

cudaError_t registerOpenGlBuffer(cudaGraphicsResource** resource, unsigned int glBuffer);
cudaError_t mapOpenGlBuffer(cudaGraphicsResource* resource, cudaStream_t stream, void** devicePointer, std::size_t* bytes);
cudaError_t unmapOpenGlBuffer(cudaGraphicsResource* resource, cudaStream_t stream);
cudaError_t unregisterOpenGlBuffer(cudaGraphicsResource* resource);
cudaError_t selectCurrentOpenGlDevice(int* deviceOrdinal);
cudaError_t updateOpenGlAgentBuffer(cudaGraphicsResource* resource, cudaStream_t stream,
                                    const DeviceAgent* agents, int count);

}  // namespace evac_cuda
