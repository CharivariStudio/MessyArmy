// mosaic.cpp: the Mosaic's tables and its search (decisions 426 to 434); mosaic.hpp says what they are. The
// algorithms are hierarchy-lab's (round 2, RESULTS.md), written again here to the rules:
// - the build, a storage tile at a time: its pieces by a flood over the steps a walker makes between leaves of one
//   cost; its portals, each border between two pieces cut into stretches by a grid of LOUM_MOSAIC_PORTAL tiles, the
//   step nearest each stretch's middle kept; its tables, a Dijkstra inside the piece from each node, which also
//   tells the nodes another node lies on the way to, so the reduced clique comes with the distances. Then, whole,
//   the pieces joined by their portals in order of the cost gap (Kruskal, a counting sort): the regions, their tree
//   and each piece's reach (decision 432). One thread builds it; where decision 430's parallel build goes is said
//   at each step: a storage tile's part reads only what the step before finished, and whatever numbers pieces and
//   nodes or mixes hashes runs over the tiles in order.
// - an edit (decision 432): the same steps, for the storage tiles the edit reaches alone. A tile's pieces and the
//   ways through them hang on its own tiles' costs; its portals on those and on the tiles round it; its nodes on
//   its portals and its neighbours'. So the tiles a cost changes in are cut again, the tiles holding a step that
//   reads them have their portals looked for again, and where those changed, the tiles they stand on are given
//   their nodes and tables again. What's left as it was keeps its tables but for the nodes' numbers, which are
//   by storage tile: its edges are numbered again in one pass. Then the join, whole. Nothing else is whole: a
//   tile's hash is its own tables', an edge's far node named there by its leaf, so the tiles left aren't hashed
//   again either.
// - the search (decision 427): one A* over the leaves of the piece it starts in and the nodes, in one open list
//   keyed by the way so far and the least the rest can cost; each node of the goal's piece joined to the goal as
//   it's reached. It runs until nothing queued could cost as little as the best route, so every cheapest route is
//   seen, and of those the one kept is always the same: the goal's piece reached by the lowest node, each node by
//   the lowest node before it. That makes a route's end from any node it goes by the route a search from that
//   node's leaf finds, which is what lets a search remember: asked again from such a leaf for the same goal, it
//   reads what it found. The answer is the same with or without (the tests check).
// - a leg (decision 431): the same A* inside one piece, between two of its leaves.
// - a short route (decisions 436 and 447): the same A* again, over every leaf of the square round the goal when the
//   start lies in it, the answer where its route costs no more than the portals'.

#include "mosaic.hpp"

#include <algorithm>
#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <functional>
#include <iterator>
#include <limits>
#include <memory>
#include <span>
#include <utility>
#include <vector>

#include "layout.hpp"
#include "loum_mosaic.h"
#include "loum_path.h"

namespace loum::mosaic {

namespace {

constexpr Cost straight_scale = LOUM_PATH_STRAIGHT;
constexpr Cost diagonal_scale = LOUM_PATH_DIAGONAL;
constexpr std::size_t straight_ways = 4;
// The most steps a leaf has: a whole tile's, every tile round it cut 8 a side, 8 along each side and its four
// corners.
constexpr std::size_t most_steps = (straight_ways * 8) + 4;
constexpr std::int64_t milli = LOUM_MOSAIC_MILLI;
constexpr std::int64_t twice_milli = 2 * milli;
// Decision 453: a border's steps are bucketed by their middle on a grid of LOUM_MOSAIC_PORTAL tiles, in milli-tiles
// whatever the leaves' size: one portal a bucket, so on whole tiles one each LOUM_MOSAIC_PORTAL steps, as before.
constexpr std::int64_t portal_milli = std::int64_t{LOUM_MOSAIC_PORTAL} * milli;
// A step's middle is the sum of its two leaves' centres, which are in half milli-tiles: four times its milli-tiles.
constexpr std::int64_t quarters = 4;
constexpr std::uint32_t unqueued = std::numeric_limits<std::uint32_t>::max();
constexpr std::int32_t no_parent = -1;
// The most a tile costs, and one: how many cost gaps there are to sort the pieces' joins by.
constexpr std::size_t gaps = LOUM_PATH_MAX_COST + 1;
// A leaf's mark's bits: a listed shape's box near it (decision 454), and its centre within the kind's radius of a
// shape, or nearer than it to a tile the kind can't cross or the map's edge, which closes it to the kind (decisions
// 462 and 474).
constexpr std::uint8_t near_mark = 1;
constexpr std::uint8_t closed_mark = 2;

// The eight ways out of a leaf, by how many columns and rows each goes: the four straight ones first.
struct Way {
    std::int32_t across;
    std::int32_t down;
};
constexpr std::array<Way, way_count> ways = {Way{.across = 1, .down = 0},  Way{.across = -1, .down = 0},
                                             Way{.across = 0, .down = 1},  Way{.across = 0, .down = -1},
                                             Way{.across = 1, .down = 1},  Way{.across = -1, .down = 1},
                                             Way{.across = 1, .down = -1}, Way{.across = -1, .down = -1}};
// The ways to a leaf later row by row: east, south, south-east and south-west. Every step is one of them from its
// lower leaf, so going over each leaf's finds each step once.
constexpr std::array<std::size_t, straight_ways> later_ways = {0, 2, 4, 5};

// Which storage tiles an edit reaches from one whose costs or pieces changed (`open`, `stand`): a tile's place
// from it, in storage tiles. A tile's portals are the steps it holds, each from one of its leaves to a later one
// or, down and west, from the first column of the tile to its east onto it; and a diagonal's cost counts the two
// tiles beside it. So the steps reading a tile are held by itself, by the tiles to its west and to its east, and
// by the three above it.
constexpr std::array<Offset, 6> readers = {Offset{.across = 0, .down = 0},  Offset{.across = -1, .down = 0},
                                           Offset{.across = 1, .down = 0},  Offset{.across = -1, .down = -1},
                                           Offset{.across = 0, .down = -1}, Offset{.across = 1, .down = -1}};
// The tiles a portal a tile holds can stand on: itself, the tile to its east and the three below it. The two
// below on the diagonals are never what finds a change, another tile's offset always bringing them in first: a
// portal tile T holds standing on its south-west tile can only be the corner diagonal T(0,63) to SW(63,0), alone in
// its stretch and set by the four corner tiles' costs; the other diagonal across that corner, W(63,63) to S(0,0),
// needs the same four tiles open, costs the same, and is held by W, which is read again whenever one of those
// costs changes, and W's own south offset brings SW in. The south-east is the mirror case, through E. Kept, as
// harmless, they can only add a tile to price again that nothing changed in, when T's other portals moved.
constexpr std::array<Offset, 5> stood_on = {Offset{.across = 0, .down = 0}, Offset{.across = 1, .down = 0},
                                            Offset{.across = -1, .down = 1}, Offset{.across = 0, .down = 1},
                                            Offset{.across = 1, .down = 1}};
// And so the tiles that may hold a portal standing on a tile: itself, the tile to its west and the three above.
constexpr std::array<Offset, 5> holding = {Offset{.across = 0, .down = 0}, Offset{.across = -1, .down = 0},
                                           Offset{.across = -1, .down = -1}, Offset{.across = 0, .down = -1},
                                           Offset{.across = 1, .down = -1}};

// What the parts of an edit take (`Rebuilt`): a clock read between them, for a benchmark's report and nothing
// else. No table, hash or route hangs on it (D1 keeps time out of the sim, and it stays out).
class Lap {
public:
    // What passed since the last call, or since it was made, in nanoseconds.
    [[nodiscard]] auto take() noexcept -> std::int64_t {
        const auto now = std::chrono::steady_clock::now();
        const std::int64_t passed = std::chrono::duration_cast<std::chrono::nanoseconds>(now - last_).count();
        last_ = now;
        return passed;
    }

private:
    std::chrono::steady_clock::time_point last_ = std::chrono::steady_clock::now();
};

// I1: every read and write of a table below goes through these. A place past the end reads a zero and writes
// nothing, so a slip is a wrong route and never a wild read.
template <class Value>
[[nodiscard]] auto at(std::span<const Value> from, std::size_t index) noexcept -> Value {
    return index < from.size() ? from[index] : Value{};
}

template <class Value>
[[nodiscard]] auto at(const std::vector<Value>& from, std::size_t index) noexcept -> Value {
    return index < from.size() ? from[index] : Value{};
}

template <class Value>
auto set(std::vector<Value>& into, std::size_t index, Value value) noexcept -> void {
    if (index < into.size()) { into[index] = value; }
}

[[nodiscard]] auto cost_at(std::span<const std::uint8_t> costs, std::int64_t place) noexcept -> Cost {
    return place >= 0 ? Cost{at(costs, static_cast<std::size_t>(place))} : 0;
}

// How many children a slot of a Heap has: against two, half the levels to sink through (#138).
constexpr std::size_t heap_children = 4;

// The least `across` and `down` half milli-tiles apart can cost, each leaf between costing `least`: the length
// octile, a straight milli-tile 1 and a diagonal one 1.414, times twice the cost, rounded down. Between two tiles'
// centres it's whole: as many diagonal steps as the lesser of the columns and rows, straight ones for the rest.
[[nodiscard]] constexpr auto octile_half(Cost least, std::int64_t across, std::int64_t down) noexcept -> Cost {
    const std::int64_t diagonal = std::min(across, down);
    const std::int64_t straight = std::max(across, down) - diagonal;
    return least * ((straight * straight_scale) + (diagonal * 2 * diagonal_scale)) / milli;
}

// `numerator / denominator`, the denominator above 0, rounded down and up.
[[nodiscard]] constexpr auto floor_div(std::int64_t numerator, std::int64_t denominator) noexcept -> std::int64_t {
    const std::int64_t quotient = numerator / denominator;
    return (numerator % denominator != 0 && numerator < 0) ? quotient - 1 : quotient;
}

[[nodiscard]] constexpr auto ceil_div(std::int64_t numerator, std::int64_t denominator) noexcept -> std::int64_t {
    return -floor_div(-numerator, denominator);
}

// True when the segment from `end`, going `run_across` and `run_down` from there (or coming, the other end's run
// turned), meets the closed square from (`left`, `top`) to (`right`, `bottom`) at `end` alone: `end` is on it, and
// the segment leaves it at once. A straight line meets a square in one stretch, so it meets it nowhere else.
[[nodiscard]] constexpr auto met_at_end_alone(Point end, std::int64_t run_across, std::int64_t run_down,
                                              std::int64_t left, std::int64_t top, std::int64_t right,
                                              std::int64_t bottom) noexcept -> bool {
    const bool touched = end.across >= left && end.across <= right && end.down >= top && end.down <= bottom;
    const bool stays = (end.across != left || run_across >= 0) && (end.across != right || run_across <= 0) &&
                       (end.down != top || run_down >= 0) && (end.down != bottom || run_down <= 0);
    return touched && !stays;
}

// The cells of the grid of `side` milli-tiles a side, `columns` by `rows` of them from the map's corner, whose closed
// square the segment from `from` to `goal`, two points of the map apart, meets, but where it meets one at one of its
// ends alone: `visit(column, row)` for each, column by column from the least, each column's rows from the least,
// until it returns false. So a segment along a cell's edge meets the cells on both sides, and one through a corner
// every cell round it (decision 459, as Messy's line test has it for tiles). Exact: each column's least and most y
// of the segment are fractions over its run across, compared multiplied out (decision 430).
template <class Visit>
auto sweep(Point from, Point goal, std::int64_t side, std::int64_t columns, std::int64_t rows,
           const Visit& visit) noexcept -> void {
    const std::int64_t run_across = std::int64_t{goal.across} - from.across;
    const std::int64_t run_down = std::int64_t{goal.down} - from.down;
    const std::int64_t least_x = std::min(from.across, goal.across);
    const std::int64_t most_x = std::max(from.across, goal.across);
    const std::int64_t over = run_across == 0 ? 1 : std::abs(run_across);
    // The segment's y where it's `across` milli-tiles along the map, times `over`: whole numbers under 2^51.
    const auto y_at = [&](std::int64_t across) noexcept -> std::int64_t {
        const std::int64_t along = run_across > 0 ? across - from.across : from.across - across;
        return (std::int64_t{from.down} * over) + (along * run_down);
    };
    const std::int64_t first_column = std::max<std::int64_t>(0, ceil_div(least_x, side) - 1);
    const std::int64_t last_column = std::min(columns - 1, floor_div(most_x, side));
    for (std::int64_t column = first_column; column <= last_column; ++column) {
        const std::int64_t left = column * side;
        const std::int64_t right = left + side;
        const std::int64_t near = std::max(least_x, left);
        const std::int64_t far = std::min(most_x, right);
        const std::int64_t one = run_across == 0 ? std::int64_t{from.down} : y_at(near);
        const std::int64_t other = run_across == 0 ? std::int64_t{goal.down} : y_at(far);
        const std::int64_t first_row = std::max<std::int64_t>(0, ceil_div(std::min(one, other), side * over) - 1);
        const std::int64_t last_row = std::min(rows - 1, floor_div(std::max(one, other), side * over));
        for (std::int64_t row = first_row; row <= last_row; ++row) {
            const std::int64_t top = row * side;
            if (met_at_end_alone(from, run_across, run_down, left, top, right, top + side) ||
                met_at_end_alone(goal, -run_across, -run_down, left, top, right, top + side)) {
                continue;
            }
            if (!visit(column, row)) { return; }
        }
    }
}

// How many storage tiles hold `tiles` tiles in a row.
[[nodiscard]] constexpr auto storages_along(std::int64_t tiles) noexcept -> std::int64_t {
    return (tiles + storage_side - 1) / storage_side;
}

// The place in a storage tile's rows of the tile `across` columns and `down` rows from its first.
[[nodiscard]] constexpr auto place_in(std::int64_t across, std::int64_t down) noexcept -> std::size_t {
    return static_cast<std::size_t>((down * storage_side) + across);   // I2: both within a storage tile
}

// The leaves of one piece, as a leg is searched over them (decision 431): its storage tile's, by their place there,
// a step made only inside the piece. A view, kept for the length of a call (O3).
class PieceArea {
public:
    PieceArea(const Hierarchy& map, std::size_t storage) noexcept : map_{map}, storage_{storage} {}

    [[nodiscard]] auto place(Leaf leaf) const noexcept -> std::size_t { return map_.get().place_of(leaf); }
    [[nodiscard]] auto leaf(std::size_t place) const noexcept -> Leaf { return map_.get().leaf_of(storage_, place); }
    // Calls `visit(next, cost, centre)` for each leaf of the piece a step from the one at `place` leads to, `centre()`
    // giving its centre: found only when asked, for a step that's kept.
    template <class Visit>
    auto around(std::size_t place, const Visit& visit) const noexcept -> void {
        const Hierarchy& map = map_.get();
        map.around(storage_, place, [&](std::size_t next, Cost cost) noexcept -> void {
            visit(next, cost, [&]() noexcept -> Half { return map.centre_of(storage_, next); });
        });
    }

private:
    std::reference_wrapper<const Hierarchy> map_;
    std::size_t storage_;
};

// The leaves of a box (decision 436), by their place in it: a whole tile's is its own among the box's tiles, row by
// row; a cut tile's sub-tiles come after every tile, `squared` places a cut tile, the tiles in the order the search
// first reached them (`BoxPlaces`, decision 456: a search numbers only the cut tiles it reaches, whatever the box
// holds). A step made between any two of them that a walker can make. A view, as above, but for the places it
// numbers as it's asked them.
class BoxArea {
public:
    BoxArea(const Hierarchy& map, Box box, BoxPlaces& places) noexcept
        : map_{map},
          box_{box},
          places_{places},
          squared_{std::int64_t{map.layout().sub_tiles()} * map.layout().sub_tiles()} {}

    [[nodiscard]] auto place(Leaf leaf) const noexcept -> std::size_t {
        const Layout& layout = map_.get().layout();
        const std::int64_t tile = layout.tile_of(leaf);
        // I2: a leaf of the box, so both within it
        const auto within = static_cast<std::size_t>((((tile / layout.width()) - box_.top) * columns()) +
                                                     (tile % layout.width()) - box_.left);
        if (leaf < layout.tiles()) { return within; }
        return base_of(within) + static_cast<std::size_t>(layout.sub_of(leaf));
    }
    [[nodiscard]] auto leaf(std::size_t place) const noexcept -> Leaf {
        const Layout& layout = map_.get().layout();
        if (place < tiles()) { return tile_at(place); }
        const std::size_t beyond = place - tiles();
        const auto squared = static_cast<std::size_t>(squared_);
        return layout.leaf(tile_at(at(places_.get().tiles, beyond / squared)),
                           static_cast<std::int64_t>(beyond % squared));
    }
    // Calls `visit(next, cost, centre)` for each leaf of the box a step from the one at `place` leads to, as
    // PieceArea's does.
    template <class Visit>
    auto around(std::size_t place, const Visit& visit) const noexcept -> void {
        const Hierarchy& map = map_.get();
        const Layout& layout = map.layout();
        if (place < tiles()) {
            const std::int64_t across = static_cast<std::int64_t>(place) % columns();
            const std::int64_t down = static_cast<std::int64_t>(place) / columns();
            // I2: a tile of the box, the map's
            const Spot spot{.across = static_cast<std::int32_t>(box_.left + across),
                            .down = static_cast<std::int32_t>(box_.top + down)};
            if (map.plain_tile((std::int64_t{spot.down} * layout.width()) + spot.across)) {
                // A whole tile among whole tiles, no shape near: its neighbours' places by their offsets.
                map.tile_steps(spot, [&](std::size_t way, Cost cost) noexcept -> void {
                    const std::int64_t next_across = across + ways[way].across;   // I1: `tile_steps` gives ways
                    const std::int64_t next_down = down + ways[way].down;
                    if (next_across < 0 || next_across >= columns() || next_down < 0 || next_down >= rows()) { return; }
                    visit(static_cast<std::size_t>((next_down * columns()) + next_across), cost,
                          [&]() noexcept -> Half {
                              return Half{.across = (twice_milli * (box_.left + next_across)) + milli,
                                          .down = (twice_milli * (box_.top + next_down)) + milli};
                          });
                });
                return;
            }
        }
        map.steps(leaf(place), [&](Leaf next, Cost cost) noexcept -> void {
            const std::int64_t tile = layout.tile_of(next);
            const std::int64_t across = tile % layout.width();
            const std::int64_t down = tile / layout.width();
            if (across < box_.left || across > box_.right || down < box_.top || down > box_.bottom) { return; }
            visit(this->place(next), cost, [&]() noexcept -> Half { return layout.centre(next); });
        });
    }

private:
    [[nodiscard]] auto columns() const noexcept -> std::int64_t { return std::int64_t{box_.right} - box_.left + 1; }
    [[nodiscard]] auto rows() const noexcept -> std::int64_t { return std::int64_t{box_.bottom} - box_.top + 1; }
    [[nodiscard]] auto tiles() const noexcept -> std::size_t {
        return static_cast<std::size_t>(columns() * rows());   // I2: a box's, at least 1
    }
    // The map's tile at `within`, a place among the box's tiles.
    [[nodiscard]] auto tile_at(std::size_t within) const noexcept -> std::int64_t {
        const auto offset = static_cast<std::int64_t>(within);
        return ((box_.top + (offset / columns())) * map_.get().layout().width()) + box_.left + (offset % columns());
    }
    // Where the places of the cut tile at `within` start: numbered the first time the search asks.
    [[nodiscard]] auto base_of(std::size_t within) const noexcept -> std::size_t {
        BoxPlaces& places = places_.get();
        if (at(places.stamps, within) != places.current) {
            set(places.stamps, within, places.current);
            // I2: below the box's leaves, which a place's 32 bits hold
            set(places.bases, within,
                static_cast<Place>(tiles() + (places.count * static_cast<std::size_t>(squared_))));
            set(places.tiles, places.count, static_cast<Place>(within));
            ++places.count;
        }
        return at(places.bases, within);
    }

