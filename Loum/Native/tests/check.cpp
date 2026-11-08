// The native tests' check and report (check.hpp).

#include "check.hpp"

#include <array>
#include <atomic>
#include <charconv>
#include <cstddef>
#include <cstdio>
#include <memory>
#include <source_location>
#include <string_view>

namespace {

// NOLINTNEXTLINE(cppcoreguidelines-avoid-non-const-global-variables): the run's one tally, written only by check.
constinit std::atomic<int> failed{0};   // tests on several threads check too

}   // namespace

auto loum::tests::say(const std::string_view text) noexcept -> void {
    static_cast<void>(std::fwrite(text.data(), 1, text.size(), stderr));   // E3: nowhere to report a failed write
}

auto loum::tests::check(const bool holds, const std::string_view what, const std::source_location where) noexcept
    -> void {
    if (holds) { return; }
    failed.fetch_add(1);
    // A line number's digits, on the stack: no allocation. Ten digits hold any unsigned 32-bit.
    constexpr std::size_t digits = 10;
    std::array<char, digits> line{};
    // Pointers, not iterators: MSVC's array iterators aren't pointers, and to_chars takes those.
    const auto written = std::to_chars(line.data(), std::to_address(line.end()), where.line());
    say(where.file_name());
    say(":");
    say(std::string_view{line.data(), written.ptr});
    say(": failed: ");
    say(what);
    say("\n");
}

auto loum::tests::failures() noexcept -> int {
    return failed.load();
}
