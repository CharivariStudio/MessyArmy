cmake_minimum_required(VERSION 3.25)
project(LoumNative LANGUAGES C CXX)

# loum_native: Flecs (extern/flecs, pinned submodule), our C layer (include/, the only
# entry point) and, later, the C++ kernels (src/kernels). See "The native library" in
# Docs/Architecture.md.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)   # no C++ modules (see "The native library")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(FLECS_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/flecs/distr)

# Our own sources: the C layer and the kernels. Coverage measures these, never Flecs.
set(LOUM_SOURCES
  src/loum_native.c
  src/ecs/loum_ecs.c)

add_library(loum_native SHARED ${LOUM_SOURCES} ${FLECS_DIR}/flecs.c)
target_include_directories(loum_native PRIVATE include ${FLECS_DIR})
target_compile_definitions(loum_native PRIVATE LOUM_BUILDING)   # flecs.h defines flecs_STATIC itself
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

# Coverage (the clang-coverage preset): Clang's source-based coverage on our sources only. Each
# process that loads the library writes a .profraw where LLVM_PROFILE_FILE says; the coverage
# tool (Loum/Tools/Coverage) merges them.
option(LOUM_COVERAGE "Instrument our sources for coverage (Clang only)" OFF)
if(LOUM_COVERAGE)
  if(NOT CMAKE_C_COMPILER_ID MATCHES "Clang")
    message(FATAL_ERROR "LOUM_COVERAGE needs Clang")
  endif()
  set_source_files_properties(${LOUM_SOURCES} PROPERTIES
    COMPILE_OPTIONS "-fprofile-instr-generate;-fcoverage-mapping")
  target_link_options(loum_native PRIVATE -fprofile-instr-generate)
endif()
