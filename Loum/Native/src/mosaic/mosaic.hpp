// mosaic.hpp: the Mosaic (decisions 426 to 434): a map cut into pieces of one cost, the portals between them, and
// the route search over both. Three parts: a Hierarchy, one kind of movement's tables, built once, and after an
// edit of the map's costs rebuilt where the edit reaches, to what a fresh build of the edited map gives (decisions
// 430 and 432); a Search, everything a search writes, so several read one hierarchy at once, each on its own
// (decision 415's workers; mosaics.cpp keeps as many as a mosaic is made for, and lets none run during an edit);
// and a Mosaic, a map's hierarchies, one a kind (decision 429), over one Layout, what stands on the map (layout.hpp).
// Whole numbers only (CppRules D1), every tie broken by position (decision 430): the same costs give the same tables
// and the same routes on every build.
//
// What the tables hold, per storage tile (decision 432): each leaf's piece, a piece being the leaves of one cost a
// walker steps between without leaving the tile; the portals, one step each between two pieces, one for each
// stretch of their border; the nodes, the leaves a portal stands on, called its sides; and each node's edges: across
// its portals, and inside its piece to each other node no third one lies on the way to, with what the cheapest way
// there costs (the piece's clique of all pairs, transitively reduced: decision 427). Above the pieces, whole: which
// pieces portals join (a walker's reach), and the tree of the regions they make as the cost gap allowed grows.
//
// A leaf is a whole tile, or one of the sub-tiles of a tile a footprint touches (m5b, #132): `sub_tiles` a side,
// those it blocks holes. A step joins two leaves sharing an edge, or a corner alone with both leaves beside it
// crossed (no corner cut), and is no step when the segment between their centres comes within the kind's radius of
// a map object's shape (decision 454), or nearer than it to a tile the kind can't cross or the map's edge (decision
// 474).

#ifndef LOUM_MOSAIC_MOSAIC_HPP
#define LOUM_MOSAIC_MOSAIC_HPP

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <limits>
#include <memory>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

#include "layout.hpp"
#include "loum_mosaic.h"

namespace loum::mosaic {

// What a route costs, in loum_path.h's scale.
using Cost = std::int64_t;
// A piece's number among its kind's: by storage tile, then by its first leaf.
using Piece = std::int32_t;
// A node's number among its kind's: by storage tile, then by its leaf.
using Node = std::uint32_t;
// A leaf's place in its storage tile, or in a box: by its tile's place row by row, then by its place in its tile.
// 32 bits: a storage tile whose tiles are all cut has 64 times as many leaves as tiles at 8 a side.
using Place = std::uint32_t;

inline constexpr Piece no_piece = -1;
inline constexpr Node no_node = std::numeric_limits<Node>::max();
inline constexpr Cost unreached = std::numeric_limits<Cost>::max();
// The place that is none: no piece, or no node.
inline constexpr Place no_place = std::numeric_limits<Place>::max();
// Tiles a side of a storage tile, and in one: as many leaves when none of them is cut.
inline constexpr std::int64_t storage_side = 64;
inline constexpr std::size_t storage_tiles = 4096;
inline constexpr std::size_t way_count = 8;
// Decisions 436 and 447: a route whose start lies in the square of `box_half` tiles each way round its goal is also
// searched leaf by leaf in that square, the box, and that route is the answer where it costs no more than the
// portals' one. Every turn of the box's route is in the same box, so a walker asking on from any of them is
// searched the same box again and never answered dearer. H, LOUM_MOSAIC_BOX, is 64, one storage tile, as #141's
// sweep of 16 to 128 chose: from 64 short routes cost what the cheapest does on both its maps (2.3 and 14 % more
// at 16), twice as fast at the median on the lab's map, while the long routes, whose last asks now search the box,
// take 3 % longer whole and 11 % walked, where 128 takes 10 and 59 %; and a search state, sized to the box, is
// 0.8 MB, against 1.4 at 96 and 2.6 at 128. Its cost: the 95th percentile of short routes, a box with no route
// searched whole before the portals, 1.5 times master's. In tiles whatever the leaves (m5b, #132): a box holds as
// many leaves as its tiles have, its places 32 bits, and a search state is sized to the most any box of its map
// holds (decision 447's note).
inline constexpr std::int64_t box_half = LOUM_MOSAIC_BOX;
inline constexpr std::int64_t box_side = (2 * box_half) + 1;
inline constexpr std::size_t box_tiles = static_cast<std::size_t>(box_side * box_side);
// How many values a tile's cost has, none among them: what the map's tiles are counted by.
inline constexpr std::size_t cost_values = 256;

// A tile by its column and row.
struct Spot {
    std::int32_t across = 0;
    std::int32_t down = 0;
};

// A rectangle of tiles, its first and last columns and rows, both in: the box a short route is searched in.
struct Box {
    std::int32_t left = 0;
    std::int32_t top = 0;
    std::int32_t right = -1;
    std::int32_t bottom = -1;
};

// A portal: the step between `low` and `high`, two leaves of two pieces, and what it costs.
struct Portal {
    Leaf low = no_leaf;
    Leaf high = no_leaf;
    std::uint32_t cost = 0;
};

// An edge of the portal graph: from a node to `to`, across a portal or through their piece. 32 bits hold the
// dearest way through a piece of whole tiles, fewer than 4,096 steps of 4 * 255 * 707 at most. A way winding through
// a storage tile's sub-tiles one by one can cost more (up to about 2^35 at 8 a side): its edge holds `wide_edge`, and
// what it costs is kept whole beside it, in its storage tile's list of such edges, so a map of any costs is searched
// exactly (PR #169's review). A map with none has 8-byte edges, its tables as before.
struct Edge {
    Node to = no_node;
    std::uint32_t cost = 0;
};
inline constexpr std::uint32_t wide_edge = std::numeric_limits<std::uint32_t>::max();

// What the step from the padded place `place` going `way`, 0 to 7, the four straight ways first, costs, in
// loum_path.h's scale; 0 when it can't be made: an end nothing crosses, or, for a diagonal, a tile beside it nothing
// crosses (no corner is cut). Between two whole tiles.
[[nodiscard]] auto step_cost(std::span<const std::uint8_t> costs, std::int64_t stride, std::int64_t place,
                             std::size_t way) noexcept -> Cost;

// What a step between two leaves of `side` and `other_side` milli-tiles, crossed at `cost` and `other_cost`,
// costs (decision 431's note, m5b): each leaf's share of the segment between their centres, `across` and `down`
// half milli-tiles apart, at its cost, the segment's length taken octile (a straight milli-tile 1, a diagonal one
// 1.414); for a diagonal step, whose segment passes the corner, that and the mean of the two leaves beside the
// corner, at `beside` and `other_beside`, halved, as Messy's pricing has it (loum_path.h). So a step between two
// whole tiles costs what step_cost says, to the unit. Rounded up, which keeps least_left, rounded down, a bound no
// route undercuts.
[[nodiscard]] auto leaf_step(std::int64_t side, Cost cost, std::int64_t other_side, Cost other_cost,
                             std::int64_t across, std::int64_t down, bool diagonal, Cost beside,
                             Cost other_beside) noexcept -> Cost;

// A heap of numbers, each queued with a key: the least key comes out first, and among equal keys the lower number
// (decision 430: every tie broken). Sized once for the numbers below `numbers`, so queueing allocates nothing (A1).
// How it's laid out is what the routes benchmark measured cheapest (#138), and changes nothing of what comes out
// when: four children a slot, and each slot's key kept in the heap's own order, beside its number's.
class Heap {
public:
    // Throws std::bad_alloc: only made inside `boundary`.
    explicit Heap(std::size_t numbers);