    std::reference_wrapper<const Hierarchy> map_;
    Box box_;
    std::reference_wrapper<BoxPlaces> places_;
    std::int64_t squared_;
};

// The box round `goal`, a tile of `map`: the square of `box_half` tiles each way round it, clipped to the map
// (decision 447).
[[nodiscard]] auto box_round(const Hierarchy& map, Spot goal) noexcept -> Box {
    // I2: each side between the map's first and last tile, whose sides fit 32 bits
    return Box{.left = static_cast<std::int32_t>(std::max<std::int64_t>(0, goal.across - box_half)),
               .top = static_cast<std::int32_t>(std::max<std::int64_t>(0, goal.down - box_half)),
               .right = static_cast<std::int32_t>(std::min<std::int64_t>(map.width() - 1, goal.across + box_half)),
               .bottom = static_cast<std::int32_t>(std::min<std::int64_t>(map.height() - 1, goal.down + box_half))};
}

// The least a route from `from` to `goal`, two leaves' centres in `box`, can cost if it leaves the box: it steps onto
// a leaf past one of the box's sides the map goes on beyond (a side on the map's edge has none past it), and
// least_left says what it costs at least to get there and on to the goal. A leaf `q` past the west side, say, has its
// centre at least half the least leaf's side past it, so at least that many columns from `from`, and least_left
// grows with the columns whatever the rows, a diagonal costing more than a straight line: so getting to `q` costs at
// least what least_left says from `from` to that point in `from`'s row, and from `q` to the goal, from the one in the
// goal's. `unreached` when the box is the whole map.
[[nodiscard]] auto outside(const Hierarchy& map, Half from, Half goal, Box box) noexcept -> Cost {
    Cost least = unreached;
    const std::int64_t past = map.layout().least_side();   // half milli-tiles: half the least side, doubled
    const auto beyond = [&](Half near_from, Half near_goal) noexcept -> void {
        least = std::min(least, map.least_left(from, near_from) + map.least_left(near_goal, goal));
    };
    const std::int64_t left = (twice_milli * box.left) - past;
    const std::int64_t right = (twice_milli * (std::int64_t{box.right} + 1)) + past;
    const std::int64_t top = (twice_milli * box.top) - past;
    const std::int64_t bottom = (twice_milli * (std::int64_t{box.bottom} + 1)) + past;
    if (box.left > 0) { beyond(Half{.across = left, .down = from.down}, Half{.across = left, .down = goal.down}); }
    if (box.right < map.width() - 1) {
        beyond(Half{.across = right, .down = from.down}, Half{.across = right, .down = goal.down});
    }
    if (box.top > 0) { beyond(Half{.across = from.across, .down = top}, Half{.across = goal.across, .down = top}); }
    if (box.bottom < map.height() - 1) {
        beyond(Half{.across = from.across, .down = bottom}, Half{.across = goal.across, .down = bottom});
    }
    return least;
}

// FNV-1a over 64 bits (decision 430): ours, so the same on every platform. Each value goes in by its bytes, the
// least first, whatever the machine's order.
class Fnv {
public:
    auto add(std::uint64_t value, std::size_t bytes) noexcept -> void {
        constexpr std::uint64_t prime = 1099511628211ULL;
        constexpr std::uint64_t byte = 0xFF;
        constexpr std::size_t bits = 8;
        for (std::size_t i = 0; i < bytes; ++i) {
            value_ ^= (value >> (i * bits)) & byte;
            value_ *= prime;
        }
    }
    auto add(std::uint64_t value) noexcept -> void { add(value, sizeof(std::uint64_t)); }
    [[nodiscard]] auto value() const noexcept -> std::uint64_t { return value_; }

private:
    std::uint64_t value_ = 14695981039346656037ULL;
};

// What decision 428's hash of a kind's tables begins with: the map's sides, and its radius past 0 (decision 474).
auto sides_hashed(std::int32_t width, std::int32_t height, std::int64_t radius) noexcept -> Fnv {
    Fnv hash;
    hash.add(static_cast<std::uint32_t>(width), sizeof(width));                                // I2: at least 1
    hash.add(static_cast<std::uint32_t>(height), sizeof(height));                              // I2: at least 1
    if (radius > 0) { hash.add(static_cast<std::uint64_t>(radius), sizeof(std::uint32_t)); }   // I2: a tile at most
    return hash;
}

// A step between two pieces, as a tile's borders are sorted: by the two pieces, then by the square of the portal
// grid its middle is in, then by its leaves.
struct Border {
    Piece low_piece = no_piece;
    Piece high_piece = no_piece;
    std::int64_t square_across = 0;
    std::int64_t square_down = 0;
    Leaf low = no_leaf;
    Leaf high = no_leaf;
    std::int64_t twice_across = 0;   // twice its middle, the sum of its leaves' centres, in `Hierarchy::unit`s
    std::int64_t twice_down = 0;
    std::uint32_t cost = 0;
};

[[nodiscard]] auto same_stretch(const Border& left, const Border& right) noexcept -> bool {
    return left.low_piece == right.low_piece && left.high_piece == right.high_piece &&
           left.square_across == right.square_across && left.square_down == right.square_down;
}

// Decision 430: every tie broken, a step's two leaves being its own.
[[nodiscard]] auto border_before(const Border& left, const Border& right) noexcept -> bool {
    if (left.low_piece != right.low_piece) { return left.low_piece < right.low_piece; }
    if (left.high_piece != right.high_piece) { return left.high_piece < right.high_piece; }
    if (left.square_across != right.square_across) { return left.square_across < right.square_across; }
    if (left.square_down != right.square_down) { return left.square_down < right.square_down; }
    if (left.low != right.low) { return left.low < right.low; }
    return left.high < right.high;
}

// The step of a stretch of border, `borders` from `first` to before `end`, nearest the middle of them all: the
// stretch's portal. Distances are compared times the stretch's count, so nothing is divided; the first by its
// leaves among those as near (decision 430).
[[nodiscard]] auto middle_of(const std::vector<Border>& borders, std::size_t first, std::size_t end) noexcept
    -> Portal {
    std::int64_t sum_across = 0;
    std::int64_t sum_down = 0;
    for (std::size_t i = first; i < end && i < borders.size(); ++i) {
        sum_across += borders[i].twice_across;
        sum_down += borders[i].twice_down;
    }
    const auto count = static_cast<std::int64_t>(end - first);
    std::int64_t nearest = std::numeric_limits<std::int64_t>::max();
    Portal portal;
    for (std::size_t i = first; i < end && i < borders.size(); ++i) {
        const std::int64_t off_across = (count * borders[i].twice_across) - sum_across;
        const std::int64_t off_down = (count * borders[i].twice_down) - sum_down;
        const std::int64_t distance = (off_across * off_across) + (off_down * off_down);
        if (distance < nearest) {
            nearest = distance;
            portal = Portal{.low = borders[i].low, .high = borders[i].high, .cost = borders[i].cost};
        }
    }
    return portal;
}

// An edge as a build finds it: what it costs whole, before it's kept (`Edge`, `wide_edge`).
struct Kept {
    Node to = no_node;
    Cost cost = 0;
};

// An edge across a portal, from a node of the tile being priced.
struct Crossing {
    Place from = no_place;   // the node, among its tile's
    Edge edge;
};

}   // namespace

// A join of two pieces by a portal, for the regions' tree.
struct Join {
    Piece low = no_piece;
    Piece high = no_piece;
};

// The pieces as sets that join: each piece's leader is the lowest piece of its set (decision 430: a set's name
// never hangs on the order its pieces joined in).
class Sets {
public:
    explicit Sets(std::size_t pieces) : leaders_(pieces) {
        for (std::size_t i = 0; i < leaders_.size(); ++i) {
            leaders_[i] = static_cast<Piece>(i);
        }   // I2: a piece's number
    }

    [[nodiscard]] auto leader(Piece piece) noexcept -> Piece {
        Piece top = piece;
        while (parent(top) != top) { top = parent(top); }
        // Every piece on the way now names the leader, so the next look is one step.
        for (Piece next = piece; next != top;) {
            const Piece above = parent(next);
            set(leaders_, static_cast<std::size_t>(next), top);
            next = above;
        }
        return top;
    }

    auto join(Piece left, Piece right) noexcept -> void {
        // Each leader looked for once: the join runs whole at every edit (decision 432), a portal a call.
        const Piece one = leader(left);
        const Piece other = leader(right);
        const Piece low = std::min(one, other);
        const Piece high = std::max(one, other);
        if (low != high && high >= 0) { set(leaders_, static_cast<std::size_t>(high), low); }
    }

private:
    [[nodiscard]] auto parent(Piece piece) const noexcept -> Piece {
        return piece >= 0 && static_cast<std::size_t>(piece) < leaders_.size()
                   ? leaders_[static_cast<std::size_t>(piece)]
                   : piece;
    }

    std::vector<Piece> leaders_;
};

namespace {

// Each set's number among the sets, by its leader, into `labels`, a place a piece: how many sets there are.
[[nodiscard]] auto label(Sets& sets, std::vector<Piece>& labels) -> std::size_t {
    std::vector<Piece> numbers(labels.size(), no_piece);
    Piece next = 0;
    for (std::size_t piece = 0; piece < labels.size(); ++piece) {
        const auto leader = static_cast<std::size_t>(sets.leader(static_cast<Piece>(piece)));
        if (at(numbers, leader) == no_piece) {
            set(numbers, leader, next);
            ++next;
        }
        labels[piece] = at(numbers, leader);
    }
    return static_cast<std::size_t>(next);
}

}   // namespace

// What a build writes and throws away.
struct Workshop {
    std::vector<Place> stack;                                       // a flood's leaves to visit
    std::vector<Border> borders;                                    // a tile's steps between pieces
    std::vector<Crossing> crossings;                                // a tile's edges across portals
    std::vector<Kept> kept;                                         // a node's edges, before they're sorted
    std::vector<Cost> reached = std::vector<Cost>(storage_tiles);   // a spread's cheapest way to each leaf
    std::vector<std::uint32_t> marks = std::vector<std::uint32_t>(storage_tiles);     // the spread that way is of
    std::vector<std::uint32_t> settled = std::vector<std::uint32_t>(storage_tiles);   // the spread it was settled in
    // Whether a cheapest way to the leaf goes through another node, of the ways found so far.
    std::vector<std::uint8_t> through = std::vector<std::uint8_t>(storage_tiles);
    Heap open{storage_tiles};
    std::uint32_t spread = 0;
    // The steps inside the storage tile a build is at, found once for it (`Hierarchy::link`) rather than again at each
    // spread from each of its nodes: each leaf's from `step_firsts[place]` to `step_firsts[place + 1]` in `step_places`
    // and `step_costs`, and each leaf's own cost. Empty for a tile whose steps are all between whole tiles no shape is
    // near, read from the costs as fast. `linked` is the storage tile they're of.
    std::vector<std::uint32_t> step_firsts;
    std::vector<Place> step_places;
    std::vector<std::uint32_t> step_costs;
    std::vector<Cost> leaf_costs;
    std::size_t linked = std::numeric_limits<std::size_t>::max();
};

namespace {

// Room in `workshop` for a storage tile of `leaves` leaves, its marks wiped when it grows. Throws std::bad_alloc.
auto fit(Workshop& workshop, std::size_t leaves) -> void {
    if (leaves <= workshop.reached.size()) { return; }
    workshop.reached.resize(leaves);
    workshop.marks.assign(leaves, 0);
    workshop.settled.assign(leaves, 0);
    workshop.through.resize(leaves);
    workshop.open = Heap{leaves};
    workshop.spread = 0;
}

// A leaf of the spread under way reached for `made`, by a way that is `carried` through another node, or isn't:
// kept when that's its cheapest yet, and when it's as cheap as the one it has, through another node when either
// is. `clear` counts the queued leaves no cheapest way found so far goes through another node to.
auto spread_to(Workshop& workshop, std::size_t next, Cost made, std::uint8_t carried, std::size_t& clear) noexcept
    -> void {
    if (at(workshop.settled, next) == workshop.spread) { return; }
    const bool known = at(workshop.marks, next) == workshop.spread;
    if (known && made > at(workshop.reached, next)) { return; }
    const bool was_clear = known && at(workshop.through, next) == 0;
    if (known && made == at(workshop.reached, next)) {
        if (was_clear && carried != 0) {
            set(workshop.through, next, carried);
            --clear;
        }
        return;
    }
    clear += (carried == 0 ? 1U : 0U);
    clear -= (was_clear ? 1U : 0U);
    set(workshop.reached, next, made);
    set(workshop.marks, next, workshop.spread);
    set(workshop.through, next, carried);
    workshop.open.put(static_cast<std::uint32_t>(next), made);   // I2: a place in a storage tile
}

}   // namespace

auto step_cost(std::span<const std::uint8_t> costs, std::int64_t stride, std::int64_t place, std::size_t way) noexcept
    -> Cost {
    if (way >= ways.size()) { return 0; }
    const Way going = ways[way];
    const Cost here = cost_at(costs, place);
    const Cost there = cost_at(costs, place + going.across + (going.down * stride));
    if (here == 0 || there == 0) { return 0; }
    if (way < straight_ways) { return (here + there) * straight_scale; }
    const Cost beside = cost_at(costs, place + going.across);
    const Cost above = cost_at(costs, place + (going.down * stride));
    if (beside == 0 || above == 0) { return 0; }
    return (here + there + beside + above) * diagonal_scale;
}

// The length octile in half milli-tiles times a thousand, so whole: a straight half milli-tile 1000, a diagonal one
// 1414 (twice LOUM_PATH_DIAGONAL). Each leaf's share of the segment between the centres is its half side over the
// two half sides, the segment crossing their shared edge there. A straight step between two whole tiles: 2,000,000
// times (1000 a + 1000 b) over 1000 times 2000, (a + b) * 1000, as step_cost; a diagonal one: 2,828,000 times
// (2000 (a + b) + 2000 (c + d)) over 4000 times 2000, (a + b + c + d) * 707.
auto leaf_step(std::int64_t side, Cost cost, std::int64_t other_side, Cost other_cost, std::int64_t across,
               std::int64_t down, bool diagonal, Cost beside, Cost other_beside) noexcept -> Cost {
    const std::int64_t long_way = std::max(std::abs(across), std::abs(down));
    const std::int64_t short_way = std::min(std::abs(across), std::abs(down));
    const std::int64_t length = ((long_way - short_way) * milli) + (short_way * 2 * diagonal_scale);
    const std::int64_t sides = side + other_side;
    const std::int64_t weighed = (side * cost) + (other_side * other_cost);
    const std::int64_t numerator =
        diagonal ? length * ((2 * weighed) + ((beside + other_beside) * sides)) : length * weighed;
    const std::int64_t denominator = (diagonal ? 2 * twice_milli : milli) * sides;
    return (numerator + denominator - 1) / denominator;   // rounded up: both at least 0, the denominator above
}

Heap::Heap(std::size_t numbers) : keys_(numbers), numbers_(numbers), slots_(numbers, unqueued) {}

auto Heap::clear() noexcept -> void {
    for (std::size_t slot = 0; slot < count_ && slot < numbers_.size(); ++slot) {
        set(slots_, numbers_[slot], unqueued);
    }
    count_ = 0;
}

auto Heap::least() const noexcept -> Cost {
    return count_ == 0 ? unreached : at(keys_, 0);
}

// The lesser key, and of two keys alike the lower number (decision 430), in one comparison: a lower number takes
// one off its key first, so a key as great as the other's is then the lesser. Testing the keys alike on its own
// cost a route 5 % more (#138). The one is taken off without a sign, so nothing overflows (I2): right for every
// key but the least number a Cost holds, which no cost is.
auto Heap::before(Entry left, Entry right) noexcept -> bool {
    const std::uint64_t lower = left.number < right.number ? 1U : 0U;
    const auto key = static_cast<Cost>(static_cast<std::uint64_t>(left.key) - lower);
    return key < right.key;
}

// Each field chosen on its own: chosen whole, the compiler keeps both entries in memory and reads the one chosen
// back from there, which costs more than the branch this spares (#138).
auto Heap::either(bool second, Entry one, Entry other) noexcept -> Entry {
    return Entry{.key = second ? other.key : one.key, .number = second ? other.number : one.number};
}

auto Heap::rise(std::size_t slot, Entry entry) noexcept -> void {
    // I1: every slot read or written below, `place`'s `where` among them, is under `count`, which both lists hold.
    const std::size_t count = std::min({count_, keys_.size(), numbers_.size()});
    const std::span<Cost> keys = std::span{keys_}.first(count);
    const std::span<std::uint32_t> numbers = std::span{numbers_}.first(count);
    if (slot >= count) { return; }
    const auto place = [&](std::size_t where, Entry placed) noexcept -> void {
        keys[where] = placed.key;
        numbers[where] = placed.number;
        // I2: a slot is below the numbers' count, 32 bits.
        set(slots_, placed.number, static_cast<std::uint32_t>(where));
    };
    while (slot > 0) {
        const std::size_t above = (slot - 1) / heap_children;
        const Entry other{.key = keys[above], .number = numbers[above]};
        if (!before(entry, other)) { break; }
        place(slot, other);
        slot = above;
    }
    place(slot, entry);
}

auto Heap::sink(std::size_t slot, Entry entry) noexcept -> void {
    // I1: every slot read or written below, `place`'s `where` among them, is under `count`, which both lists hold.
    const std::size_t count = std::min({count_, keys_.size(), numbers_.size()});
    const std::span<Cost> keys = std::span{keys_}.first(count);
    const std::span<std::uint32_t> numbers = std::span{numbers_}.first(count);
    if (slot >= count) { return; }
    const auto place = [&](std::size_t where, Entry placed) noexcept -> void {
        keys[where] = placed.key;
        numbers[where] = placed.number;
        // I2: a slot is below the numbers' count, 32 bits.
        set(slots_, placed.number, static_cast<std::uint32_t>(where));
    };
    while (true) {
        const std::size_t first = (heap_children * slot) + 1;
        if (first >= count) { break; }
        std::size_t below = first;
        Entry least{.key = keys[first], .number = numbers[first]};
        const std::size_t fourth_slot = first + heap_children - 1;
        if (fourth_slot < count) {
            // All four children: the lesser of the first two, of the last two, then of those, each chosen as a
            // value. Which child is the lesser is a coin's toss: a branch on it is guessed wrong half the time,
            // which cost a route a seventh of its time (#138).
            const Entry second{.key = keys[first + 1], .number = numbers[first + 1]};
            const Entry third{.key = keys[first + 2], .number = numbers[first + 2]};
            const Entry fourth{.key = keys[fourth_slot], .number = numbers[fourth_slot]};
            const bool odd = before(second, least);
            const bool end = before(fourth, third);
            const Entry early = either(odd, least, second);
            const Entry late = either(end, third, fourth);
            const std::size_t early_slot = first + (odd ? 1U : 0U);
            const std::size_t late_slot = first + 2 + (end ? 1U : 0U);
            const bool later = before(late, early);
            least = either(later, early, late);
            below = later ? late_slot : early_slot;
        } else {
            for (std::size_t child = first + 1; child < count; ++child) {
                const Entry next{.key = keys[child], .number = numbers[child]};
                if (before(next, least)) {
                    least = next;
                    below = child;
                }
            }
        }
        if (!before(least, entry)) { break; }
        place(slot, least);
        slot = below;
    }
    place(slot, entry);
}

auto Heap::put(std::uint32_t number, Cost key) noexcept -> void {
    if (number >= slots_.size()) { return; }   // I1: not one of the numbers it was sized for
    const std::uint32_t slot = slots_[number];
    if (slot == unqueued) {
        if (count_ >= numbers_.size()) { return; }   // never: each number is queued once at most
        ++count_;
        rise(count_ - 1, Entry{.key = key, .number = number});
    } else if (key < at(keys_, slot)) {
        rise(slot, Entry{.key = key, .number = number});
    }
}

auto Heap::take() noexcept -> std::uint32_t {
    const std::uint32_t least = at(numbers_, 0);
    if (count_ == 0) { return least; }
    set(slots_, least, unqueued);
    --count_;
    if (count_ > 0) { sink(0, Entry{.key = at(keys_, count_), .number = at(numbers_, count_)}); }
    return least;
}

Hierarchy::Hierarchy(std::int32_t width, std::int32_t height, std::span<const std::uint8_t> costs)
    : Hierarchy(std::make_shared<const Layout>(width, height, box_side), costs, 0) {}

Hierarchy::Hierarchy(std::shared_ptr<const Layout> layout, std::span<const std::uint8_t> costs, std::int64_t radius)
    : layout_{std::move(layout)},
      radius_{radius},
      width_{layout_->width()},
      height_{layout_->height()},
      stride_{std::int64_t{width_} + 2},
      costs_(static_cast<std::size_t>(stride_ * (std::int64_t{height_} + 2))),
      storages_(static_cast<std::size_t>(storages_along(width_) * storages_along(height_))) {
    copy(costs);
    if (radius_ > 0) {
        rough_.assign(static_cast<std::size_t>(layout_->tiles()), 0);
        lay_rough(0, 0, std::int64_t{width_} - 1, std::int64_t{height_} - 1);
    }
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) {
        Storage& held = storages_[storage];
        const auto number = static_cast<std::int64_t>(storage);
        // I2: a storage tile's first tile is the map's, whose sides fit 32 bits.
        held.first = Spot{.across = static_cast<std::int32_t>((number % across()) * storage_side),
                          .down = static_cast<std::int32_t>((number / across()) * storage_side)};
        held.columns = std::min(storage_side, std::int64_t{width_} - held.first.across);
        held.rows = std::min(storage_side, std::int64_t{height_} - held.first.down);
        lay(storage);
    }
    count_closed();
    count_leaves();
    // Decision 430: each loop over the storage tiles below is one a parallel build splits, a Workshop a thread:
    // a tile's part writes its own Storage and reads the others' only as the loop before left them. The numbering
    // between two loops, and the hash, go over the tiles in order on one thread, so nothing hangs on which thread
    // finished first.
    Workshop workshop;
    fit(workshop, most_leaves_);
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { cut(storage, workshop); }
    number_pieces();
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { open(storage, workshop); }
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { stand(storage); }
    number_nodes();
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { price(storage, workshop); }
    join();
    count_portals();
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { storages_[storage].hash = hashed(storage); }
    hash_ = hashed();
}

