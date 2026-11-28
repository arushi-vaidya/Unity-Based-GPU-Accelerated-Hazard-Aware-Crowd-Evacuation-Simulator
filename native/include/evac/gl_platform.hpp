#pragma once
// OpenGL loader / version selection. Windows and Linux use GLAD with a 4.5 core context.
// macOS caps OpenGL at 4.1 core and ships its own headers, so GLAD is not needed there.
// The renderer only uses GL 3.3-level entry points, so both paths run the same code.
#if defined(__APPLE__)
#define GL_SILENCE_DEPRECATION 1
#include <OpenGL/gl3.h>
#define EVAC_GL_MAJOR 4
#define EVAC_GL_MINOR 1
#define EVAC_GLSL_HEADER "#version 410 core\n"
using GLADloadfunc = void* (*)(const char*);
inline int gladLoadGL(GLADloadfunc) { return 1; }
#else
#include <glad/gl.h>
#define EVAC_GL_MAJOR 4
#define EVAC_GL_MINOR 5
#define EVAC_GLSL_HEADER "#version 450 core\n"
#endif