    auto clear() noexcept -> void;
    [[nodiscard]] auto empty() const noexcept -> bool { return count_ == 0; }
    // The least key queued; `unreached` when nothing is.
    [[nodiscard]] auto least() const noexcept -> Cost;
    // `number` queued with `key`, or moved up to it when it's queued already with a greater one. A key is a cost,
    // never the least number a Cost holds: the order isn't kept for that one (`before`).
    auto put(std::uint32_t number, Cost key) noexcept -> void;
    // The number with the least key, taken out. Only when something is queued.
    [[nodiscard]] auto take() noexcept -> std::uint32_t;

private:
    // What a slot holds: a number queued, and its key.
    struct Entry {
        Cost key = 0;
        std::uint32_t number = 0;
    };

    // True when `left` comes out before `right`.
    [[nodiscard]] static auto before(Entry left, Entry right) noexcept -> bool;
    // `other` when `second`, else `one`.
    [[nodiscard]] static auto either(bool second, Entry one, Entry other) noexcept -> Entry;
    auto rise(std::size_t slot, Entry entry) noexcept -> void;
    auto sink(std::size_t slot, Entry entry) noexcept -> void;

    std::vector<Cost> keys_;               // the heap: each slot's key
    std::vector<std::uint32_t> numbers_;   // and each slot's number
    std::vector<std::uint32_t> slots_;     // each number's slot in the heap; `unqueued` when it has none
    std::size_t count_ = 0;
};

// What an edit rebuilt of one kind's tables, and what that took (decision 432): for a benchmark and a dev build's
// eyes. Nothing a route depends on: the times are a clock's, and no table, hash or search reads them.
struct Rebuilt {
    std::int32_t tiles = 0;      // the storage tiles whose tables were worked out again
    std::int64_t tiles_ns = 0;   // what those took, in nanoseconds: their pieces, their portals, their tables
    std::int64_t whole_ns = 0;   // and what's rebuilt whole: the numbering, the regions' tree and the reach
};

// A storage tile's place from another's: so many columns and rows of storage tiles away.
struct Offset {
    std::int64_t across = 0;
    std::int64_t down = 0;
};

// What building a hierarchy writes and throws away: lists that grow to the largest storage tile's needs once and
// are used again for each. One a build or an edit; the parallel build of decision 430 gives each thread its own.
struct Workshop;
// The pieces as sets that join, and a join of two of them by a portal: what the regions' tree is built with.
class Sets;
struct Join;

// One kind of movement's tables. Nothing changes once it's made, but by `edit`, which no search runs beside.
class Hierarchy {
public:
    // A map with no footprint and no shape: `costs` holds `width * height` of them, row by row, each side at least
    // 1, checked by the caller. Throws std::bad_alloc: only made inside `boundary`.
    Hierarchy(std::int32_t width, std::int32_t height, std::span<const std::uint8_t> costs);
    // `layout`'s map, its leaves and shapes, the kind's `costs` a tile as above, its shapes grown by `radius`
    // milli-tiles (decision 454; at most the layout's reach). Throws std::bad_alloc.
    Hierarchy(std::shared_ptr<const Layout> layout, std::span<const std::uint8_t> costs, std::int64_t radius);

