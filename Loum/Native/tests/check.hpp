// check.hpp: the native tests' one tool (CppRules T3, decision 128). No framework: a test is a
// function that calls `check`, and main runs them; a failed check prints its place and what
// failed, and the run exits non-zero. Loum.Tests runs the executable (NativeTests.cs).

#ifndef LOUM_TESTS_CHECK_HPP
#define LOUM_TESTS_CHECK_HPP

#include <source_location>
#include <string_view>

namespace loum::tests {

// Writes `text` to stderr, unbuffered, so nothing written is lost if a later check aborts the
// process (a sanitizer finding), and without allocating: the allocator may be what's under test.
auto say(std::string_view text) noexcept -> void;

// Records `what` as failed unless `holds`, with the place of the check.
auto check(bool holds, std::string_view what, std::source_location where = std::source_location::current()) noexcept
    -> void;

// How many checks have failed so far: the run's result.
[[nodiscard]] auto failures() noexcept -> int;

// The tests of each file, run by main.
auto allocations_tests() -> void;
auto save_tests() -> void;
auto ecs_tests() -> void;
auto path_tests() -> void;
auto mosaic_tests() -> void;
// Decision 426's bounds on 200 pairs of a 512 by 512 map, and routes on per-tile noise, walkers sharing a state
// and walks stopping at any turn (#137): a process of their own, for their time (NativeTests).
auto mosaic_routes_tests() -> void;
// Decision 447's contract on 10,000 short pairs of one map each: a process each, for its time (NativeTests).
auto short_routes_labs_tests() -> void;
auto short_routes_tile_by_tile_tests() -> void;
// The Mosaic's sub-tile leaves (m5b, #132): their numbers, prices, line test and the ABI, in the run of them all.
auto mosaic_leaves_tests() -> void;
// Routes on wooded maps against a Dijkstra over the leaves found anew, and edits with objects against a fresh build:
// a process of their own, for their time (NativeTests).
auto mosaic_woods_tests() -> void;
auto profile_tests() -> void;
auto profile_stop_first_tests() -> void;
auto profile_stop_while_starting_tests() -> void;

}   // namespace loum::tests

#endif
