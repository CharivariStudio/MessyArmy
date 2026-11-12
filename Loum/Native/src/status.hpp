// The native code's own status: a scoped enum, so the compiler refuses `return 5;`, a status
// passed as a count, or one status type mixed with another. It becomes the C ABI's loum_status in
// one place only, `boundary`, which every extern "C" function goes through.

#ifndef LOUM_STATUS_HPP
#define LOUM_STATUS_HPP

#include <cstdint>
#include <new>
#include <utility>

#include "loum_native.h"

namespace loum {

// Each value is its C constant, so the two can't drift apart. 32 bits like loum_status, not the one
// byte the values would fit in: B1, it is the ABI's width.
enum class Status : std::int32_t {   // NOLINT(performance-enum-size)
    ok = LOUM_OK,
    bad_world = LOUM_BAD_WORLD,
    dead_entity = LOUM_DEAD_ENTITY,
    unknown_component = LOUM_UNKNOWN_COMPONENT,
    wrong_size = LOUM_WRONG_SIZE,
    not_found = LOUM_NOT_FOUND,
    bad_argument = LOUM_BAD_ARGUMENT,
    already_exists = LOUM_ALREADY_EXISTS,
    too_many_worlds = LOUM_TOO_MANY_WORLDS,
    out_of_memory = LOUM_OUT_OF_MEMORY,
    failed = LOUM_FAILED,
    not_a_prefab = LOUM_NOT_A_PREFAB,
    not_a_query = LOUM_NOT_A_QUERY,
    query_busy = LOUM_QUERY_BUSY,
    not_iterating = LOUM_NOT_ITERATING,
    iterating = LOUM_ITERATING,
    too_many_loops = LOUM_TOO_MANY_LOOPS,
    in_use = LOUM_IN_USE,
    already_spawned = LOUM_ALREADY_SPAWNED,
    unavailable = LOUM_UNAVAILABLE,
    too_deep = LOUM_TOO_DEEP,
    too_small = LOUM_TOO_SMALL,
    corrupt = LOUM_CORRUPT,
    bad_buffer = LOUM_BAD_BUFFER,
    bad_grid = LOUM_BAD_GRID,
    bad_mosaic = LOUM_BAD_MOSAIC,
};

// The body of an extern "C" function: runs `body` (a callable returning Status) and hands its
// status to C. An exception escaping it (only allocation can throw here) becomes a status too, so
// none ever crosses into C#.
template <class Body>
[[nodiscard]] auto boundary(Body&& body) noexcept -> loum_status {
    try {
        const Status status = std::forward<Body>(body)();
        return static_cast<loum_status>(status);
    } catch (const std::bad_alloc&) { return LOUM_OUT_OF_MEMORY; } catch (...) {
        return LOUM_FAILED;
    }
}

}   // namespace loum

#endif   // LOUM_STATUS_HPP
