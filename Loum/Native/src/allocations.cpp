// The library's allocation counts (decisions 49 and 51), each atomic, so a reading is right even
// while other threads allocate:
// - our own C++: operator new and delete are replaced inside loum_native only, and
//   loum_native_allocations reads the count. The standard library is linked statically, so its
//   allocations (std::string, std::map nodes) come here too.
// - Flecs: it allocates through the functions of its OS API, which we set to counting ones;
//   loum_ecs_allocations reads that count. (Flecs' own counters are plain increments, and its
//   FLECS_ACCURATE_COUNTERS option applies 64-bit atomics to 32-bit fields: neither will do.)

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <new>

#ifdef _WIN32
#include <malloc.h>   // _aligned_malloc: Windows' C runtime has no aligned_alloc
#endif

#include "flecs.h"

#include "allocations.hpp"
#include "loum_native.h"
#include "profile.hpp"
#include "status.hpp"

namespace {

// NOLINTBEGIN(cppcoreguidelines-avoid-non-const-global-variables): the counts are process-wide by nature.
constinit std::atomic<std::int64_t> allocations{0};
constinit std::atomic<std::int64_t> flecs_count{0};
// NOLINTEND(cppcoreguidelines-avoid-non-const-global-variables)

// Decision 373: Tracy hears of each allocation, in the Profile build; `pointer` handed on.
[[nodiscard]] auto told(void* pointer, std::size_t size, loum::profile::Pool pool) noexcept -> void* {
    loum::profile::allocated(pointer, size, pool);
    return pointer;
}

// A realloc's block: Tracy hears of a move only, a failed realloc keeping the old block.
// `old_block` is only Tracy's key for it, never read. Its free is told after realloc released it,
// so another thread may be handed the address and tell Tracy first: Tracy then sees two blocks at
// one address, a fault it's told to ignore (TRACY_IGNORE_MEMORY_FAULTS), its memory view perhaps
// wrong for that block. Telling the free first would need the old size, to tell Tracy again of
// the old block when realloc fails: a view seldom off, for an allocator kept simple.
[[nodiscard]] auto moved(const void* old_block, void* new_block, std::size_t size) noexcept -> void* {
    if (new_block != nullptr) {
        loum::profile::freed(old_block, loum::profile::Pool::flecs);
        loum::profile::allocated(new_block, size, loum::profile::Pool::flecs);
    }
    return new_block;
}

// O1: operator new and Flecs' allocator, the two places raw memory is owned by hand.
// NOLINTBEGIN(cppcoreguidelines-no-malloc,cppcoreguidelines-owning-memory)

[[nodiscard]] auto allocate(std::size_t size) noexcept -> void* {
    allocations.fetch_add(1, std::memory_order_relaxed);
    return told(std::malloc(size == 0 ? 1 : size), size, loum::profile::Pool::ours);   // new never returns null for 0
}

[[nodiscard]] auto allocate(std::size_t size, std::align_val_t alignment) noexcept -> void* {
    allocations.fetch_add(1, std::memory_order_relaxed);
    const auto align = static_cast<std::size_t>(alignment);
#ifdef _WIN32
    return told(_aligned_malloc(size == 0 ? 1 : size, align), size, loum::profile::Pool::ours);
#else
    if (size > SIZE_MAX - (align - 1)) { return nullptr; }     // the rounding would wrap: fail like malloc
    const auto rounded = (size + align - 1) / align * align;   // aligned_alloc wants a multiple
    return told(std::aligned_alloc(align, rounded == 0 ? align : rounded), size, loum::profile::Pool::ours);
#endif
}

auto release(void* pointer) noexcept -> void {
    loum::profile::freed(pointer, loum::profile::Pool::ours);
    std::free(pointer);
}

auto release_aligned(void* pointer) noexcept -> void {
    loum::profile::freed(pointer, loum::profile::Pool::ours);
#ifdef _WIN32
    _aligned_free(pointer);
#else
    std::free(pointer);
#endif
}

// Flecs' allocator. Flecs asserts every size is positive; one that isn't fails like an
// allocation would, instead of becoming a huge size_t.
[[nodiscard]] auto counting_malloc(ecs_size_t size) noexcept -> void* {
    if (size <= 0) { return nullptr; }
    flecs_count.fetch_add(1, std::memory_order_relaxed);
    return told(std::malloc(static_cast<std::size_t>(size)), static_cast<std::size_t>(size),
                loum::profile::Pool::flecs);
}

[[nodiscard]] auto counting_calloc(ecs_size_t size) noexcept -> void* {
    if (size <= 0) { return nullptr; }
    flecs_count.fetch_add(1, std::memory_order_relaxed);
    return told(std::calloc(1, static_cast<std::size_t>(size)), static_cast<std::size_t>(size),
                loum::profile::Pool::flecs);
}

[[nodiscard]] auto counting_realloc(void* pointer, ecs_size_t size) noexcept -> void* {
    if (size <= 0) {   // Flecs never asks this; if it does, don't leak the block too
        loum::profile::freed(pointer, loum::profile::Pool::flecs);
        std::free(pointer);
        return nullptr;
    }
    flecs_count.fetch_add(1, std::memory_order_relaxed);
    return moved(pointer, std::realloc(pointer, static_cast<std::size_t>(size)), static_cast<std::size_t>(size));
}

auto counting_free(void* pointer) noexcept -> void {
    loum::profile::freed(pointer, loum::profile::Pool::flecs);
    std::free(pointer);
}

// NOLINTEND(cppcoreguidelines-no-malloc,cppcoreguidelines-owning-memory)

// Throwing is how operator new fails; `boundary` turns it into LOUM_OUT_OF_MEMORY (A2).
[[nodiscard]] auto or_throw(void* pointer) -> void* {
    if (pointer == nullptr) { throw std::bad_alloc{}; }
    return pointer;
}

}   // namespace

