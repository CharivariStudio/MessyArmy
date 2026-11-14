// loum_mosaic.h: mosaics as checked handles, and the searches on them (decisions 415 and 429). The tables and the
// search are mosaic.cpp's; here are the handles, the argument checks and the locks, as path.cpp has them for a
// path grid: a mosaic is reached through a table whose lock only the look-up takes, and is held for the length of
// each call, so a free on another thread can't take it away under a search. And an edit's turn (decision 432): it
// holds the mosaic's own lock from the moment no search runs until its tables are rebuilt, so none reads them
// meanwhile, whoever calls.

#include <algorithm>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <memory>
#include <mutex>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

#include "kernels/mosaic.hpp"
#include "loum_mosaic.h"
#include "loum_native.h"
#include "status.hpp"

namespace loum::mosaic {

namespace {

// A mosaic and the searches' worth of state that go with it (decision 415): a search writes one of them, so each
// takes one that's free for its length, and as many searches of one mosaic run at once as it has. The tables are
// only read, but by an edit, which waits until every state is free and keeps the lock the states are taken under
// until it's done: a search holds a state for as long as it reads the tables, and whatever else reads them
// (`read`) holds that lock, so nothing reads tables being rebuilt. Which state a search runs on changes nothing it
// gives (mosaic.hpp).
class Held {
public:
    // `searches` is at least 1: checked by the caller. Throws std::bad_alloc: only made inside `boundary`.
    Held(Mosaic tables, std::size_t searches) : tables_{std::move(tables)} {
        searches_.reserve(searches);
        free_.reserve(searches);   // A1: giving one back never allocates
        for (std::size_t place = 0; place < searches; ++place) {
            searches_.emplace_back(tables_.most_nodes());
            free_.push_back(place);
        }
    }

    // True for `kind`, a kind's place, when the mosaic has it. No lock: an edit changes neither the kinds nor the
    // map's sides.
    [[nodiscard]] auto has(std::int32_t kind) const noexcept -> bool {
        return kind >= 0 && static_cast<std::size_t>(kind) < tables_.kinds();
    }
    [[nodiscard]] auto width() const noexcept -> std::int32_t { return tables_.width(); }
    [[nodiscard]] auto height() const noexcept -> std::int32_t { return tables_.height(); }
    [[nodiscard]] auto kinds() const noexcept -> std::size_t { return tables_.kinds(); }
    // True when `point` is on the map.
    [[nodiscard]] auto holds(Point point) const noexcept -> bool {
        return point.across >= 0 && point.down >= 0 && point.across / LOUM_MOSAIC_MILLI < tables_.width() &&
               point.down / LOUM_MOSAIC_MILLI < tables_.height();
    }

    // Runs `use` on the hierarchy of `kind`, which the mosaic has: for what only reads the tables, and not for
    // long. Under the lock, so no edit rebuilds them meanwhile. O2 and O3: lent for the length of the call. Only
    // called inside `boundary`: the lock, when it fails, throws.
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const Hierarchy&>
    [[nodiscard]] auto read(std::int32_t kind, Use&& use) -> Status {
        const std::scoped_lock reading{lock_};
        return tables_.with(static_cast<std::size_t>(kind), std::forward<Use>(use));   // I2: `has` said so
    }

    // `Mosaic::edit`, once no search runs, and with none starting before it's done (decision 432). Each state is
    // then made to fit the tables, with nothing remembered. Throws std::bad_alloc, the mosaic then spoiled: only
    // called inside `boundary`. The searches it held back are woken on every path.
    auto edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs) -> void {
        try {
            turn(first, columns, rows, costs);
        } catch (...) {
            freed_.notify_all();
            throw;
        }
        freed_.notify_all();
    }

