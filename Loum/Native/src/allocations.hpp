// allocations.hpp: the library's allocation counts (decisions 49 and 51), kept by allocations.cpp.

#ifndef LOUM_ALLOCATIONS_HPP
#define LOUM_ALLOCATIONS_HPP

#include <cstdint>

namespace loum {

// Makes Flecs allocate through our counting functions. Called before the first world: Flecs takes
// its allocator once, when it starts. Calling it again does nothing.
auto count_flecs_allocations() noexcept -> void;

// Flecs' malloc, calloc and realloc calls so far, every world together, counted atomically.
[[nodiscard]] auto flecs_allocations() noexcept -> std::int64_t;

}   // namespace loum

#endif
