// profile.cpp: Tracy in the Profile build (decisions 358 and 369 to 373), and the loum_profile_*
// exports, LOUM_UNAVAILABLE in any other build.

#include "profile.hpp"

#include <cstdint>

#include "loum_native.h"
#include "loum_profile.h"
#include "status.hpp"

#ifdef TRACY_ENABLE
#include <array>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <deque>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <string_view>
#include <thread>

#include "flecs.h"

#include "tracy/TracyC.h"
#endif

namespace loum::profile {

namespace {

#ifdef TRACY_ENABLE

// A name a location takes: 1 to LOUM_PROFILE_MAX_NAME bytes, no NUL, since Tracy reads C strings.
[[nodiscard]] auto is_name(const char* name, std::int32_t length) noexcept -> bool {
    if (name == nullptr || length < 1 || length > LOUM_PROFILE_MAX_NAME) { return false; }
    return std::string_view{name, static_cast<std::size_t>(length)}.find('\0') == std::string_view::npos;
}

constexpr std::int32_t callstack = 16;   // frames kept with each allocation (decision 373)

// Whether Tracy runs, whether a stop has come, and how many calls into it are under way, every
// thread's: the stop waits for those, so no thread is inside Tracy as it stops, and none goes in after.
// NOLINTBEGIN(cppcoreguidelines-avoid-non-const-global-variables): the process's one Tracy
constinit std::atomic<bool> running{false};
constinit std::atomic<bool> stopped{false};
constinit std::atomic<std::int32_t> inside{0};
// NOLINTEND(cppcoreguidelines-avoid-non-const-global-variables)

// One call into Tracy: true while Tracy runs, its stop waiting for this one's end. Sequentially
// consistent, so either the stop sees this call counted or this call sees the stop.
class Inside {
public:
    Inside() noexcept {
        // Looked at first, so a call that won't enter is never counted: a stop would take threads
        // calling often for a call stuck inside, and give up.
        if (!running.load()) {
            entered_ = false;
            return;
        }
        inside.fetch_add(1);
        if (!running.load()) {
            inside.fetch_sub(1);
            entered_ = false;
        }
    }
    Inside(const Inside&) = delete;
    Inside(Inside&&) = delete;
    auto operator=(const Inside&) -> Inside& = delete;
    auto operator=(Inside&&) -> Inside& = delete;
    ~Inside() {
        if (entered_) { inside.fetch_sub(1); }
    }
    [[nodiscard]] explicit operator bool() const noexcept { return entered_; }

private:
    bool entered_ = true;
};

// Stops Tracy, once, the calls under way ended first: Tracy then sends what it holds and waits for
// its viewer. At most a second's wait, a thread stuck inside Tracy not keeping the process from
// ending: Tracy isn't freed under that call then, and the process's end reclaims it. Inside covers
// calls, not a thread's end: one ending just as Tracy's queue goes races with it, which only a patch
// to Tracy would mend, and which a process's exit makes rare.
void stop() noexcept {
    stopped.store(true);
    if (!running.exchange(false)) { return; }
    const auto until = std::chrono::steady_clock::now() + std::chrono::seconds{1};
    while (inside.load() != 0) {
        if (std::chrono::steady_clock::now() >= until) { return; }
        std::this_thread::yield();
    }
    ___tracy_shutdown_profiler();
}

// Tracy itself, started once by the first loum_profile_* call (never while the library loads). A
// managed process stops it as it exits, with loum_profile_stop (decision 369). The destructor is for
// a process that didn't: on Linux the same stop, but on Windows a DLL's statics are destroyed after
// every other thread was killed, Tracy's own among them, so what Tracy still holds isn't sent.
class Tracy {
public:
    Tracy() noexcept {
        ___tracy_startup_profiler();
        running.store(true);
        // A stop that came as Tracy started found nothing to stop. Sequentially consistent with its
        // two steps, so one of them sees the other, and `running`'s exchange lets only one go on.
        if (stopped.load()) { stop(); }
    }
    Tracy(const Tracy&) = delete;
    Tracy(Tracy&&) = delete;
    auto operator=(const Tracy&) -> Tracy& = delete;
    auto operator=(Tracy&&) -> Tracy& = delete;
    ~Tracy() { stop(); }
};

void start() noexcept {
    if (stopped.load()) { return; }   // the process is ending: not the moment to start Tracy
    static const Tracy tracy;         // a function's static: started once, whichever thread comes first
}

// A zone's or plot's name and Tracy's source location pointing at it, kept for the process's life.
struct Location {
    std::string name;
    ___tracy_source_location_data source{};
};

class Locations {
public:
    // The location named `name`, made the first time (`file` and `line` Flecs' trace point's, or
    // none), Status::out_of_memory past LOUM_PROFILE_MAX_LOCATIONS. Throws std::bad_alloc.
    [[nodiscard]] auto find_or_add(std::string_view name, const char* file, std::uint32_t line, std::uint64_t& out)
        -> Status {
        const std::scoped_lock lock{mutex_};
        if (const auto found = ids_.find(name); found != ids_.end()) {
            out = found->second;
            return Status::ok;
        }
        if (made_.size() >= LOUM_PROFILE_MAX_LOCATIONS) { return Status::out_of_memory; }
        // A deque never moves what it holds: Tracy keeps the pointers into it. Should the index's
        // insert throw, the location is only unreachable.
        Location& made = made_.emplace_back(Location{.name = std::string{name}, .source = {}});
        made.source = {
            .name = made.name.c_str(), .function = made.name.c_str(), .file = file, .line = line, .color = 0};
        out = made_.size() - 1;
        ids_.emplace(made.name, out);
        return Status::ok;
    }

