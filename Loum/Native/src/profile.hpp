// profile.hpp: Tracy's side of the allocation hooks and of Flecs' perf trace, in the Profile build
// (decisions 369 and 373); the loum_profile_* exports are in profile.cpp. Nothing in any other build.

#ifndef LOUM_PROFILE_HPP
#define LOUM_PROFILE_HPP

#include <cstddef>
#include <cstdint>

#include "flecs.h"

namespace loum::profile {

// Whose native memory an allocation is: Tracy shows each as its own pool (decision 373).
enum class Pool : std::uint8_t {
    flecs,
    ours
};

#ifdef TRACY_ENABLE

// Tells Tracy of an allocation, or of its free, once Tracy has started (before, nothing: a free of a
// block made earlier is no fault, TRACY_IGNORE_MEMORY_FAULTS).
void allocated(const void* pointer, std::size_t size, Pool pool) noexcept;
void freed(const void* pointer, Pool pool) noexcept;

// Points Flecs' perf trace at Tracy's zones (FLECS_PERF_TRACE): each of Flecs' traced steps a
// zone, inside the thread's open ones.
void trace_flecs(ecs_os_api_t& api) noexcept;

#else

inline void allocated(const void* /*pointer*/, std::size_t /*size*/, Pool /*pool*/) noexcept {}
inline void freed(const void* /*pointer*/, Pool /*pool*/) noexcept {}
inline void trace_flecs(ecs_os_api_t& /*api*/) noexcept {}

#endif

}   // namespace loum::profile

#endif   // LOUM_PROFILE_HPP
