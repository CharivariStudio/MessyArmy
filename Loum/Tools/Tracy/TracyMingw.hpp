// What Tracy's viewer takes from MSVC or libstdc++ and the pinned llvm-mingw lacks (decision 370):
// Tracy.cs includes this first in each of the viewer's C++ files on Windows, so the submodule stays
// untouched and a Tracy upgrade is still its bump alone. Only the viewer is built with it.

#ifndef LOUM_TRACY_MINGW_HPP
#define LOUM_TRACY_MINGW_HPP

#include <atomic>
#include <cerrno>   // for TracyStorage.cpp, which MSVC's headers give it
#include <cstddef>
#include <memory>
#include <string_view>
#include <utility>
#include <version>

// For TracyMarkdown.cpp, which writes its own for MSVC only: the C library has none. Global, as the
// viewer calls it; like C's own, it hands back a pointer that isn't const.
[[nodiscard]] inline auto memmem(const void* haystack, std::size_t haystack_size, const char* needle,
                                 std::size_t needle_size) noexcept -> void* {
    const std::string_view text{static_cast<const char*>(haystack), haystack_size};
    const std::size_t found = text.find(std::string_view{needle, needle_size});
    return found == std::string_view::npos ? nullptr : const_cast<char*>(text.data() + found);
}

// For main.cpp's view: libc++ hasn't written C++20's atomic shared_ptr, and its feature macro will
// say when it has. Only what main.cpp calls, over the free functions libc++ does have.
#ifndef __cpp_lib_atomic_shared_ptr
template <class T>
struct std::atomic<std::shared_ptr<T>> {
    atomic() = default;
    atomic(const atomic&) = delete;
    auto operator=(const atomic&) -> atomic& = delete;

    [[nodiscard]] auto load(std::memory_order order = std::memory_order_seq_cst) const noexcept -> std::shared_ptr<T> {
        return std::atomic_load_explicit(&value_, order);
    }
    void store(std::shared_ptr<T> next, std::memory_order order = std::memory_order_seq_cst) noexcept {
        std::atomic_store_explicit(&value_, std::move(next), order);
    }

private:
    std::shared_ptr<T> value_;
};
#endif

#endif   // LOUM_TRACY_MINGW_HPP
