// loum_path.h: path grids as checked handles, and the searches on them (decisions 415 and 420). The search
// itself is jpsw.cpp's; here are the handles, the argument checks and the locks. Like a save's buffers
// (save.cpp), a grid is reached through a table whose lock only the look-up takes, and is held for the length
// of each call, so a free on another thread can't take it away under a search.

#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

#include "kernels/jpsw.hpp"
#include "loum_native.h"
#include "loum_path.h"
#include "status.hpp"

namespace loum::path {

namespace {

// A grid and the searches' worth of state that go with it (decision 415): a search writes one of them, so
// each takes one that's free for its length, and as many searches of one grid run at once as it has. The
// grid itself is only read. Which state a search runs on changes nothing it gives: a state is set again
// before it's read (jpsw.hpp).
class Held {
public:
    // `searches` is at least 1: checked by the caller. Throws std::bad_alloc: only made inside `boundary`.
    Held(Grid grid, std::size_t searches) : grid_{std::move(grid)} {
        searches_.reserve(searches);
        free_.reserve(searches);   // A1: giving one back never allocates
        for (std::size_t place = 0; place < searches; ++place) {
            searches_.emplace_back(grid_.tiles());
            free_.push_back(place);
        }
    }

    // True for `index`, a tile's place row by row, when the grid has one there.
    [[nodiscard]] auto holds(std::int32_t index) const noexcept -> bool { return grid_.holds(index); }

    // Runs `use` on the grid and one of its searches, no other call's for that long: this waits while every
    // one is taken. O2 and O3: `use` gets both for the length of the call and keeps neither. Neither `use`
    // nor `give` can throw, so the search is given back on every path. Only called inside `boundary`:
    // `take`'s lock, when it fails, throws before anything is taken.
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const Grid&, Search&>
    [[nodiscard]] auto search(Use&& use) -> Status {
        const std::size_t place = take();
        // I1: `take` gives places of `searches_` only; any other is refused, never read.
        const Status status =
            place < searches_.size() ? std::forward<Use>(use)(grid_, searches_[place]) : Status::failed;
        give(place);
        return status;
    }

private:
    [[nodiscard]] auto take() -> std::size_t {
        std::unique_lock waiting{lock_};
        freed_.wait(waiting, [this]() -> bool { return !free_.empty(); });
        const std::size_t place = free_.back();
        free_.pop_back();
        return place;
    }

    // E2: noexcept on purpose. A mutex that locked in `take` and can't be locked here is a broken process:
    // stopping it beats losing a search for good, which would leave every later call of the grid waiting.
    auto give(std::size_t place) noexcept -> void {
        {
            const std::scoped_lock giving{lock_};
            free_.push_back(place);   // A1: room for every place was reserved
        }
        freed_.notify_one();
    }

    Grid grid_;
    std::vector<Search> searches_;    // each written by one search at a time
    std::vector<std::size_t> free_;   // the places in `searches_` no search holds
    std::mutex lock_;                 // guards `free_`
    std::condition_variable freed_;   // a search given back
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

[[nodiscard]] constexpr auto is_searches(std::int32_t searches) noexcept -> bool {
    return searches >= 1 && searches <= LOUM_PATH_MAX_SEARCHES;
}

}   // namespace

}   // namespace loum::path

extern "C" {

auto loum_path_grid_new(std::int32_t width, std::int32_t height, const std::uint8_t* costs, std::int64_t length,
                        std::int32_t searches, loum_path_grid* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || costs == nullptr || !loum::path::is_side(width) || !loum::path::is_side(height) ||
            !loum::path::is_searches(searches) || length != std::int64_t{width} * height) {
            return loum::Status::bad_argument;
        }
        loum::path::Grid made{width, height, std::span{costs, static_cast<std::size_t>(length)}};
        auto held = std::make_shared<loum::path::Held>(std::move(made), static_cast<std::size_t>(searches));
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
            !held->holds(from) || !held->holds(goal)) {
            return loum::Status::bad_argument;
        }
        return held->search([&](const loum::path::Grid& map, loum::path::Search& search) noexcept -> loum::Status {
            const loum::path::Tile start = map.tile_at(from);
            const loum::path::Tile end = map.tile_at(goal);
            *count = 0;
            *cost = 0;
            if (!search.find(map, start, end)) { return loum::Status::ok; }
            *cost = search.cost(end);
            *count = search.route(map, start, end, std::span{tiles, static_cast<std::size_t>(capacity)});
            return loum::Status::ok;
        });
    });
}

auto loum_path_next_waypoint(loum_path_grid grid, std::int32_t from, std::int32_t goal, std::int32_t* next)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::path::grids().find(grid);
        if (!held) { return loum::Status::bad_grid; }
        if (next == nullptr || !held->holds(from) || !held->holds(goal)) { return loum::Status::bad_argument; }
        return held->search([&](const loum::path::Grid& map, loum::path::Search& search) noexcept -> loum::Status {
            const loum::path::Tile start = map.tile_at(from);
            const loum::path::Tile end = map.tile_at(goal);
            *next = search.find(map, start, end) ? map.index_of(search.first_leg(start, end)) : LOUM_PATH_NO_TILE;
            return loum::Status::ok;
        });
    });
}

}   // extern "C"