    // Tracy's source location of `location`, null for one never made. O2: a pointer into the store,
    // which never frees or moves what it holds (an immortal deque), as Tracy needs it to.
    [[nodiscard]] auto source(std::uint64_t location) -> const ___tracy_source_location_data* {
        const std::scoped_lock lock{mutex_};
        return location < made_.size() ? &made_[location].source : nullptr;
    }

private:
    std::mutex mutex_;
    std::deque<Location> made_;
    std::map<std::string, std::uint64_t, std::less<>> ids_;
};

// Never freed: Tracy reads the names until the process ends. Throws std::bad_alloc the first time.
auto locations() -> Locations& {
    // O1: owned by nothing on purpose, no destructor at exit while Tracy may still read a name
    static auto* const kept = new Locations{};   // NOLINT(cppcoreguidelines-owning-memory)
    return *kept;
}

// This thread's open zones, innermost last, and its Flecs steps' locations by their names'
// addresses (string literals: a step traced often costs no lock). On the heap, made the first time
// the thread needs them: a library loaded with dlopen gets little static thread storage, which
// Tracy's allocator already takes (its initial-exec model), so only a pointer is thread-local.
struct Open {
    TracyCZoneCtx zone{};
    bool flecs = false;   // begun by Flecs' trace: ended by its pop only
};
struct Traced {
    const char* name = nullptr;
    const ___tracy_source_location_data* source = nullptr;
};
constexpr std::size_t most_traced = 32;   // Flecs traces 13 steps
struct Here {
    std::array<Open, LOUM_PROFILE_MAX_DEPTH> open{};
    std::size_t depth = 0;
    std::array<Traced, most_traced> traced{};
};

// NOLINTBEGIN(cppcoreguidelines-avoid-non-const-global-variables): each thread's own
// Flecs' pushes that made no zone (Tracy not yet running, too deep, no memory): their pops end none.
// Trivial, so a thread that never meets Tracy keeps it with no allocation.
thread_local std::size_t untraced = 0;
// True while this thread makes or frees its own Here: the allocation hooks tell Tracy nothing of
// it, its free coming as the thread ends, perhaps after Tracy's state for the thread has gone.
thread_local bool quiet = false;
// NOLINTEND(cppcoreguidelines-avoid-non-const-global-variables)

struct Quietly {
    void operator()(Here* thread) const noexcept {
        quiet = true;
        std::default_delete<Here>{}(thread);
        quiet = false;
    }
};
thread_local std::unique_ptr<Here, Quietly>
    here;   // NOLINT(cppcoreguidelines-avoid-non-const-global-variables): each thread's own

// This thread's state, made the first time; null when there's no memory for it.
[[nodiscard]] auto this_thread() noexcept -> Here* {
    if (!here) {
        quiet = true;
        try {
            here.reset(std::make_unique<Here>().release());   // O1: its own deleter, quiet
        } catch (...) {                                       // E2: the caller says so, or a Flecs step goes untraced
            quiet = false;
            return nullptr;
        }
        quiet = false;
    }
    return here.get();
}

[[nodiscard]] auto begin(Here& thread, const ___tracy_source_location_data& source, bool flecs) noexcept -> Status {
    if (thread.depth >= thread.open.size()) { return Status::too_deep; }
    thread.open[thread.depth] = {.zone = ___tracy_emit_zone_begin(&source, 1), .flecs = flecs};   // I1: checked above
    ++thread.depth;
    return Status::ok;
}

[[nodiscard]] auto end(Here& thread, bool flecs) noexcept -> Status {
    if (thread.depth == 0 || thread.open[thread.depth - 1].flecs != flecs) {
        return Status::not_found;
    }   // I1: depth > 0
    --thread.depth;
    ___tracy_emit_zone_end(thread.open[thread.depth].zone);
    return Status::ok;
}

[[nodiscard]] auto traced_source(Here& thread, const char* file, std::size_t line, const char* name) noexcept
    -> const ___tracy_source_location_data* {
    for (const Traced& known : thread.traced) {
        if (known.name == name) { return known.source; }
        if (known.name == nullptr) { break; }
    }
    try {
        std::uint64_t location = 0;
        if (locations().find_or_add(name, file, static_cast<std::uint32_t>(line), location) != Status::ok) {
            return nullptr;
        }
        const auto* source = locations().source(location);
        for (Traced& slot : thread.traced) {
            if (slot.name == nullptr) {
                slot = {.name = name, .source = source};
                break;
            }
        }
        return source;
    } catch (...) {   // E2: a Flecs callback never throws; its step goes untraced
        return nullptr;
    }
}

void trace_push(const char* file, std::size_t line, const char* name) noexcept {
    const Inside tracy;
    Here* const thread = tracy ? this_thread() : nullptr;
    const ___tracy_source_location_data* source =
        thread == nullptr ? nullptr : traced_source(*thread, file, line, name);
    if (source == nullptr || begin(*thread, *source, true) != Status::ok) { ++untraced; }
}

void trace_pop(const char* /*file*/, std::size_t /*line*/, const char* /*name*/) noexcept {
    if (untraced > 0) {
        --untraced;
        return;
    }
    const Inside tracy;
    if (tracy && here) { static_cast<void>(end(*here, true)); }   // E3: a push made a zone, so its pop ends one
}

[[nodiscard]] constexpr auto pool_name(Pool pool) noexcept -> const char* {
    return pool == Pool::flecs ? "Flecs" : "loum";
}

// Each export starts Tracy, then calls it from inside an `Inside`: once Tracy has stopped, as the
// process exits, a call does nothing and says so with Status::ok, there being nothing to tell.
auto make_location(std::string_view name, std::uint64_t& out) -> Status {
    start();
    return locations().find_or_add(name, "", 0, out);
}

auto begin_zone(std::uint64_t location) -> Status {
    start();
    const auto* source = locations().source(location);
    if (source == nullptr) { return Status::bad_argument; }
    const Inside tracy;
    if (!tracy) { return Status::ok; }
    Here* const thread = this_thread();
    return thread == nullptr ? Status::out_of_memory : begin(*thread, *source, false);
}

auto end_zone() -> Status {
    start();
    const Inside tracy;
    if (!tracy) { return Status::ok; }
    return here ? end(*here, false) : Status::not_found;
}

auto mark_frame() -> Status {
    start();
    if (const Inside tracy; tracy) { ___tracy_emit_frame_mark(nullptr); }
    return Status::ok;
}

auto plot(std::uint64_t location, std::int64_t value) -> Status {
    start();
    const auto* source = locations().source(location);
    if (source == nullptr) { return Status::bad_argument; }
    if (const Inside tracy; tracy) {
        ___tracy_emit_plot_int(source->name, value);
    }   // its kept name, as a plot's must be
    return Status::ok;
}

auto name_thread(std::string_view name) -> Status {
    start();
    if (const Inside tracy; tracy) { ___tracy_set_thread_name(std::string{name}.c_str()); }   // Tracy copies it
    return Status::ok;
}

#endif

}   // namespace

#ifdef TRACY_ENABLE

// A relaxed look at `running` first: a Profile build whose Tracy never starts pays no shared write
// per allocation. Once a call goes in, `Inside` decides.
void allocated(const void* pointer, std::size_t size, Pool pool) noexcept {
    if (pointer == nullptr || quiet || !running.load(std::memory_order_relaxed)) { return; }
    if (const Inside tracy; tracy) {
        ___tracy_emit_memory_alloc_callstack_named(pointer, size, callstack, pool_name(pool));
    }
}

void freed(const void* pointer, Pool pool) noexcept {
    if (pointer == nullptr || quiet || !running.load(std::memory_order_relaxed)) { return; }
    if (const Inside tracy; tracy) { ___tracy_emit_memory_free_callstack_named(pointer, callstack, pool_name(pool)); }
}

void trace_flecs(ecs_os_api_t& api) noexcept {
    api.perf_trace_push_ = trace_push;
    api.perf_trace_pop_ = trace_pop;
}

// Never starts Tracy (decision 369: a loum_profile_* call does), so a Mosaic call before the start times nothing.
Zone::Zone(const ___tracy_source_location_data& source) noexcept {
    if (const Inside tracy; tracy) {
        zone_ = ___tracy_emit_zone_begin(&source, 1);
        begun_ = true;
    }
}

// Only a zone this one began: Tracy started meanwhile has none to end. Once stopped, Tracy is gone, so nothing.
Zone::~Zone() {
    if (!begun_) { return; }
    if (const Inside tracy; tracy) { ___tracy_emit_zone_end(zone_); }
}

#endif

}   // namespace loum::profile