    [[nodiscard]] auto width() const noexcept -> std::int32_t { return width_; }
    [[nodiscard]] auto height() const noexcept -> std::int32_t { return height_; }
    // What stands on the map. O2: lent for the length of the call that asked, as `edges`.
    [[nodiscard]] auto layout() const noexcept -> const Layout& { return *layout_; }
    [[nodiscard]] auto radius() const noexcept -> std::int64_t { return radius_; }
    // True when `point` is on the map.
    [[nodiscard]] auto holds(Point point) const noexcept -> bool;
    // The leaf `point`, a point of the map, is on.
    [[nodiscard]] auto leaf_at(Point point) const noexcept -> Leaf;
    // The tile `leaf`, one of the map's, is of.
    [[nodiscard]] auto spot(Leaf leaf) const noexcept -> Spot;
    // What crossing `leaf` costs; 0 for one the kind doesn't cross, a hole or a leaf closed to it (decision 462), and
    // for none of the map's.
    [[nodiscard]] auto cost(Leaf leaf) const noexcept -> Cost;
    // The least a route between two points of the half milli-tile lattice can cost: as if every leaf between cost
    // the map's least, the length octile, rounded down.
    [[nodiscard]] auto least_left(Half from, Half goal) const noexcept -> Cost;
    // The same between two tiles' centres.
    [[nodiscard]] auto least_left(Spot from, Spot goal) const noexcept -> Cost;
    // The most leaves a storage tile of the map has, and a box: what a search is sized for.
    [[nodiscard]] auto most_storage_leaves() const noexcept -> std::size_t { return most_leaves_; }
    // True when every step from the whole tile `tile` is priced from the costs alone: `plain` in the layout, and for a
    // kind with a radius no tile it can't cross, nor the map's edge, near enough to close or cut what it steps to
    // (decision 474).
    [[nodiscard]] auto plain_tile(std::int64_t tile) const noexcept -> bool;