auto Hierarchy::copy(std::span<const std::uint8_t> costs) noexcept -> void {
    for (std::int64_t row = 0; row < height_; ++row) {
        for (std::int64_t column = 0; column < width_; ++column) {
            const std::uint8_t cost = at(costs, static_cast<std::size_t>((row * width_) + column));
            ++counts_[cost];   // I1: a byte's value, of which the list holds every one
            if (cost == 0) { continue; }
            set(costs_, static_cast<std::size_t>(((row + 1) * stride_) + column + 1), cost);
        }
    }
    least_cost_ = least_counted();
}

// The least cost a tile of the map has that something crosses; 0 when nothing crosses any.
auto Hierarchy::least_counted() const noexcept -> Cost {
    for (std::size_t cost = 1; cost < counts_.size(); ++cost) {
        if (counts_[cost] > 0) { return static_cast<Cost>(cost); }   // I2: below 256
    }
    return 0;
}

auto Hierarchy::holds(Point point) const noexcept -> bool {
    return point.across >= 0 && point.down >= 0 && point.across / milli < width_ && point.down / milli < height_;
}

auto Hierarchy::leaf_at(Point point) const noexcept -> Leaf {
    return layout_->leaf_at(point.across, point.down);
}

auto Hierarchy::spot(Leaf leaf) const noexcept -> Spot {
    const std::int64_t tile = layout_->tile_of(leaf);
    // I2: a tile of the map, whose sides fit 32 bits
    return Spot{.across = static_cast<std::int32_t>(tile % width_), .down = static_cast<std::int32_t>(tile / width_)};
}

auto Hierarchy::across() const noexcept -> std::int64_t {
    return storages_along(width_);
}

auto Hierarchy::padded(std::int64_t tile) const noexcept -> std::int64_t {
    return (((tile / width_) + 1) * stride_) + (tile % width_) + 1;
}

auto Hierarchy::cost(Leaf leaf) const noexcept -> Cost {
    if (leaf < 0) { return 0; }
    const std::int64_t tile = layout_->tile_of(leaf);
    if (tile >= layout_->tiles() || layout_->blocked(leaf) || (closes_ && closed(leaf))) { return 0; }
    return cost_at(costs_, padded(tile));
}

auto Hierarchy::least_left(Half from, Half goal) const noexcept -> Cost {
    return octile_half(least_cost_, std::abs(from.across - goal.across), std::abs(from.down - goal.down));
}

auto Hierarchy::least_left(Spot from, Spot goal) const noexcept -> Cost {
    return octile_half(least_cost_, twice_milli * std::abs(std::int64_t{from.across} - goal.across),
                       twice_milli * std::abs(std::int64_t{from.down} - goal.down));
}

auto Hierarchy::storage_of(Leaf leaf) const noexcept -> std::size_t {
    return locate(leaf).storage;
}

auto Hierarchy::place_of(Leaf leaf) const noexcept -> std::size_t {
    return locate(leaf).place;
}

// Its tile found once: what a piece or a node is looked up by, as often as a search steps.
auto Hierarchy::locate(Leaf leaf) const noexcept -> Located {
    const Spot where = spot(leaf);
    const auto storage =
        static_cast<std::size_t>(((where.down / storage_side) * across()) + (where.across / storage_side));
    const std::size_t tile = place_in(where.across % storage_side, where.down % storage_side);
    if (storage >= storages_.size() || storages_[storage].firsts.empty()) {
        return Located{.storage = storage, .place = tile};
    }
    return Located{.storage = storage,
                   .place = at(storages_[storage].firsts, tile) + static_cast<std::size_t>(layout_->sub_of(leaf))};
}

auto Hierarchy::first_spot(std::size_t storage) const noexcept -> Spot {
    return storage < storages_.size() ? storages_[storage].first : Spot{};
}

auto Hierarchy::columns_of(std::size_t storage) const noexcept -> std::int64_t {
    return storage < storages_.size() ? storages_[storage].columns : 0;
}

auto Hierarchy::rows_of(std::size_t storage) const noexcept -> std::int64_t {
    return storage < storages_.size() ? storages_[storage].rows : 0;
}

auto Hierarchy::centre_of(std::size_t storage, std::size_t place) const noexcept -> Half {
    if (storage < storages_.size() && storages_[storage].firsts.empty()) {
        const Spot first = storages_[storage].first;
        const auto across = std::int64_t{first.across} + static_cast<std::int64_t>(place % storage_side);
        const auto down = std::int64_t{first.down} + static_cast<std::int64_t>(place / storage_side);
        return Half{.across = (twice_milli * across) + milli, .down = (twice_milli * down) + milli};
    }
    return layout_->centre(leaf_of(storage, place));
}

auto Hierarchy::leaf_of(std::size_t storage, std::size_t place) const noexcept -> Leaf {
    const Spot first = first_spot(storage);
    if (storage >= storages_.size() || storages_[storage].firsts.empty()) {
        // No tile of it cut: the place's tile, a whole one.
        const auto within = static_cast<std::int64_t>(place);
        return ((first.down + (within / storage_side)) * width_) + first.across + (within % storage_side);
    }
    const std::size_t tile = at(storages_[storage].owners, place);
    const std::int64_t sub = static_cast<std::int64_t>(place) - at(storages_[storage].firsts, tile);
    const auto within = static_cast<std::int64_t>(tile);
    return layout_->leaf(((first.down + (within / storage_side)) * width_) + first.across + (within % storage_side),
                         sub);
}

auto Hierarchy::leaves_in(std::size_t storage) const noexcept -> std::size_t {
    if (storage >= storages_.size() || storages_[storage].firsts.empty()) { return storage_tiles; }
    return storages_[storage].firsts.back();
}

auto Hierarchy::plain(Leaf leaf) const noexcept -> bool {
    return leaf < layout_->tiles() && plain_tile(leaf);
}

auto Hierarchy::plain_tile(std::int64_t tile) const noexcept -> bool {
    return layout_->plain(tile) && !rough(tile);
}

auto Hierarchy::rough(std::int64_t tile) const noexcept -> bool {
    return tile >= 0 && at(rough_, static_cast<std::size_t>(tile)) != 0;
}

// Decision 474: `terrain_near` looks at the three by three round a tile, `rough` two tiles at most: a radius of a
// tile at the most.
static_assert(LOUM_MOSAIC_MAX_RADIUS <= LOUM_MOSAIC_MILLI);

auto Hierarchy::rough_reach() const noexcept -> std::int64_t {
    return 2 * radius_ > milli ? 2 : 1;
}

auto Hierarchy::lay_rough(std::int64_t left, std::int64_t top, std::int64_t right, std::int64_t bottom) noexcept
    -> void {
    if (rough_.empty()) { return; }
    const std::int64_t reach = rough_reach();
    for (std::int64_t row = std::max<std::int64_t>(0, top); row <= std::min<std::int64_t>(height_ - 1, bottom); ++row) {
        for (std::int64_t column = std::max<std::int64_t>(0, left); column <= std::min<std::int64_t>(width_ - 1, right);
             ++column) {
            bool near = false;
            for (std::int64_t down = row - reach; down <= row + reach && !near; ++down) {
                for (std::int64_t across = column - reach; across <= column + reach && !near; ++across) {
                    near = obstacle(across, down);
                }
            }
            set(rough_, static_cast<std::size_t>((row * width_) + column), static_cast<std::uint8_t>(near ? 1 : 0));
        }
    }
}

auto Hierarchy::obstacle(std::int64_t column, std::int64_t row) const noexcept -> bool {
    if (column < 0 || row < 0 || column >= width_ || row >= height_) { return true; }
    return cost_at(costs_, ((row + 1) * stride_) + column + 1) == 0;
}

auto Hierarchy::terrain_near(Half start, Half end, std::int64_t column, std::int64_t row) const noexcept -> bool {
    for (std::int64_t down = row - 1; down <= row + 1; ++down) {
        for (std::int64_t across = column - 1; across <= column + 1; ++across) {
            if (!obstacle(across, down)) { continue; }
            const Half low{.across = across * twice_milli, .down = down * twice_milli};
            const Half high{.across = low.across + twice_milli, .down = low.down + twice_milli};
            if (square_cuts(start, end, low, high, radius_)) { return true; }
        }
    }
    return false;
}

auto Hierarchy::terrain_cuts(Half start, Half end) const noexcept -> bool {
    const std::int64_t grown = 2 * radius_;
    const std::int64_t first_column = floor_div(std::min(start.across, end.across) - grown, twice_milli);
    const std::int64_t last_column = floor_div(std::max(start.across, end.across) + grown, twice_milli);
    const std::int64_t first_row = floor_div(std::min(start.down, end.down) - grown, twice_milli);
    const std::int64_t last_row = floor_div(std::max(start.down, end.down) + grown, twice_milli);
    for (std::int64_t down = first_row; down <= last_row; ++down) {
        for (std::int64_t across = first_column; across <= last_column; ++across) {
            if (!obstacle(across, down)) { continue; }
            const Half low{.across = across * twice_milli, .down = down * twice_milli};
            const Half high{.across = low.across + twice_milli, .down = low.down + twice_milli};
            if (square_cuts(start, end, low, high, radius_)) { return true; }
        }
    }
    return false;
}

auto Hierarchy::marked(Leaf leaf) const noexcept -> bool {
    return marked(leaf, layout_->square(leaf));
}

auto Hierarchy::marked(Leaf leaf, Square square) const noexcept -> bool {
    return (mark_of(leaf, square) & near_mark) != 0;
}

auto Hierarchy::mark_of(Leaf leaf, Square square) const noexcept -> std::uint8_t {
    const std::int64_t column = square.left / milli;
    const std::int64_t row = square.top / milli;
    const auto storage = static_cast<std::size_t>(((row / storage_side) * across()) + (column / storage_side));
    if (storage >= storages_.size() || storages_[storage].marks.empty()) { return 0; }
    const Storage& held = storages_[storage];
    const std::size_t tile = place_in(column % storage_side, row % storage_side);
    const std::size_t place =
        held.firsts.empty() ? tile : at(held.firsts, tile) + static_cast<std::size_t>(layout_->sub_of(leaf));
    return at(held.marks, place);
}

auto Hierarchy::closed(Leaf leaf) const noexcept -> bool {
    return (mark_of(leaf, layout_->square(leaf)) & closed_mark) != 0;
}

auto Hierarchy::cost_at_point(std::int64_t across, std::int64_t down) const noexcept -> Cost {
    if (across < 0 || down < 0 || across >= std::int64_t{width_} * milli || down >= std::int64_t{height_} * milli) {
        return 0;
    }
    const std::int64_t column = across / milli;
    const std::int64_t row = down / milli;
    const std::uint64_t mask = layout_->mask((row * width_) + column);
    if (mask != 0 && ((mask >> static_cast<std::uint64_t>(layout_->sub_at(across, down))) & 1U) != 0) { return 0; }
    if (closes_ && closed(layout_->leaf_at(across, down))) { return 0; }
    return cost_at(costs_, ((row + 1) * stride_) + column + 1);
}

template <class Visit>
auto Hierarchy::steps(Leaf leaf, const Visit& visit) const noexcept -> void {
    if (cost(leaf) == 0) { return; }
    if (plain(leaf)) {
        plain_steps(leaf, visit);
    } else {
        mixed_steps(leaf, visit);
    }
}

// From a whole tile all whose neighbours are whole and no shape near, nor a tile the kind can't cross for a kind with
// a radius (`plain_tile`, decision 474): the eight ways, priced from the costs alone, as before m5b.
template <class Visit>
auto Hierarchy::plain_steps(Leaf leaf, const Visit& visit) const noexcept -> void {
    const std::int64_t from = padded(leaf);
    for (std::size_t way = 0; way < ways.size(); ++way) {
        const Cost cost = step_cost(costs_, stride_, from, way);
        if (cost != 0) { visit(leaf + ways[way].across + (std::int64_t{ways[way].down} * width_), cost); }
    }
}

