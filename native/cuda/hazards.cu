#include "common.cuh"

namespace evac_cuda {

__global__ void fireStep(const unsigned char* input, unsigned char* output, const unsigned char* walls, int width, int height, float probability, unsigned int seed) {
  const int x = blockIdx.x * blockDim.x + threadIdx.x, y = blockIdx.y * blockDim.y + threadIdx.y;
  if (x >= width || y >= height) return;
  const int id = y * width + x;
  if (walls[id]) { output[id] = input[id]; return; }
  if (input[id] == 1) { output[id] = 2; return; }
  int burning = 0;
  for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx) {
    const int nx = x + dx, ny = y + dy;
    if (nx >= 0 && ny >= 0 && nx < width && ny < height && input[ny * width + nx] == 1) ++burning;
  }
  unsigned int state = seed ^ static_cast<unsigned int>(id * 747796405u + 2891336453u);
  state = state * 1664525u + 1013904223u;
  const float random = static_cast<float>(state & 0x00ffffffu) / 16777216.0f;
  output[id] = burning > 0 && random < 1.0f - powf(1.0f - probability, static_cast<float>(burning)) ? 1 : 0;
}

}  // namespace evac_cuda
