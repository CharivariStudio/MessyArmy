// profile.hpp: Tracy's side of the allocation hooks, of Flecs' perf trace and of the Mosaic library's zones
// (decisions 369, 373 and 481); the loum_profile_* exports are in profile.cpp. Nothing outside the Profile build.

#ifndef LOUM_PROFILE_HPP
#define LOUM_PROFILE_HPP

#include <cstddef>
#include <cstdint>

#ifdef TRACY_ENABLE
#include "tracy/TracyC.h"
#endif

// Flecs' OS API, named and not included: the Mosaic library's sources read this header for its zones (decision 481,
// src/kernels/mosaic_zone.hpp), and Flecs isn't theirs to see.
struct ecs_os_api_t;   // NOLINT(readability-identifier-naming): Flecs' name, not ours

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

// A zone over the rest of a scope, the Mosaic library's MOSAIC_ZONE (decision 481): Tracy's only while Loum's profiler
// runs, which a bare ZoneScopedN can't know, Tracy existing only between Loum's start and stop (TRACY_MANUAL_LIFETIME).
// Its begin and its end each go into Tracy as one of Loum's calls does, so loum_profile_stop waits for either under
// way, and a zone begun before the start, or open at the stop, ends nothing. `source` is a static's: Tracy keeps it.
class Zone {
public:
    explicit Zone(const ___tracy_source_location_data& source) noexcept;
    Zone(const Zone&) = delete;
    Zone(Zone&&) = delete;
    auto operator=(const Zone&) -> Zone& = delete;
    auto operator=(Zone&&) -> Zone& = delete;
    ~Zone();

private:
    TracyCZoneCtx zone_{};
    bool begun_ = false;
};

#else

inline void allocated(const void* /*pointer*/, std::size_t /*size*/, Pool /*pool*/) noexcept {}
inline void freed(const void* /*pointer*/, Pool /*pool*/) noexcept {}
inline void trace_flecs(ecs_os_api_t& /*api*/) noexcept {}

#endif

}   // namespace loum::profile

#endif   // LOUM_PROFILE_HPP