// From any leaf: round 4's steps (the hierarchy lab, cpp/round4.cpp's `around`): each leaf along each of its four
// sides, east, west, south and north (`side_steps`), then each leaf touching it at a corner alone, south-east,
// south-west, north-east and north-west, the two beside that corner crossed (`corner_steps`: no corner cut). A step
// whose segment comes within the kind's radius of a shape is none (decision 454), asked only where one of its leaves
// is marked. The segment tested runs between the points a walker stands on, the centres floored (decision 461): a run
// of steps one way is then the very line it walks. It lies within half a milli-tile of the two leaves, and a mark's box
// is grown by a milli-tile past the radius, so a shape it could come within the radius of marks one of them.
template <class Visit>
auto Hierarchy::mixed_steps(Leaf leaf, const Visit& visit) const noexcept -> void {
    const Layout& layout = *layout_;
    const Square here = layout.square(leaf);
    const Half centre{.across = (2 * here.left) + here.side, .down = (2 * here.top) + here.side};
    const Half standing = floored(centre);
    const Cost own = cost(leaf);
    const bool own_mark = marked(leaf, here);
    const bool own_rough = rough(layout.tile_of(leaf));
    const auto offer = [&](Leaf next, Square square, bool diagonal, Cost beside, Cost other_beside) noexcept -> void {
        const Cost other = cost_at_point(square.left, square.top);
        if (other == 0) { return; }
        const Half there{.across = (2 * square.left) + square.side, .down = (2 * square.top) + square.side};
        if ((own_mark || marked(next, square)) && layout.cuts(standing, floored(there), radius_)) { return; }
        // Decision 474: near a tile it can't cross, or the map's edge, no step comes nearer to it than the radius.
        if ((own_rough || rough(layout.tile_of(next))) && terrain_cuts(standing, floored(there))) { return; }
        visit(next, leaf_step(here.side, own, square.side, other, there.across - centre.across,
                              there.down - centre.down, diagonal, beside, other_beside));
    };
    side_steps(here, offer);
    corner_steps(here, offer);
}

// The leaf of the map the point (`across`, `down`), milli-tiles, is on; none off the map.
auto Hierarchy::look(std::int64_t across, std::int64_t down) const noexcept -> Leaf {
    if (across < 0 || down < 0 || across >= std::int64_t{width_} * milli || down >= std::int64_t{height_} * milli) {
        return no_leaf;
    }
    return layout_->leaf_at(across, down);
}

// `offer(next, square, false, 0, 0)` for each leaf, `square` its own, along each side of the square `here`, in turn
// east, west, south, north.
template <class Offer>
auto Hierarchy::side_steps(Square here, const Offer& offer) const noexcept -> void {
    const Layout& layout = *layout_;
    const std::array<std::int64_t, straight_ways> fixed = {here.left + here.side, here.left - 1, here.top + here.side,
                                                           here.top - 1};
    for (std::size_t side = 0; side < fixed.size(); ++side) {
        const bool upright = side < 2;           // east and west: the leaves along a column
        const std::int64_t line = fixed[side];   // I1: below its size
        std::int64_t along = upright ? here.top : here.left;
        const std::int64_t end = along + here.side;
        while (along < end) {
            const Leaf next = upright ? look(line, along) : look(along, line);
            if (next == no_leaf) { break; }
            const Square there = layout.square(next);
            offer(next, there, false, Cost{0}, Cost{0});
            along = (upright ? there.top : there.left) + there.side;
        }
    }
}

// `offer(next, square, true, beside, other_beside)` for each leaf touching the square `here` at one of its corners
// alone, south-east, south-west, north-east then north-west, the two leaves beside that corner crossed at `beside` and
// `other_beside`.
template <class Offer>
auto Hierarchy::corner_steps(Square here, const Offer& offer) const noexcept -> void {
    const Layout& layout = *layout_;
    constexpr std::array<std::array<bool, 2>, 4> corners = {
        {{true, true}, {false, true}, {true, false}, {false, false}}};   // east, south
    for (const auto& [east, south] : corners) {
        const std::int64_t corner_across = east ? here.left + here.side : here.left;
        const std::int64_t corner_down = south ? here.top + here.side : here.top;
        const std::int64_t past_across = east ? corner_across : corner_across - 1;
        const std::int64_t past_down = south ? corner_down : corner_down - 1;
        const Leaf diagonal = look(past_across, past_down);
        if (diagonal == no_leaf) { continue; }
        const Square there = layout.square(diagonal);
        const bool touches = (east ? there.left == corner_across : there.left + there.side == corner_across) &&
                             (south ? there.top == corner_down : there.top + there.side == corner_down);
        if (!touches) { continue; }
        const Cost beside = cost_at_point(past_across, south ? corner_down - 1 : corner_down);   // across the column
        const Cost other_beside = cost_at_point(east ? corner_across - 1 : corner_across, past_down);   // the row
        if (beside == 0 || other_beside == 0) { continue; }
        offer(diagonal, there, true, beside, other_beside);
    }
}

template <class Visit>
auto Hierarchy::tile_steps(Spot spot, const Visit& visit) const noexcept -> void {
    const std::int64_t from = ((std::int64_t{spot.down} + 1) * stride_) + spot.across + 1;
    for (std::size_t way = 0; way < ways.size(); ++way) {
        const Cost cost = step_cost(costs_, stride_, from, way);
        if (cost != 0) { visit(way, cost); }
    }
}

