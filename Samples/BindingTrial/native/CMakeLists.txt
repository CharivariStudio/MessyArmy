cmake_minimum_required(VERSION 3.25)
project(MessyNative LANGUAGES C CXX)

# One native library: Flecs 4.1.6, our C layer (messy_ecs.h) and the C++ kernels.
# Trial only: Flecs comes from FetchContent; the engine will use a submodule.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

include(FetchContent)
FetchContent_Declare(flecs GIT_REPOSITORY https://github.com/SanderMertens/flecs.git GIT_TAG v4.1.6 GIT_SHALLOW TRUE)
FetchContent_GetProperties(flecs)
if(NOT flecs_POPULATED)
  FetchContent_Populate(flecs)
endif()

add_library(messy_native SHARED
  src/messy_ecs.c
  src/kernels.cpp
  ${flecs_SOURCE_DIR}/distr/flecs.c)
target_include_directories(messy_native PRIVATE include ${flecs_SOURCE_DIR}/distr)
target_compile_definitions(messy_native PRIVATE flecs_STATIC)
set_target_properties(messy_native PROPERTIES PREFIX "")   # messy_native.dll with every compiler

if(MSVC)
  target_compile_options(messy_native PRIVATE /fp:precise /utf-8)
else()
  target_compile_options(messy_native PRIVATE -ffp-contract=off -fno-fast-math)
endif()
if(WIN32)
  target_link_libraries(messy_native PRIVATE ws2_32 dbghelp)
endif()
if(MINGW)
  target_link_options(messy_native PRIVATE -static)
endif()