extern "C" {

// Each export is Tracy's in the Profile build, LOUM_UNAVAILABLE in every other (decision 369).

// NOLINTNEXTLINE(readability-non-const-parameter): the header's signature, written in the Profile build
auto loum_profile_location(const char* name, std::int32_t name_length, std::uint64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        if (out == nullptr || !loum::profile::is_name(name, name_length)) { return loum::Status::bad_argument; }
        return loum::profile::make_location({name, static_cast<std::size_t>(name_length)}, *out);
#else
        static_cast<void>(name), static_cast<void>(name_length), static_cast<void>(out);
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_zone_begin(std::uint64_t location) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        return loum::profile::begin_zone(location);
#else
        static_cast<void>(location);
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_zone_end() -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        return loum::profile::end_zone();
#else
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_frame() -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        return loum::profile::mark_frame();
#else
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_plot(std::uint64_t location, std::int64_t value) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        return loum::profile::plot(location, value);
#else
        static_cast<void>(location), static_cast<void>(value);
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_thread_name(const char* name, std::int32_t name_length) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        if (!loum::profile::is_name(name, name_length)) { return loum::Status::bad_argument; }
        return loum::profile::name_thread({name, static_cast<std::size_t>(name_length)});
#else
        static_cast<void>(name), static_cast<void>(name_length);
        return loum::Status::unavailable;
#endif
    });
}

auto loum_profile_stop() -> loum_status {
    return loum::boundary([&]() -> loum::Status {
#ifdef TRACY_ENABLE
        loum::profile::stop();
        return loum::Status::ok;
#else
        return loum::Status::unavailable;
#endif
    });
}

}   // extern "C"