    // The storage tile `leaf`, one of the map's, is in, and its place there.
    [[nodiscard]] auto storage_of(Leaf leaf) const noexcept -> std::size_t;
    [[nodiscard]] auto place_of(Leaf leaf) const noexcept -> std::size_t;
    // The leaf at `place` in storage tile `storage`.
    [[nodiscard]] auto leaf_of(std::size_t storage, std::size_t place) const noexcept -> Leaf;
    // How many leaves storage tile `storage` has.
    [[nodiscard]] auto leaves_in(std::size_t storage) const noexcept -> std::size_t;
    // The centre of the leaf at `place` in storage tile `storage`, on the half milli-tile lattice.
    [[nodiscard]] auto centre_of(std::size_t storage, std::size_t place) const noexcept -> Half;
    // Calls `visit(way, cost)` for each way of the eight from the whole tile at `spot`, `plain_tile`, a step leads,
    // with what it costs from the costs alone: the steps of a whole tile among whole tiles, by way.
    template <class Visit>
    auto tile_steps(Spot spot, const Visit& visit) const noexcept -> void;
    // Calls `visit(next, cost)` for each leaf a step from `leaf` leads to, with what the step costs: every step a
    // walker makes (decision 454's among them), in a fixed order.
    template <class Visit>
    auto steps(Leaf leaf, const Visit& visit) const noexcept -> void;
    // Calls `visit(next, cost)` for each leaf of storage tile `storage` and of the piece of its leaf at `place` a
    // step leads to, by its place: the steps a search inside a piece makes.
    template <class Visit>
    auto around(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void;

    // `leaf`'s piece; none for a leaf the kind doesn't cross.
    [[nodiscard]] auto piece(Leaf leaf) const noexcept -> Piece;
    // `leaf`'s node; none for a leaf no portal stands on.
    [[nodiscard]] auto node(Leaf leaf) const noexcept -> Node;
    // The leaf `node` stands on.
    [[nodiscard]] auto leaf(Node node) const noexcept -> Leaf;
    // That leaf's centre, read from its place in its storage tile.
    [[nodiscard]] auto centre(Node node) const noexcept -> Half;
    // `node`'s edges, by the node each leads to. O2: a view into the hierarchy, lent to the function that asked and
    // kept no longer; a hierarchy's tables neither change nor move while a search reads them, an edit taking its
    // turn when none does (mosaics.cpp). An edge's cost may be `wide_edge`: `edge_cost` says what it is.
    [[nodiscard]] auto edges(Node node) const noexcept -> std::span<const Edge>;
    // What `node`'s edge at `index` among its own costs, whole: 0 for none.
    [[nodiscard]] auto edge_cost(Node node, std::size_t index) const noexcept -> Cost;
    // Calls `visit(to, cost)` for each of `node`'s edges, by the node each leads to, with what it costs whole. Defined
    // in mosaic.cpp, whose search alone calls it: elsewhere `edge_cost` reads an edge's whole cost.
    template <class Visit>
    auto far(Node node, const Visit& visit) const noexcept -> void;
    // What walkers reach from `piece`, as a label: two pieces a route joins have the same.
    [[nodiscard]] auto reach(Piece piece) const noexcept -> Piece;
    // `piece`'s region: the pieces of its cost that portals join to it.
    [[nodiscard]] auto region(Piece piece) const noexcept -> Piece;

    [[nodiscard]] auto pieces() const noexcept -> std::size_t { return regions_.size(); }
    [[nodiscard]] auto nodes() const noexcept -> std::size_t { return node_storages_.size(); }
    [[nodiscard]] auto portals() const noexcept -> std::size_t { return portal_count_; }
    [[nodiscard]] auto region_count() const noexcept -> std::size_t { return region_count_; }
    // The regions' tree (decision 432): its first `region_count` nodes are the regions, each later one the regions
    // that become one when steps between costs `altitude` apart are allowed; -1 is no parent.
    [[nodiscard]] auto tree_nodes() const noexcept -> std::size_t { return tree_parents_.size(); }
    [[nodiscard]] auto tree_parent(std::size_t node) const noexcept -> std::int32_t;
    [[nodiscard]] auto tree_altitude(std::size_t node) const noexcept -> std::int32_t;

    // Decision 428's hash of the tables a route depends on; 0 once spoiled.
    [[nodiscard]] auto hash() const noexcept -> std::uint64_t { return hash_; }
    // The same hash worked out again from the tables as they stand, nothing read of what a build or an edit kept
    // of it: what an edit's is checked against (decision 430).
    [[nodiscard]] auto hashed_again() const noexcept -> std::uint64_t;
    [[nodiscard]] auto storages() const noexcept -> std::size_t { return storages_.size(); }
    // Each storage tile's own hash, in tile order, worked out again as above: as many as `hashes` holds. Two
    // builds of one map differ at the first tile whose tables do.
    auto hashes_into(std::span<std::uint64_t> hashes) const noexcept -> void;
    // The costs, row by row, as it was made from them and edited since: as many as `costs` holds.
    auto costs_into(std::span<std::uint8_t> costs) const noexcept -> void;

    // The tiles of the rectangle `columns` by `rows` whose first is `first`, all of them the map's, given `costs`,
    // one each, row by row (decision 432), and the layout changed by its own edit in `changed`'s tiles: the storage
    // tiles a cost or a leaf changes in are rebuilt, for a kind with a radius those `rough_reach` tiles round a tile it
    // now crosses or no longer does too (decision 474), with those round them whose portals or nodes stood on theirs,
    // and what's above the pieces, whole. The tables are then a fresh build's of the map as it now is, to the bit
    // (decision 430). No search may run meanwhile, and what one remembers is no use after: the caller's to see to
    // (mosaics.cpp). Throws std::bad_alloc, so it's only called inside `boundary`; its tables may then be half
    // rebuilt, and the caller spoils it (`spoil`).
    auto edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs,
              Layout::Changed changed) -> void;
    // From now on no leaf of it is crossed: no route, no reach, no piece, no portal, and its hash and its storage
    // tiles' are 0. What the caller of an edit that ran out of memory does, to this kind and to the others of its
    // mosaic, so that nothing is ever read from tables half rebuilt. Its costs alone are still read, as they
    // stand: some kinds' may be the edit's and others' not.
    auto spoil() noexcept -> void;
    // What the last edit rebuilt; nothing before the first.
    [[nodiscard]] auto rebuilt() const noexcept -> Rebuilt { return rebuilt_; }
    // Each tile's piece and its region's cost, row by row, as loum_mosaic_pieces gives them: both hold a place for
    // each tile of the map. A cut tile's piece is its first crossed leaf's.
    auto pieces_into(std::span<std::int32_t> pieces, std::span<std::uint8_t> costs) const noexcept -> void;
    // The pieces of tile `tile`'s leaves and their regions' costs, as loum_mosaic_leaf_pieces gives them, as many as
    // both hold: how many leaves the tile is.
    [[nodiscard]] auto leaf_pieces_into(std::int64_t tile, std::span<std::int32_t> pieces,
                                        std::span<std::uint8_t> costs) const noexcept -> std::int32_t;
    // True when a unit of this kind walks the straight line from `from` to `goal`, two points of the map, clear
    // (decision 459), as loum_mosaic_clear says: through leaves it crosses alone, clear of every shape grown by its
    // radius, and no nearer than it to a tile it can't cross or the map's edge (decision 474), but where it moves off
    // one it starts too near (`square_cuts`, `Layout::cuts`). Allocates nothing.
    [[nodiscard]] auto clear(Point from, Point goal) const noexcept -> bool;
    // The portals, as loum_mosaic_portals gives them, two leaves each in loum_mosaic.h's numbering: as many as
    // `leaves` holds.
    auto portals_into(std::span<std::int64_t> leaves) const noexcept -> void;

private:
    // An edge past 32 bits: its place among its storage tile's edges, and what it costs.
    struct Wide {
        std::uint32_t edge = 0;
        Cost cost = 0;
    };
    // One storage tile (decision 432): its pieces, its portals and its tables, and nothing of the outside.
    struct Storage {
        std::vector<Place> firsts;           // each tile's first leaf's place, and the count; empty: none cut
        std::vector<std::uint16_t> owners;   // each leaf's tile's place, by the leaf's place; empty: none cut
        // Each leaf's mark by place, `near` and `closed`, a leaf closed by terrain with no `near` (decisions 454, 462
        // and 474); empty: none marked.
        std::vector<std::uint8_t> marks;
        bool closed = false;         // some leaf of it `closed`
        bool plain = true;           // every tile of it `plain_tile`: no step from one is but between whole tiles
        std::vector<Place> pieces;   // each leaf's piece among the tile's, by place; `no_place` for none
        std::vector<std::uint8_t> piece_costs;   // each of its pieces' cost
        std::vector<Portal> portals;             // those it holds, between its leaves or onto a later tile's
        std::vector<Place> sides;                // each of its nodes' leaf's place, ascending
        std::vector<Place> nodes;                // each leaf's node among the tile's, by place; `no_place` for none
        std::vector<std::uint32_t> starts;       // where each node's edges start in `edges`, and where the last end
        std::vector<Edge> edges;
        std::vector<Wide> wide;     // what its edges holding `wide_edge` cost, by their place, ascending
        Spot first;                 // its first tile, the map's
        std::int64_t columns = 0;   // how many of its columns and rows are the map's
        std::int64_t rows = 0;
        Piece first_piece = 0;    // its first piece's number among the kind's
        Node first_node = 0;      // its first node's
        std::uint64_t hash = 0;   // its tables' own hash, kept: an edit hashes again only the tiles it rebuilt
    };
    // What an edit keeps of the nodes as they were numbered before it, to number the edges it leaves again.
    struct Former;