    // Runs `use` on the hierarchy of `kind` and one of the searches, no other call's for that long: this waits
    // while every one is taken. O2 and O3: `use` gets both for the length of the call and keeps neither. Neither
    // `use` nor `give` can throw, so the search is given back on every path. Only called inside `boundary`:
    // `take`'s lock, when it fails, throws before anything is taken.
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const Hierarchy&, Search&>
    [[nodiscard]] auto search(std::int32_t kind, Use&& use) -> Status {
        const std::size_t place = take();
        // I1: `take` gives places of `searches_` only; any other is refused, never read.
        const Status status = place < searches_.size() ? tables_.with(
                                                             static_cast<std::size_t>(kind),
                                                             [&](const Hierarchy& map) noexcept -> Status {
                                                                 return std::forward<Use>(use)(map, searches_[place]);
                                                             })
                                                       : Status::failed;
        give(place);
        return status;
    }

private:
    // The edit's turn: from the moment it asks, no search takes a state, so its wait for those running to end is
    // no longer than they are, however many threads search; then it keeps the lock a state is taken under until
    // the tables are rebuilt and every state fits them.
    auto turn(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs) -> void {
        std::unique_lock waiting{lock_};
        ++editors_;
        freed_.wait(waiting, [this]() -> bool { return free_.size() == searches_.size(); });
        --editors_;
        try {
            tables_.edit(first, columns, rows, costs);
            for (Search& search : searches_) { search.fit(tables_.most_nodes()); }
        } catch (...) {
            // Out of memory part-way: the tables may be half rebuilt, or a state too small for them. Spoiled, no
            // leaf is crossed, so neither is read. T1: no test can make the allocation fail; what a spoiled mosaic
            // answers is tested on `Mosaic::spoil` itself (mosaic_tests.cpp).
            tables_.spoil();
            throw;
        }
    }

    [[nodiscard]] auto take() -> std::size_t {
        std::unique_lock waiting{lock_};
        // Not while an edit waits its turn: a search asked after an edit runs after it (loum_mosaic.h).
        freed_.wait(waiting, [this]() -> bool { return editors_ == 0 && !free_.empty(); });
        const std::size_t place = free_.back();
        free_.pop_back();
        return place;
    }

    // E2: noexcept on purpose, as path.cpp's: a mutex that locked in `take` and can't be locked here is a broken
    // process, and stopping it beats losing a search for good.
    auto give(std::size_t place) noexcept -> void {
        {
            const std::scoped_lock giving{lock_};
            free_.push_back(place);   // A1: room for every place was reserved
        }
        freed_.notify_all();   // a search waits for one state, an edit for them all
    }

    Mosaic tables_;
    std::vector<Search> searches_;    // each written by one search at a time
    std::vector<std::size_t> free_;   // the places in `searches_` no search holds
    std::mutex lock_;                 // guards `free_` and `editors_`, and the tables against an edit
    std::condition_variable freed_;   // a search given back, or an edit done
    std::size_t editors_ = 0;         // the edits waiting their turn: no search starts while there's one
};

// Every live mosaic. A handle is never used twice, so a stale one can't reach another's memory.
class Mosaics {
public:
    [[nodiscard]] auto add(std::shared_ptr<Held> held) -> loum_mosaic {
        const std::scoped_lock lock{mutex_};
        const loum_mosaic handle = next_;
        live_.emplace(handle, std::move(held));
        ++next_;
        return handle;
    }

    [[nodiscard]] auto remove(loum_mosaic handle) -> Status {
        std::shared_ptr<Held> last;   // declared before the lock: the memory goes after it's released
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        if (found == live_.end()) { return Status::bad_mosaic; }
        last = std::move(found->second);
        live_.erase(found);
        return Status::ok;
    }

    // The mosaic, or null for a handle that isn't live. A1: a look-up and a count, no allocation.
    [[nodiscard]] auto find(loum_mosaic handle) -> std::shared_ptr<Held> {
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        return found == live_.end() ? nullptr : found->second;
    }

private:
    std::mutex mutex_;
    std::map<loum_mosaic, std::shared_ptr<Held>> live_;
    loum_mosaic next_ = 1;   // no handle is 0
};

// Never freed: another thread may still be in a call as the process exits. Throws std::bad_alloc the first time,
// so it's only called inside `boundary`.
auto mosaics() -> Mosaics& {
    // O1: owned by nothing on purpose
    static auto* const kept = new Mosaics{};   // NOLINT(cppcoreguidelines-owning-memory)
    return *kept;
}

[[nodiscard]] constexpr auto is_side(std::int32_t side) noexcept -> bool {
    return side >= 1 && side <= LOUM_MOSAIC_MAX_SIDE;
}

// The two ends of a route as the ABI gives them, with the room for its turns.
struct Asked {
    Point from;
    Point goal;
    std::int32_t* into = nullptr;
    std::int32_t capacity = 0;
};

// `asked` checked against `held`'s map: both points on it, and the room for the turns what it says. B2: before a
// search's state is taken, which may wait for one, so a call that can't be answered is refused at once; and
// without the lock, a map's sides never changing.
[[nodiscard]] auto check(const Held& held, const Asked& asked) noexcept -> Status {
    const bool fine = asked.capacity >= 0 && (asked.into != nullptr || asked.capacity == 0) && held.holds(asked.from) &&
                      held.holds(asked.goal);
    return fine ? Status::ok : Status::bad_argument;
}

// The room for `asked`'s turns, two int32 each.
[[nodiscard]] auto room(const Asked& asked) noexcept -> std::span<std::int32_t> {
    return std::span{asked.into, static_cast<std::size_t>(asked.capacity) * 2};   // B2: checked by `check`
}

}   // namespace

}   // namespace loum::mosaic

