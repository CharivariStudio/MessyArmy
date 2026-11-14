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

#include "kernels/mosaic.hpp"

#include <algorithm>
#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <iterator>
#include <limits>
#include <span>
#include <utility>
#include <vector>

#include "loum_mosaic.h"
#include "loum_path.h"

namespace loum::mosaic {

namespace {

constexpr Cost straight_scale = LOUM_PATH_STRAIGHT;
constexpr Cost diagonal_scale = LOUM_PATH_DIAGONAL;
// How many tiles' costs a step adds: the least a step costs is the map's least cost that many times.
constexpr Cost straight_tiles = 2;
constexpr Cost diagonal_tiles = 4;
constexpr std::size_t straight_ways = 4;
constexpr std::int32_t milli = LOUM_MOSAIC_MILLI;
constexpr std::int32_t half_tile = LOUM_MOSAIC_MILLI / 2;
constexpr std::int64_t leaves_per_tile = LOUM_MOSAIC_LEAVES_PER_TILE;
// Twice LOUM_MOSAIC_PORTAL: a border step's middle is kept as twice its place, so a whole number.
constexpr std::int64_t twice_portal = std::int64_t{2} * LOUM_MOSAIC_PORTAL;
constexpr std::uint32_t unqueued = std::numeric_limits<std::uint32_t>::max();
constexpr std::int32_t no_parent = -1;
// The most a tile costs, and one: how many cost gaps there are to sort the pieces' joins by.
constexpr std::size_t gaps = LOUM_PATH_MAX_COST + 1;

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

// The least `columns` and `rows` apart can cost, each tile between costing `least`: as many diagonal steps as the
// lesser, straight ones for the rest.
[[nodiscard]] constexpr auto octile(Cost least, std::int64_t columns, std::int64_t rows) noexcept -> Cost {
    const std::int64_t diagonal = std::min(columns, rows);
    const std::int64_t straight = std::max(columns, rows) - diagonal;
    return least * ((diagonal * diagonal_tiles * diagonal_scale) + (straight * straight_tiles * straight_scale));
}

// A way as one number, for telling two apart: 0 is no way.
[[nodiscard]] constexpr auto way_between(Spot from, Spot next) noexcept -> std::int32_t {
    constexpr std::int32_t columns = 3;
    return ((next.down - from.down + 1) * columns) + (next.across - from.across + 1) + 1;
}

// How many storage tiles hold `tiles` tiles in a row.
[[nodiscard]] constexpr auto storages_along(std::int64_t tiles) noexcept -> std::int64_t {
    return (tiles + storage_side - 1) / storage_side;
}

// The place in a storage tile's rows of the leaf `across` columns and `down` rows from its first.
[[nodiscard]] constexpr auto place_in(std::int64_t across, std::int64_t down) noexcept -> std::size_t {
    return static_cast<std::size_t>((down * storage_side) + across);   // I2: both within a storage tile
}

// Calls `visit(next, cost)` for each leaf next to the one at `place` in `ground`'s storage tile that is of its
// piece, with what the step there costs: the steps a search inside a piece makes.
template <class Visit>
auto around(const Ground& ground, std::size_t place, const Visit& visit) noexcept -> void {
    const std::uint16_t piece = at(ground.pieces, place);
    const auto across = static_cast<std::int64_t>(place) % storage_side;
    const auto down = static_cast<std::int64_t>(place) / storage_side;
    const std::int64_t padded = ground.origin + (down * ground.stride) + across;
    for (std::size_t way = 0; way < ways.size(); ++way) {
        const std::int64_t next_across = across + ways[way].across;
        const std::int64_t next_down = down + ways[way].down;
        if (next_across < 0 || next_across >= ground.columns || next_down < 0 || next_down >= ground.rows) { continue; }
        const std::size_t next = place_in(next_across, next_down);
        if (at(ground.pieces, next) != piece) { continue; }
        const Cost cost = step_cost(ground.costs, ground.stride, padded, way);
        if (cost != 0) { visit(next, cost); }
    }
}

// The leaf at `place` of `ground`'s storage tile, by its column and row in the map.
[[nodiscard]] auto spot_in(const Ground& ground, std::size_t place) noexcept -> Spot {
    // I2: a storage tile's place is below 4,096, and the tile is the map's, whose sides fit 32 bits.
    return Spot{.across = ground.first.across + static_cast<std::int32_t>(place % storage_leaves % storage_side),
                .down = ground.first.down + static_cast<std::int32_t>(place % storage_leaves / storage_side)};
}

// The leaves of one piece, as a leg is searched over them (decision 431): its storage tile's, by their place there,
// a step made only inside the piece. A view, kept for the length of a call (O3).
class PieceArea {
public:
    PieceArea(const Ground& ground, std::int32_t width) noexcept : ground_{ground}, width_{width} {}

    [[nodiscard]] auto place(Leaf leaf) const noexcept -> std::size_t {
        // I2: a leaf of the tile, so both within it
        return place_in((leaf % width_) - ground_.first.across, (leaf / width_) - ground_.first.down);
    }
    [[nodiscard]] auto leaf(std::size_t place) const noexcept -> Leaf {
        const Spot where = spot(place);
        return (where.down * width_) + where.across;
    }
    [[nodiscard]] auto spot(std::size_t place) const noexcept -> Spot { return spot_in(ground_, place); }
    template <class Visit>
    auto around(std::size_t place, const Visit& visit) const noexcept -> void {
        loum::mosaic::around(ground_, place, visit);
    }

private:
    Ground ground_;
    std::int32_t width_;
};

// The leaves of a box (decision 436), by their place in it row by row, a step made between any two of them that a
// walker can make. A view, as above.
class BoxArea {
public:
    BoxArea(const Ground& field, Box box, std::int32_t width) noexcept : field_{field}, box_{box}, width_{width} {}

