// The Flecs Explorer's REST server for one world (decisions 261 and 357 to 367): Flecs' REST
// handlers with no socket of their own. Loum's front (C#, decision 362) listens and hands each GET
// here, on the world's thread between two ticks; only what reads is answered (decision 359). Flecs'
// statistics run in the frames a serving sim opens around its ticks (decision 358). A release
// build compiles Flecs' REST, HTTP and statistics code out (decisions 363 and 365): there, `open`
// is Status::unavailable and nothing else is reached.

#ifndef LOUM_ECS_EXPLORER_HPP
#define LOUM_ECS_EXPLORER_HPP

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>

#include "flecs.h"

#include "status.hpp"

namespace loum::ecs {

// Whether this build has Flecs' REST server and statistics: a release build's library doesn't
// (decisions 363 and 365).
#if defined(FLECS_REST) && defined(FLECS_STATS)
inline constexpr bool explorer_built = true;
#else
inline constexpr bool explorer_built = false;
#endif

class Explorer {
    // Only `open` makes one, through std::make_unique (O1), which needs a public constructor.
    struct Key {
        explicit Key() = default;
    };

public:
    explicit Explorer(Key /*key*/) noexcept {}

    // What a world needs to serve later, done as it's made, before any entity of ours: Flecs'
    // statistics (decisions 367 and 368). Nothing in a release build.
    static void prepare(ecs_world_t& world) noexcept;

    // Ends `world`'s frame, which a failed tick left open, without Flecs' systems: the world is
    // being freed (O5). Nothing in a release build, which opens none.
    static void abandon_frame(ecs_world_t& world) noexcept;

    // A REST server for `world`, which must outlive it (its WorldState owns it), its frames
    // `frame_us` long, or measured by Flecs for 0 (decision 372). Status::unavailable in a release
    // build. Throws std::bad_alloc: only called inside `boundary`.
    [[nodiscard]] static auto open(ecs_world_t& world, std::int32_t frame_us, std::unique_ptr<Explorer>& out) -> Status;

    // Whether `request` is a GET target Flecs' parser takes whole: "/" and a path, its parameters
    // no more than its arrays hold, printable ASCII but a space.
    [[nodiscard]] static auto is_valid(std::string_view request) noexcept -> bool;

    // Answers one GET whose target `is_valid`, on the world's thread outside any loop: its HTTP
    // status in `code`, its body's size in `length`, the body kept for `take`. Throws
    // std::bad_alloc, and std::system_error from the lock on Flecs' REST calls: only called inside
    // `boundary`.
    void request(std::string_view request, std::int32_t& code, std::size_t& length);

    // The size of the body kept by the last `request`, none once taken.
    [[nodiscard]] auto waiting() const noexcept -> std::optional<std::size_t> {
        return replied_ ? std::optional{reply_.size()} : std::nullopt;
    }

    // Copies the kept body into `out`, at least `waiting()` long, and forgets it.
    void take(std::span<char> out) noexcept;

    // Opens `world`'s frame for Flecs' statistics, its length measured by Flecs on the wall clock
    // (decision 364): Status::already_exists while one is open. On the world's thread, outside any
    // loop.
    [[nodiscard]] auto begin_frame(ecs_world_t& world) noexcept -> Status;

    // Runs Flecs' statistics systems, then closes the frame: Status::not_found when none is open.
    [[nodiscard]] auto end_frame(ecs_world_t& world) noexcept -> Status;

    // Whether a frame is open.
    [[nodiscard]] auto framing() const noexcept -> bool { return framing_; }

    Explorer(const Explorer&) = delete;
    Explorer(Explorer&&) = delete;
    auto operator=(const Explorer&) -> Explorer& = delete;
    auto operator=(Explorer&&) -> Explorer& = delete;
    ~Explorer() = default;

private:
#if defined(FLECS_REST) && defined(FLECS_STATS)
    struct RestFini {
        void operator()(ecs_http_server_t* server) const noexcept { ecs_rest_server_fini(server); }
    };
    std::unique_ptr<ecs_http_server_t, RestFini> rest_;
    ecs_ftime_t frame_ = 0;   // each frame's length in seconds, 0 for Flecs to measure it (decision 372)
#endif
    std::string reply_;   // the last reply's body, until taken
    bool replied_ = false;
    bool framing_ = false;   // between begin_frame and end_frame
};

}   // namespace loum::ecs

#endif   // LOUM_ECS_EXPLORER_HPP