extern "C" {

auto loum_mosaic_new(std::int32_t width, std::int32_t height, std::int32_t kinds, const std::uint8_t* costs,
                     std::int64_t length, const std::uint16_t* footprints, std::int32_t searches, loum_mosaic* out)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        // Decision 429: the footprints have their place in the call; until the sub-tile leaves (m5b) none is read,
        // so any is refused rather than silently ignored.
        if (out == nullptr || costs == nullptr || footprints != nullptr || !loum::mosaic::is_side(width) ||
            !loum::mosaic::is_side(height) || kinds < 1 || kinds > LOUM_MOSAIC_MAX_KINDS || searches < 1 ||
            searches > LOUM_MOSAIC_MAX_SEARCHES || length != std::int64_t{width} * height * kinds) {
            return loum::Status::bad_argument;
        }
        loum::mosaic::Mosaic made{width, height, kinds, std::span{costs, static_cast<std::size_t>(length)}};
        auto held = std::make_shared<loum::mosaic::Held>(std::move(made), static_cast<std::size_t>(searches));
        *out = loum::mosaic::mosaics().add(std::move(held));
        return loum::Status::ok;
    });
}

auto loum_mosaic_free(loum_mosaic mosaic) -> loum_status {
    return loum::boundary([&]() -> loum::Status { return loum::mosaic::mosaics().remove(mosaic); });
}

auto loum_mosaic_edit(loum_mosaic mosaic, std::int32_t left, std::int32_t top, std::int32_t width, std::int32_t height,
                      const std::uint8_t* costs, std::int64_t length, const std::uint16_t* footprints) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        // B2: the rectangle whole on the map, each sum in 64 bits; the footprints as loum_mosaic_new takes them.
        if (costs == nullptr || footprints != nullptr || left < 0 || top < 0 || width < 1 || height < 1 ||
            std::int64_t{left} + width > held->width() || std::int64_t{top} + height > held->height() ||
            length != std::int64_t{width} * height * static_cast<std::int64_t>(held->kinds())) {
            return loum::Status::bad_argument;
        }
        held->edit(loum::mosaic::Spot{.across = left, .down = top}, width, height,
                   std::span{costs, static_cast<std::size_t>(length)});
        return loum::Status::ok;
    });
}

auto loum_mosaic_rebuilt(loum_mosaic mosaic, std::int32_t kind, std::int32_t* tiles, std::int64_t* tiles_ns,
                         std::int64_t* whole_ns) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (tiles == nullptr || tiles_ns == nullptr || whole_ns == nullptr || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            const loum::mosaic::Rebuilt rebuilt = map.rebuilt();
            *tiles = rebuilt.tiles;
            *tiles_ns = rebuilt.tiles_ns;
            *whole_ns = rebuilt.whole_ns;
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_way_on(loum_mosaic mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                        std::int32_t goal_x, std::int32_t goal_y, std::int32_t* turns, std::int32_t capacity,
                        std::int32_t* count) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const loum::mosaic::Asked asked{.from = {.across = from_x, .down = from_y},
                                        .goal = {.across = goal_x, .down = goal_y},
                                        .into = turns,
                                        .capacity = capacity};
        if (const loum::Status checked = loum::mosaic::check(*held, asked); checked != loum::Status::ok) {
            return checked;
        }
        return held->search(
            kind, [&](const loum::mosaic::Hierarchy& map, loum::mosaic::Search& search) noexcept -> loum::Status {
                *count = search.way_on(map, static_cast<std::size_t>(kind), asked.from, asked.goal,
                                       loum::mosaic::room(asked));
                return loum::Status::ok;
            });
    });
}