    [[nodiscard]] auto place(Leaf leaf) const noexcept -> std::size_t {
        // I2: a leaf of the box, so both within it
        return static_cast<std::size_t>(((std::int64_t{leaf / width_} - box_.top) * columns()) + (leaf % width_) -
                                        box_.left);
    }
    [[nodiscard]] auto leaf(std::size_t place) const noexcept -> Leaf {
        const Spot where = spot(place);
        return (where.down * width_) + where.across;
    }
    [[nodiscard]] auto spot(std::size_t place) const noexcept -> Spot {
        // I2: a place of the box, whose sides are the map's
        const auto within = static_cast<std::int64_t>(place);
        return Spot{.across = box_.left + static_cast<std::int32_t>(within % columns()),
                    .down = box_.top + static_cast<std::int32_t>(within / columns())};
    }
    template <class Visit>
    auto around(std::size_t place, const Visit& visit) const noexcept -> void {
        const Spot here = spot(place);
        const std::int64_t padded = field_.origin + (std::int64_t{here.down} * field_.stride) + here.across;
        for (std::size_t way = 0; way < ways.size(); ++way) {
            const std::int64_t across = std::int64_t{here.across} + ways[way].across;
            const std::int64_t down = std::int64_t{here.down} + ways[way].down;
            if (across < box_.left || across > box_.right || down < box_.top || down > box_.bottom) { continue; }
            const Cost cost = step_cost(field_.costs, field_.stride, padded, way);
            // I2: a leaf of the box
            if (cost != 0) {
                visit(static_cast<std::size_t>(((down - box_.top) * columns()) + across - box_.left), cost);
            }
        }
    }

private:
    [[nodiscard]] auto columns() const noexcept -> std::int64_t { return std::int64_t{box_.right} - box_.left + 1; }