// Every replaceable form, so none falls back to the library's own and goes uncounted.
auto operator new(std::size_t size) -> void* {
    return or_throw(allocate(size));
}
auto operator new[](std::size_t size) -> void* {
    return or_throw(allocate(size));
}
auto operator new(std::size_t size, const std::nothrow_t& /*tag*/) noexcept -> void* {
    return allocate(size);
}
auto operator new[](std::size_t size, const std::nothrow_t& /*tag*/) noexcept -> void* {
    return allocate(size);
}
auto operator new(std::size_t size, std::align_val_t alignment) -> void* {
    return or_throw(allocate(size, alignment));
}
auto operator new[](std::size_t size, std::align_val_t alignment) -> void* {
    return or_throw(allocate(size, alignment));
}
auto operator new(std::size_t size, std::align_val_t alignment, const std::nothrow_t& /*tag*/) noexcept -> void* {
    return allocate(size, alignment);
}
auto operator new[](std::size_t size, std::align_val_t alignment, const std::nothrow_t& /*tag*/) noexcept -> void* {
    return allocate(size, alignment);
}

auto operator delete(void* pointer) noexcept -> void {
    release(pointer);
}
auto operator delete[](void* pointer) noexcept -> void {
    release(pointer);
}
auto operator delete(void* pointer, const std::nothrow_t& /*tag*/) noexcept -> void {
    release(pointer);
}
auto operator delete[](void* pointer, const std::nothrow_t& /*tag*/) noexcept -> void {
    release(pointer);
}
auto operator delete(void* pointer, std::size_t /*size*/) noexcept -> void {
    release(pointer);
}
auto operator delete[](void* pointer, std::size_t /*size*/) noexcept -> void {
    release(pointer);
}
auto operator delete(void* pointer, std::align_val_t /*alignment*/) noexcept -> void {
    release_aligned(pointer);
}
auto operator delete[](void* pointer, std::align_val_t /*alignment*/) noexcept -> void {
    release_aligned(pointer);
}
auto operator delete(void* pointer, std::align_val_t /*alignment*/, const std::nothrow_t& /*tag*/) noexcept -> void {
    release_aligned(pointer);
}
auto operator delete[](void* pointer, std::align_val_t /*alignment*/, const std::nothrow_t& /*tag*/) noexcept -> void {
    release_aligned(pointer);
}
auto operator delete(void* pointer, std::size_t /*size*/, std::align_val_t /*alignment*/) noexcept -> void {
    release_aligned(pointer);
}
auto operator delete[](void* pointer, std::size_t /*size*/, std::align_val_t /*alignment*/) noexcept -> void {
    release_aligned(pointer);
}

namespace loum {

auto count_flecs_allocations() noexcept -> void {
    // A function's static is set once, even when two threads create the first worlds together.
    static const bool installed = []() -> bool {
        ecs_os_set_api_defaults();   // everything else stays Flecs' own
        ecs_os_api_t api = ecs_os_get_api();
        api.malloc_ = counting_malloc;
        api.calloc_ = counting_calloc;
        api.realloc_ = counting_realloc;
        api.free_ = counting_free;
        profile::trace_flecs(api);   // decision 369: Flecs' own work in Tracy's zones, in the Profile build
        ecs_os_set_api(&api);
        return true;
    }();
    static_cast<void>(installed);   // E3: only its one-time initialisation matters
}

auto flecs_allocations() noexcept -> std::int64_t {
    return flecs_count.load(std::memory_order_relaxed);
}

}   // namespace loum

extern "C" auto loum_native_allocations(std::int64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr) { return loum::Status::bad_argument; }
        *out = allocations.load(std::memory_order_relaxed);
        return loum::Status::ok;
    });
}