template <class Visit>
auto Hierarchy::local(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void {
    if (storage >= storages_.size()) { return; }
    const Storage& held = storages_[storage];
    if (held.firsts.empty()) {
        const auto across = static_cast<std::int64_t>(place) % storage_side;
        const auto down = static_cast<std::int64_t>(place) / storage_side;
        if (held.plain || plain_tile(((held.first.down + down) * width_) + held.first.across + across)) {
            plain_local(storage, place, visit);
            return;
        }
    }
    steps(leaf_of(storage, place), [&](Leaf next, Cost cost) noexcept -> void {
        const Located found = locate(next);
        if (found.storage == storage) { visit(found.place, cost); }
    });
}

// `local` for a whole tile among whole tiles, no shape near: the steps to its neighbours in the storage tile, by
// place.
template <class Visit>
auto Hierarchy::plain_local(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void {
    if (storage >= storages_.size()) { return; }
    const Storage& held = storages_[storage];
    const auto across = static_cast<std::int64_t>(place) % storage_side;
    const auto down = static_cast<std::int64_t>(place) / storage_side;
    const Spot spot{.across = static_cast<std::int32_t>(held.first.across + across),   // I2: a tile of the map
                    .down = static_cast<std::int32_t>(held.first.down + down)};
    tile_steps(spot, [&](std::size_t way, Cost cost) noexcept -> void {
        const std::int64_t next_across = across + ways[way].across;   // I1: `tile_steps` gives ways
        const std::int64_t next_down = down + ways[way].down;
        if (next_across < 0 || next_across >= held.columns || next_down < 0 || next_down >= held.rows) { return; }
        visit(place_in(next_across, next_down), cost);
    });
}

template <class Visit>
auto Hierarchy::around(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void {
    if (storage >= storages_.size()) { return; }
    const Storage& held = storages_[storage];
    const Place piece = at(held.pieces, place);
    if (!held.plain) {
        local(storage, place, [&](std::size_t next, Cost cost) noexcept -> void {
            if (at(held.pieces, next) == piece) { visit(next, cost); }
        });
        return;
    }
    // Every tile of it whole and no shape near: as `local` and the piece's filter give them, in the same order, with
    // a neighbour's piece looked at before its step is priced. As often as a search or a build steps, and as before
    // m5b.
    const auto across = static_cast<std::int64_t>(place) % storage_side;
    const auto down = static_cast<std::int64_t>(place) / storage_side;
    const std::int64_t padded = ((held.first.down + down + 1) * stride_) + held.first.across + across + 1;
    for (std::size_t way = 0; way < ways.size(); ++way) {
        const std::int64_t next_across = across + ways[way].across;   // I1: `way` is one of `ways`
        const std::int64_t next_down = down + ways[way].down;
        if (next_across < 0 || next_across >= held.columns || next_down < 0 || next_down >= held.rows) { continue; }
        const std::size_t next = place_in(next_across, next_down);
        if (at(held.pieces, next) != piece) { continue; }
        const Cost cost = step_cost(costs_, stride_, padded, way);
        if (cost != 0) { visit(next, cost); }
    }
}

auto Hierarchy::piece(Leaf leaf) const noexcept -> Piece {
    if (spoiled_ || leaf < 0) { return no_piece; }
    const Located found = locate(leaf);
    if (found.storage >= storages_.size()) { return no_piece; }
    const Place within = at(storages_[found.storage].pieces, found.place);
    return within == no_place ? no_piece : storages_[found.storage].first_piece + static_cast<Piece>(within);
}

auto Hierarchy::node(Leaf leaf) const noexcept -> Node {
    if (leaf < 0) { return no_node; }
    const Located found = locate(leaf);
    if (found.storage >= storages_.size() || storages_[found.storage].nodes.empty()) { return no_node; }
    const Place within = at(storages_[found.storage].nodes, found.place);
    return within == no_place ? no_node : storages_[found.storage].first_node + within;
}

auto Hierarchy::leaf(Node node) const noexcept -> Leaf {
    const std::size_t storage = at(node_storages_, node);
    if (node >= node_storages_.size() || storage >= storages_.size()) { return no_leaf; }
    return leaf_of(storage, at(storages_[storage].sides, node - storages_[storage].first_node));
}

auto Hierarchy::centre(Node node) const noexcept -> Half {
    const std::size_t storage = at(node_storages_, node);
    if (node >= node_storages_.size() || storage >= storages_.size()) { return Half{}; }
    return centre_of(storage, at(storages_[storage].sides, node - storages_[storage].first_node));
}

auto Hierarchy::edges(Node node) const noexcept -> std::span<const Edge> {
    const std::size_t storage = at(node_storages_, node);
    if (node >= node_storages_.size() || storage >= storages_.size()) { return {}; }
    const Storage& held = storages_[storage];
    const std::size_t within = node - held.first_node;
    const std::size_t first = at(held.starts, within);
    const std::size_t end = at(held.starts, within + 1);
    if (first > end || end > held.edges.size()) { return {}; }
    return std::span{held.edges}.subspan(first, end - first);
}

auto Hierarchy::wide_of(const Storage& held, std::size_t index) noexcept -> Cost {
    const auto found = std::ranges::lower_bound(held.wide, index, std::less{},
                                                [](const Wide& wide) noexcept -> std::size_t { return wide.edge; });
    return found != held.wide.end() && found->edge == index ? found->cost : Cost{wide_edge};
}

template <class Visit>
auto Hierarchy::far(Node node, const Visit& visit) const noexcept -> void {
    const std::size_t storage = at(node_storages_, node);
    if (node >= node_storages_.size() || storage >= storages_.size()) { return; }
    const Storage& held = storages_[storage];
    const std::size_t within = node - held.first_node;
    const std::size_t end = std::min<std::size_t>(at(held.starts, within + 1), held.edges.size());
    for (std::size_t index = at(held.starts, within); index < end; ++index) {
        const Edge edge = held.edges[index];
        visit(edge.to, edge.cost != wide_edge ? Cost{edge.cost} : wide_of(held, index));
    }
}

auto Hierarchy::edge_cost(Node node, std::size_t index) const noexcept -> Cost {
    Cost cost = 0;
    std::size_t at_edge = 0;
    far(node, [&](Node, Cost whole) noexcept -> void {
        if (at_edge == index) { cost = whole; }
        ++at_edge;
    });
    return cost;
}

auto Hierarchy::reach(Piece piece) const noexcept -> Piece {
    return piece >= 0 ? at(reaches_, static_cast<std::size_t>(piece)) : no_piece;
}

auto Hierarchy::region(Piece piece) const noexcept -> Piece {
    return piece >= 0 ? at(regions_, static_cast<std::size_t>(piece)) : no_piece;
}

auto Hierarchy::tree_parent(std::size_t node) const noexcept -> std::int32_t {
    return node < tree_parents_.size() ? tree_parents_[node] : no_parent;
}

auto Hierarchy::tree_altitude(std::size_t node) const noexcept -> std::int32_t {
    return at(tree_altitudes_, node);
}

// A storage tile's leaves, as the layout has them: where each tile's leaves start among the tile's, when some tile
// of it is cut; and each leaf's mark (decision 454).
auto Hierarchy::lay(std::size_t storage) -> void {
    if (storage >= storages_.size()) { return; }
    lay_firsts(storage);
    lay_marks(storage);
    Storage& held = storages_[storage];
    held.plain = held.firsts.empty();
    for (std::int64_t down = 0; down < held.rows && held.plain; ++down) {
        for (std::int64_t across = 0; across < held.columns && held.plain; ++across) {
            held.plain = plain_tile(tile_in(storage, across, down));
        }
    }
}

// The map's tile at (`across`, `down`) of `storage`, tiles from its first.
auto Hierarchy::tile_in(std::size_t storage, std::int64_t across, std::int64_t down) const noexcept -> std::int64_t {
    const Spot first = first_spot(storage);
    return ((first.down + down) * std::int64_t{width_}) + first.across + across;
}

// Where each tile's leaves start among `storage`'s, by the tile's place: none kept when no tile of it is cut, a place
// then being its tile's.
auto Hierarchy::lay_firsts(std::size_t storage) -> void {
    Storage& held = storages_[storage];
    const Spot first = first_spot(storage);
    const std::int64_t columns = columns_of(storage);
    const std::int64_t rows = rows_of(storage);
    held.firsts.clear();
    held.owners.clear();
    if (layout_->split_in(first.across, first.down, first.across + columns - 1, first.down + rows - 1) == 0) { return; }
    held.firsts.assign(storage_tiles + 1, 0);
    Place next = 0;
    for (std::size_t place = 0; place < storage_tiles; ++place) {
        held.firsts[place] = next;
        const auto across = static_cast<std::int64_t>(place) % storage_side;
        const auto down = static_cast<std::int64_t>(place) / storage_side;
        const bool on_map = across < columns && down < rows;
        // I2: at most 64 leaves a tile, 4,096 tiles
        next += on_map ? static_cast<Place>(layout_->leaves_of(tile_in(storage, across, down))) : 1U;
    }
    held.firsts[storage_tiles] = next;
    held.owners.reserve(next);
    for (std::size_t place = 0; place < storage_tiles; ++place) {
        // I2: a place among a storage tile's 4,096 tiles
        held.owners.insert(held.owners.end(), held.firsts[place + 1] - held.firsts[place],
                           static_cast<std::uint16_t>(place));
    }
}

// Each of `storage`'s leaves' mark (decision 454): none kept when none is marked. A marked leaf a footprint doesn't
// block is closed when its centre, floored as a walker stands on it, is within the kind's radius of a shape listed on
// its tile, touching counting (decision 462): so no open leaf's centre lies inside a grown shape, whatever the radius.
// Every shape that near is listed there, and its box marks the leaf. With the masks made from the shapes, at radius 0
// and 2, 4 or 5 a side none is closed: a sub-tile whose centre a shape covers is blocked already. A leaf of a `rough`
// tile the kind crosses is closed too when its centre is nearer than the radius to a tile the kind can't cross, or
// past the map's edge, touching allowed (decision 474): a body of half a tile fits a corridor one tile wide.
auto Hierarchy::lay_marks(std::size_t storage) -> void {
    Storage& held = storages_[storage];
    const Layout& layout = *layout_;
    held.marks.clear();
    held.closed = false;
    std::vector<std::uint8_t> marks;
    for (std::int64_t down = 0; down < rows_of(storage); ++down) {
        for (std::int64_t across = 0; across < columns_of(storage); ++across) {
            const std::int64_t tile = tile_in(storage, across, down);
            const bool shaped = layout.listed(tile);
            // Decision 474: a tile the kind crosses with one it can't, or the map's edge, near.
            const bool rough_here = rough(tile) && !obstacle(tile % width_, tile / width_);
            if (!shaped && !rough_here) { continue; }
            for (std::int64_t sub = 0; sub < layout.leaves_of(tile); ++sub) {
                const Leaf leaf = layout.leaf(tile, sub);
                const std::uint8_t mark = mark_of_leaf(leaf, shaped, rough_here);
                if (mark == 0) { continue; }
                if (marks.empty()) { marks.assign(leaves_in(storage), 0); }
                set(marks, place_of(leaf), mark);
                held.closed = held.closed || (mark & closed_mark) != 0;
            }
        }
    }
    held.marks = std::move(marks);
}

// `leaf`'s mark, its tile `shaped` when a shape is listed on it and `rough_here` when it's a rough tile the kind
// crosses (`lay_marks`): `near_mark` when a listed shape's box grown by the radius meets it, with `closed_mark` when
// it's open and its centre, floored, is within the radius of a listed shape or nearer than it to a tile the kind can't
// cross or past the map's edge.
auto Hierarchy::mark_of_leaf(Leaf leaf, bool shaped, bool rough_here) const noexcept -> std::uint8_t {
    const Layout& layout = *layout_;
    const Square square = layout.square(leaf);
    const bool near = shaped && layout.marked(square, radius_);
    if (!near && !rough_here) { return 0; }
    const Half centre =
        floored(Half{.across = (2 * square.left) + square.side, .down = (2 * square.top) + square.side});
    const std::array<std::int64_t, 1> listed{layout.tile_of(leaf)};
    const bool closing = !layout.blocked(leaf) &&
                         ((near && layout.cuts(centre, centre, radius_, listed)) ||
                          (rough_here && terrain_near(centre, centre, square.left / milli, square.top / milli)));
    return static_cast<std::uint8_t>((near ? near_mark : 0U) | (closing ? closed_mark : 0U));
}

// Whether some leaf of the map is closed, from each storage tile's: after the tiles' marks are laid.
auto Hierarchy::count_closed() noexcept -> void {
    closes_ = std::ranges::any_of(storages_, [](const Storage& storage) noexcept -> bool { return storage.closed; });
}

auto Hierarchy::count_leaves() noexcept -> void {
    most_leaves_ = storage_tiles;
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) {
        most_leaves_ = std::max(most_leaves_, leaves_in(storage));
    }
}

// The piece `piece` of `storage` flooded from the leaf at `first`, its first: every leaf of the tile and of its cost
// a step leads to, from one to the next.
auto Hierarchy::flood(std::size_t storage, std::size_t first, Place piece, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    std::vector<Place>& pieces = storages_[storage].pieces;
    const Cost cost = linked_cost(storage, first, workshop);
    set(pieces, first, piece);
    workshop.stack.assign(1, static_cast<Place>(first));   // I2: a place in a storage tile
    while (!workshop.stack.empty()) {
        const std::size_t place = workshop.stack.back();
        workshop.stack.pop_back();
        linked_steps(storage, place, workshop, [&](std::size_t next, Cost) noexcept -> void {
            if (at(pieces, next) != no_place || linked_cost(storage, next, workshop) != cost) { return; }
            // I1: never full: `cut` made room for every leaf of the tile, and a leaf is stacked once, its piece set.
            if (workshop.stack.size() == workshop.stack.capacity()) { return; }
            set(pieces, next, piece);
            workshop.stack.push_back(static_cast<Place>(next));   // I2: a place in a storage tile
        });
    }
}

// `storage`'s steps inside it found once into `workshop` (its `step_*`), with each leaf's cost; none for a tile all
// of whose steps are between whole tiles no shape is near. Throws std::bad_alloc.
auto Hierarchy::link(std::size_t storage, Workshop& workshop) const -> void {
    workshop.linked = storage;
    workshop.step_firsts.clear();
    workshop.step_places.clear();
    workshop.step_costs.clear();
    workshop.leaf_costs.clear();
    if (storage >= storages_.size() || storages_[storage].plain) { return; }
    const std::size_t leaves = leaves_in(storage);
    workshop.step_firsts.reserve(leaves + 1);
    workshop.leaf_costs.reserve(leaves);
    std::size_t room = std::min(workshop.step_places.capacity(), workshop.step_costs.capacity());
    for (std::size_t place = 0; place < leaves; ++place) {
        // I2: fewer steps than 32 bits count, a storage tile's
        workshop.step_firsts.push_back(static_cast<std::uint32_t>(workshop.step_places.size()));
        workshop.leaf_costs.push_back(cost(leaf_of(storage, place)));
        // Room made first for the most steps a leaf has, so that nothing is allocated inside `local`, which can't
        // throw.
        if (workshop.step_places.size() + most_steps > room) {
            room = std::max(2 * room, workshop.step_places.size() + most_steps);
            workshop.step_places.reserve(room);
            workshop.step_costs.reserve(room);
        }
        local(storage, place, [&](std::size_t next, Cost cost) noexcept -> void {
            if (workshop.step_places.size() >= room) { return; }        // I1: never, as above
            workshop.step_places.push_back(static_cast<Place>(next));   // I2: a place in the storage tile
            // I2: a step's cost, under 32 bits: a few tiles' costs times LOUM_PATH_STRAIGHT at the most
            workshop.step_costs.push_back(static_cast<std::uint32_t>(cost));
        });
    }
    workshop.step_firsts.push_back(static_cast<std::uint32_t>(workshop.step_places.size()));
}

// `local`'s steps, read from what `link` found when it's this tile's.
template <class Visit>
auto Hierarchy::linked_steps(std::size_t storage, std::size_t place, const Workshop& workshop,
                             const Visit& visit) const noexcept -> void {
    if (workshop.linked != storage || workshop.step_firsts.empty()) {
        local(storage, place, visit);
        return;
    }
    const std::size_t first = at(workshop.step_firsts, place);
    const std::size_t end = at(workshop.step_firsts, place + 1);
    for (std::size_t step = first; step < end && step < workshop.step_places.size(); ++step) {
        visit(std::size_t{workshop.step_places[step]}, Cost{at(workshop.step_costs, step)});
    }
}

// The cost of the leaf at `place` of `storage`, read from what `link` found when it's this tile's.
auto Hierarchy::linked_cost(std::size_t storage, std::size_t place, const Workshop& workshop) const noexcept -> Cost {
    if (workshop.linked != storage || workshop.leaf_costs.empty()) { return cost(leaf_of(storage, place)); }
    return at(workshop.leaf_costs, place);
}

// A storage tile's pieces: each leaf not yet of one starts one, which floods. Leaves are taken in place order, tile
// by tile row by row, so a tile's pieces come numbered by their first leaf (decision 430).
auto Hierarchy::cut(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    link(storage, workshop);
    storages_[storage].pieces.assign(leaves_in(storage), no_place);
    workshop.stack.reserve(
        leaves_in(storage));                  // room made here, so a flood's steps, which can't throw, allocate none
    storages_[storage].piece_costs.clear();   // an edit cuts a tile again
    const Spot first = first_spot(storage);
    const std::int64_t columns = columns_of(storage);
    const std::int64_t rows = rows_of(storage);
    for (std::int64_t down = 0; down < rows; ++down) {
        for (std::int64_t across = 0; across < columns; ++across) {
            const std::int64_t tile = ((first.down + down) * std::int64_t{width_}) + first.across + across;
            for (std::int64_t sub = 0; sub < layout_->leaves_of(tile); ++sub) {
                const Leaf leaf = layout_->leaf(tile, sub);
                const Cost cost = this->cost(leaf);
                const std::size_t place = place_of(leaf);
                if (cost == 0 || at(storages_[storage].pieces, place) != no_place) { continue; }
                // I2: fewer pieces than a storage tile has leaves; a cost read from a byte.
                const auto piece = static_cast<Place>(storages_[storage].piece_costs.size());
                storages_[storage].piece_costs.push_back(static_cast<std::uint8_t>(cost));
                flood(storage, place, piece, workshop);
            }
        }
    }
    storages_[storage].piece_costs.shrink_to_fit();
}

// Decision 430: in tile order, on one thread.
auto Hierarchy::number_pieces() noexcept -> void {
    Piece next = 0;
    for (Storage& storage : storages_) {
        storage.first_piece = next;
        next += static_cast<Piece>(storage.piece_costs.size());   // I2: fewer pieces than the map has leaves
    }
}

// The steps from the leaf at `place` of `storage` to later leaves of other pieces that `holder` holds: a step is
// held by the lower of its two leaves' storage tiles, so every step between two tiles is with the others between
// them, whichever way it goes, and their border is cut into stretches once. A later leaf is one whose centre is
// lower down the map, or as low and further east: from a whole tile among whole tiles, its east, south, south-east
// and south-west neighbours.
auto Hierarchy::borders(std::size_t storage, std::size_t place, std::size_t holder, Workshop& workshop) const -> void {
    const Leaf low = leaf_of(storage, place);
    const Piece low_piece = piece(low);
    if (low_piece == no_piece) { return; }
    const Layout& layout = *layout_;
    const Half from = layout.centre(low);
    const std::int64_t sub_tiles = layout.sub_tiles();
    // Room made first for the most steps a leaf has, so that `add`, called where nothing can throw, allocates none.
    if (workshop.borders.capacity() - workshop.borders.size() < most_steps) {
        workshop.borders.reserve(std::max(2 * workshop.borders.capacity(), workshop.borders.size() + most_steps));
    }
    const auto add = [&](Leaf high, Cost cost) noexcept -> void {
        const Piece high_piece = piece(high);
        if (high_piece == low_piece || std::min(storage, storage_of(high)) != holder) { return; }
        const Half next = layout.centre(high);
        Border border;
        border.low_piece = std::min(low_piece, high_piece);
        border.high_piece = std::max(low_piece, high_piece);
        // Decision 453: the bucket of the step's middle, on the grid of LOUM_MOSAIC_PORTAL tiles; and twice the
        // middle in units of a quarter of the least side a leaf may have, a whole number at every size.
        border.square_across = (from.across + next.across) / (quarters * portal_milli);
        border.square_down = (from.down + next.down) / (quarters * portal_milli);
        border.twice_across = (from.across + next.across) * sub_tiles / milli;
        border.twice_down = (from.down + next.down) * sub_tiles / milli;
        border.low = low;
        border.high = high;
        // I2: one step's cost, 4 * 255 * 707 at most
        border.cost = static_cast<std::uint32_t>(std::min<Cost>(cost, std::numeric_limits<std::uint32_t>::max()));
        if (workshop.borders.size() == workshop.borders.capacity()) { return; }   // I1: never, as above
        workshop.borders.push_back(border);
    };
    if (plain(low)) {
        for (const std::size_t way : later_ways) {
            if (way >= ways.size()) { continue; }
            const Cost cost = step_cost(costs_, stride_, padded(low), way);
            if (cost != 0) { add(low + ways[way].across + (std::int64_t{ways[way].down} * width_), cost); }
        }
        return;
    }
    steps(low, [&](Leaf high, Cost cost) noexcept -> void {
        const Half next = layout.centre(high);
        if (next.down > from.down || (next.down == from.down && next.across > from.across)) { add(high, cost); }
    });
}

// A storage tile's portals: every step between two pieces that the tile holds, sorted into stretches, one portal
// each. Those are the steps from its leaves to later ones, but a step west off its first column to a later leaf,
// which the tile to the west holds; and so, from the first column of the tile to the east, the steps west onto this
// one. Reads the pieces of the tiles round it, which `cut` finished.
auto Hierarchy::open(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    workshop.borders.clear();
    const auto leaves = [&](std::size_t tile_storage, std::int64_t across, std::int64_t down,
                            std::size_t holder) -> void {
        const std::vector<Place>& firsts = storages_[tile_storage].firsts;
        const std::size_t tile = place_in(across, down);
        const std::size_t first = firsts.empty() ? tile : at(firsts, tile);
        const std::size_t end = firsts.empty() ? tile + 1 : at(firsts, tile + 1);
        for (std::size_t place = first; place < end; ++place) { borders(tile_storage, place, holder, workshop); }
    };
    for (std::int64_t down = 0; down < rows_of(storage); ++down) {
        for (std::int64_t across = 0; across < columns_of(storage); ++across) {
            leaves(storage, across, down, storage);
        }
    }
    const bool has_east = (static_cast<std::int64_t>(storage) + 1) % this->across() != 0;
    if (has_east) {
        for (std::int64_t down = 0; down < rows_of(storage + 1); ++down) { leaves(storage + 1, 0, down, storage); }
    }
    std::ranges::sort(workshop.borders, border_before);
    std::vector<Portal>& portals = storages_[storage].portals;
    portals.clear();   // an edit looks for a tile's again
    for (std::size_t first = 0; first < workshop.borders.size();) {
        std::size_t end = first + 1;
        while (end < workshop.borders.size() && same_stretch(workshop.borders[first], workshop.borders[end])) { ++end; }
        portals.push_back(middle_of(workshop.borders, first, end));
        first = end;
    }
    // Decision 430: by their leaves, whatever pieces they join.
    std::ranges::sort(portals, [](const Portal& left, const Portal& right) noexcept -> bool {
        return left.low != right.low ? left.low < right.low : left.high < right.high;
    });
    portals.shrink_to_fit();
}

// The storage tile `offset` away from `storage`; `storages_.size()`, which is none, when the map has none there.
auto Hierarchy::beside(std::size_t storage, Offset offset) const noexcept -> std::size_t {
    const auto number = static_cast<std::int64_t>(storage);
    const std::int64_t column = (number % across()) + offset.across;
    const std::int64_t row = (number / across()) + offset.down;
    if (column < 0 || column >= across() || row < 0 || row >= storages_along(height_)) { return storages_.size(); }
    return static_cast<std::size_t>((row * across()) + column);   // I2: one of the map's storage tiles
}

// The storage tiles `offsets` away from each of `tiles`, those the map has: ascending, each once.
template <std::size_t Count>
auto Hierarchy::round(const std::vector<std::size_t>& tiles, const std::array<Offset, Count>& offsets) const
    -> std::vector<std::size_t> {
    std::vector<std::size_t> all;
    all.reserve(tiles.size() * Count);
    for (const std::size_t tile : tiles) {
        for (const Offset offset : offsets) {
            if (const std::size_t near = beside(tile, offset); near < storages_.size()) { all.push_back(near); }
        }
    }
    std::ranges::sort(all);
    const auto repeated = std::ranges::unique(all);
    all.erase(repeated.begin(), repeated.end());
    return all;
}

// The leaves of `storage` that a portal of `holder` stands on, marked as nodes of it.
auto Hierarchy::stand_on(std::size_t storage, std::size_t holder) noexcept -> void {
    if (storage >= storages_.size() || holder >= storages_.size()) { return; }
    std::vector<Place>& nodes = storages_[storage].nodes;
    for (const Portal portal : storages_[holder].portals) {
        if (storage_of(portal.low) == storage) { set(nodes, place_of(portal.low), Place{0}); }
        if (storage_of(portal.high) == storage) { set(nodes, place_of(portal.high), Place{0}); }
    }
}

// A storage tile's nodes: each of its leaves a portal stands on, numbered among the tile's by its place (decision
// 430). The portals are its own and those of the tiles before it that hold a step onto it (`holding`). Writes the
// tile's own nodes and reads the others' portals, which `open` finished: a parallel build's loop, as `cut`.
auto Hierarchy::stand(std::size_t storage) -> void {
    if (storage >= storages_.size()) { return; }
    Storage& held = storages_[storage];
    held.nodes.assign(leaves_in(storage), no_place);
    for (const Offset offset : holding) { stand_on(storage, beside(storage, offset)); }
    held.sides.clear();   // an edit numbers a tile's again
    for (std::size_t place = 0; place < held.nodes.size(); ++place) {
        if (held.nodes[place] == no_place) { continue; }
        held.nodes[place] = static_cast<Place>(held.sides.size());   // I2: fewer nodes than leaves
        held.sides.push_back(static_cast<Place>(place));             // I2: a place in a storage tile
    }
    held.sides.shrink_to_fit();
}

// Decision 430: the tiles' nodes numbered among the kind's, the tiles in order, on one thread.
auto Hierarchy::number_nodes() -> void {
    Node next = 0;
    for (Storage& storage : storages_) {
        storage.first_node = next;
        next += static_cast<Node>(storage.sides.size());   // I2: fewer nodes than the map has leaves
    }
    node_storages_.clear();
    node_storages_.reserve(next);
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) {
        node_storages_.insert(node_storages_.end(), storages_[storage].sides.size(),
                              static_cast<std::uint32_t>(storage));   // I2: fewer tiles than leaves
    }
}

auto Hierarchy::count_portals() noexcept -> void {
    portal_count_ = 0;
    for (const Storage& storage : storages_) { portal_count_ += storage.portals.size(); }
}

// The edges across `holder`'s portals from the nodes of `storage`, one of the tiles a portal of `holder` can
// stand on.
auto Hierarchy::crossings_of(std::size_t storage, std::size_t holder, Workshop& workshop) const -> void {
    if (holder >= storages_.size() || storage >= storages_.size()) { return; }
    for (const Portal& portal : storages_[holder].portals) {
        if (storage_of(portal.low) == storage) {
            workshop.crossings.push_back(Crossing{.from = at(storages_[storage].nodes, place_of(portal.low)),
                                                  .edge = Edge{.to = node(portal.high), .cost = portal.cost}});
        }
        if (storage_of(portal.high) == storage) {
            workshop.crossings.push_back(Crossing{.from = at(storages_[storage].nodes, place_of(portal.high)),
                                                  .edge = Edge{.to = node(portal.low), .cost = portal.cost}});
        }
    }
}

// The edges across portals from each node of `storage`, sorted by node: its own portals', and those of the tiles
// before it that hold a portal onto it (`borders`): the tile to the west and the three above.
auto Hierarchy::crossings(std::size_t storage, Workshop& workshop) const -> void {
    workshop.crossings.clear();
    crossings_of(storage, storage, workshop);
    const auto number = static_cast<std::int64_t>(storage);
    const std::int64_t column = number % across();
    if (column > 0) { crossings_of(storage, storage - 1, workshop); }
    if (number >= across()) {
        const auto north = static_cast<std::size_t>(number - across());
        crossings_of(storage, north, workshop);
        if (column > 0) { crossings_of(storage, north - 1, workshop); }
        if (column + 1 < across()) { crossings_of(storage, north + 1, workshop); }
    }
    std::ranges::sort(workshop.crossings, [](const Crossing& left, const Crossing& right) noexcept -> bool {
        return left.from != right.from ? left.from < right.from : left.edge.to < right.edge.to;
    });
}

// The cheapest way from the node on the leaf at `from` to the nodes of its piece no other node lies on the way to,
// with what each costs, into `workshop.kept`: the node's part of the piece's reduced clique (decision 427), the
// others being reached through the nodes on the way, for the same cost. A Dijkstra inside the piece in which each
// leaf carries whether a cheapest way to it goes through another node: it does when the leaf it's reached from
// does, or is one, and when two ways cost the same, when either does. A leaf is settled after every leaf a
// cheapest way to it comes by, so it's known then. And once no queued leaf is still clear of other nodes, none
// left to settle can be, since a clear leaf's way is clear all along: the spread ends there, having gone no
// further than the nodes round its own, which is what keeps a piece of many nodes cheap to price.
auto Hierarchy::spread(std::size_t storage, std::size_t from, Workshop& workshop) const -> void {
    if (storage >= storages_.size()) { return; }
    const Storage& held = storages_[storage];
    ++workshop.spread;
    workshop.open.clear();
    set(workshop.reached, from, Cost{0});
    set(workshop.marks, from, workshop.spread);
    set(workshop.through, from, std::uint8_t{0});
    workshop.open.put(static_cast<std::uint32_t>(from), 0);   // I2: a place in a storage tile
    std::size_t clear = 1;                                    // the queued leaves no other node is on the way to
    while (!workshop.open.empty() && clear > 0) {
        const std::size_t place = workshop.open.take();
        const Cost reached = at(workshop.reached, place);
        const bool through = at(workshop.through, place) != 0;
        const Place node = at(held.nodes, place);
        set(workshop.settled, place, workshop.spread);
        if (!through) {
            --clear;
            if (place != from && node != no_place) {
                workshop.kept.push_back(Kept{.to = held.first_node + node, .cost = reached});
            }
        }
        // What a leaf reached from here carries: through another node when this one is, or is one.
        const auto carried = static_cast<std::uint8_t>(through || (place != from && node != no_place) ? 1 : 0);
        if (held.plain) {   // a plain storage tile's steps, read from the costs as fast
            around(storage, place, [&](std::size_t next, Cost cost) noexcept -> void {
                spread_to(workshop, next, reached + cost, carried, clear);
            });
            continue;
        }
        const Place piece = at(held.pieces, place);
        linked_steps(storage, place, workshop, [&](std::size_t next, Cost cost) noexcept -> void {
            if (at(held.pieces, next) == piece) { spread_to(workshop, next, reached + cost, carried, clear); }
        });
    }
}

// A storage tile's tables: each node's edges, across its portals and through its piece, by the node each leads to.
// Reads the nodes of the tiles round it, which `number_nodes` finished.
auto Hierarchy::price(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    link(storage, workshop);
    crossings(storage, workshop);
    std::vector<Edge> edges;
    std::vector<Wide> wide;
    std::vector<std::uint32_t> starts;
    starts.reserve(storages_[storage].sides.size() + 1);
    std::size_t crossing = 0;
    for (std::size_t node = 0; node < storages_[storage].sides.size(); ++node) {
        starts.push_back(static_cast<std::uint32_t>(edges.size()));   // I2: fewer edges than 32 bits count
        workshop.kept.clear();
        for (; crossing < workshop.crossings.size() && workshop.crossings[crossing].from == node; ++crossing) {
            const Edge& across = workshop.crossings[crossing].edge;
            workshop.kept.push_back(Kept{.to = across.to, .cost = across.cost});
        }
        spread(storage, storages_[storage].sides[node], workshop);
        std::ranges::sort(workshop.kept,
                          [](const Kept& left, const Kept& right) noexcept -> bool { return left.to < right.to; });
        for (const Kept& kept : workshop.kept) {
            // A way past 32 bits kept whole beside its edge (`Edge`). I2: fewer edges than 32 bits count.
            if (kept.cost >= Cost{wide_edge}) {
                wide.push_back(Wide{.edge = static_cast<std::uint32_t>(edges.size()), .cost = kept.cost});
            }
            edges.push_back(
                Edge{.to = kept.to, .cost = static_cast<std::uint32_t>(std::min<Cost>(kept.cost, wide_edge))});
        }
    }
    starts.push_back(static_cast<std::uint32_t>(edges.size()));
    edges.shrink_to_fit();
    storages_[storage].edges = std::move(edges);
    storages_[storage].wide = std::move(wide);
    storages_[storage].starts = std::move(starts);
}

// The tree's nodes for one cost gap: `joins` are the portals between pieces whose costs are that far apart, in
// their order. The sets they join are taken as they were before the gap, joined, and one node made for each set
// that results, over the nodes of those it's made of; `holders` is each set's node, by its leader.
auto Hierarchy::raise(Sets& sets, const std::vector<Join>& joins, std::int32_t gap, std::vector<std::int32_t>& holders)
    -> void {
    std::vector<Piece> leaders;
    for (const Join& joined : joins) {
        const Piece low = sets.leader(joined.low);
        const Piece high = sets.leader(joined.high);
        if (low != high) {
            leaders.push_back(low);
            leaders.push_back(high);
        }
    }
    for (std::size_t i = 0; i + 1 < leaders.size(); i += 2) { sets.join(leaders[i], leaders[i + 1]); }
    const auto first_made = static_cast<std::int32_t>(tree_parents_.size());   // I2: fewer nodes than pieces, twice
    for (const Piece before : leaders) {
        const auto leader = static_cast<std::size_t>(sets.leader(before));
        const std::int32_t child = at(holders, static_cast<std::size_t>(before));
        // The set's node, when an earlier one of `leaders` made it: its leader's holder is of this gap then.
        std::int32_t node = at(holders, leader);
        if (node < first_made) {
            node = static_cast<std::int32_t>(tree_parents_.size());   // I2: as above
            tree_parents_.push_back(no_parent);
            tree_altitudes_.push_back(gap);
            // The leader's own node goes under the new one before its holder moves.
            if (at(holders, leader) >= 0) { set(tree_parents_, static_cast<std::size_t>(at(holders, leader)), node); }
            set(holders, leader, node);
        }
        if (child >= 0 && child < first_made) { set(tree_parents_, static_cast<std::size_t>(child), node); }
    }
}

// The pieces joined by their portals, whole (decision 432): Kruskal over the portals in order of the gap between
// the two pieces' costs, a counting sort, equal gaps in the portals' own order (decision 430). The pieces joined
// at no gap are the regions; each greater gap that joins some makes nodes of the tree over them; and what's joined
// at the end is what a walker reaches.
auto Hierarchy::join() -> void {
    std::vector<std::uint8_t> costs;
    for (const Storage& storage : storages_) {
        costs.insert(costs.end(), storage.piece_costs.begin(), storage.piece_costs.end());
    }
    std::vector<std::vector<Join>> by_gap(gaps);
    for (const Storage& storage : storages_) {
        for (const Portal& portal : storage.portals) {
            const Join joined{.low = piece(portal.low), .high = piece(portal.high)};
            const int gap = std::abs(int{at(costs, static_cast<std::size_t>(joined.low))} -
                                     int{at(costs, static_cast<std::size_t>(joined.high))});
            if (static_cast<std::size_t>(gap) < by_gap.size()) {
                by_gap[static_cast<std::size_t>(gap)].push_back(joined);
            }
        }
    }
    Sets sets{costs.size()};
    for (const Join& joined : by_gap.front()) { sets.join(joined.low, joined.high); }
    regions_.assign(costs.size(), no_piece);
    region_count_ = label(sets, regions_);
    tree_parents_.assign(region_count_, no_parent);
    tree_altitudes_.assign(region_count_, 0);
    // Each set's node of the tree, by its leader: its region to begin with.
    std::vector<std::int32_t> holders(costs.size(), no_parent);
    for (std::size_t piece = 0; piece < costs.size(); ++piece) {
        if (sets.leader(static_cast<Piece>(piece)) == static_cast<Piece>(piece)) { holders[piece] = regions_[piece]; }
    }
    for (std::size_t gap = 1; gap < by_gap.size(); ++gap) {
        if (!by_gap[gap].empty()) {
            raise(sets, by_gap[gap], static_cast<std::int32_t>(gap), holders);
        }   // I2: below 256
    }
    reaches_.assign(costs.size(), no_piece);
    static_cast<void>(label(sets, reaches_));   // E3's like: how many reaches there are is asked by nothing yet
}

// One storage tile's hash: its tiles' costs, its pieces, its portals, its nodes and their edges. An edge's far
// node is named by the leaf it stands on, never by its number, which an edit of another tile changes (the nodes
// are numbered by storage tile): so a tile's hash is its own tables' alone, and an edit hashes again only the
// tiles it rebuilt (decision 432). A tile none of whose tiles is cut is hashed as before m5b, to the byte: a place
// by two bytes, a leaf by its tile's four; one some of whose tiles are cut has their masks too, and its places by
// four bytes. A sub-tile is named by its tile's four bytes and its own place in its tile, one more.
auto Hierarchy::hashed(std::size_t storage) const noexcept -> std::uint64_t {
    Fnv hash;
    if (storage >= storages_.size()) { return hash.value(); }
    const Storage& held = storages_[storage];
    const Layout& layout = *layout_;
    const Spot first = first_spot(storage);
    const bool cut_tiles = !held.firsts.empty();
    const std::size_t place_bytes = cut_tiles ? sizeof(Place) : sizeof(std::uint16_t);
    const auto name = [&](Leaf leaf) noexcept -> void {
        hash.add(static_cast<std::uint64_t>(layout.tile_of(leaf)), sizeof(std::uint32_t));   // I2: its bits
        if (leaf >= layout.tiles()) { hash.add(static_cast<std::uint64_t>(layout.sub_of(leaf)), 1); }
    };
    for (std::int64_t down = 0; down < rows_of(storage); ++down) {
        for (std::int64_t across = 0; across < columns_of(storage); ++across) {
            const std::int64_t tile = ((first.down + down) * std::int64_t{width_}) + first.across + across;
            // I2: a byte.
            hash.add(static_cast<std::uint64_t>(cost_at(costs_, padded(tile))), 1);
        }
    }
    if (cut_tiles) {
        for (std::int64_t down = 0; down < rows_of(storage); ++down) {
            for (std::int64_t across = 0; across < columns_of(storage); ++across) {
                hash.add(layout.mask(((first.down + down) * std::int64_t{width_}) + first.across + across));
            }
        }
    }
    hash.add(held.piece_costs.size());
    for (const std::uint8_t cost : held.piece_costs) { hash.add(cost, sizeof(cost)); }
    for (const Place piece : held.pieces) { hash.add(piece, place_bytes); }
    hash.add(held.portals.size());
    for (const Portal& portal : held.portals) {
        name(portal.low);
        name(portal.high);
        hash.add(portal.cost, sizeof(portal.cost));
    }
    hash.add(held.sides.size());
    for (const Place side : held.sides) { hash.add(side, place_bytes); }
    for (const std::uint32_t start : held.starts) { hash.add(start, sizeof(start)); }
    for (std::size_t index = 0; index < held.edges.size(); ++index) {
        const Edge& edge = held.edges[index];
        name(leaf(edge.to));
        hash.add(edge.cost, sizeof(edge.cost));
        // An edge past 32 bits, what it costs whole too: a map with none is hashed as before.
        if (edge.cost == wide_edge) { hash.add(static_cast<std::uint64_t>(wide_of(held, index))); }
    }
    return hash.value();
}

// Decision 428's hash: the map's sides, a kind's radius past 0 (decision 474: its lines keep it, where its tables
// alone may not differ from a point's), then each storage tile's own hash as it's kept, in tile order (decision 430: a
// parallel build hashes each tile on its thread and mixes them here, on one). At radius 0, as it was before.
auto Hierarchy::hashed() const noexcept -> std::uint64_t {
    Fnv hash = sides_hashed(width_, height_, radius_);
    for (const Storage& storage : storages_) { hash.add(storage.hash); }
    return hash.value();
}

auto Hierarchy::hashed_again() const noexcept -> std::uint64_t {
    Fnv hash = sides_hashed(width_, height_, radius_);
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { hash.add(hashed(storage)); }
    return hash.value();
}

auto Hierarchy::hashes_into(std::span<std::uint64_t> hashes) const noexcept -> void {
    // Spoiled, its tables aren't a map's: no tile's hash, as it has no hash of its own.
    for (std::size_t storage = 0; storage < hashes.size(); ++storage) {
        hashes[storage] = spoiled_ ? 0 : hashed(storage);
    }
}

// The costs as given, whatever the masks and the shapes leave of each tile: a tile's own cost, as a fresh build takes
// it.
auto Hierarchy::costs_into(std::span<std::uint8_t> costs) const noexcept -> void {
    for (std::size_t tile = 0; tile < costs.size(); ++tile) {
        // I2: read from a byte; a tile of the map
        costs[tile] = static_cast<std::uint8_t>(cost_at(costs_, padded(static_cast<std::int64_t>(tile))));
    }
}

// What an edit keeps of the nodes as they were numbered before it: the edges of the tiles it leaves as they were
// name nodes by those numbers, and are given the new ones (`renumber`).
struct Hierarchy::Former {
    std::vector<Node> firsts;               // each storage tile's first node
    std::vector<std::uint32_t> storages;    // each node's storage tile
    std::vector<std::size_t> altered;       // the tiles whose nodes aren't what they were, ascending
    std::vector<std::vector<Leaf>> sides;   // and the leaves each one's stood on, in `altered`'s order
};

// The costs of the rectangle that are `storage`'s tiles written, each counted: true when one changed. `crossed` grows
// round each tile the kind now crosses where it didn't, or no longer crosses where it did.
auto Hierarchy::rewrite(std::size_t storage, Spot first, std::int32_t columns, std::int32_t rows,
                        std::span<const std::uint8_t> costs, Layout::Changed& crossed) noexcept -> bool {
    const Spot here = first_spot(storage);
    const std::int64_t from_across = std::max(std::int64_t{first.across}, std::int64_t{here.across});
    const std::int64_t from_down = std::max(std::int64_t{first.down}, std::int64_t{here.down});
    const std::int64_t to_across = std::min(std::int64_t{first.across} + columns, here.across + columns_of(storage));
    const std::int64_t to_down = std::min(std::int64_t{first.down} + rows, here.down + rows_of(storage));
    bool changed = false;
    for (std::int64_t down = from_down; down < to_down; ++down) {
        for (std::int64_t across = from_across; across < to_across; ++across) {
            const auto given = static_cast<std::size_t>(((down - first.down) * columns) + across - first.across);
            const auto place = static_cast<std::size_t>(((down + 1) * stride_) + across + 1);
            const std::uint8_t cost = at(costs, given);
            const std::uint8_t before = at(costs_, place);
            if (cost == before || place >= costs_.size()) { continue; }
            costs_[place] = cost;
            // I1: a byte's value, of which the list holds every one.
            --counts_[before];
            ++counts_[cost];
            changed = true;
            if ((cost == 0) == (before == 0)) { continue; }
            crossed = crossed.right < crossed.left
                          ? Layout::Changed{.left = across, .top = down, .right = across, .bottom = down}
                          : Layout::Changed{.left = std::min(crossed.left, across),
                                            .top = std::min(crossed.top, down),
                                            .right = std::max(crossed.right, across),
                                            .bottom = std::max(crossed.bottom, down)};
        }
    }
    return changed;
}

// The portals of each of `opened` looked for again: the tiles whose portals aren't what they were, in order.
auto Hierarchy::reopen(const std::vector<std::size_t>& opened, Workshop& workshop) -> std::vector<std::size_t> {
    std::vector<std::size_t> moved;
    std::vector<Portal> before;
    for (const std::size_t storage : opened) {
        if (storage >= storages_.size()) { continue; }
        before = storages_[storage].portals;
        open(storage, workshop);
        const bool same = std::ranges::equal(
            before, storages_[storage].portals, [](const Portal& left, const Portal& right) noexcept -> bool {
                return left.low == right.low && left.high == right.high && left.cost == right.cost;
            });
        if (!same) { moved.push_back(storage); }
    }
    return moved;
}

// The leaves `storage`'s nodes stand on, in their order.
auto Hierarchy::side_leaves(std::size_t storage) const -> std::vector<Leaf> {
    std::vector<Leaf> leaves;
    if (storage >= storages_.size()) { return leaves; }
    leaves.reserve(storages_[storage].sides.size());
    for (const Place side : storages_[storage].sides) { leaves.push_back(leaf_of(storage, side)); }
    return leaves;
}

// The nodes of each of `stood` found again from the portals now standing on it: those that aren't what they were
// kept in `former`, with the leaves they stood on, `before` holding them for each of `near`, ascending, as they
// were before the edit laid any tile's leaves again.
auto Hierarchy::restand(const std::vector<std::size_t>& stood, const std::vector<std::size_t>& near,
                        std::vector<std::vector<Leaf>>& before, Former& former) -> void {
    for (const std::size_t storage : stood) {
        if (storage >= storages_.size()) { continue; }
        const auto found = std::ranges::lower_bound(near, storage);
        const auto index = static_cast<std::size_t>(std::distance(near.begin(), found));
        std::vector<Leaf> was = found != near.end() && *found == storage && index < before.size()
                                    ? std::move(before[index])
                                    : side_leaves(storage);
        stand(storage);
        if (was != side_leaves(storage)) {
            former.altered.push_back(storage);
            former.sides.push_back(std::move(was));
        }
    }
}

// Each node as it was numbered before an edit, to its number now that the nodes are numbered again: none for
// one that's gone. A node of a tile whose nodes are what they were keeps its place among the tile's; one of a
// tile whose nodes changed is found by the leaf it stood on.
auto Hierarchy::renumbered(const Former& former) const -> std::vector<Node> {
    std::vector<Node> now(former.storages.size(), no_node);
    std::size_t altered = 0;   // nodes come in tile order: so does this
    for (std::size_t node = 0; node < now.size(); ++node) {
        const std::size_t storage = former.storages[node];
        if (storage >= storages_.size() || storage >= former.firsts.size()) { continue; }
        const std::size_t within = node - former.firsts[storage];
        while (altered < former.altered.size() && former.altered[altered] < storage) { ++altered; }
        const bool changed =
            altered < former.altered.size() && altered < former.sides.size() && former.altered[altered] == storage;
        if (changed) {
            now[node] = this->node(at(former.sides[altered], within));
        } else {
            now[node] = storages_[storage].first_node + static_cast<Node>(within);   // I2: a node's place in its tile
        }
    }
    return now;
}

// The nodes numbered again after some tiles' changed, and with them the edges of every tile but `priced`, whose
// tables are worked out after, with the numbers as they then are. A tile left as it was keeps its edges, and
// every node one of them leads to still stands: of its own tile, whose nodes are what they were, or across a
// portal no edit moved. So each is the same node under its new number, and the edges keep their order, the
// nodes that stay keeping theirs. One pass over the nodes and one over the edges (decision 432's whole part).
auto Hierarchy::renumber(const Former& former, const std::vector<std::size_t>& priced) -> void {
    number_nodes();
    const std::vector<Node> now = renumbered(former);
    std::size_t next = 0;   // in `priced`, ascending
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) {
        while (next < priced.size() && priced[next] < storage) { ++next; }
        if (next < priced.size() && priced[next] == storage) { continue; }
        for (Edge& edge : storages_[storage].edges) {
            if (edge.to < now.size()) { edge.to = now[edge.to]; }   // I1
        }
    }
}

