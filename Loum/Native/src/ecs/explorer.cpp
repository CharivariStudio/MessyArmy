// explorer.hpp: the REST server behind Loum's front, what it answers, and its release build's absence.

#include "explorer.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <string>
#include <string_view>

#include "flecs.h"

#if defined(FLECS_REST) && defined(FLECS_STATS)
#include <array>
#include <mutex>
#include <utility>
#endif

#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

namespace {

constexpr int not_found = 404;

}   // namespace

auto Explorer::is_valid(std::string_view request) noexcept -> bool {
    constexpr char first_printable = '!';   // a space ends the target in a request line
    constexpr char last_printable = '~';
    if (request.empty() || request.size() > LOUM_EXPLORER_MAX_REQUEST || request.front() != '/') { return false; }
    // Flecs' parser writes each '?', '&' and '=' into arrays of LOUM_EXPLORER_MAX_PARAMS, unchecked.
    const auto marks = std::ranges::count_if(
        request, [](char character) -> bool { return character == '?' || character == '&' || character == '='; });
    return marks <= LOUM_EXPLORER_MAX_PARAMS && std::ranges::all_of(request, [](char character) -> bool {
               return character >= first_printable && character <= last_printable;
           });
}

void Explorer::take(std::span<char> out) noexcept {
    const auto copied = static_cast<std::ptrdiff_t>(std::min(out.size(), reply_.size()));
    std::ranges::copy(reply_.begin(), reply_.begin() + copied, out.begin());
    reply_.clear();
    replied_ = false;
}

#if defined(FLECS_REST) && defined(FLECS_STATS)

namespace {

constexpr int reply_ok = 200;

// Decision 359: only what reads. Flecs' REST also answers `commands/capture` and
// `commands/frame/`, which write the world through a GET. `stats/` reads the statistics module
// every dev world imports at its creation (decision 367). `path` is the request's, its leading '/'
// dropped, up to its parameters.
[[nodiscard]] auto reads(std::string_view path) noexcept -> bool {
    constexpr std::array<std::string_view, 7> prefixes{"entity/", "component/", "type_info/", "components",
                                                       "queries", "tables",     "stats/"};
    return path == "query" || path == "world" ||
           std::ranges::any_of(prefixes, [&](std::string_view prefix) -> bool { return path.starts_with(prefix); });
}

// Flecs' `/query` swaps the process' log function while it runs: two worlds answering at once on
// two threads would leave it swapped. Requests are rare, so one at a time in the process.
std::mutex rest_requests;   // NOLINT(cppcoreguidelines-avoid-non-const-global-variables): one lock for the process, as
                            // Flecs' log is one

}   // namespace

void Explorer::prepare(ecs_world_t& world) noexcept {
    // Decision 367: Flecs defines a module's ids from process-wide variables, the last world's, so
    // every dev world imports its statistics at the same point. Their systems run only in a
    // serving sim's frames. E3: the module's id is Flecs' own (ecs_id(FlecsStats)).
    (void)ecs_import_c(&world, FlecsStatsImport, "FlecsStats");
    // Decision 368: the pipeline monitor times the sync points between Flecs' systems, its
    // statistics' own only, and allocates a scratch copy every frame: its systems, the children of
    // its component, are off. Deferred, so none moves out of the table being walked (O5: the walk
    // has no early exit, so the end below is always reached).
    ecs_defer_begin(&world);
    ecs_iter_t monitors = ecs_children(&world, ecs_id(EcsPipelineStats));
    while (ecs_children_next(&monitors)) {
        for (const ecs_entity_t monitor : std::span{monitors.entities, static_cast<std::size_t>(monitors.count)}) {
            ecs_enable(&world, monitor, false);
        }
    }
    ecs_defer_end(&world);
}

void Explorer::abandon_frame(ecs_world_t& world) noexcept {
    ecs_frame_end(&world);
}

