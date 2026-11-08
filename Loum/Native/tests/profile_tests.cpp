// loum_profile_stop (decision 369): it ends Tracy for the whole process, so the C# tests, which share
// theirs with every other test, can't call it in the Profile build. And a stop comes once a process,
// so each way one can go is a run of this executable (main.cpp, NativeTests.cs).

#ifdef TRACY_ENABLE
#include <atomic>
#include <chrono>
#include <cstdint>
#include <limits>
#include <string_view>
#include <thread>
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
    a_stop_ends_what_tracy_does_but_not_the_checks_of_its_arguments();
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