// The tables rebuilt after the costs or the leaves of `touched`, storage tiles in order, changed (decision 432):
// each step the build's own, for the tiles it reaches alone. `laid`, among them, are those whose leaves changed,
// and `relaid` those whose leaves, marks or steps' reading may have: laid again first.
auto Hierarchy::rebuild(const std::vector<std::size_t>& touched, const std::vector<std::size_t>& laid,
                        const std::vector<std::size_t>& relaid, Workshop& workshop) -> void {
    Lap lap;
    least_cost_ = least_counted();
    // The nodes of every tile an edit may give others, as the leaves they stand on, before a tile is laid again:
    // a place is another leaf's once its tile's leaves change.
    std::vector<std::size_t> near;
    std::ranges::set_union(round(round(touched, readers), stood_on), touched, std::back_inserter(near));
    std::vector<std::vector<Leaf>> before;
    before.reserve(near.size());
    for (const std::size_t storage : near) { before.push_back(side_leaves(storage)); }
    for (const std::size_t storage : relaid) { lay(storage); }
    count_closed();
    count_leaves();
    fit(workshop, most_leaves_);
    for (const std::size_t storage : touched) { cut(storage, workshop); }
    rebuilt_.tiles_ns += lap.take();
    number_pieces();
    rebuilt_.whole_ns += lap.take();
    // The tiles holding a step that reads a touched tile's costs or pieces, their portals looked for again; where
    // they changed, the tiles they stand on, their nodes found again.
    const std::vector<std::size_t> moved = reopen(round(touched, readers), workshop);
    std::vector<std::size_t> stood;
    std::ranges::set_union(round(moved, stood_on), laid, std::back_inserter(stood));
    Former former;
    restand(stood, near, before, former);
    // What's worked out again: the tiles whose costs changed, and those a portal that changed can stand on.
    std::vector<std::size_t> priced;
    priced.reserve(touched.size() + stood.size());
    std::ranges::set_union(touched, stood, std::back_inserter(priced));
    rebuilt_.tiles_ns += lap.take();
    if (!former.altered.empty()) {
        former.firsts.reserve(storages_.size());
        for (const Storage& storage : storages_) { former.firsts.push_back(storage.first_node); }
        former.storages = node_storages_;
        renumber(former, priced);
    }
    rebuilt_.whole_ns += lap.take();
    for (const std::size_t storage : priced) { price(storage, workshop); }
    for (const std::size_t storage : priced) {
        if (storage < storages_.size()) { storages_[storage].hash = hashed(storage); }
    }
    rebuilt_.tiles_ns += lap.take();
    join();
    count_portals();
    hash_ = hashed();
    rebuilt_.whole_ns += lap.take();
    // I2: fewer storage tiles than 32 bits count.
    rebuilt_.tiles = static_cast<std::int32_t>(priced.size());
}

