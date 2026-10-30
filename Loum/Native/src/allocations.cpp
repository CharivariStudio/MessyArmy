// Counts every allocation our own C++ makes (decision 51): operator new and delete are replaced
// inside loum_native only, and loum_native_allocations reads the count. The standard library is
// linked statically, so its allocations (std::string, std::map nodes) come here too. Flecs
// allocates with malloc and keeps its own count (loum_ecs_allocations).

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <new>

#ifdef _WIN32
#include <malloc.h>   // _aligned_malloc: Windows' C runtime has no aligned_alloc
#endif

#include "loum_native.h"
#include "status.hpp"

namespace {

// NOLINTNEXTLINE(cppcoreguidelines-avoid-non-const-global-variables): the count is process-wide by nature.
constinit std::atomic<std::int64_t> allocations{0};

// O1: this is operator new itself, the one place raw memory is owned by hand.
// NOLINTBEGIN(cppcoreguidelines-no-malloc,cppcoreguidelines-owning-memory)

[[nodiscard]] auto allocate(std::size_t size) noexcept -> void* {
    allocations.fetch_add(1, std::memory_order_relaxed);
    return std::malloc(size == 0 ? 1 : size);   // new never returns null for size 0
}

[[nodiscard]] auto allocate(std::size_t size, std::align_val_t alignment) noexcept -> void* {
    allocations.fetch_add(1, std::memory_order_relaxed);
    const auto align = static_cast<std::size_t>(alignment);
#ifdef _WIN32
    return _aligned_malloc(size == 0 ? 1 : size, align);
#else
    if (size > SIZE_MAX - (align - 1)) { return nullptr; }     // the rounding would wrap: fail like malloc
    const auto rounded = (size + align - 1) / align * align;   // aligned_alloc wants a multiple
    return std::aligned_alloc(align, rounded == 0 ? align : rounded);
#endif
}

auto release(void* pointer) noexcept -> void {
    std::free(pointer);
}

auto release_aligned(void* pointer) noexcept -> void {
#ifdef _WIN32
    _aligned_free(pointer);
#else
    std::free(pointer);
#endif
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

extern "C" auto loum_native_allocations(std::int64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr) { return loum::Status::bad_argument; }
        *out = allocations.load(std::memory_order_relaxed);
        return loum::Status::ok;
    });
}
