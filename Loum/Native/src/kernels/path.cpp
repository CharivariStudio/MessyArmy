// loum_path.h: path grids as checked handles, and the searches on them (decision 420). The search itself is
// jpsw.cpp's; here are the handles, the argument checks and the locks. Like a save's buffers (save.cpp), a
// grid is reached through a table whose lock only the look-up takes, and is held for the length of each
// call, so a free on another thread can't take it away under a search.

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <span>
#include <utility>

#include "kernels/jpsw.hpp"
#include "loum_native.h"
#include "loum_path.h"
#include "status.hpp"

namespace loum::path {

namespace {

// A grid and the one search's worth of state that goes with it: a search writes that state, so each
// takes the lock, and searches of one grid run one after the other.
struct Held {
    Grid grid;
    Search search;
    std::mutex lock;
};

// Every live grid. A handle is never used twice, so a stale one can't reach another's memory.
class Grids {
public:
    [[nodiscard]] auto add(std::shared_ptr<Held> held) -> loum_path_grid {
        const std::scoped_lock lock{mutex_};
        const loum_path_grid handle = next_;
        live_.emplace(handle, std::move(held));
        ++next_;
        return handle;
    }

    [[nodiscard]] auto remove(loum_path_grid handle) -> Status {
        std::shared_ptr<Held> last;   // declared before the lock: the memory goes after it's released
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        if (found == live_.end()) { return Status::bad_grid; }
        last = std::move(found->second);
        live_.erase(found);
        return Status::ok;
    }

    // The grid, or null for a handle that isn't live. A1: a look-up and a count, no allocation.
    [[nodiscard]] auto find(loum_path_grid handle) -> std::shared_ptr<Held> {
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        return found == live_.end() ? nullptr : found->second;
    }

private:
    std::mutex mutex_;
    std::map<loum_path_grid, std::shared_ptr<Held>> live_;
    loum_path_grid next_ = 1;   // no handle is 0
};

// Never freed: another thread may still be in a call as the process exits. Throws std::bad_alloc the
// first time, so it's only called inside `boundary`.
auto grids() -> Grids& {
    // O1: owned by nothing on purpose
    static auto* const kept = new Grids{};   // NOLINT(cppcoreguidelines-owning-memory)
    return *kept;
}

[[nodiscard]] constexpr auto is_side(std::int32_t side) noexcept -> bool {
    return side >= 1 && side <= LOUM_PATH_MAX_SIDE;
}

}   // namespace

}   // namespace loum::path

extern "C" {

auto loum_path_grid_new(std::int32_t width, std::int32_t height, const std::uint8_t* costs, std::int64_t length,
                        loum_path_grid* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || costs == nullptr || !loum::path::is_side(width) || !loum::path::is_side(height) ||
            length != std::int64_t{width} * height) {
            return loum::Status::bad_argument;
        }
        loum::path::Grid made{width, height, std::span{costs, static_cast<std::size_t>(length)}};
        const std::size_t tiles = made.tiles();
        auto held = std::make_shared<loum::path::Held>(std::move(made), loum::path::Search{tiles});
        *out = loum::path::grids().add(std::move(held));
        return loum::Status::ok;
    });
}

auto loum_path_grid_free(loum_path_grid grid) -> loum_status {
    return loum::boundary([&]() -> loum::Status { return loum::path::grids().remove(grid); });
}

auto loum_path_route(loum_path_grid grid, std::int32_t from, std::int32_t goal, std::int32_t* tiles,
                     std::int32_t capacity, std::int32_t* count, std::int64_t* cost) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::path::grids().find(grid);
        if (!held) { return loum::Status::bad_grid; }
        if (count == nullptr || cost == nullptr || capacity < 0 || (tiles == nullptr && capacity != 0) ||
            !held->grid.holds(from) || !held->grid.holds(goal)) {
            return loum::Status::bad_argument;
        }
        const std::scoped_lock searching{held->lock};
        const loum::path::Tile start = held->grid.tile_at(from);
        const loum::path::Tile end = held->grid.tile_at(goal);
        *count = 0;
        *cost = 0;
        if (!held->search.find(held->grid, start, end)) { return loum::Status::ok; }
        *cost = held->search.cost(end);
        *count = held->search.route(held->grid, start, end, std::span{tiles, static_cast<std::size_t>(capacity)});
        return loum::Status::ok;
    });
}

auto loum_path_next_waypoint(loum_path_grid grid, std::int32_t from, std::int32_t goal, std::int32_t* next)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::path::grids().find(grid);
        if (!held) { return loum::Status::bad_grid; }
        if (next == nullptr || !held->grid.holds(from) || !held->grid.holds(goal)) {
            return loum::Status::bad_argument;
        }
        const std::scoped_lock searching{held->lock};
        const loum::path::Tile start = held->grid.tile_at(from);
        const loum::path::Tile end = held->grid.tile_at(goal);
        *next = held->search.find(held->grid, start, end) ? held->grid.index_of(held->search.first_leg(start, end))
                                                          : LOUM_PATH_NO_TILE;
        return loum::Status::ok;
    });
}

}   // extern "C"