auto Hierarchy::edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs,
                     Layout::Changed changed) -> void {
    rebuilt_ = Rebuilt{};
    if (spoiled_ || columns < 1 || rows < 1) { return; }
    // What can fail before a cost is written is asked for first, so the costs are never half written.
    Workshop workshop;
    const std::int64_t last_across = (std::int64_t{first.across} + columns - 1) / storage_side;
    const std::int64_t last_down = (std::int64_t{first.down} + rows - 1) / storage_side;
    std::vector<std::size_t> costed;   // the storage tiles a cost changes in, in order
    costed.reserve(static_cast<std::size_t>((last_across - (first.across / storage_side) + 1) *
                                            (last_down - (first.down / storage_side) + 1)));
    Layout::Changed crossed;   // a box round the tiles the kind crosses now where it didn't, or no longer does
    for (std::int64_t down = first.down / storage_side; down <= last_down; ++down) {
        for (std::int64_t along = first.across / storage_side; along <= last_across; ++along) {
            const auto storage = static_cast<std::size_t>((down * across()) + along);
            if (storage < storages_.size() && rewrite(storage, first, columns, rows, costs, crossed)) {
                costed.push_back(storage);
            }
        }
    }
    // The storage tiles of the box `box` of tiles grown by `grown` tiles each way, clipped to the map, in order.
    const auto storages_in = [&](Layout::Changed box, std::int64_t grown) -> std::vector<std::size_t> {
        std::vector<std::size_t> within;
        if (box.right < box.left) { return within; }
        const std::int64_t left = std::max<std::int64_t>(0, box.left - grown) / storage_side;
        const std::int64_t top = std::max<std::int64_t>(0, box.top - grown) / storage_side;
        const std::int64_t right = std::min<std::int64_t>(width_ - 1, box.right + grown) / storage_side;
        const std::int64_t bottom = std::min<std::int64_t>(height_ - 1, box.bottom + grown) / storage_side;
        for (std::int64_t down = top; down <= bottom; ++down) {
            for (std::int64_t along = left; along <= right; ++along) {
                within.push_back(static_cast<std::size_t>((down * across()) + along));
            }
        }
        return within;
    };
    // The storage tiles of the layout's change, and those one tile round it, whose steps read its tiles.
    const std::vector<std::size_t> laid = storages_in(changed, 0);
    std::vector<std::size_t> relaid = storages_in(changed, 1);
    std::vector<std::size_t> touched;
    std::ranges::set_union(costed, laid, std::back_inserter(touched));
    if (!rough_.empty() && crossed.right >= crossed.left) {
        // Decision 474: a tile the kind can't cross closes the leaves near it, cuts the steps near it and makes the
        // tiles round it rough, `rough_reach` tiles each way: their storage tiles are laid again and rebuilt.
        const std::int64_t reach = rough_reach();
        lay_rough(crossed.left - reach, crossed.top - reach, crossed.right + reach, crossed.bottom + reach);
        const std::vector<std::size_t> near = storages_in(crossed, reach);
        std::vector<std::size_t> relaid_and_near;
        std::ranges::set_union(relaid, near, std::back_inserter(relaid_and_near));
        relaid = std::move(relaid_and_near);
        std::vector<std::size_t> touched_and_near;
        std::ranges::set_union(touched, near, std::back_inserter(touched_and_near));
        touched = std::move(touched_and_near);
    }
    if (touched.empty()) { return; }   // the costs and the leaves it has already: nothing to rebuild
    rebuild(touched, laid, relaid, workshop);
}

auto Hierarchy::spoil() noexcept -> void {
    spoiled_ = true;
    hash_ = 0;
    portal_count_ = 0;
}

auto Hierarchy::pieces_into(std::span<std::int32_t> pieces, std::span<std::uint8_t> costs) const noexcept -> void {
    for (std::size_t tile = 0; tile < pieces.size() && tile < costs.size(); ++tile) {
        const auto whole = static_cast<std::int64_t>(tile);
        Leaf leaf = layout_->leaf(whole, 0);
        // A cut tile's piece: its first crossed sub-tile's.
        for (std::int64_t sub = 1; sub < layout_->leaves_of(whole) && piece(leaf) == no_piece; ++sub) {
            leaf = layout_->leaf(whole, sub);
        }
        pieces[tile] = piece(leaf) == no_piece ? LOUM_MOSAIC_NO_PIECE : piece(leaf);
        costs[tile] = static_cast<std::uint8_t>(cost(leaf));   // I2: read from a byte
    }
}

auto Hierarchy::leaf_pieces_into(std::int64_t tile, std::span<std::int32_t> pieces,
                                 std::span<std::uint8_t> costs) const noexcept -> std::int32_t {
    const std::int64_t count = layout_->leaves_of(tile);
    for (std::int64_t sub = 0; sub < count; ++sub) {
        const auto place = static_cast<std::size_t>(sub);
        if (place >= pieces.size() || place >= costs.size()) { break; }
        const Leaf leaf = layout_->leaf(tile, sub);
        const Piece held = piece(leaf);
        pieces[place] = held == no_piece ? LOUM_MOSAIC_NO_PIECE : held;
        costs[place] = static_cast<std::uint8_t>(cost(leaf));   // I2: read from a byte
    }
    return static_cast<std::int32_t>(count);   // I2: 64 at the most
}

// Decision 459: the tiles the line meets first, each crossed when it's whole and its listed shapes tested; then,
// where it meets a cut tile, its sub-tiles. The two ends' own leaves are crossed too, as a unit stands on each. A
// line of one point is that point: clear on a leaf crossed, outside every shape grown by the radius (PR #169's
// review: a point inside a shape was read as clear). For a kind with a radius, no point of the line comes nearer than
// it to a tile the kind can't cross or the map's edge (decision 474): every point of the line lies on a tile it meets,
// or on its ends' tiles, and what's nearer than a tile to it on the three by three round that tile.
auto Hierarchy::clear(Point from, Point goal) const noexcept -> bool {
    if (spoiled_ || cost(leaf_at(from)) == 0 || cost(leaf_at(goal)) == 0) { return false; }
    const Layout& layout = *layout_;
    const Half start{.across = 2 * std::int64_t{from.across}, .down = 2 * std::int64_t{from.down}};
    const Half end{.across = 2 * std::int64_t{goal.across}, .down = 2 * std::int64_t{goal.down}};
    const auto terrain = [&](std::int64_t column, std::int64_t row) noexcept -> bool {
        return rough((row * width_) + column) && terrain_near(start, end, column, row);
    };
    if (terrain(from.across / milli, from.down / milli) || terrain(goal.across / milli, goal.down / milli)) {
        return false;
    }
    if (from.across == goal.across && from.down == goal.down) {
        // Every shape near the point, grown by the radius, is listed on its tile (`Layout::list`).
        const std::array<std::int64_t, 1> tile{((from.down / milli) * std::int64_t{width_}) + (from.across / milli)};
        return !layout.cuts(start, start, radius_, tile);
    }
    bool open = true;
    bool cut = false;
    sweep(from, goal, milli, width_, height_, [&](std::int64_t column, std::int64_t row) noexcept -> bool {
        const std::array<std::int64_t, 1> tile{(row * width_) + column};
        if (layout.split(tile[0])) {
            cut = true;
        } else if (cost(tile[0]) == 0) {
            open = false;   // a whole tile's leaf is its own number
        }
        open = open && !(layout.listed(tile[0]) && layout.cuts(start, end, radius_, tile)) && !terrain(column, row);
        return open;
    });
    if (!open || !cut) { return open; }
    const std::int64_t sub_tiles = layout.sub_tiles();
    sweep(from, goal, milli / sub_tiles, width_ * sub_tiles, height_ * sub_tiles,
          [&](std::int64_t column, std::int64_t row) noexcept -> bool {
              const std::int64_t tile = ((row / sub_tiles) * width_) + (column / sub_tiles);
              if (layout.split(tile)) {
                  open = cost(layout.leaf(tile, ((row % sub_tiles) * sub_tiles) + (column % sub_tiles))) != 0;
              }
              return open;
          });
    return open;
}

auto Hierarchy::portals_into(std::span<std::int64_t> leaves) const noexcept -> void {
    if (spoiled_) { return; }   // none: `portals()` says so too
    std::size_t next = 0;
    for (const Storage& storage : storages_) {
        for (const Portal& portal : storage.portals) {
            if (next + 1 >= leaves.size()) { return; }
            leaves[next] = layout_->named(portal.low);
            leaves[next + 1] = layout_->named(portal.high);
            next += 2;
        }
    }
}

auto Turns::room() const noexcept -> std::int32_t {
    return static_cast<std::int32_t>(into_.size() / 2);   // I2: the ABI's capacity, 32 bits
}

auto Turns::write(Point point) noexcept -> void {
    const auto slot = static_cast<std::size_t>(count_) * 2;
    if (count_ >= 0 && slot + 1 < into_.size()) {
        into_[slot] = point.across;
        into_[slot + 1] = point.down;
    }
    ++count_;
}

auto Turns::turn() noexcept -> void {
    if (written_) { return; }
    const Half centre = layout_.get().centre(last_);
    // I2: a point of the map, whose milli-tiles fit 32 bits; a centre at 62.5 milli-tiles (8 sub-tiles a side) is
    // written at 62, in its leaf.
    write(Point{.across = static_cast<std::int32_t>(centre.across / 2),
                .down = static_cast<std::int32_t>(centre.down / 2)});
    written_ = true;
}

// The way is the floored centres' (decision 461), the points written: a turn is written wherever the line the walker
// walks bends, so each leg it walks is a run of steps one way, each tested on those same points, and as clear as they.
// Two runs one way between exact centres can bend between floored ones, where a sub-tile at 8 a side meets a whole tile
// on a diagonal.
auto Turns::step(Leaf next) noexcept -> void {
    const Layout& layout = layout_.get();
    const Half from = floored(layout.centre(last_));
    const Half onto = floored(layout.centre(next));
    const Half going{.across = onto.across - from.across, .down = onto.down - from.down};
    const bool begun = way_.across != 0 || way_.down != 0;
    // Another way: not along the last one, or back along it.
    const bool other = (going.across * way_.down) - (going.down * way_.across) != 0 ||
                       (going.across * way_.across) + (going.down * way_.down) <= 0;
    if (begun && other) { turn(); }
    last_ = next;
    way_ = going;
    written_ = false;
}

auto Turns::finish(Point end) noexcept -> void {
    // The leaf it ends on is a turn already when a portal's side: the goal's point takes its place.
    const bool begun = way_.across != 0 || way_.down != 0;
    if (written_ && begun && count_ > 0) { --count_; }
    write(end);
    written_ = true;
}

Search::Search(Sizes sizes)
    : leaf_base_{sizes.nodes},
      reached_(sizes.nodes),
      parents_(sizes.nodes),
      stamps_(sizes.nodes),
      near_reached_(sizes.storage_leaves),
      near_stamps_(sizes.storage_leaves),
      open_{sizes.nodes + sizes.storage_leaves},
      leg_reached_(std::max(sizes.storage_leaves, sizes.box_leaves)),
      leg_parents_(std::max(sizes.storage_leaves, sizes.box_leaves)),
      leg_stamps_(std::max(sizes.storage_leaves, sizes.box_leaves)),
      leg_path_(std::max(sizes.storage_leaves, sizes.box_leaves)),
      leg_open_{std::max(sizes.storage_leaves, sizes.box_leaves)},
      // Only on a map with cut tiles: a plain box numbers no place.
      box_places_{.stamps = std::vector<std::uint32_t>(sizes.box_cut_tiles > 0 ? box_tiles : 0),
                  .bases = std::vector<Place>(sizes.box_cut_tiles > 0 ? box_tiles : 0),
                  .tiles = std::vector<Place>(sizes.box_cut_tiles)},
      goal_reached_(sizes.storage_leaves),
      goal_marks_(sizes.storage_leaves),
      goal_settled_(sizes.storage_leaves),
      goal_open_{sizes.storage_leaves},
      sequence_(sizes.nodes),
      kept_next_(sizes.nodes),
      kept_left_(sizes.nodes),
      kept_stamps_(sizes.nodes),
      sizes_{sizes} {}

auto Search::fit(Sizes sizes) -> void {
    kept_goal_ = no_leaf;   // decision 432: nothing remembered is read again, and the next route kept starts anew
    if (sizes.nodes <= sizes_.nodes && sizes.storage_leaves <= sizes_.storage_leaves &&
        sizes.box_leaves <= sizes_.box_leaves && sizes.box_cut_tiles <= sizes_.box_cut_tiles) {
        return;
    }
    // Made anew for the most of either: nothing a search wrote is kept between two, the remembered route aside,
    // which an edit drops anyway.
    const Sizes most{.nodes = std::max(sizes.nodes, sizes_.nodes),
                     .storage_leaves = std::max(sizes.storage_leaves, sizes_.storage_leaves),
                     .box_leaves = std::max(sizes.box_leaves, sizes_.box_leaves),
                     .box_cut_tiles = std::max(sizes.box_cut_tiles, sizes_.box_cut_tiles)};
    *this = Search{most};
}

// A new search's mark: nothing a search before it wrote is read as its own. The marks come round after four
// thousand million searches; every one is wiped then.
auto Search::begin() noexcept -> void {
    open_.clear();
    ++current_;
    if (current_ == 0) {
        std::ranges::fill(stamps_, 0U);
        std::ranges::fill(near_stamps_, 0U);
        std::ranges::fill(goal_marks_, 0U);
        std::ranges::fill(goal_settled_, 0U);
        goal_begun_ = 0;
        current_ = 1;
    }
}

// `node` reached for `reached` from `parent`, a node and one, or 0 for the search's start: queued when that's its
// cheapest way yet; and when it's as cheap as the one it has, the lower parent kept, so of all cheapest routes the
// one found is always the same.
auto Search::reach_node(const Hierarchy& map, const Ends& ends, Node node, Cost reached, std::uint32_t parent) noexcept
    -> void {
    if (node >= reached_.size()) { return; }   // I1: not a node of the hierarchy it was sized for
    if (at(stamps_, node) == current_) {
        if (reached == reached_[node] && parent < at(parents_, node)) { set(parents_, node, parent); }
        if (reached >= reached_[node]) { return; }
    }
    reached_[node] = reached;
    set(parents_, node, parent);
    set(stamps_, node, current_);
    open_.put(node, reached + map.least_left(map.centre(node), ends.goal_centre));
}

auto Search::reach_leaf(const Hierarchy& map, std::size_t storage, const Ends& ends, std::size_t place,
                        Cost reached) noexcept -> void {
    if (place >= near_reached_.size()) { return; }   // I1: not a place of a storage tile
    if (at(near_stamps_, place) == current_ && reached >= near_reached_[place]) { return; }
    near_reached_[place] = reached;
    set(near_stamps_, place, current_);
    // I2: the open list's numbers fit 32 bits: the nodes, then a storage tile's leaves.
    open_.put(static_cast<std::uint32_t>(leaf_base_ + place),
              reached + map.least_left(map.centre_of(storage, place), ends.goal_centre));
}

// A node taken off the open list: its way so far is its cheapest. One of the goal's piece is joined to the goal,
// by the cheapest way there inside the piece; then its edges.
auto Search::expand_node(const Hierarchy& map, const Ends& ends, Node node, Best& best) noexcept -> void {
    const Cost reached = at(reached_, node);
    const Leaf standing = map.leaf(node);
    if (map.piece(standing) == ends.goal_piece) {
        const Cost whole = reached + to_goal(map, ends, standing);
        // Decision 430: among routes costing the same, one that never leaves the piece, then the lowest node.
        if (whole < best.cost || (whole == best.cost && !best.direct && node < best.last)) {
            best = Best{.cost = whole, .last = node, .direct = false};
        }
    }
    map.far(node,
            [&](Node next, Cost cost) noexcept -> void { reach_node(map, ends, next, reached + cost, node + 1); });
}