auto Explorer::open(ecs_world_t& world, std::int32_t frame_us, std::unique_ptr<Explorer>& out) -> Status {
    constexpr ecs_ftime_t micros = 1'000'000;
    auto explorer = std::make_unique<Explorer>(Key{});
    const ecs_http_server_desc_t behind{};   // no port, never started: no socket, no thread; no cache
    explorer->rest_.reset(ecs_rest_server_init(&world, &behind));
    if (!explorer->rest_) { return Status::out_of_memory; }
    explorer->frame_ = static_cast<ecs_ftime_t>(frame_us) / micros;
    out = std::move(explorer);
    return Status::ok;
}

void Explorer::request(std::string_view request, std::int32_t& code, std::size_t& length) {
    const std::string target{request};                 // Flecs wants it NUL-terminated
    const std::size_t parameters = target.find('?');   // npos for none: the path is the rest
    const std::string_view path =
        std::string_view{target}.substr(1, parameters == std::string::npos ? parameters : parameters - 1);
    reply_.clear();
    replied_ = true;
    if (!reads(path)) {
        code = not_found;
        reply_ = R"json({"error": "not something the Explorer reads (decision 359)"})json";
        length = reply_.size();
        return;
    }
    ecs_http_reply_t answered{};
    answered.code = reply_ok;
    {
        const std::scoped_lock lock{rest_requests};
        // E3: the reply's code says how it went, and is handed on as it is.
        (void)ecs_http_server_request(rest_.get(), "GET", target.c_str(), nullptr, &answered);
    }
    code = answered.code;
    ecs_strbuf_reset(&answered.headers);   // Flecs' extra headers: the front writes its own
    // The body taken out of Flecs' buffer: the copy may throw, so the buffer is freed either way.
    const std::unique_ptr<char, ecs_os_api_free_t> body{ecs_strbuf_get(&answered.body), ecs_os_api.free_};
    if (body) { reply_.assign(body.get()); }
    length = reply_.size();
}

auto Explorer::begin_frame(ecs_world_t& world) noexcept -> Status {
    if (framing_) { return Status::already_exists; }
    // E3: the frame's length (decisions 364 and 372), Flecs' measure or ours, is read back by end_frame.
    (void)ecs_frame_begin(&world, frame_);
    framing_ = true;
    return Status::ok;
}

auto Explorer::end_frame(ecs_world_t& world) noexcept -> Status {
    if (!framing_) { return Status::not_found; }
    // The world's own pipeline holds Flecs' systems only, its statistics' and timers' (no Flecs
    // system of ours, the trials' rules), run on this thread.
    ecs_run_pipeline(&world, 0, ecs_get_world_info(&world)->delta_time);
    ecs_frame_end(&world);
    framing_ = false;
    return Status::ok;
}

#else

// Decision 365: a release build has no statistics to prepare, and no frame to end.
void Explorer::prepare(ecs_world_t& /*world*/) noexcept {}

void Explorer::abandon_frame(ecs_world_t& /*world*/) noexcept {}

// Decision 363: a release build has no REST server, nor Flecs' HTTP code.
auto Explorer::open(ecs_world_t& /*world*/, std::int32_t /*frame_us*/, std::unique_ptr<Explorer>& /*out*/) -> Status {
    return Status::unavailable;
}

void Explorer::request(std::string_view /*request*/, std::int32_t& code, std::size_t& length) {
    reply_.clear();   // not reached: no Explorer is ever opened; an empty 404 if it were
    replied_ = true;
    code = not_found;
    length = 0;
}

// Not reached either: a release build has no frame to open (decision 365).
auto Explorer::begin_frame(ecs_world_t& /*world*/) noexcept -> Status {
    framing_ = false;
    return Status::unavailable;
}

auto Explorer::end_frame(ecs_world_t& /*world*/) noexcept -> Status {
    framing_ = false;
    return Status::unavailable;
}

#endif

}   // namespace loum::ecs
