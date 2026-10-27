cmake_minimum_required(VERSION 3.25)
project(LoumNative LANGUAGES C CXX)

# loum_native: Flecs (extern/flecs, pinned submodule), our C layer (include/loum_ecs.h, the only
# entry point) and, later, the C++ kernels (src/kernels). See "The native library" in
# Docs/Architecture.md.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(FLECS_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/flecs/distr)

add_library(loum_native SHARED
  src/ecs/loum_ecs.c
  ${FLECS_DIR}/flecs.c)
target_include_directories(loum_native PRIVATE include ${FLECS_DIR})
target_compile_definitions(loum_native PRIVATE flecs_STATIC LOUM_BUILDING)
set_target_properties(loum_native PROPERTIES PREFIX "")   # loum_native.dll with every compiler

# Determinism: no contraction into FMA, no fast math (see "Determinism").
if(MSVC)
  target_compile_options(loum_native PRIVATE /fp:precise /utf-8)
else()
  target_compile_options(loum_native PRIVATE -ffp-contract=off -fno-fast-math)
endif()
if(WIN32)
  target_link_libraries(loum_native PRIVATE ws2_32 dbghelp)
endif()
if(MINGW)
  target_link_options(loum_native PRIVATE -static)
endif()