    // A leaf's storage tile and its place there.
    struct Located {
        std::size_t storage = 0;
        std::size_t place = 0;
    };
    [[nodiscard]] auto locate(Leaf leaf) const noexcept -> Located;
    // What `held`'s edge at `index` costs whole, its cost there being `wide_edge`.
    [[nodiscard]] static auto wide_of(const Storage& held, std::size_t index) noexcept -> Cost;
    // How many storage tiles hold a row of the map.
    [[nodiscard]] auto across() const noexcept -> std::int64_t;
    [[nodiscard]] auto padded(std::int64_t tile) const noexcept -> std::int64_t;
    [[nodiscard]] auto first_spot(std::size_t storage) const noexcept -> Spot;
    // The tiles of `storage` that are the map's: how many columns and rows.
    [[nodiscard]] auto columns_of(std::size_t storage) const noexcept -> std::int64_t;
    [[nodiscard]] auto rows_of(std::size_t storage) const noexcept -> std::int64_t;
    // True when every step from `leaf` is between whole tiles no shape is near, nor for a kind with a radius a tile it
    // can't cross (`plain_tile`): priced from their costs alone.
    [[nodiscard]] auto plain(Leaf leaf) const noexcept -> bool;
    [[nodiscard]] auto marked(Leaf leaf) const noexcept -> bool;
    // The same, `square` being the leaf's, which places it with no division by the map's width.
    [[nodiscard]] auto marked(Leaf leaf, Square square) const noexcept -> bool;
    // `leaf`'s mark, `square` its own: 0 for one with none.
    [[nodiscard]] auto mark_of(Leaf leaf, Square square) const noexcept -> std::uint8_t;
    // True when `leaf` is closed to the kind (decision 462): its centre, floored, within the radius of a shape, or
    // nearer than it to a tile the kind can't cross or the map's edge (decision 474).
    [[nodiscard]] auto closed(Leaf leaf) const noexcept -> bool;
    // True when a tile the kind can't cross, or one past the map's edge, lies within `rough_reach` tiles of `tile`
    // either way, for a kind with a radius (decision 474): its leaves' closing, their steps and the lines through it
    // are then held off those tiles. Never for a kind of radius 0.
    [[nodiscard]] auto rough(std::int64_t tile) const noexcept -> bool;
    // How many tiles round a tile `rough` looks: 1, or 2 past half a tile, where a whole tile beside one the kind
    // can't cross is closed, and a plain tile next to it mustn't step onto it.
    [[nodiscard]] auto rough_reach() const noexcept -> std::int64_t;
    // `rough` laid again for the tiles from (`left`, `top`) to (`right`, `bottom`), both in, clipped to the map.
    auto lay_rough(std::int64_t left, std::int64_t top, std::int64_t right, std::int64_t bottom) noexcept -> void;
    // True when the tile at (`column`, `row`), which may be past the map's edge, is one the kind can't cross.
    [[nodiscard]] auto obstacle(std::int64_t column, std::int64_t row) const noexcept -> bool;
    // True when the segment from `start` to `end` comes nearer than the radius to a tile the kind can't cross, or past
    // the map's edge, of the three by three round (`column`, `row`) (decision 474), but one it moves off from a start
    // too near it (`square_cuts`).
    [[nodiscard]] auto terrain_near(Half start, Half end, std::int64_t column, std::int64_t row) const noexcept -> bool;
    // The same against every such tile the segment's box, grown by the radius, meets: for a step, whose segment is
    // short.
    [[nodiscard]] auto terrain_cuts(Half start, Half end) const noexcept -> bool;
    // The cost of the leaf the point (`across`, `down`), milli-tiles, lies on: 0 off the map, or where nothing crosses.
    [[nodiscard]] auto cost_at_point(std::int64_t across, std::int64_t down) const noexcept -> Cost;
    // `steps` inside storage tile `storage`, from its leaf at `place`, each to a place of it.
    template <class Visit>
    auto local(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void;
    // `local` from a whole tile among whole tiles, no shape near: read from the costs alone.
    template <class Visit>
    auto plain_local(std::size_t storage, std::size_t place, const Visit& visit) const noexcept -> void;
    auto copy(std::span<const std::uint8_t> costs) noexcept -> void;
    [[nodiscard]] auto least_counted() const noexcept -> Cost;
    auto lay(std::size_t storage) -> void;
    [[nodiscard]] auto tile_in(std::size_t storage, std::int64_t across, std::int64_t down) const noexcept
        -> std::int64_t;
    auto lay_firsts(std::size_t storage) -> void;
    auto lay_marks(std::size_t storage) -> void;
    [[nodiscard]] auto mark_of_leaf(Leaf leaf, bool shaped, bool rough_here) const noexcept -> std::uint8_t;
    auto count_closed() noexcept -> void;
    auto count_leaves() noexcept -> void;
    auto cut(std::size_t storage, Workshop& workshop) -> void;
    auto flood(std::size_t storage, std::size_t first, Place piece, Workshop& workshop) -> void;
    auto link(std::size_t storage, Workshop& workshop) const -> void;
    template <class Visit>
    auto linked_steps(std::size_t storage, std::size_t place, const Workshop& workshop,
                      const Visit& visit) const noexcept -> void;
    [[nodiscard]] auto linked_cost(std::size_t storage, std::size_t place, const Workshop& workshop) const noexcept
        -> Cost;
    auto number_pieces() noexcept -> void;
    auto open(std::size_t storage, Workshop& workshop) -> void;
    auto borders(std::size_t storage, std::size_t place, std::size_t holder, Workshop& workshop) const -> void;
    // The storage tile `offset` away from `storage`, or `storages_.size()` when the map has none there.
    [[nodiscard]] auto beside(std::size_t storage, Offset offset) const noexcept -> std::size_t;
    template <std::size_t Count>
    [[nodiscard]] auto round(const std::vector<std::size_t>& tiles, const std::array<Offset, Count>& offsets) const
        -> std::vector<std::size_t>;
    auto stand(std::size_t storage) -> void;
    auto stand_on(std::size_t storage, std::size_t holder) noexcept -> void;
    auto number_nodes() -> void;
    auto count_portals() noexcept -> void;
    [[nodiscard]] auto rewrite(std::size_t storage, Spot first, std::int32_t columns, std::int32_t rows,
                               std::span<const std::uint8_t> costs, Layout::Changed& crossed) noexcept -> bool;
    auto rebuild(const std::vector<std::size_t>& touched, const std::vector<std::size_t>& laid,
                 const std::vector<std::size_t>& relaid, Workshop& workshop) -> void;
    [[nodiscard]] auto side_leaves(std::size_t storage) const -> std::vector<Leaf>;
    [[nodiscard]] auto reopen(const std::vector<std::size_t>& opened, Workshop& workshop) -> std::vector<std::size_t>;
    auto restand(const std::vector<std::size_t>& stood, const std::vector<std::size_t>& near,
                 std::vector<std::vector<Leaf>>& before, Former& former) -> void;
    [[nodiscard]] auto renumbered(const Former& former) const -> std::vector<Node>;
    auto renumber(const Former& former, const std::vector<std::size_t>& priced) -> void;
    auto price(std::size_t storage, Workshop& workshop) -> void;
    auto crossings(std::size_t storage, Workshop& workshop) const -> void;
    auto crossings_of(std::size_t storage, std::size_t holder, Workshop& workshop) const -> void;
    auto spread(std::size_t storage, std::size_t from, Workshop& workshop) const -> void;
    auto join() -> void;
    auto raise(Sets& sets, const std::vector<Join>& joins, std::int32_t gap, std::vector<std::int32_t>& holders)
        -> void;
    [[nodiscard]] auto hashed() const noexcept -> std::uint64_t;
    [[nodiscard]] auto hashed(std::size_t storage) const noexcept -> std::uint64_t;
    template <class Visit>
    auto plain_steps(Leaf leaf, const Visit& visit) const noexcept -> void;
    template <class Visit>
    auto mixed_steps(Leaf leaf, const Visit& visit) const noexcept -> void;
    [[nodiscard]] auto look(std::int64_t across, std::int64_t down) const noexcept -> Leaf;
    template <class Offer>
    auto side_steps(Square here, const Offer& offer) const noexcept -> void;
    template <class Offer>
    auto corner_steps(Square here, const Offer& offer) const noexcept -> void;

    std::shared_ptr<const Layout> layout_;
    std::int64_t radius_ = 0;
    std::int32_t width_;
    std::int32_t height_;
    std::int64_t stride_;
    Cost least_cost_ = 0;
    std::array<std::int64_t, cost_values> counts_{};   // how many of the map's tiles cost each value
    std::vector<std::uint8_t> costs_;   // padded: one more row and column all round, which nothing crosses
    std::vector<Storage> storages_;
    std::size_t most_leaves_ = storage_tiles;    // the most leaves a storage tile has
    std::vector<std::uint32_t> node_storages_;   // each node's storage tile
    std::vector<Piece> regions_;                 // each piece's region
    std::vector<Piece> reaches_;                 // each piece's reach
    std::vector<std::int32_t> tree_parents_;
    std::vector<std::int32_t> tree_altitudes_;
    std::size_t region_count_ = 0;
    std::size_t portal_count_ = 0;
    std::uint64_t hash_ = 0;
    Rebuilt rebuilt_;
    // Each tile's `rough` flag, by its place row by row; empty for a kind of radius 0, whose every tile is smooth.
    std::vector<std::uint8_t> rough_;
    bool closes_ = false;   // some leaf of the map `closed`: a cost then asks its mark
    bool spoiled_ = false;
};

// Where a route's turns are written as it's walked out, leaf by leaf: a leaf is a turn when the way changes on it,
// or when it's said to be one. Values only, so a copy is a mark to go back to.
class Turns {
public:
    // The turns of a route from `from`, a leaf of `layout`'s map, written to `into`, two int32 a turn: those past its
    // end are counted and not written. O3: `layout` is kept no longer than the call that made it.
    Turns(std::span<std::int32_t> into, const Layout& layout, Leaf from) noexcept
        : into_{into}, layout_{layout}, last_{from} {}