auto loum_mosaic_route(loum_mosaic mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                       std::int32_t goal_x, std::int32_t goal_y, std::int32_t* points, std::int32_t capacity,
                       std::int32_t* count, std::int64_t* cost) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || cost == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const loum::mosaic::Asked asked{.from = {.across = from_x, .down = from_y},
                                        .goal = {.across = goal_x, .down = goal_y},
                                        .into = points,
                                        .capacity = capacity};
        if (const loum::Status checked = loum::mosaic::check(*held, asked); checked != loum::Status::ok) {
            return checked;
        }
        return held->search(
            kind, [&](const loum::mosaic::Hierarchy& map, loum::mosaic::Search& search) noexcept -> loum::Status {
                *count = search.route(map, static_cast<std::size_t>(kind), asked.from, asked.goal,
                                      loum::mosaic::room(asked), *cost);
                return loum::Status::ok;
            });
    });
}

auto loum_mosaic_box(loum_mosaic mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                     std::int32_t goal_x, std::int32_t goal_y, std::int32_t* left, std::int32_t* top,
                     std::int32_t* right, std::int32_t* bottom) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (left == nullptr || top == nullptr || right == nullptr || bottom == nullptr || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        const loum::mosaic::Asked asked{.from = {.across = from_x, .down = from_y},
                                        .goal = {.across = goal_x, .down = goal_y}};
        if (const loum::Status checked = loum::mosaic::check(*held, asked); checked != loum::Status::ok) {
            return checked;
        }
        return held->search(
            kind, [&](const loum::mosaic::Hierarchy& map, loum::mosaic::Search& search) noexcept -> loum::Status {
                const loum::mosaic::Box box = search.box(map, static_cast<std::size_t>(kind), asked.from, asked.goal);
                *left = box.left;
                *top = box.top;
                *right = box.right;
                *bottom = box.bottom;
                return loum::Status::ok;
            });
    });
}

auto loum_mosaic_reaches(loum_mosaic mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                         std::int32_t goal_x, std::int32_t goal_y, std::int32_t* reaches) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (reaches == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            const loum::mosaic::Point from{.across = from_x, .down = from_y};
            const loum::mosaic::Point goal{.across = goal_x, .down = goal_y};
            if (!map.holds(from) || !map.holds(goal)) { return loum::Status::bad_argument; }
            const loum::mosaic::Piece start = map.piece(map.leaf_at(from));
            const loum::mosaic::Piece end = map.piece(map.leaf_at(goal));
            const bool joined =
                start != loum::mosaic::no_piece && end != loum::mosaic::no_piece && map.reach(start) == map.reach(end);
            *reaches = joined ? 1 : 0;
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_tables_hash(loum_mosaic mosaic, std::int32_t kind, std::uint64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (out == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            *out = map.hash();
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_storage_hashes(loum_mosaic mosaic, std::int32_t kind, std::uint64_t* hashes, std::int32_t capacity,
                                std::int32_t* count) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || capacity < 0 || (hashes == nullptr && capacity != 0) || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            // I2: a map's storage tiles, 512 a side at the most, fit 32 bits.
            *count = static_cast<std::int32_t>(map.storages());
            map.hashes_into(std::span{hashes, std::min(static_cast<std::size_t>(capacity), map.storages())});
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_costs(loum_mosaic mosaic, std::int32_t kind, std::uint8_t* costs, std::int64_t length) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (costs == nullptr || !held->has(kind) || length != std::int64_t{held->width()} * held->height()) {
            return loum::Status::bad_argument;
        }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            map.costs_into(std::span{costs, static_cast<std::size_t>(length)});
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_pieces(loum_mosaic mosaic, std::int32_t kind, std::int32_t* pieces, std::uint8_t* costs,
                        std::int64_t length) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (pieces == nullptr || costs == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            if (length != std::int64_t{map.width()} * map.height()) { return loum::Status::bad_argument; }
            const auto tiles = static_cast<std::size_t>(length);
            map.pieces_into(std::span{pieces, tiles}, std::span{costs, tiles});
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic_portals(loum_mosaic mosaic, std::int32_t kind, std::int64_t* leaves, std::int32_t capacity,
                         std::int32_t* count) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || capacity < 0 || (leaves == nullptr && capacity != 0) || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        return held->read(kind, [&](const loum::mosaic::Hierarchy& map) noexcept -> loum::Status {
            // I2: held to what 32 bits count, which no map a machine has the memory for comes near.
            constexpr std::size_t most = std::numeric_limits<std::int32_t>::max();
            *count = static_cast<std::int32_t>(std::min(map.portals(), most));
            map.portals_into(std::span{leaves, static_cast<std::size_t>(capacity) * 2});
            return loum::Status::ok;
        });
    });
}

}   // extern "C"
