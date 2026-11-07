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

#ifdef FLECS_REST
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

#ifdef FLECS_REST

namespace {

constexpr int reply_ok = 200;

// Decision 359: only what reads. Flecs' REST also answers `stats/`, whose module x2 imports (the
// world has none to read before, and Flecs would crash on it), and `commands/capture` and
// `commands/frame/`, which write the world through a GET. `path` is the request's, its leading
// '/' dropped, up to its parameters.
[[nodiscard]] auto reads(std::string_view path) noexcept -> bool {
    constexpr std::array<std::string_view, 6> prefixes{"entity/",    "component/", "type_info/",
                                                       "components", "queries",    "tables"};
    return path == "query" || path == "world" ||
           std::ranges::any_of(prefixes, [&](std::string_view prefix) -> bool { return path.starts_with(prefix); });
}

// Flecs' `/query` swaps the process' log function while it runs: two worlds answering at once on
// two threads would leave it swapped. Requests are rare, so one at a time in the process.
std::mutex rest_requests;   // NOLINT(cppcoreguidelines-avoid-non-const-global-variables): one lock for the process, as
                            // Flecs' log is one

}   // namespace

auto Explorer::open(ecs_world_t& world, std::unique_ptr<Explorer>& out) -> Status {
    auto explorer = std::make_unique<Explorer>(Key{});
    const ecs_http_server_desc_t behind{};   // no port, never started: no socket, no thread; no cache
    explorer->rest_.reset(ecs_rest_server_init(&world, &behind));
    if (!explorer->rest_) { return Status::out_of_memory; }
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

#else

// Decision 363: a release build has no REST server, nor Flecs' HTTP code.
auto Explorer::open(ecs_world_t& /*world*/, std::unique_ptr<Explorer>& /*out*/) -> Status {
    return Status::unavailable;
}

void Explorer::request(std::string_view /*request*/, std::int32_t& code, std::size_t& length) {
    reply_.clear();   // not reached: no Explorer is ever opened; an empty 404 if it were
    replied_ = true;
    code = not_found;
    length = 0;
}

#endif

}   // namespace loum::ecs