    // How many turns were walked so far, written or not, and how many `into` holds.
    [[nodiscard]] auto count() const noexcept -> std::int32_t { return count_; }
    [[nodiscard]] auto room() const noexcept -> std::int32_t;
    auto step(Leaf next) noexcept -> void;
    // The leaf it stands on is a turn, whichever way the route goes on: a portal's side.
    auto turn() noexcept -> void;
    // The route ends on the leaf it stands on, at `end`: its last turn, in place of the leaf's centre.
    auto finish(Point end) noexcept -> void;

private:
    auto write(Point point) noexcept -> void;

    std::span<std::int32_t> into_;
    std::reference_wrapper<const Layout> layout_;
    std::int32_t count_ = 0;
    Leaf last_;             // the leaf walked to last
    Half way_;              // the way of the step onto it, from centre to centre; none yet when both are 0
    bool written_ = true;   // whether `last_` is a turn already, or where the route starts, which is none
};

// The places a box's cut tiles' sub-tiles take (decision 456), numbered as a search reaches each tile: `bases`, each
// cut tile's first, by its place among the box's tiles, `stamps` saying which box it was numbered in; and `tiles`,
// each numbered tile's place, in the order numbered. The box's search writes them, and walks its route by them.
struct BoxPlaces {
    std::vector<std::uint32_t> stamps;
    std::vector<Place> bases;
    std::vector<Place> tiles;
    std::uint32_t current = 0;   // the box being searched
    std::size_t count = 0;       // how many of its cut tiles are numbered
};

// What a search writes: sized once for the most leaves a storage tile of its mosaic has, the most a box (decision
// 447) holds and the most nodes a kind has, so searching allocates nothing (A1). A search leaves nothing the next
// one's answer depends on: every leaf's and node's state is marked with the search it's of, and what it remembers of
// the last route (decision 427) only spares it searching what it would find again.
class Search {
public:
    // How many a search is sized for.
    struct Sizes {
        std::size_t nodes = 0;            // the most a hierarchy searched with it has
        std::size_t storage_leaves = 0;   // the most leaves a storage tile has
        std::size_t box_leaves = 0;       // the most leaves a box holds
        std::size_t box_cut_tiles = 0;    // the most cut tiles a box holds
    };

