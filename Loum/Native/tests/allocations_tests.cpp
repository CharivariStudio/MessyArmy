// The counting allocators of allocations.cpp (decisions 49, 51 and 52): every replaceable form of
// operator new counts once and gives a block its delete takes back, and Flecs' allocator refuses
// what Flecs' asserts would. The library's own code calls only the plain forms, and C# none of
// them (the sized deletes only where the compiler has sized deallocation: not clang for MinGW).
// That each delete really frees is checked by the sanitized run, which runs these with
// LeakSanitizer on (Sanitize.cs), and on Windows, where freeing an aligned block the wrong way
// crashes.

#include <bit>
#include <cstddef>
#include <cstdint>
#include <new>
#include <span>

#include "flecs.h"

#include "allocations.hpp"
#include "check.hpp"
#include "loum_native.h"

namespace {

// Above the default new alignment, so the aligned forms are the ones a type like this would use.
constexpr std::align_val_t wide_alignment{64};
constexpr std::size_t block_size = 24;

[[nodiscard]] auto allocations() noexcept -> std::int64_t {
    std::int64_t count = 0;
    const loum_status status = loum_native_allocations(&count);
    loum::tests::check(status == LOUM_OK, "loum_native_allocations answers");
    return count;
}

[[nodiscard]] auto is_wide(const void* block) noexcept -> bool {
    // I3: an address read as a number, to test its alignment.
    return std::bit_cast<std::uintptr_t>(block) % static_cast<std::size_t>(wide_alignment) == 0;
}

// One form: `make` allocates once and is counted once, `release` takes the block back. Writing
// the block's last byte shows the memory is there (the sanitized run checks it).
template <typename Make, typename Release>
auto counts_once(const Make& make, const Release& release, const char* what) -> void {
    const std::int64_t before = allocations();
    void* const block = make();
    loum::tests::check(block != nullptr, what);
    loum::tests::check(allocations() == before + 1, what);
    if (block != nullptr) { std::span{static_cast<std::byte*>(block), block_size}.back() = std::byte{1}; }
    release(block);
}

// NOLINTBEGIN(cppcoreguidelines-owning-memory): each form of operator new and its delete, called by hand.
auto every_form_of_new_counts_once() -> void {
    counts_once([]() -> void* { return ::operator new(block_size); },
                [](void* block) -> void { ::operator delete(block); }, "new");
    counts_once([]() -> void* { return ::operator new[](block_size); },
                [](void* block) -> void { ::operator delete[](block); }, "new[]");
    counts_once([]() -> void* { return ::operator new(block_size, std::nothrow); },
                [](void* block) -> void { ::operator delete(block, std::nothrow); }, "nothrow new");
    counts_once([]() -> void* { return ::operator new[](block_size, std::nothrow); },
                [](void* block) -> void { ::operator delete[](block, std::nothrow); }, "nothrow new[]");
}

auto every_aligned_form_counts_once_and_is_aligned() -> void {
    const auto checked = [](void* block) -> void* {
        loum::tests::check(is_wide(block), "aligned to 64");
        return block;
    };
    counts_once([&]() -> void* { return checked(::operator new(block_size, wide_alignment)); },
                [](void* block) -> void { ::operator delete(block, wide_alignment); }, "aligned new");
    counts_once([&]() -> void* { return checked(::operator new[](block_size, wide_alignment)); },
                [](void* block) -> void { ::operator delete[](block, wide_alignment); }, "aligned new[]");
    counts_once([&]() -> void* { return checked(::operator new(block_size, wide_alignment, std::nothrow)); },
                [](void* block) -> void { ::operator delete(block, wide_alignment, std::nothrow); },
                "aligned nothrow new");
    counts_once([&]() -> void* { return checked(::operator new[](block_size, wide_alignment, std::nothrow)); },
                [](void* block) -> void { ::operator delete[](block, wide_alignment, std::nothrow); },
                "aligned nothrow new[]");
}

// The sized deletes, where the compiler has sized deallocation: clang for MinGW turns it off, so
// <new> doesn't declare them there and nothing calls them; allocations.cpp still defines them.
auto every_sized_delete_takes_its_block_back() -> void {
#ifdef __cpp_sized_deallocation
    counts_once([]() -> void* { return ::operator new(block_size); },
                [](void* block) -> void { ::operator delete(block, block_size); }, "sized delete");
    counts_once([]() -> void* { return ::operator new[](block_size); },
                [](void* block) -> void { ::operator delete[](block, block_size); }, "sized delete[]");
    counts_once([]() -> void* { return ::operator new(block_size, wide_alignment); },
                [](void* block) -> void { ::operator delete(block, block_size, wide_alignment); },
                "aligned sized delete");
    counts_once([]() -> void* { return ::operator new[](block_size, wide_alignment); },
                [](void* block) -> void { ::operator delete[](block, block_size, wide_alignment); },
                "aligned sized delete[]");
#endif
}

// new never returns null for size 0, aligned or not.
auto a_zero_size_still_gives_a_block() -> void {
    void* const plain = ::operator new(0);
    loum::tests::check(plain != nullptr, "new of 0 bytes");
    ::operator delete(plain);
    void* const aligned = ::operator new(0, wide_alignment);
    loum::tests::check(aligned != nullptr && is_wide(aligned), "aligned new of 0 bytes");
    ::operator delete(aligned, wide_alignment);
}

// A size the rounding up to the alignment would wrap fails as an allocation does: null, or
// std::bad_alloc from the throwing form. On POSIX that's our guard against the wrap; on Windows,
// _aligned_malloc's own.
auto an_aligned_size_that_would_wrap_fails() -> void {
    void* const refused = ::operator new(SIZE_MAX, wide_alignment, std::nothrow);
    loum::tests::check(refused == nullptr, "nothrow: null");
    ::operator delete(refused, wide_alignment);   // a no-op on null: there only if the check failed
    bool threw = false;
    try {
        void* const given = ::operator new(SIZE_MAX, wide_alignment);
        ::operator delete(given, wide_alignment);   // reached only if it didn't throw, which the check reports
    } catch (const std::bad_alloc&) { threw = true; }
    loum::tests::check(threw, "throwing: std::bad_alloc");
}
// NOLINTEND(cppcoreguidelines-owning-memory)

// Flecs' allocator, once installed, counts each block it gives.
auto flecs_allocator_counts_what_it_gives() noexcept -> void {
    loum::count_flecs_allocations();
    const std::int64_t before = loum::flecs_allocations();
    void* const block = ecs_os_api.malloc_(block_size);
    loum::tests::check(block != nullptr, "malloc gives a block");
    loum::tests::check(loum::flecs_allocations() == before + 1, "malloc counts");
    ecs_os_api.free_(block);
}

// Flecs asserts every size is positive; one that isn't fails like an allocation would, and isn't
// counted.
auto flecs_allocator_refuses_sizes_that_arent_positive() noexcept -> void {
    loum::count_flecs_allocations();
    const std::int64_t before = loum::flecs_allocations();
    loum::tests::check(ecs_os_api.malloc_(0) == nullptr, "malloc of 0: null");
    loum::tests::check(ecs_os_api.calloc_(-1) == nullptr, "calloc of -1: null");
    loum::tests::check(loum::flecs_allocations() == before, "a refused size isn't counted");
}

// A realloc to 0 frees the block rather than leaking it (the sanitized run's LeakSanitizer sees a
// leak), and returns null.
auto flecs_realloc_to_zero_frees_the_block() noexcept -> void {
    loum::count_flecs_allocations();
    void* const block = ecs_os_api.malloc_(block_size);
    loum::tests::check(ecs_os_api.realloc_(block, 0) == nullptr, "realloc to 0: null");
}

}   // namespace

auto loum::tests::allocations_tests() -> void {
    every_form_of_new_counts_once();
    every_aligned_form_counts_once_and_is_aligned();
    every_sized_delete_takes_its_block_back();
    a_zero_size_still_gives_a_block();
    an_aligned_size_that_would_wrap_fails();
    flecs_allocator_counts_what_it_gives();
    flecs_allocator_refuses_sizes_that_arent_positive();
    flecs_realloc_to_zero_frees_the_block();
}
