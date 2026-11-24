// loum_profile_stop (decision 369): it ends Tracy for the whole process, so the C# tests, which share
// theirs with every other test, can't call it in the Profile build. And a stop comes once a process,
// so each way one can go is a run of this executable (main.cpp, NativeTests.cs). The Mosaic library's
// zones (decision 481) are tried on each side of the default run's stop.

#ifdef TRACY_ENABLE
#include <array>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>
#include <thread>

#include "loum_mosaic.h"
#include "tracy/TracyC.h"
#endif

#include "check.hpp"
#include "loum_native.h"
#include "loum_profile.h"

namespace {

#ifdef TRACY_ENABLE

constexpr std::uint64_t never_made = std::numeric_limits<std::uint64_t>::max();

[[nodiscard]] auto make_location(std::uint64_t& out) noexcept -> loum_status {
    constexpr std::string_view name = "Probe stop";
    return loum_profile_location(name.data(), static_cast<std::int32_t>(name.size()), &out);
}

[[nodiscard]] auto name_thread(std::string_view name) noexcept -> loum_status {
    return loum_profile_thread_name(name.data(), static_cast<std::int32_t>(name.size()));
}

// With none open, ending a zone is refused while Tracy runs, and does nothing once it has stopped.
[[nodiscard]] auto tracy_runs() noexcept -> bool {
    return loum_profile_zone_end() == LOUM_NOT_FOUND;
}

// A mosaic of a small map made, searched each way, edited and freed, so a call of each kind goes through the library's
// zones (MOSAIC_ZONE, decision 481): true when each answers. Its centre tile closed, then opened by the edit.
[[nodiscard]] auto a_mosaic_answers() noexcept -> bool {
    constexpr std::int32_t side = 3;
    constexpr std::int32_t sub_tiles = 5;
    const std::array<std::uint8_t, static_cast<std::size_t>(side * side)> costs{1, 1, 1, 1, 0, 1, 1, 1, 1};
    const std::array<std::int32_t, 1> kind_movements{0};
    const std::array<std::int32_t, 1> radii{0};
    loum_mosaic mosaic = 0;
    if (loum_mosaic_new(side, side, 1, costs.data(), static_cast<std::int64_t>(costs.size()), 1, kind_movements.data(),
                        radii.data(), sub_tiles, nullptr, 0, 0, nullptr, 0, nullptr, 0, 1, &mosaic) != LOUM_OK) {
        return false;
    }
    constexpr std::int32_t start = LOUM_MOSAIC_MILLI / 2;            // the first tile's centre
    constexpr std::int32_t goal = (2 * LOUM_MOSAIC_MILLI) + start;   // the last one's
    constexpr std::int32_t capacity = 8;
    std::array<std::int32_t, static_cast<std::size_t>(capacity * 2)> points{};
    std::int32_t count = 0;
    std::int64_t cost = 0;
    std::int32_t left = 0;
    std::int32_t top = 0;
    std::int32_t right = 0;
    std::int32_t bottom = 0;
    std::int32_t clear = 0;
    const std::uint8_t opened = 1;
    const bool answered =
        loum_mosaic_route(mosaic, 0, start, start, goal, goal, points.data(), capacity, &count, &cost) == LOUM_OK &&
        count > 0 &&
        loum_mosaic_way_on(mosaic, 0, start, start, goal, goal, points.data(), capacity, &count) == LOUM_OK &&
        count > 0 && loum_mosaic_box(mosaic, 0, start, start, goal, goal, &left, &top, &right, &bottom) == LOUM_OK &&
        loum_mosaic_clear(mosaic, 0, start, start, goal, start, &clear) == LOUM_OK && clear == 1 &&
        loum_mosaic_edit(mosaic, 1, 1, 1, 1, &opened, 1, nullptr, 0, nullptr, 0) == LOUM_OK &&
        loum_mosaic_clear(mosaic, 0, start, start, goal, goal, &clear) == LOUM_OK && clear == 1;
    const bool freed = loum_mosaic_free(mosaic) == LOUM_OK;
    return answered && freed;
}

// The default run's first: nothing before it starts Tracy, so the library's zones meet no profiler. A bare
// ZoneScopedN asks one whether its viewer is there, and there's none to ask until Loum starts it: a crash.
auto the_mosaic_answers_before_tracy_starts_and_never_starts_it() -> void {
    using loum::tests::check;
    check(___tracy_profiler_started() == 0, "nothing has started Tracy yet");
    check(a_mosaic_answers(), "before Tracy starts, the Mosaic answers");
    check(___tracy_profiler_started() == 0, "the Mosaic's zones don't start Tracy");
}

// After the default run's stop: Tracy is gone, and a bare ZoneScopedN would ask it of its viewer all the same.
auto the_mosaic_answers_once_tracy_has_stopped() -> void {
    using loum::tests::check;
    check(!tracy_runs(), "Tracy has stopped");
    check(a_mosaic_answers(), "once Tracy has stopped, the Mosaic answers");
}

auto a_stop_ends_what_tracy_does_but_not_the_checks_of_its_arguments() -> void {
    using loum::tests::check;
    std::uint64_t location = 0;
    std::atomic<bool> started{false};
    std::atomic<bool> stop_returned{false};
    // Another thread starts Tracy, so its place in Tracy's queue is another thread's, and it ends
    // after the stop has destroyed that queue.
    std::thread starter{[&]() -> void {
        check(make_location(location) == LOUM_OK, "the first call starts Tracy");
        check(loum_profile_zone_begin(location) == LOUM_OK, "another thread's zone begins");
        started.store(true);
        while (!stop_returned.load()) { std::this_thread::yield(); }
    }};
    while (!started.load()) { std::this_thread::yield(); }

    check(tracy_runs(), "while Tracy runs, no zone of this thread's is open to end");
    // The library's zones begun and ended in Tracy (decision 481): the way they're meant to go.
    check(a_mosaic_answers(), "while Tracy runs, the Mosaic answers");
    check(loum_profile_zone_begin(location) == LOUM_OK, "a zone begins while Tracy runs");

    check(loum_profile_stop() == LOUM_OK, "Tracy stops, zones still open on two threads");
    stop_returned.store(true);
    starter.join();

    check(!tracy_runs(), "once stopped, ending a zone does nothing, none being looked for");
    check(loum_profile_zone_begin(location) == LOUM_OK, "once stopped, beginning a zone does nothing");
    check(loum_profile_frame() == LOUM_OK, "once stopped, a frame mark does nothing");
    check(loum_profile_plot(location, 1) == LOUM_OK, "once stopped, a plot does nothing");
    check(name_thread("Probe thread") == LOUM_OK, "once stopped, naming a thread does nothing");

    check(loum_profile_zone_begin(never_made) == LOUM_BAD_ARGUMENT, "once stopped, a zone's location is still checked");
    check(loum_profile_plot(never_made, 1) == LOUM_BAD_ARGUMENT, "once stopped, a plot's location is still checked");
    check(name_thread("") == LOUM_BAD_ARGUMENT, "once stopped, a thread's name is still checked");

    check(loum_profile_stop() == LOUM_OK, "a second stop has nothing to stop");
}

auto a_stop_before_the_first_call_keeps_tracy_from_starting() -> void {
    using loum::tests::check;
    check(loum_profile_stop() == LOUM_OK, "a stop with Tracy not started has nothing to stop");
    std::uint64_t location = 0;
    check(make_location(location) == LOUM_OK, "a location is still made");
    check(!tracy_runs(), "the first call after a stop doesn't start Tracy");
}

auto a_stop_as_tracy_starts_still_ends_it() -> void {
    using loum::tests::check;
    std::uint64_t location = 0;
    std::thread starter{
        [&]() -> void { check(make_location(location) == LOUM_OK, "a location is made, Tracy started or not"); }};
    std::this_thread::sleep_for(std::chrono::milliseconds{1});   // about when Tracy is halfway through starting
    check(loum_profile_stop() == LOUM_OK, "a stop while Tracy may be starting");
    starter.join();
    check(!tracy_runs(), "whichever came first, Tracy isn't running now");
}

#else

auto without_tracy_there_is_nothing_to_stop() -> void {
    loum::tests::check(loum_profile_stop() == LOUM_UNAVAILABLE, "Tracy is the Profile build's");
}

#endif

}   // namespace

auto loum::tests::profile_tests() -> void {
#ifdef TRACY_ENABLE
    the_mosaic_answers_before_tracy_starts_and_never_starts_it();
    a_stop_ends_what_tracy_does_but_not_the_checks_of_its_arguments();
    the_mosaic_answers_once_tracy_has_stopped();
#else
    without_tracy_there_is_nothing_to_stop();
#endif
}

auto loum::tests::profile_stop_first_tests() -> void {
#ifdef TRACY_ENABLE
    a_stop_before_the_first_call_keeps_tracy_from_starting();
#else
    without_tracy_there_is_nothing_to_stop();
#endif
}

auto loum::tests::profile_stop_while_starting_tests() -> void {
#ifdef TRACY_ENABLE
    a_stop_as_tracy_starts_still_ends_it();
#else
    without_tracy_there_is_nothing_to_stop();
#endif
}
