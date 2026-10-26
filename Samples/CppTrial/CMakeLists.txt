cmake_minimum_required(VERSION 3.25)
project(CppTrial LANGUAGES C CXX)

# Flecs vs EnTT trial: the same checks as Samples/FlecsTrial, in C++20, on both libraries.
# Trial only: dependencies come from FetchContent; the engine will use git submodules.

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

include(FetchContent)
FetchContent_Declare(flecs GIT_REPOSITORY https://github.com/SanderMertens/flecs.git GIT_TAG v4.1.6 GIT_SHALLOW TRUE)
FetchContent_Declare(entt GIT_REPOSITORY https://github.com/skypjack/entt.git GIT_TAG v4.0.0 GIT_SHALLOW TRUE)
set(FLECS_SHARED OFF CACHE BOOL "" FORCE)
set(FLECS_STATIC ON CACHE BOOL "" FORCE)
set(FLECS_TESTS OFF CACHE BOOL "" FORCE)
FetchContent_MakeAvailable(flecs entt)

# Determinism: no fast math, no float contraction; integer-only code anyway.
if(MSVC)
  set(TRIAL_FLAGS /W4 /permissive- /fp:precise /utf-8)
else()
  set(TRIAL_FLAGS -Wall -Wextra -ffp-contract=off -fno-fast-math)
endif()

set(TRIAL_SOURCES src/data.cpp src/flecs_trial.cpp src/entt_trial.cpp src/trial.cpp)

add_library(trial_core STATIC ${TRIAL_SOURCES})
target_include_directories(trial_core PUBLIC src)
target_compile_options(trial_core PRIVATE ${TRIAL_FLAGS})
target_link_libraries(trial_core PUBLIC flecs::flecs_static EnTT::EnTT)

add_executable(cpptrial src/main.cpp)
target_compile_options(cpptrial PRIVATE ${TRIAL_FLAGS})
target_link_libraries(cpptrial PRIVATE trial_core)

# Check 5: the C ABI as a native library, loaded from C# and from Godot.
add_library(cpptrial_native SHARED src/abi.cpp)
target_compile_options(cpptrial_native PRIVATE ${TRIAL_FLAGS})
target_compile_definitions(cpptrial_native PRIVATE TRIAL_BUILD_DLL)
target_link_libraries(cpptrial_native PRIVATE trial_core)

if(MINGW)
  target_link_options(cpptrial PRIVATE -static)
  target_link_options(cpptrial_native PRIVATE -static)
endif()
