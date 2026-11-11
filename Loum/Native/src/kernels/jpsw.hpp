// jpsw.hpp: the cheapest route on a grid of movement costs (decision 420), by JPSW, jump point search for
// weighted grids. Ported from Warthog's src/jpsw (MIT, copyright 2012 Daniel Harabor): jpsw.cpp holds its
// notice, and says what was taken and what changed. Two parts: a Grid, everything a search reads, worked out
// once and never changed after; and a Search, everything a search writes, so several read one grid at once,
// each on its own (decision 415's workers; path.cpp keeps as many as a grid is made for). Tiles are whole
// numbers and so are costs (CppRules D1): the same grid gives the same route on every build.

#ifndef LOUM_KERNELS_JPSW_HPP
#define LOUM_KERNELS_JPSW_HPP

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace loum::path {

// A tile's place in a grid's padded rows: the grid's own rows and columns with one more all round, an
// edge nothing crosses, so a tile's eight neighbours are always there to read.
using Tile = std::uint32_t;
// What a route costs, in loum_path.h's scale.
using Cost = std::int64_t;
// A set of the eight ways, one bit each, numbered as Warthog numbers them.
using Directions = std::uint8_t;

inline constexpr Tile no_tile = std::numeric_limits<Tile>::max();
inline constexpr Directions no_way = 0;
inline constexpr std::size_t way_count = 8;
inline constexpr std::size_t straight_count = 4;

// The eight ways out of a tile, north being up a column (y - 1). The four straight ones come first: a
// way's number is its bit in a Directions and its place in a tile's tables.
enum class Way : std::uint8_t {
    north,
    south,
    east,
    west,
    north_east,
    north_west,
    south_east,
    south_west,
};

[[nodiscard]] constexpr auto bit(Way way) noexcept -> Directions {
    return static_cast<Directions>(1U << static_cast<unsigned>(way));
}

[[nodiscard]] constexpr auto is_straight(Way way) noexcept -> bool {
    return way == Way::north || way == Way::south || way == Way::east || way == Way::west;
}

// Costs in padded rows, `stride` tiles a row, and nothing else: what a step is read from. A view, kept
// for the length of a call only (O3).
struct Field {
    std::span<const std::uint8_t> costs;
    std::int64_t stride = 0;
};

// What crossing `tile` costs; 0 for one nothing crosses, and for a tile that isn't of the field.
[[nodiscard]] auto cost_at(const Field& field, Tile tile) noexcept -> Cost;
// The tile next to `tile`, going `way`, in rows `field.stride` long. `tile` is a place in such rows: a step
// off either end gives a place no field has, which costs 0.
[[nodiscard]] auto neighbour(const Field& field, Tile tile, Way way) noexcept -> Tile;
// What the step from `tile` going `way` costs, in loum_path.h's scale; 0 when it can't be made: an end
// nothing crosses, or, for a diagonal, a tile beside it nothing crosses (no corner is cut).
[[nodiscard]] auto step_cost(const Field& field, Tile tile, Way way) noexcept -> Cost;

// The nine costs around a tile, in a square of five by five whose outer ring nothing crosses.
inline constexpr std::size_t local_side = 5;
inline constexpr std::size_t local_tiles = local_side * local_side;
using Neighbourhood = std::array<std::uint8_t, local_tiles>;
// The middle of a Neighbourhood, and the places of its nine tiles, row by row.
inline constexpr Tile local_centre = 12;
inline constexpr std::array<Tile, 9> local_inner = {6, 7, 8, 11, 12, 13, 16, 17, 18};

// The ways a cheapest route can go on from the middle of `around`, having stepped onto it going
// `arriving`: every neighbour whose cheapest way from the tile behind, inside the neighbourhood, comes
// through the middle; among ways costing the same, one ending on a straight step is kept over one ending
// on a diagonal, and the middle over another tile. None when that arrival can't be made.
[[nodiscard]] auto successors_after(const Neighbourhood& around, Way arriving) noexcept -> Directions;

// A grid of costs and what every search reads of it. Nothing changes once it's made.
class Grid {
public:
    // `costs` holds `width * height` of them, row by row, each side at least 1: checked by the caller.
    // Throws std::bad_alloc: only made inside `boundary`.
    Grid(std::int32_t width, std::int32_t height, std::span<const std::uint8_t> costs);

    // How many tiles the padded rows hold: what a Search is sized for.
    [[nodiscard]] auto tiles() const noexcept -> std::size_t { return costs_.size(); }

    // True for `index`, a tile's place row by row in the costs the grid was made from, when it's one.
    [[nodiscard]] auto holds(std::int32_t index) const noexcept -> bool;
    // The tile at `index`, which the grid holds.
    [[nodiscard]] auto tile_at(std::int32_t index) const noexcept -> Tile;
    // The place row by row of `tile`, one of the grid's own.
    [[nodiscard]] auto index_of(Tile tile) const noexcept -> std::int32_t;

    // The costs, to read steps from. O2: a view into the grid, lent to the function that asked and kept no
    // longer; the grid's costs never change or move once it's made and held.
    [[nodiscard]] auto field() const noexcept -> Field { return Field{.costs = costs_, .stride = stride_}; }
    // True when the tile and its eight neighbours all cost the same, and can be crossed: a jump runs
    // through such tiles.
    [[nodiscard]] auto uniform(Tile tile) const noexcept -> bool;
    // Where a jump from `tile` going `way`, a straight one, ends: the first tile that isn't uniform.
    [[nodiscard]] auto jump(Tile tile, Way way) const noexcept -> Tile;
    // The ways a route goes on from `tile`, having stepped onto it going `arriving`.
    [[nodiscard]] auto successors(Tile tile, Way arriving) const noexcept -> Directions;
    // The least a route from `from` to `goal` can cost: as if every tile between cost the grid's least.
    [[nodiscard]] auto least_left(Tile from, Tile goal) const noexcept -> Cost;

private:
    [[nodiscard]] auto is_own(Tile tile) const noexcept -> bool;
    [[nodiscard]] auto neighbourhood(Tile tile) const noexcept -> Neighbourhood;
    auto mark_uniform() noexcept -> void;
    auto fill_jumps(Way way) noexcept -> void;
    auto fill_successors() -> void;

    std::int64_t width_;
    std::int64_t height_;
    std::int64_t stride_;
    Cost least_cost_ = 0;
    std::vector<std::uint8_t> costs_;
    std::vector<std::uint8_t> uniform_;   // 1 or 0 a tile: a vector<bool> would pack bits, slower to read
    std::vector<std::array<Tile, straight_count>> jumps_;
    std::vector<std::array<Directions, way_count>> successors_;
};

// What a search writes: sized for a grid's tiles once, so searching allocates nothing (A1). A search
// leaves nothing the next one reads: every tile's state is marked with the search it's of, and set again
// before it's read in another.
class Search {
public:
    // Throws std::bad_alloc: only made inside `boundary`.
    explicit Search(std::size_t tiles);

    // Searches `grid` for the cheapest route from `from` to `goal`: true when there's one. `grid` is the
    // one this was sized for, in this and the calls below.
    [[nodiscard]] auto find(const Grid& grid, Tile from, Tile goal) noexcept -> bool;
    // What the route just found costs.
    [[nodiscard]] auto cost(Tile goal) const noexcept -> Cost;
    // How many tiles the last search took off its open list: what its pruning is measured by, in the tests.
    [[nodiscard]] auto expanded() const noexcept -> std::int64_t { return expanded_; }
    // How many times the last search reached a tile, by a jump or a step, whether or not it kept the way:
    // what a rule that prunes the ways tried, and not the tiles expanded, is measured by, in the tests.
    [[nodiscard]] auto generated() const noexcept -> std::int64_t { return generated_; }
    // The first tile to walk straight to on the route just found; `goal` when `from` is `goal`.
    [[nodiscard]] auto first_leg(Tile from, Tile goal) const noexcept -> Tile;
    // The route just found, by its jump points and where it turns between two, both ends among them, as
    // places row by row in `into`, as many as it holds: returns how many there are.
    [[nodiscard]] auto route(const Grid& grid, Tile from, Tile goal, std::span<std::int32_t> into) const noexcept
        -> std::int32_t;

private:
    // A tile's state in the search that last touched it.
    struct Node {
        Cost reached = 0;               // the cheapest way found to it
        Cost estimate = 0;              // `reached` and the least the rest can cost: the open list's order
        Cost prospective = 0;           // the cheapest any tile reached so far says it could get here for
        std::uint64_t search = 0;       // the search the fields above `prospective`, and those below, are of
        std::uint64_t prospected = 0;   // the search `prospective` and `straight_last` are of
        Tile parent = no_tile;          // the tile it was reached from; none for where the search began
        Tile turn = no_tile;   // where the way from `parent` turns from a diagonal to a straight line, else `parent`
        std::uint32_t queued_at = 0;      // its place in the open list, when `queued`
        Directions successors = no_way;   // the ways the route goes on from it
        bool straight_last = false;       // some way of cost `prospective` ends on a straight step
        bool queued = false;
    };

    // I1: the tiles a search handles are its grid's, whose count sized `nodes_`; any other reads tile 0,
    // part of the edge nothing crosses, so a slip is a wrong route and never a wild read. O2: private,
    // and no caller keeps the reference past its own call.
    [[nodiscard]] auto at(Tile tile) noexcept -> Node& { return nodes_[tile < nodes_.size() ? tile : 0]; }
    [[nodiscard]] auto at(Tile tile) const noexcept -> const Node& { return nodes_[tile < nodes_.size() ? tile : 0]; }

    auto begin(const Grid& grid, Tile from) noexcept -> void;
    auto expand(const Grid& grid, Tile tile) noexcept -> void;
    auto jump_straight(const Grid& grid, Way way, Tile from, Tile turn, Cost reached, Cost so_far) noexcept -> void;
    auto jump_diagonal(const Grid& grid, Way way, Tile from, Cost reached, Directions kept) noexcept -> void;
    auto reach(const Grid& grid, Tile tile, Way arriving, Tile from, Tile turn, Cost reached) noexcept -> void;
    auto prospect(Tile tile, Cost reached, bool straight) noexcept -> void;
    auto prospect_successors(const Grid& grid, Tile tile, Directions successors, Cost reached) noexcept -> void;
    [[nodiscard]] auto is_prospect(Tile tile, Cost reached) const noexcept -> bool;

    [[nodiscard]] auto before(Tile left, Tile right) const noexcept -> bool;
    [[nodiscard]] auto queued(std::size_t place) const noexcept -> Tile;
    auto put(std::size_t place, Tile tile) noexcept -> void;
    auto rise(std::size_t place) noexcept -> void;
    auto sink(std::size_t place) noexcept -> void;
    auto push(Tile tile) noexcept -> void;
    [[nodiscard]] auto pop() noexcept -> Tile;

    std::vector<Node> nodes_;
    std::vector<Tile> open_;   // a binary heap of the tiles to expand, sized once
    std::size_t open_count_ = 0;
    std::uint64_t current_ = 0;   // this search's number: 64 bits never come round
    std::int64_t expanded_ = 0;
    std::int64_t generated_ = 0;
    Tile goal_ = no_tile;
};

}   // namespace loum::path

#endif   // LOUM_KERNELS_JPSW_HPP
