cmake_minimum_required(VERSION 3.25)
project(LoumNative LANGUAGES C CXX)

# loum_native: Flecs (extern/flecs, pinned submodule, C), our layer (include/ is the only entry
# point: a C ABI over C++20 sources) and, later, the C++ kernels (src/kernels). See "The native
# library" in Docs/Architecture.md.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)   # no C++ modules (see "The native library")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(FLECS_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/flecs/distr)

# Our own sources, built apart from Flecs so they get the strict warnings and, in the coverage
# preset, the instrumentation. Flecs gets neither.
add_library(loum_sources OBJECT
  src/loum_native.cpp
  src/allocations.cpp
  src/ecs/world_registry.cpp
  src/ecs/iterations.cpp
  src/ecs/world_state.cpp
  src/ecs/loum_ecs.cpp)
target_include_directories(loum_sources PRIVATE include src)   # src: headers shared inside the library (status.hpp)
target_include_directories(loum_sources SYSTEM PRIVATE ${FLECS_DIR})   # no warnings from Flecs' header
target_compile_definitions(loum_sources PRIVATE LOUM_BUILDING)
# Flecs counts its allocations with atomic increments, so loum_ecs_allocations reads them safely
# while worlds of other threads allocate (decision 49). Both targets see flecs.h the same way.
target_compile_definitions(loum_sources PRIVATE FLECS_ACCURATE_COUNTERS)
if(MSVC)
  target_compile_options(loum_sources PRIVATE /W4 /WX /permissive-)
else()
  target_compile_options(loum_sources PRIVATE -Wall -Wextra -Wpedantic -Wconversion -Wsign-conversion
                                              -Wshadow -Wnon-virtual-dtor -Wold-style-cast -Werror)
endif()

# clang-tidy (.clang-tidy, rules in CppRules.md) checks our sources as they compile; a finding
# fails the build like a warning does. Only the pinned toolchain's clang-tidy is used, never one
# found on PATH, so everyone gets the same findings. Linux only: on Windows it would read
# llvm-mingw's libc++ and MinGW headers, which raise findings in the library's own code and parse
# errors the reference toolchain doesn't; the Linux build and CI job enforce it for everyone.
option(LOUM_CLANG_TIDY "Check our sources with the pinned clang-tidy while compiling" ON)
if(LOUM_CLANG_TIDY AND LOUM_LLVM_DIR AND WIN32)
  message(STATUS "clang-tidy runs on Linux only (see CMakeLists.txt): not on this build.")
elseif(LOUM_CLANG_TIDY AND LOUM_LLVM_DIR)
  find_program(LOUM_CLANG_TIDY_EXE clang-tidy PATHS ${LOUM_LLVM_DIR}/bin NO_DEFAULT_PATH)
  if(LOUM_CLANG_TIDY_EXE)
    set_target_properties(loum_sources PROPERTIES CXX_CLANG_TIDY "${LOUM_CLANG_TIDY_EXE}")
  else()
    message(WARNING "The pinned toolchain has no clang-tidy: our sources aren't checked here (CI checks them).")
  endif()
endif()

add_library(loum_native SHARED $<TARGET_OBJECTS:loum_sources> ${FLECS_DIR}/flecs.c)
target_include_directories(loum_native PRIVATE include ${FLECS_DIR})   # flecs.h defines flecs_STATIC itself
target_compile_definitions(loum_native PRIVATE FLECS_ACCURATE_COUNTERS)
set_target_properties(loum_native PROPERTIES PREFIX "")   # loum_native.dll with every compiler

# Determinism: no contraction into FMA, no fast math (see "Determinism"), for Flecs and for us.
foreach(target loum_sources loum_native)
  if(MSVC)
    target_compile_options(${target} PRIVATE /fp:precise /utf-8)
  else()
    target_compile_options(${target} PRIVATE -ffp-contract=off -fno-fast-math)
  endif()
endforeach()
if(WIN32)
  target_link_libraries(loum_native PRIVATE ws2_32 dbghelp)
endif()
if(MINGW)
  target_link_options(loum_native PRIVATE -static)   # no C++ runtime DLL to ship
elseif(UNIX AND NOT APPLE)
  target_link_options(loum_native PRIVATE -static-libstdc++ -static-libgcc)
  # Only loum_* is exported, and every other symbol binds inside the library: so our operator new
  # (src/allocations.cpp) serves our code and the static libstdc++, and nothing else in the
  # process, which keeps its own (a DLL gets this by itself: it exports only LOUM_API).
  target_link_options(loum_native PRIVATE -Wl,--version-script=${CMAKE_CURRENT_SOURCE_DIR}/src/exports.map)
  set_target_properties(loum_native PROPERTIES LINK_DEPENDS ${CMAKE_CURRENT_SOURCE_DIR}/src/exports.map)
endif()

# Coverage (the clang-coverage preset): Clang's source-based coverage on our sources only. Each
# process that loads the library writes a .profraw where LLVM_PROFILE_FILE says; the coverage
# tool (Loum/Tools/Coverage) merges them.
option(LOUM_COVERAGE "Instrument our sources for coverage (Clang only)" OFF)
if(LOUM_COVERAGE)
  if(NOT CMAKE_CXX_COMPILER_ID MATCHES "Clang")
    message(FATAL_ERROR "LOUM_COVERAGE needs Clang")
  endif()
  target_compile_options(loum_sources PRIVATE -fprofile-instr-generate -fcoverage-mapping)
  target_link_options(loum_native PRIVATE -fprofile-instr-generate)
endif()