// The cheapest way from `leaf`, one of the goal's piece, to the goal, staying inside the piece: read off a
// Dijkstra from the goal over its piece, carried on only as far as each leaf asked needs, so a search joins every
// node of the goal's piece it reaches with one spread at the most, however many they are. A step costs the same
// both ways, so what the goal is from a leaf is what the leaf is from the goal.
auto Search::to_goal(const Hierarchy& map, const Ends& ends, Leaf leaf) noexcept -> Cost {
    const std::size_t storage = map.storage_of(ends.goal);
    const std::size_t asked = map.place_of(leaf);
    if (goal_begun_ != current_) {
        goal_begun_ = current_;
        goal_open_.clear();
        const std::size_t first = map.place_of(ends.goal);
        set(goal_reached_, first, Cost{0});
        set(goal_marks_, first, current_);
        goal_open_.put(static_cast<std::uint32_t>(first), 0);   // I2: a place in a storage tile
    }
    while (at(goal_settled_, asked) != current_ && !goal_open_.empty()) {
        const std::size_t place = goal_open_.take();
        const Cost reached = at(goal_reached_, place);
        set(goal_settled_, place, current_);
        map.around(storage, place, [&](std::size_t next, Cost cost) noexcept -> void {
            if (at(goal_settled_, next) == current_) { return; }
            if (at(goal_marks_, next) == current_ && reached + cost >= at(goal_reached_, next)) { return; }
            set(goal_reached_, next, reached + cost);
            set(goal_marks_, next, current_);
            goal_open_.put(static_cast<std::uint32_t>(next), reached + cost);   // I2: as above
        });
    }
    return at(goal_settled_, asked) == current_ ? at(goal_reached_, asked) : unreached;
}

// A leaf of the start's piece taken off the open list: true when it's the goal, which ends the search, nothing
// queued costing less. A leaf a portal stands on starts its node; then the steps inside the piece.
auto Search::expand_leaf(const Hierarchy& map, std::size_t storage, const Ends& ends, std::size_t place,
                         Best& best) noexcept -> bool {
    const Cost reached = at(near_reached_, place);
    const Leaf standing = map.leaf_of(storage, place);
    if (standing == ends.goal) {
        best = Best{.cost = reached, .last = no_node, .direct = true};
        return true;
    }
    const Node node = map.node(standing);
    if (node != no_node) { reach_node(map, ends, node, reached, 0); }
    map.around(storage, place, [&](std::size_t next, Cost cost) noexcept -> void {
        reach_leaf(map, storage, ends, next, reached + cost);
    });
    return false;
}

// The route found, from the node it reaches the goal's piece by back to the first, each node's parent in turn,
// then put in order.
auto Search::trace(Node last) noexcept -> void {
    count_ = 0;
    for (Node node = last; node != no_node && count_ < sequence_.size();) {
        sequence_[count_] = node;
        ++count_;
        const std::uint32_t parent = at(parents_, node);
        node = parent == 0 ? no_node : parent - 1;
    }
    std::ranges::reverse(std::span{sequence_}.first(std::min(count_, sequence_.size())));
}

// The route found remembered (decision 427): each of its nodes with the one it goes on to. A route to another
// goal, or of another kind, replaces what was remembered; one to the same goal adds to it, two cheapest routes to
// one goal going on alike from a node they share. An edit of the tables drops what every state remembers
// (decision 432, `fit`).
auto Search::keep(std::size_t kind, Leaf goal) noexcept -> void {
    if (kind != kept_kind_ || goal != kept_goal_ || kept_epoch_ == 0) {
        ++kept_epoch_;
        if (kept_epoch_ == 0) {
            std::ranges::fill(kept_stamps_, 0U);
            kept_epoch_ = 1;
        }
        kept_kind_ = kind;
        kept_goal_ = goal;
    }
    for (std::size_t i = 0; i < count_ && i < sequence_.size(); ++i) {
        set(kept_next_, sequence_[i], i + 1 < count_ ? at(sequence_, i + 1) : no_node);
        // What the route costs from the node on: the same from any route found by it (decision 430).
        set(kept_left_, sequence_[i], cost_ - at(reached_, sequence_[i]));
        set(kept_stamps_, sequence_[i], kept_epoch_);
    }
}

// True when a route to `goal` for `kind` going by `standing` is remembered: the route from there, read back.
auto Search::recall(std::size_t kind, Leaf goal, Node standing) noexcept -> bool {
    if (kind != kept_kind_ || goal != kept_goal_ || kept_epoch_ == 0 || at(kept_stamps_, standing) != kept_epoch_) {
        return false;
    }
    count_ = 0;
    for (Node node = standing; node != no_node && count_ < sequence_.size(); node = at(kept_next_, node)) {
        sequence_[count_] = node;
        ++count_;
    }
    cost_ = at(kept_left_, standing);
    return true;
}

// The route between two leaves a route joins, on different leaves (decisions 436 and 447): when the start is in
// the box round the goal, no more than `box_half` from it each way, the cheapest in the box, unless the portals'
// route costs less; a tie goes to the box. The portals' isn't searched when the box's costs no more than any route
// leaving the box could (`outside`): every route staying in it costs at least as much as the box's. True when a
// route is found; the box's then in `box_` and the A*'s state, the portals' in `sequence_`, and what it costs in
// `cost_`.
auto Search::choose(const Hierarchy& map, std::size_t kind, const Ends& ends) noexcept -> bool {
    box_ = Box{};
    portals_searched_ = true;
    const Spot from = map.spot(ends.from);
    const Spot goal = map.spot(ends.goal);
    const std::int64_t columns = std::abs(std::int64_t{from.across} - goal.across);
    const std::int64_t rows = std::abs(std::int64_t{from.down} - goal.down);
    if (std::max(columns, rows) <= box_half) {
        const Box box = box_round(map, goal);
        new_box();
        const Cost inside = cheapest(map, BoxArea{map, box, box_places_}, ends.from, ends.goal);
        if (inside != unreached) {
            portals_searched_ = inside > outside(map, map.layout().centre(ends.from), ends.goal_centre, box);
            if (!portals_searched_ || !find(map, kind, ends) || inside <= cost_) {
                box_ = box;
                cost_ = inside;
            }
            return true;
        }
    }
    return find(map, kind, ends);
}

// The search of decision 427, between two leaves a route joins, on different leaves: true when it found one, its
// nodes then in `sequence_`, none when it never leaves the piece both are in, and what it costs in `cost_`.
auto Search::find(const Hierarchy& map, std::size_t kind, const Ends& ends) noexcept -> bool {
    count_ = 0;
    expanded_ = 0;
    const Node standing = map.node(ends.from);
    if (standing != no_node && recall(kind, ends.goal, standing)) { return true; }
    begin();
    const std::size_t storage = map.storage_of(ends.from);
    // From a leaf a portal stands on, its node alone: its edges already hold every way through its piece. So a
    // search from a node of a route goes over that route's own nodes, and finds its end again.
    if (standing != no_node) {
        reach_node(map, ends, standing, 0, 0);
    } else {
        reach_leaf(map, storage, ends, map.place_of(ends.from), 0);
    }
    Best best;
    // Until nothing queued could cost as little as the best: every route as cheap is seen, and the same one kept.
    while (!open_.empty() && open_.least() <= best.cost) {
        const std::uint32_t number = open_.take();
        ++expanded_;
        if (number < leaf_base_) {
            expand_node(map, ends, number, best);
        } else if (expand_leaf(map, storage, ends, number - leaf_base_, best)) {
            break;
        }
    }
    if (best.cost == unreached) { return false; }
    cost_ = best.cost;
    if (!best.direct) {
        trace(best.last);
        keep(kind, ends.goal);
    }
    return true;
}

// A new box's places: none of its cut tiles numbered yet. The marks come round after four thousand million boxes;
// every one is wiped then.
auto Search::new_box() noexcept -> void {
    box_places_.count = 0;
    ++box_places_.current;
    if (box_places_.current == 0) {
        std::ranges::fill(box_places_.stamps, 0U);
        box_places_.current = 1;
    }
}

// The cheapest way from `from` to `goal`, two leaves of `area`, staying inside it: the kernel's one A* over leaves
// (decision 431), its open list keyed by the way so far and least_left, a tie to the lower place. Returns what it
// costs, `unreached` when no way inside joins them, and leaves each leaf's parent for `tread`.
template <class Area>
auto Search::cheapest(const Hierarchy& map, const Area& area, Leaf from, Leaf goal) noexcept -> Cost {
    const std::size_t first = area.place(from);
    const std::size_t last = area.place(goal);
    const Half goal_centre = map.layout().centre(goal);
    leg_open_.clear();
    ++leg_current_;
    if (leg_current_ == 0) {
        std::ranges::fill(leg_stamps_, 0U);
        leg_current_ = 1;
    }
    set(leg_reached_, first, Cost{0});
    set(leg_stamps_, first, leg_current_);
    set(leg_parents_, first, no_place);
    // I2: a place
    leg_open_.put(static_cast<std::uint32_t>(first), map.least_left(map.layout().centre(from), goal_centre));
    while (!leg_open_.empty()) {
        const std::size_t place = leg_open_.take();
        const Cost reached = at(leg_reached_, place);
        if (place == last) { return reached; }
        area.around(place, [&](std::size_t next, Cost cost, const auto& centre) noexcept -> void {
            if (at(leg_stamps_, next) == leg_current_ && reached + cost >= at(leg_reached_, next)) { return; }
            set(leg_reached_, next, reached + cost);
            set(leg_stamps_, next, leg_current_);
            set(leg_parents_, next, static_cast<Place>(place));   // I2: below the leaves it's sized for
            leg_open_.put(static_cast<std::uint32_t>(next), reached + cost + map.least_left(centre(), goal_centre));
        });
    }
    return unreached;
}

// The way `cheapest` just found walked out, from `from` to `goal`, into `turns`: its leaves from the goal back by
// their parents, then in order.
template <class Area>
auto Search::tread(const Area& area, Leaf from, Leaf goal, Turns& turns) noexcept -> void {
    const std::size_t first = area.place(from);
    std::size_t length = 0;
    for (std::size_t place = area.place(goal); place != first && length < leg_path_.size();) {
        leg_path_[length] = static_cast<Place>(place);   // I2: below the leaves it's sized for
        ++length;
        place = at(leg_parents_, place);
    }
    for (std::size_t i = length; i > 0; --i) { turns.step(area.leaf(at(leg_path_, i - 1))); }
}

// The cheapest way from `from` to `goal`, two leaves of one piece, staying inside it (decision 431).
auto Search::leg(const Hierarchy& map, Leaf from, Leaf goal) noexcept -> Cost {
    return cheapest(map, PieceArea{map, map.storage_of(from)}, from, goal);
}

auto Search::tread(const Hierarchy& map, Leaf from, Leaf goal, Turns& turns) noexcept -> void {
    tread(PieceArea{map, map.storage_of(from)}, from, goal, turns);
}

auto Search::walk_leg(const Hierarchy& map, Leaf from, Leaf goal, Turns& turns) noexcept -> Cost {
    if (from == goal) { return 0; }
    const Cost cost = leg(map, from, goal);
    if (cost == unreached) { return 0; }
    tread(map, from, goal, turns);
    return cost;
}

// The route's part to its node at `place` of the sequence walked, from `standing`, the leaf of the node before or
// where the route starts: a leg inside the piece when both are of one, else the step across their portal. Returns
// what it costs.
auto Search::walk_to(const Hierarchy& map, std::size_t place, Leaf standing, Turns& turns) noexcept -> Cost {
    const Node node = at(sequence_, place);
    const Leaf side = map.leaf(node);
    Cost cost = 0;
    if (map.piece(standing) == map.piece(side)) {
        cost = walk_leg(map, standing, side, turns);
    } else {
        // Across a portal: the edge from the node before, which the sequence's order says is there.
        map.far(place > 0 ? at(sequence_, place - 1) : no_node, [&](Node onto, Cost whole) noexcept -> void {
            if (onto == node) { cost = whole; }
        });
        turns.step(side);
    }
    turns.turn();   // a portal's side is a turn whichever way the route goes on
    return cost;
}

// The route found walked out into `turns`, as loum_mosaic.h says: all of it when `whole`; else its first leg and
// the portal it leads to, then each leg and portal after while the whole of it fits. Returns what was walked costs.
auto Search::walk(const Hierarchy& map, const Ends& ends, Point end, Turns& turns, bool whole) noexcept -> Cost {
    if (box_.right >= box_.left) {
        // The box's route (decision 436): every turn of it, as many as fit, the goal its last.
        tread(BoxArea{map, box_, box_places_}, ends.from, ends.goal, turns);
        turns.finish(end);
        return cost_;
    }
    Cost cost = 0;
    Leaf standing = ends.from;
    Turns fits = turns;   // the turns as they were when what's written last fitted whole
    bool first = true;    // still on the first leg and its portal, written whatever fits
    for (std::size_t place = 0; place < count_; ++place) {
        const bool crossed = map.piece(standing) != map.piece(map.leaf(at(sequence_, place)));
        cost += walk_to(map, place, standing, turns);
        standing = map.leaf(at(sequence_, place));
        if (whole || !crossed) { continue; }
        // A portal crossed: the route so far ends on its far side.
        if (turns.count() > turns.room() && !first) {
            turns = fits;
            return cost;
        }
        if (turns.count() >= turns.room()) { return cost; }
        fits = turns;
        first = false;
    }
    cost += walk_leg(map, standing, ends.goal, turns);
    turns.finish(end);
    if (!whole && !first && turns.count() > turns.room()) { turns = fits; }   // the last leg didn't fit whole
    return cost;
}

// True when a route leads from `from` to `goal`, two points of `map`: the two ends then in `ends`.
auto Search::ask(const Hierarchy& map, std::size_t kind, Point from, Point goal, Ends& ends) noexcept -> bool {
    ends.from = map.leaf_at(from);
    ends.goal = map.leaf_at(goal);
    ends.goal_centre = map.layout().centre(ends.goal);
    ends.from_piece = map.piece(ends.from);
    ends.goal_piece = map.piece(ends.goal);
    count_ = 0;
    expanded_ = 0;
    box_ = Box{};
    portals_searched_ = false;
    if (ends.from_piece == no_piece || ends.goal_piece == no_piece ||
        map.reach(ends.from_piece) != map.reach(ends.goal_piece)) {
        return false;
    }
    return ends.from == ends.goal || choose(map, kind, ends);
}

auto Search::way_on(const Hierarchy& map, std::size_t kind, Point from, Point goal,
                    std::span<std::int32_t> turns) noexcept -> std::int32_t {
    Ends ends;
    if (!ask(map, kind, from, goal, ends)) { return 0; }
    Turns written{turns, map.layout(), ends.from};
    static_cast<void>(walk(map, ends, goal, written, false));   // E3: a walker asks the way, not what it costs
    return std::min(written.count(), written.room());
}

auto Search::box(const Hierarchy& map, std::size_t kind, Point from, Point goal) noexcept -> Box {
    Ends ends;
    static_cast<void>(ask(map, kind, from, goal, ends));   // E3: no route, or the portals', leaves no box
    return box_;
}

auto Search::route(const Hierarchy& map, std::size_t kind, Point from, Point goal, std::span<std::int32_t> points,
                   Cost& cost) noexcept -> std::int32_t {
    cost = 0;
    Ends ends;
    if (!ask(map, kind, from, goal, ends)) { return 0; }
    Turns written{points, map.layout(), ends.from};
    cost = walk(map, ends, goal, written, true);
    return written.count();
}

Mosaic::Mosaic(std::int32_t width, std::int32_t height, std::int32_t kinds, std::span<const std::uint8_t> costs)
    : Mosaic(Layout{width, height, box_side}, kinds, costs, {}) {}

Mosaic::Mosaic(Layout layout, std::int32_t kinds, std::span<const std::uint8_t> costs,
               std::span<const std::int64_t> radii)
    : width_{layout.width()}, height_{layout.height()}, layout_{std::make_shared<Layout>(std::move(layout))} {
    const auto tiles = static_cast<std::size_t>(std::int64_t{width_} * height_);
    kinds_.reserve(static_cast<std::size_t>(kinds));
    for (std::size_t kind = 0; std::cmp_less(kind, kinds); ++kind) {
        const std::size_t first = std::min(kind * tiles, costs.size());
        kinds_.emplace_back(std::shared_ptr<const Layout>{layout_},
                            costs.subspan(first, std::min(tiles, costs.size() - first)),
                            kind < radii.size() ? radii[kind] : 0);
    }
}

auto Mosaic::edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs,
                  std::span<const std::uint64_t> masks, std::span<const Placed> placed) -> void {
    if (spoiled_) { return; }   // a spoiled mosaic is only freed (loum_mosaic.h)
    const Layout::Changed changed = layout_->edit(first.across, first.down, columns, rows, masks, placed);
    const auto tiles = static_cast<std::size_t>(std::int64_t{columns} * rows);   // I2: checked by the caller
    for (std::size_t kind = 0; kind < kinds_.size(); ++kind) {
        const std::size_t from = std::min(kind * tiles, costs.size());
        kinds_[kind].edit(first, columns, rows, costs.subspan(from, std::min(tiles, costs.size() - from)), changed);
    }
}

auto Mosaic::spoil() noexcept -> void {
    spoiled_ = true;
    for (Hierarchy& kind : kinds_) { kind.spoil(); }
}

auto Mosaic::sizes() const noexcept -> Search::Sizes {
    Search::Sizes sizes;
    for (const Hierarchy& kind : kinds_) {
        sizes.nodes = std::max(sizes.nodes, kind.nodes());
        sizes.storage_leaves = std::max(sizes.storage_leaves, kind.most_storage_leaves());
    }
    // A box's tiles, then the sub-tiles of as many cut tiles as the most any box holds (decision 456).
    const auto squared = static_cast<std::size_t>(std::int64_t{layout_->sub_tiles()} * layout_->sub_tiles());
    sizes.box_cut_tiles = static_cast<std::size_t>(layout_->most_split());
    sizes.box_leaves = box_tiles + (sizes.box_cut_tiles * squared);
    return sizes;
}

}   // namespace loum::mosaic