    Ground field_;
    Box box_;
    std::int32_t width_;
};

// The box round `goal`, a leaf of `map`: the square of `box_half` tiles each way round it, clipped to the map
// (decision 447).
[[nodiscard]] auto box_round(const Hierarchy& map, Spot goal) noexcept -> Box {
    // I2: each side between the map's first and last leaf, whose sides fit 32 bits
    return Box{.left = static_cast<std::int32_t>(std::max<std::int64_t>(0, goal.across - box_half)),
               .top = static_cast<std::int32_t>(std::max<std::int64_t>(0, goal.down - box_half)),
               .right = static_cast<std::int32_t>(std::min<std::int64_t>(map.width() - 1, goal.across + box_half)),
               .bottom = static_cast<std::int32_t>(std::min<std::int64_t>(map.height() - 1, goal.down + box_half))};
}

// The least a route from `from` to `goal`, two leaves of `box`, can cost if it leaves the box: it steps onto a leaf
// past one of the box's sides the map goes on beyond (a side on the map's edge has none past it), and least_left
// says what it costs at least to get there and on to the goal. A leaf `q` past the west side, say, is at least
// `from.across - (left - 1)` columns from `from`, and least_left grows with the columns whatever the rows, a
// diagonal step costing more than a straight one: so getting to `q` costs at least what least_left says from
// `from` to the leaf just past that side in `from`'s row, and from `q` to the goal, from the one in the goal's.
// `unreached` when the box is the whole map.
[[nodiscard]] auto outside(const Hierarchy& map, Spot from, Spot goal, Box box) noexcept -> Cost {
    Cost least = unreached;
    const auto past = [&](Spot near_from, Spot near_goal) noexcept -> void {
        least = std::min(least, map.least_left(from, near_from) + map.least_left(near_goal, goal));
    };
    if (box.left > 0) {
        past(Spot{.across = box.left - 1, .down = from.down}, Spot{.across = box.left - 1, .down = goal.down});
    }
    if (box.right < map.width() - 1) {
        past(Spot{.across = box.right + 1, .down = from.down}, Spot{.across = box.right + 1, .down = goal.down});
    }
    if (box.top > 0) {
        past(Spot{.across = from.across, .down = box.top - 1}, Spot{.across = goal.across, .down = box.top - 1});
    }
    if (box.bottom < map.height() - 1) {
        past(Spot{.across = from.across, .down = box.bottom + 1}, Spot{.across = goal.across, .down = box.bottom + 1});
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

// A step between two pieces, as a tile's borders are sorted: by the two pieces, then by the square of the portal
// grid its middle is in, then by its leaves.
struct Border {
    Piece low_piece = no_piece;
    Piece high_piece = no_piece;
    std::int64_t square_across = 0;
    std::int64_t square_down = 0;
    Leaf low = no_leaf;
    Leaf high = no_leaf;
    std::int64_t twice_across = 0;   // twice its middle's column and row: whole numbers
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

// An edge across a portal, from a node of the tile being priced.
struct Crossing {
    std::uint16_t from = no_place;   // the node, among its tile's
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
    std::vector<std::uint16_t> stack;                                // a flood's leaves to visit
    std::vector<Border> borders;                                     // a tile's steps between pieces
    std::vector<Crossing> crossings;                                 // a tile's edges across portals
    std::vector<Edge> kept;                                          // a node's edges, before they're sorted
    std::vector<Cost> reached = std::vector<Cost>(storage_leaves);   // a spread's cheapest way to each leaf
    std::vector<std::uint32_t> marks = std::vector<std::uint32_t>(storage_leaves);     // the spread that way is of
    std::vector<std::uint32_t> settled = std::vector<std::uint32_t>(storage_leaves);   // the spread it was settled in
    // Whether a cheapest way to the leaf goes through another node, of the ways found so far.
    std::vector<std::uint8_t> through = std::vector<std::uint8_t>(storage_leaves);
    Heap open{storage_leaves};
    std::uint32_t spread = 0;
};

namespace {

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
    : width_{width},
      height_{height},
      stride_{std::int64_t{width} + 2},
      costs_(static_cast<std::size_t>(stride_ * (std::int64_t{height} + 2))),
      storages_(static_cast<std::size_t>(storages_along(width) * storages_along(height))) {
    copy(costs);
    // Decision 430: each loop over the storage tiles below is one a parallel build splits, a Workshop a thread:
    // a tile's part writes its own Storage and reads the others' only as the loop before left them. The numbering
    // between two loops, and the hash, go over the tiles in order on one thread, so nothing hangs on which thread
    // finished first.
    Workshop workshop;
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
    return ((point.down / milli) * width_) + (point.across / milli);
}

auto Hierarchy::spot(Leaf leaf) const noexcept -> Spot {
    return Spot{.across = leaf % width_, .down = leaf / width_};
}

auto Hierarchy::across() const noexcept -> std::int64_t {
    return storages_along(width_);
}

auto Hierarchy::padded(Leaf leaf) const noexcept -> std::int64_t {
    const Spot where = spot(leaf);
    return ((std::int64_t{where.down} + 1) * stride_) + where.across + 1;
}

auto Hierarchy::cost(Leaf leaf) const noexcept -> Cost {
    return leaf >= 0 && leaf / width_ < height_ ? cost_at(costs_, padded(leaf)) : 0;
}

auto Hierarchy::least_left(Spot from, Spot goal) const noexcept -> Cost {
    return octile(least_cost_, std::abs(std::int64_t{from.across} - goal.across),
                  std::abs(std::int64_t{from.down} - goal.down));
}

auto Hierarchy::storage_of(Leaf leaf) const noexcept -> std::size_t {
    const Spot where = spot(leaf);
    return static_cast<std::size_t>(((where.down / storage_side) * across()) + (where.across / storage_side));
}

auto Hierarchy::place_of(Leaf leaf) const noexcept -> std::size_t {
    const Spot where = spot(leaf);
    return place_in(where.across % storage_side, where.down % storage_side);
}

auto Hierarchy::first_spot(std::size_t storage) const noexcept -> Spot {
    const auto number = static_cast<std::int64_t>(storage);
    // I2: a storage tile's first leaf is the map's, whose sides fit 32 bits.
    return Spot{.across = static_cast<std::int32_t>((number % across()) * storage_side),
                .down = static_cast<std::int32_t>((number / across()) * storage_side)};
}

auto Hierarchy::leaf_of(std::size_t storage, std::size_t place) const noexcept -> Leaf {
    const Spot first = first_spot(storage);
    const auto within = static_cast<std::int64_t>(place);
    return static_cast<Leaf>(((first.down + (within / storage_side)) * width_) + first.across +
                             (within % storage_side));   // I2: one of the map's leaves
}

auto Hierarchy::ground(std::size_t storage) const noexcept -> Ground {
    const Spot first = first_spot(storage);
    Ground ground;
    ground.costs = costs_;
    if (storage < storages_.size()) { ground.pieces = storages_[storage].pieces; }
    ground.stride = stride_;
    ground.origin = ((std::int64_t{first.down} + 1) * stride_) + first.across + 1;
    ground.columns = std::min(storage_side, std::int64_t{width_} - first.across);
    ground.rows = std::min(storage_side, std::int64_t{height_} - first.down);
    ground.first = first;
    return ground;
}

auto Hierarchy::field() const noexcept -> Ground {
    Ground field;
    field.costs = costs_;
    field.stride = stride_;
    field.origin = stride_ + 1;
    field.columns = width_;
    field.rows = height_;
    return field;
}

auto Hierarchy::piece(Leaf leaf) const noexcept -> Piece {
    const std::size_t storage = storage_of(leaf);
    if (spoiled_ || leaf < 0 || storage >= storages_.size()) { return no_piece; }
    const std::uint16_t within = at(storages_[storage].pieces, place_of(leaf));
    return within == no_place ? no_piece : storages_[storage].first_piece + within;
}

auto Hierarchy::node(Leaf leaf) const noexcept -> Node {
    const std::size_t storage = storage_of(leaf);
    if (leaf < 0 || storage >= storages_.size() || storages_[storage].nodes.empty()) { return no_node; }
    const std::uint16_t within = at(storages_[storage].nodes, place_of(leaf));
    return within == no_place ? no_node : storages_[storage].first_node + within;
}

auto Hierarchy::leaf(Node node) const noexcept -> Leaf {
    const std::size_t storage = at(node_storages_, node);
    if (node >= node_storages_.size() || storage >= storages_.size()) { return no_leaf; }
    return leaf_of(storage, at(storages_[storage].sides, node - storages_[storage].first_node));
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

// The piece `piece` of `storage` flooded from the leaf at `first`, its first: every leaf of the tile and of its cost
// a step leads to, from one to the next.
auto Hierarchy::flood(std::size_t storage, std::size_t first, std::uint16_t piece, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    std::vector<std::uint16_t>& pieces = storages_[storage].pieces;
    const Ground here = ground(storage);
    const Cost cost = cost_at(costs_, here.origin + ((static_cast<std::int64_t>(first) / storage_side) * stride_) +
                                          (static_cast<std::int64_t>(first) % storage_side));
    set(pieces, first, piece);
    workshop.stack.assign(1, static_cast<std::uint16_t>(first));   // I2: a place in a storage tile
    while (!workshop.stack.empty()) {
        const std::int64_t place = workshop.stack.back();
        workshop.stack.pop_back();
        const std::int64_t padded_place = here.origin + ((place / storage_side) * stride_) + (place % storage_side);
        for (std::size_t way = 0; way < ways.size(); ++way) {
            const std::int64_t across = (place % storage_side) + ways[way].across;
            const std::int64_t down = (place / storage_side) + ways[way].down;
            if (across < 0 || across >= here.columns || down < 0 || down >= here.rows) { continue; }
            const std::int64_t padded_next = padded_place + ways[way].across + (ways[way].down * stride_);
            if (at(pieces, place_in(across, down)) != no_place || cost_at(costs_, padded_next) != cost ||
                step_cost(costs_, stride_, padded_place, way) == 0) {
                continue;
            }
            set(pieces, place_in(across, down), piece);
            workshop.stack.push_back(static_cast<std::uint16_t>(place_in(across, down)));   // I2: as above
        }
    }
}

// A storage tile's pieces: each leaf not yet of one starts one, which floods. Leaves are taken row by row, so a
// tile's pieces come numbered by their first leaf (decision 430).
auto Hierarchy::cut(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    storages_[storage].pieces.assign(storage_leaves, no_place);
    storages_[storage].piece_costs.clear();   // an edit cuts a tile again
    const Ground here = ground(storage);
    for (std::int64_t down = 0; down < here.rows; ++down) {
        for (std::int64_t across = 0; across < here.columns; ++across) {
            const Cost cost = cost_at(costs_, here.origin + (down * stride_) + across);
            if (cost == 0 || at(storages_[storage].pieces, place_in(across, down)) != no_place) { continue; }
            // I2: fewer pieces than a storage tile has leaves; a cost read from a byte.
            const auto piece = static_cast<std::uint16_t>(storages_[storage].piece_costs.size());
            storages_[storage].piece_costs.push_back(static_cast<std::uint8_t>(cost));
            flood(storage, place_in(across, down), piece, workshop);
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
// them, whichever way it goes, and their border is cut into stretches once.
auto Hierarchy::borders(std::size_t storage, std::size_t place, std::size_t holder, Workshop& workshop) const -> void {
    const Leaf low = leaf_of(storage, place);
    const Piece low_piece = piece(low);
    if (low_piece == no_piece) { return; }
    const Spot from = spot(low);
    for (const std::size_t way : later_ways) {
        const Cost cost = step_cost(costs_, stride_, padded(low), way);
        if (cost == 0 || way >= ways.size()) { continue; }
        const Spot next{.across = from.across + ways[way].across, .down = from.down + ways[way].down};
        const Leaf high = (next.down * width_) + next.across;
        const Piece high_piece = piece(high);
        if (high_piece == low_piece || std::min(storage, storage_of(high)) != holder) { continue; }
        Border border;
        border.low_piece = std::min(low_piece, high_piece);
        border.high_piece = std::max(low_piece, high_piece);
        border.twice_across = std::int64_t{from.across} + next.across + 1;
        border.twice_down = std::int64_t{from.down} + next.down + 1;
        border.square_across = border.twice_across / twice_portal;
        border.square_down = border.twice_down / twice_portal;
        border.low = low;
        border.high = high;
        border.cost = static_cast<std::uint32_t>(cost);   // I2: one step's cost, 4 * 255 * 707 at most
        workshop.borders.push_back(border);
    }
}

// A storage tile's portals: every step between two pieces that the tile holds, sorted into stretches, one portal
// each. Those are the steps from its leaves to later ones, but a step down and west off its first column, which
// the tile to the west holds; and so, from the first column of the tile to the east, the steps down and west onto
// this one. Reads the pieces of the tiles round it, which `cut` finished.
auto Hierarchy::open(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    workshop.borders.clear();
    const Ground here = ground(storage);
    for (std::int64_t down = 0; down < here.rows; ++down) {
        for (std::int64_t across = 0; across < here.columns; ++across) {
            borders(storage, place_in(across, down), storage, workshop);
        }
    }
    const bool has_east = (static_cast<std::int64_t>(storage) + 1) % across() != 0;
    if (has_east) {
        const Ground beside = ground(storage + 1);
        for (std::int64_t down = 0; down < beside.rows; ++down) {
            borders(storage + 1, place_in(0, down), storage, workshop);
        }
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
    std::vector<std::uint16_t>& nodes = storages_[storage].nodes;
    for (const Portal portal : storages_[holder].portals) {
        if (storage_of(portal.low) == storage) { set(nodes, place_of(portal.low), std::uint16_t{0}); }
        if (storage_of(portal.high) == storage) { set(nodes, place_of(portal.high), std::uint16_t{0}); }
    }
}

// A storage tile's nodes: each of its leaves a portal stands on, numbered among the tile's by its place (decision
// 430). The portals are its own and those of the tiles before it that hold a step onto it (`holding`). Writes the
// tile's own nodes and reads the others' portals, which `open` finished: a parallel build's loop, as `cut`.
auto Hierarchy::stand(std::size_t storage) -> void {
    if (storage >= storages_.size()) { return; }
    Storage& held = storages_[storage];
    held.nodes.assign(storage_leaves, no_place);
    for (const Offset offset : holding) { stand_on(storage, beside(storage, offset)); }
    held.sides.clear();   // an edit numbers a tile's again
    for (std::size_t place = 0; place < held.nodes.size(); ++place) {
        if (held.nodes[place] == no_place) { continue; }
        held.nodes[place] = static_cast<std::uint16_t>(held.sides.size());   // I2: fewer nodes than leaves
        held.sides.push_back(static_cast<std::uint16_t>(place));             // I2: a place in a storage tile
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
    const Ground here = ground(storage);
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
        const std::uint16_t node = at(held.nodes, place);
        set(workshop.settled, place, workshop.spread);
        if (!through) {
            --clear;
            if (place != from && node != no_place) {
                // I2: the dearest way through a piece fits 32 bits (Edge).
                workshop.kept.push_back(
                    Edge{.to = held.first_node + node, .cost = static_cast<std::uint32_t>(reached)});
            }
        }
        // What a leaf reached from here carries: through another node when this one is, or is one.
        const auto carried = static_cast<std::uint8_t>(through || (place != from && node != no_place) ? 1 : 0);
        around(here, place, [&](std::size_t next, Cost cost) noexcept -> void {
            spread_to(workshop, next, reached + cost, carried, clear);
        });
    }
}

// A storage tile's tables: each node's edges, across its portals and through its piece, by the node each leads to.
// Reads the nodes of the tiles round it, which `number_nodes` finished.
auto Hierarchy::price(std::size_t storage, Workshop& workshop) -> void {
    if (storage >= storages_.size()) { return; }
    crossings(storage, workshop);
    std::vector<Edge> edges;
    std::vector<std::uint32_t> starts;
    starts.reserve(storages_[storage].sides.size() + 1);
    std::size_t crossing = 0;
    for (std::size_t node = 0; node < storages_[storage].sides.size(); ++node) {
        starts.push_back(static_cast<std::uint32_t>(edges.size()));   // I2: fewer edges than 32 bits count
        workshop.kept.clear();
        for (; crossing < workshop.crossings.size() && workshop.crossings[crossing].from == node; ++crossing) {
            workshop.kept.push_back(workshop.crossings[crossing].edge);
        }
        spread(storage, storages_[storage].sides[node], workshop);
        std::ranges::sort(workshop.kept,
                          [](const Edge& left, const Edge& right) noexcept -> bool { return left.to < right.to; });
        edges.insert(edges.end(), workshop.kept.begin(), workshop.kept.end());
    }
    starts.push_back(static_cast<std::uint32_t>(edges.size()));
    edges.shrink_to_fit();
    storages_[storage].edges = std::move(edges);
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
// tiles it rebuilt (decision 432).
auto Hierarchy::hashed(std::size_t storage) const noexcept -> std::uint64_t {
    Fnv hash;
    if (storage >= storages_.size()) { return hash.value(); }
    const Storage& held = storages_[storage];
    const Ground here = ground(storage);
    for (std::int64_t down = 0; down < here.rows; ++down) {
        for (std::int64_t across = 0; across < here.columns; ++across) {
            // I2: a byte.
            hash.add(static_cast<std::uint64_t>(cost_at(costs_, here.origin + (down * stride_) + across)), 1);
        }
    }
    hash.add(held.piece_costs.size());
    for (const std::uint8_t cost : held.piece_costs) { hash.add(cost, sizeof(cost)); }
    for (const std::uint16_t piece : held.pieces) { hash.add(piece, sizeof(piece)); }
    hash.add(held.portals.size());
    for (const Portal& portal : held.portals) {
        hash.add(static_cast<std::uint32_t>(portal.low), sizeof(portal.low));     // I2: its bits, as they are
        hash.add(static_cast<std::uint32_t>(portal.high), sizeof(portal.high));   // I2: as above
        hash.add(portal.cost, sizeof(portal.cost));
    }
    hash.add(held.sides.size());
    for (const std::uint16_t side : held.sides) { hash.add(side, sizeof(side)); }
    for (const std::uint32_t start : held.starts) { hash.add(start, sizeof(start)); }
    for (const Edge& edge : held.edges) {
        hash.add(static_cast<std::uint32_t>(leaf(edge.to)), sizeof(Leaf));   // I2: its bits, as they are
        hash.add(edge.cost, sizeof(edge.cost));
    }
    return hash.value();
}

// Decision 428's hash: the map's sides, then each storage tile's own hash as it's kept, in tile order (decision
// 430: a parallel build hashes each tile on its thread and mixes them here, on one).
auto Hierarchy::hashed() const noexcept -> std::uint64_t {
    Fnv hash;
    hash.add(static_cast<std::uint32_t>(width_), sizeof(width_));     // I2: at least 1
    hash.add(static_cast<std::uint32_t>(height_), sizeof(height_));   // I2: at least 1
    for (const Storage& storage : storages_) { hash.add(storage.hash); }
    return hash.value();
}

auto Hierarchy::hashed_again() const noexcept -> std::uint64_t {
    Fnv hash;
    hash.add(static_cast<std::uint32_t>(width_), sizeof(width_));     // I2: at least 1
    hash.add(static_cast<std::uint32_t>(height_), sizeof(height_));   // I2: at least 1
    for (std::size_t storage = 0; storage < storages_.size(); ++storage) { hash.add(hashed(storage)); }
    return hash.value();
}

auto Hierarchy::hashes_into(std::span<std::uint64_t> hashes) const noexcept -> void {
    // Spoiled, its tables aren't a map's: no tile's hash, as it has no hash of its own.
    for (std::size_t storage = 0; storage < hashes.size(); ++storage) {
        hashes[storage] = spoiled_ ? 0 : hashed(storage);
    }
}

auto Hierarchy::costs_into(std::span<std::uint8_t> costs) const noexcept -> void {
    for (std::size_t tile = 0; tile < costs.size(); ++tile) {
        costs[tile] = static_cast<std::uint8_t>(cost(static_cast<Leaf>(tile)));   // I2: read from a byte; a leaf
    }
}

// What an edit keeps of the nodes as they were numbered before it: the edges of the tiles it leaves as they were
// name nodes by those numbers, and are given the new ones (`renumber`).
struct Hierarchy::Former {
    std::vector<Node> firsts;                        // each storage tile's first node
    std::vector<std::uint32_t> storages;             // each node's storage tile
    std::vector<std::size_t> altered;                // the tiles whose nodes aren't what they were, ascending
    std::vector<std::vector<std::uint16_t>> sides;   // and what each one's were, in `altered`'s order
};

// The costs of the rectangle that are `storage`'s tiles written, each counted: true when one changed.
auto Hierarchy::rewrite(std::size_t storage, Spot first, std::int32_t columns, std::int32_t rows,
                        std::span<const std::uint8_t> costs) noexcept -> bool {
    const Ground here = ground(storage);
    const std::int64_t from_across = std::max(std::int64_t{first.across}, std::int64_t{here.first.across});
    const std::int64_t from_down = std::max(std::int64_t{first.down}, std::int64_t{here.first.down});
    const std::int64_t to_across = std::min(std::int64_t{first.across} + columns, here.first.across + here.columns);
    const std::int64_t to_down = std::min(std::int64_t{first.down} + rows, here.first.down + here.rows);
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

// The nodes of each of `stood` found again from the portals now standing on it: those that aren't what they were
// kept in `former`, with what they were.
auto Hierarchy::restand(const std::vector<std::size_t>& stood, Former& former) -> void {
    for (const std::size_t storage : stood) {
        if (storage >= storages_.size()) { continue; }
        std::vector<std::uint16_t> before = storages_[storage].sides;
        stand(storage);
        if (before != storages_[storage].sides) {
            former.altered.push_back(storage);
            former.sides.push_back(std::move(before));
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
        const std::uint16_t standing = changed ? at(storages_[storage].nodes, at(former.sides[altered], within))
                                               : static_cast<std::uint16_t>(within);   // I2: a node's place in its tile
        if (standing != no_place) { now[node] = storages_[storage].first_node + standing; }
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

// The tables rebuilt after the costs of `touched`, storage tiles in order, changed (decision 432): each step the
// build's own, for the tiles it reaches alone.
auto Hierarchy::rebuild(const std::vector<std::size_t>& touched, Workshop& workshop) -> void {
    Lap lap;
    least_cost_ = least_counted();
    for (const std::size_t storage : touched) { cut(storage, workshop); }
    rebuilt_.tiles_ns += lap.take();
    number_pieces();
    rebuilt_.whole_ns += lap.take();
    // The tiles holding a step that reads a touched tile's costs or pieces, their portals looked for again; where
    // they changed, the tiles they stand on, their nodes found again.
    const std::vector<std::size_t> moved = reopen(round(touched, readers), workshop);
    const std::vector<std::size_t> stood = round(moved, stood_on);
    Former former;
    restand(stood, former);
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

auto Hierarchy::edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs) -> void {
    rebuilt_ = Rebuilt{};
    if (spoiled_ || columns < 1 || rows < 1) { return; }
    // What can fail before a cost is written is asked for first, so the costs are never half written.
    Workshop workshop;
    const std::int64_t last_across = (std::int64_t{first.across} + columns - 1) / storage_side;
    const std::int64_t last_down = (std::int64_t{first.down} + rows - 1) / storage_side;
    std::vector<std::size_t> touched;   // the storage tiles a cost changes in, in order
    touched.reserve(static_cast<std::size_t>((last_across - (first.across / storage_side) + 1) *
                                             (last_down - (first.down / storage_side) + 1)));
    for (std::int64_t down = first.down / storage_side; down <= last_down; ++down) {
        for (std::int64_t along = first.across / storage_side; along <= last_across; ++along) {
            const auto storage = static_cast<std::size_t>((down * across()) + along);
            if (storage < storages_.size() && rewrite(storage, first, columns, rows, costs)) {
                touched.push_back(storage);
            }
        }
    }
    if (touched.empty()) { return; }   // the costs it has already: nothing to rebuild
    rebuild(touched, workshop);
}

auto Hierarchy::spoil() noexcept -> void {
    spoiled_ = true;
    hash_ = 0;
    portal_count_ = 0;
}

auto Hierarchy::pieces_into(std::span<std::int32_t> pieces, std::span<std::uint8_t> costs) const noexcept -> void {
    for (std::size_t tile = 0; tile < pieces.size() && tile < costs.size(); ++tile) {
        const auto leaf = static_cast<Leaf>(tile);   // I2: the map's leaves fit 32 bits
        pieces[tile] = piece(leaf) == no_piece ? LOUM_MOSAIC_NO_PIECE : piece(leaf);
        costs[tile] = static_cast<std::uint8_t>(cost(leaf));   // I2: read from a byte
    }
}

auto Hierarchy::portals_into(std::span<std::int64_t> leaves) const noexcept -> void {
    if (spoiled_) { return; }   // none: `portals()` says so too
    std::size_t next = 0;
    for (const Storage& storage : storages_) {
        for (const Portal& portal : storage.portals) {
            if (next + 1 >= leaves.size()) { return; }
            leaves[next] = std::int64_t{portal.low} * leaves_per_tile;
            leaves[next + 1] = std::int64_t{portal.high} * leaves_per_tile;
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
    write(Point{.across = ((last_ % width_) * milli) + half_tile, .down = ((last_ / width_) * milli) + half_tile});
    written_ = true;
}

auto Turns::step(Leaf next) noexcept -> void {
    const std::int32_t going = way_between(Spot{.across = last_ % width_, .down = last_ / width_},
                                           Spot{.across = next % width_, .down = next / width_});
    if (way_ != 0 && going != way_) { turn(); }
    last_ = next;
    way_ = going;
    written_ = false;
}

auto Turns::finish(Point end) noexcept -> void {
    // The leaf it ends on is a turn already when a portal's side: the goal's point takes its place.
    if (written_ && way_ != 0 && count_ > 0) { --count_; }
    write(end);
    written_ = true;
}

Search::Search(std::size_t nodes)
    : leaf_base_{nodes},
      reached_(nodes),
      parents_(nodes),
      stamps_(nodes),
      near_reached_(storage_leaves),
      near_stamps_(storage_leaves),
      open_{nodes + storage_leaves},
      leg_reached_(area_leaves),
      leg_parents_(area_leaves),
      leg_stamps_(area_leaves),
      leg_path_(area_leaves),
      leg_open_{area_leaves},
      goal_reached_(storage_leaves),
      goal_marks_(storage_leaves),
      goal_settled_(storage_leaves),
      goal_open_{storage_leaves},
      sequence_(nodes),
      kept_next_(nodes),
      kept_left_(nodes),
      kept_stamps_(nodes) {}

auto Search::fit(std::size_t nodes) -> void {
    kept_goal_ = no_leaf;   // decision 432: nothing remembered is read again, and the next route kept starts anew
    if (nodes <= leaf_base_) { return; }
    reached_.resize(nodes);
    parents_.resize(nodes);
    stamps_.resize(nodes);
    sequence_.resize(nodes);
    kept_next_.resize(nodes);
    kept_left_.resize(nodes);
    kept_stamps_.resize(nodes);
    open_ = Heap{nodes + storage_leaves};
    // The leaves' numbers in the open list start further on: nothing is queued between two searches, and the
    // order is the same wherever they start, the nodes before them.
    leaf_base_ = nodes;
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
    open_.put(node, reached + map.least_left(map.spot(map.leaf(node)), ends.goal_spot));
}

auto Search::reach_leaf(const Ground& ground, const Hierarchy& map, const Ends& ends, std::size_t place,
                        Cost reached) noexcept -> void {
    if (place >= near_reached_.size()) { return; }   // I1: not a place of a storage tile
    if (at(near_stamps_, place) == current_ && reached >= near_reached_[place]) { return; }
    near_reached_[place] = reached;
    set(near_stamps_, place, current_);
    // I2: the open list's numbers fit 32 bits: the nodes, then a storage tile's leaves.
    open_.put(static_cast<std::uint32_t>(leaf_base_ + place),
              reached + map.least_left(spot_in(ground, place), ends.goal_spot));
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
    for (const Edge& edge : map.edges(node)) { reach_node(map, ends, edge.to, reached + edge.cost, node + 1); }
}

// The cheapest way from `leaf`, one of the goal's piece, to the goal, staying inside the piece: read off a
// Dijkstra from the goal over its piece, carried on only as far as each leaf asked needs, so a search joins every
// node of the goal's piece it reaches with one spread at the most, however many they are. A step costs the same
// both ways, so what the goal is from a leaf is what the leaf is from the goal.
auto Search::to_goal(const Hierarchy& map, const Ends& ends, Leaf leaf) noexcept -> Cost {
    const Ground ground = map.ground(map.storage_of(ends.goal));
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
        around(ground, place, [&](std::size_t next, Cost cost) noexcept -> void {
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
auto Search::expand_leaf(const Hierarchy& map, const Ground& ground, const Ends& ends, std::size_t place,
                         Best& best) noexcept -> bool {
    const Cost reached = at(near_reached_, place);
    const Leaf standing = map.leaf_of(map.storage_of(ends.from), place);
    if (standing == ends.goal) {
        best = Best{.cost = reached, .last = no_node, .direct = true};
        return true;
    }
    const Node node = map.node(standing);
    if (node != no_node) { reach_node(map, ends, node, reached, 0); }
    around(ground, place,
           [&](std::size_t next, Cost cost) noexcept -> void { reach_leaf(ground, map, ends, next, reached + cost); });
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
    const std::int64_t columns = std::abs(std::int64_t{from.across} - ends.goal_spot.across);
    const std::int64_t rows = std::abs(std::int64_t{from.down} - ends.goal_spot.down);
    if (std::max(columns, rows) <= box_half) {
        const Box box = box_round(map, ends.goal_spot);
        const Cost inside = cheapest(map, BoxArea{map.field(), box, map.width()}, ends.from, ends.goal);
        if (inside != unreached) {
            portals_searched_ = inside > outside(map, from, ends.goal_spot, box);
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
    const Ground ground = map.ground(map.storage_of(ends.from));
    // From a leaf a portal stands on, its node alone: its edges already hold every way through its piece. So a
    // search from a node of a route goes over that route's own nodes, and finds its end again.
    if (standing != no_node) {
        reach_node(map, ends, standing, 0, 0);
    } else {
        reach_leaf(ground, map, ends, map.place_of(ends.from), 0);
    }
    Best best;
    // Until nothing queued could cost as little as the best: every route as cheap is seen, and the same one kept.
    while (!open_.empty() && open_.least() <= best.cost) {
        const std::uint32_t number = open_.take();
        ++expanded_;
        if (number < leaf_base_) {
            expand_node(map, ends, number, best);
        } else if (expand_leaf(map, ground, ends, number - leaf_base_, best)) {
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

// The cheapest way from `from` to `goal`, two leaves of `area`, staying inside it: the kernel's one A* over leaves
// (decision 431), its open list keyed by the way so far and least_left, a tie to the lower place. Returns what it
// costs, `unreached` when no way inside joins them, and leaves each leaf's parent for `tread`.
template <class Area>
auto Search::cheapest(const Hierarchy& map, const Area& area, Leaf from, Leaf goal) noexcept -> Cost {
    const std::size_t first = area.place(from);
    const std::size_t last = area.place(goal);
    const Spot goal_spot = map.spot(goal);
    leg_open_.clear();
    ++leg_current_;
    if (leg_current_ == 0) {
        std::ranges::fill(leg_stamps_, 0U);
        leg_current_ = 1;
    }
    set(leg_reached_, first, Cost{0});
    set(leg_stamps_, first, leg_current_);
    set(leg_parents_, first, no_place);
    leg_open_.put(static_cast<std::uint32_t>(first), map.least_left(map.spot(from), goal_spot));   // I2: a place
    while (!leg_open_.empty()) {
        const std::size_t place = leg_open_.take();
        const Cost reached = at(leg_reached_, place);
        if (place == last) { return reached; }
        area.around(place, [&](std::size_t next, Cost cost) noexcept -> void {
            if (at(leg_stamps_, next) == leg_current_ && reached + cost >= at(leg_reached_, next)) { return; }
            set(leg_reached_, next, reached + cost);
            set(leg_stamps_, next, leg_current_);
            set(leg_parents_, next, static_cast<std::uint16_t>(place));   // I2: below area_leaves
            leg_open_.put(static_cast<std::uint32_t>(next),
                          reached + cost + map.least_left(area.spot(next), goal_spot));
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
        leg_path_[length] = static_cast<std::uint16_t>(place);   // I2: below area_leaves
        ++length;
        place = at(leg_parents_, place);
    }
    for (std::size_t i = length; i > 0; --i) { turns.step(area.leaf(at(leg_path_, i - 1))); }
}

// The cheapest way from `from` to `goal`, two leaves of one piece, staying inside it (decision 431).
auto Search::leg(const Hierarchy& map, Leaf from, Leaf goal) noexcept -> Cost {
    return cheapest(map, PieceArea{map.ground(map.storage_of(from)), map.width()}, from, goal);
}

auto Search::tread(const Hierarchy& map, Leaf from, Leaf goal, Turns& turns) noexcept -> void {
    tread(PieceArea{map.ground(map.storage_of(from)), map.width()}, from, goal, turns);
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
        for (const Edge& edge : map.edges(place > 0 ? at(sequence_, place - 1) : no_node)) {
            if (edge.to == node) { cost = edge.cost; }
        }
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
        tread(BoxArea{map.field(), box_, map.width()}, ends.from, ends.goal, turns);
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
    ends.goal_spot = map.spot(ends.goal);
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
    Turns written{turns, map.width(), ends.from};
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
    Turns written{points, map.width(), ends.from};
    cost = walk(map, ends, goal, written, true);
    return written.count();
}

Mosaic::Mosaic(std::int32_t width, std::int32_t height, std::int32_t kinds, std::span<const std::uint8_t> costs)
    : width_{width}, height_{height} {
    const auto tiles = static_cast<std::size_t>(std::int64_t{width} * height);
    kinds_.reserve(static_cast<std::size_t>(kinds));
    for (std::size_t kind = 0; std::cmp_less(kind, kinds); ++kind) {
        const std::size_t first = std::min(kind * tiles, costs.size());
        kinds_.emplace_back(width, height, costs.subspan(first, std::min(tiles, costs.size() - first)));
    }
}

auto Mosaic::edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs) -> void {
    const auto tiles = static_cast<std::size_t>(std::int64_t{columns} * rows);   // I2: checked by the caller
    for (std::size_t kind = 0; kind < kinds_.size(); ++kind) {
        const std::size_t from = std::min(kind * tiles, costs.size());
        kinds_[kind].edit(first, columns, rows, costs.subspan(from, std::min(tiles, costs.size() - from)));
    }
}

auto Mosaic::spoil() noexcept -> void {
    for (Hierarchy& kind : kinds_) { kind.spoil(); }
}

auto Mosaic::most_nodes() const noexcept -> std::size_t {
    std::size_t most = 0;
    for (const Hierarchy& kind : kinds_) { most = std::max(most, kind.nodes()); }
    return most;
}

}   // namespace loum::mosaic