    // Throws std::bad_alloc: only made inside `boundary`.
    explicit Search(Sizes sizes);

    // Made ready for hierarchies an edit changed, `sizes` what they now need: room for as many when that's more than
    // it had, and nothing remembered (decision 432), a node's number being another's now. Throws std::bad_alloc:
    // only called inside `boundary`, and what it's left as then is searched no more (`spoil`).
    auto fit(Sizes sizes) -> void;

    // loum_mosaic_way_on's answer on `map`, the mosaic's kind `kind`, between two of its points: how many turns
    // were written to `turns`, two int32 each.
    [[nodiscard]] auto way_on(const Hierarchy& map, std::size_t kind, Point from, Point goal,
                              std::span<std::int32_t> turns) noexcept -> std::int32_t;
    // loum_mosaic_route's: how many turns the whole route has, as many written to `points` as it holds, and what it
    // costs, into `cost`.
    [[nodiscard]] auto route(const Hierarchy& map, std::size_t kind, Point from, Point goal,
                             std::span<std::int32_t> points, Cost& cost) noexcept -> std::int32_t;
    // loum_mosaic_box's: the box the route between two points of `map` is found in, as `boxed` says.
    [[nodiscard]] auto box(const Hierarchy& map, std::size_t kind, Point from, Point goal) noexcept -> Box;
    // How many leaves and nodes the last search of the portals took off its open list, or none when it remembered
    // its route or wasn't run: what remembering is measured by, in the tests. A box's search isn't counted.
    [[nodiscard]] auto expanded() const noexcept -> std::int64_t { return expanded_; }
    // The box the last answer's route was found in (decision 447); an empty one, `right` before `left`, when it
    // was the portals' route, or none.
    [[nodiscard]] auto boxed() const noexcept -> Box { return box_; }
    // Whether the last answer searched the portals too: false when its box's route was sure to cost no more
    // (`outside`). For the tests.
    [[nodiscard]] auto portals_searched() const noexcept -> bool { return portals_searched_; }

private:
    // The cheapest route found so far: what it costs and the node it reaches the goal's piece by; `direct` when it
    // never leaves the piece both ends are in.
    struct Best {
        Cost cost = unreached;
        Node last = no_node;
        bool direct = false;
    };
    // The two ends of the search under way.
    struct Ends {
        Leaf from = no_leaf;
        Leaf goal = no_leaf;
        Half goal_centre;
        Piece from_piece = no_piece;
        Piece goal_piece = no_piece;
    };

    [[nodiscard]] auto ask(const Hierarchy& map, std::size_t kind, Point from, Point goal, Ends& ends) noexcept -> bool;
    [[nodiscard]] auto choose(const Hierarchy& map, std::size_t kind, const Ends& ends) noexcept -> bool;
    [[nodiscard]] auto find(const Hierarchy& map, std::size_t kind, const Ends& ends) noexcept -> bool;
    auto begin() noexcept -> void;
    auto reach_node(const Hierarchy& map, const Ends& ends, Node node, Cost reached, std::uint32_t parent) noexcept
        -> void;
    auto reach_leaf(const Hierarchy& map, std::size_t storage, const Ends& ends, std::size_t place,
                    Cost reached) noexcept -> void;
    auto expand_node(const Hierarchy& map, const Ends& ends, Node node, Best& best) noexcept -> void;
    [[nodiscard]] auto expand_leaf(const Hierarchy& map, std::size_t storage, const Ends& ends, std::size_t place,
                                   Best& best) noexcept -> bool;
    auto trace(Node last) noexcept -> void;
    auto keep(std::size_t kind, Leaf goal) noexcept -> void;
    [[nodiscard]] auto recall(std::size_t kind, Leaf goal, Node standing) noexcept -> bool;
    [[nodiscard]] auto to_goal(const Hierarchy& map, const Ends& ends, Leaf leaf) noexcept -> Cost;
    auto new_box() noexcept -> void;
    template <class Area>
    [[nodiscard]] auto cheapest(const Hierarchy& map, const Area& area, Leaf from, Leaf goal) noexcept -> Cost;
    template <class Area>
    auto tread(const Area& area, Leaf from, Leaf goal, Turns& turns) noexcept -> void;
    [[nodiscard]] auto leg(const Hierarchy& map, Leaf from, Leaf goal) noexcept -> Cost;
    auto tread(const Hierarchy& map, Leaf from, Leaf goal, Turns& turns) noexcept -> void;
    [[nodiscard]] auto walk_leg(const Hierarchy& map, Leaf from, Leaf goal, Turns& turns) noexcept -> Cost;
    [[nodiscard]] auto walk(const Hierarchy& map, const Ends& ends, Point end, Turns& turns, bool whole) noexcept
        -> Cost;
    [[nodiscard]] auto walk_to(const Hierarchy& map, std::size_t place, Leaf standing, Turns& turns) noexcept -> Cost;

    std::size_t leaf_base_;   // a storage tile's leaves' numbers in `open_` start here, after every node's
    // The search itself: the nodes reached, and the leaves of the piece it starts in.
    std::vector<Cost> reached_;            // each node's cheapest way found
    std::vector<std::uint32_t> parents_;   // the node it was reached from, and one; 0 for the start
    std::vector<std::uint32_t> stamps_;    // the search the two above are of
    std::vector<Cost> near_reached_;       // the same for the start piece's leaves, by place in their storage tile
    std::vector<std::uint32_t> near_stamps_;
    Heap open_;
    std::uint32_t current_ = 0;
    std::int64_t expanded_ = 0;
    // A leg, one piece's leaves from one to another, or a box's (decision 436): the one A* over leaves.
    std::vector<Cost> leg_reached_;
    std::vector<Place> leg_parents_;
    std::vector<std::uint32_t> leg_stamps_;
    std::vector<Place> leg_path_;
    Heap leg_open_;
    std::uint32_t leg_current_ = 0;
    BoxPlaces box_places_;   // a box's cut tiles' places
    // The goal's piece: each leaf's cheapest way to the goal, as far as the search asked.
    std::vector<Cost> goal_reached_;
    std::vector<std::uint32_t> goal_marks_;     // the search a leaf's way is of
    std::vector<std::uint32_t> goal_settled_;   // the search it was settled in
    Heap goal_open_;
    std::uint32_t goal_begun_ = 0;   // the search the spread from the goal was begun for
    // The route found: the nodes it goes by, in order, and what it costs.
    std::vector<Node> sequence_;
    std::size_t count_ = 0;
    Cost cost_ = 0;
    // The box the answer's route was found in, empty when it's the portals'; and whether they were searched.
    Box box_;
    bool portals_searched_ = false;
    // What's remembered (decision 427): for one goal of one kind, the node each node of a route found goes on to,
    // and what the route costs from it.
    std::vector<Node> kept_next_;
    std::vector<Cost> kept_left_;
    std::vector<std::uint32_t> kept_stamps_;
    std::uint32_t kept_epoch_ = 0;
    std::size_t kept_kind_ = 0;
    Leaf kept_goal_ = no_leaf;
    Sizes sizes_;
};

// A map's hierarchies, one a kind of movement (decision 429), over one layout. Nothing changes once it's made, but
// by `edit`.
class Mosaic {
public:
    // `costs` holds `width * height * kinds` of them, a kind's after another's, and `kinds` is at least 1: checked
    // by the caller. A map with no footprint and no shape. Throws std::bad_alloc: only made inside `boundary`.
    Mosaic(std::int32_t width, std::int32_t height, std::int32_t kinds, std::span<const std::uint8_t> costs);
    // The same over `layout`, each kind's shapes grown by its `radii`, one a kind. Throws std::bad_alloc.
    Mosaic(Layout layout, std::int32_t kinds, std::span<const std::uint8_t> costs, std::span<const std::int64_t> radii);

    [[nodiscard]] auto kinds() const noexcept -> std::size_t { return kinds_.size(); }
    [[nodiscard]] auto width() const noexcept -> std::int32_t { return width_; }
    [[nodiscard]] auto height() const noexcept -> std::int32_t { return height_; }
    [[nodiscard]] auto sub_tiles() const noexcept -> std::int32_t { return layout_->sub_tiles(); }
    [[nodiscard]] auto object_kinds() const noexcept -> std::int32_t { return layout_->object_kinds(); }
    // `Hierarchy::edit` for every kind, after the layout's own edit, `masks` and `placed` its rectangle's: `costs`
    // holds a kind's rectangle after another's, `columns * rows` each, checked by the caller with the rectangle.
    // Throws as it does: the caller then spoils every kind.
    auto edit(Spot first, std::int32_t columns, std::int32_t rows, std::span<const std::uint8_t> costs,
              std::span<const std::uint64_t> masks, std::span<const Placed> placed) -> void;
    // `Hierarchy::spoil` for every kind.
    auto spoil() noexcept -> void;
    // What a Search of it is sized for: the most nodes one of its kinds has, the most leaves a storage tile and a
    // box of its map hold.
    [[nodiscard]] auto sizes() const noexcept -> Search::Sizes;
    // Runs `use` on kind `kind`'s hierarchy, which the mosaic has. O2 and O3: lent for the length of the call.
    template <class Use>
        requires std::is_nothrow_invocable_v<Use, const Hierarchy&>
    [[nodiscard]] auto with(std::size_t kind, Use&& use) const noexcept -> std::invoke_result_t<Use, const Hierarchy&> {
        // I1: `kind` is below `kinds()`, the caller's check; any other reads the first, which every mosaic has.
        return std::forward<Use>(use)(kinds_[kind < kinds_.size() ? kind : 0]);
    }
    // Runs `use` on the layout. O2 and O3: as `with`.
    template <class Use>
        requires std::is_nothrow_invocable_v<Use, const Layout&>
    [[nodiscard]] auto with_layout(Use&& use) const noexcept -> std::invoke_result_t<Use, const Layout&> {
        return std::forward<Use>(use)(*layout_);
    }

private:
    std::int32_t width_;
    std::int32_t height_;
    std::shared_ptr<Layout> layout_;
    std::vector<Hierarchy> kinds_;
    bool spoiled_ = false;   // an edit ran out of memory: no edit runs again
};

}   // namespace loum::mosaic

#endif   // LOUM_MOSAIC_MOSAIC_HPP
