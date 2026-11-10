// jpsw.cpp: JPSW, jump point search for weighted grids (decision 420): M. Carlson, S. Moghadam, D. Harabor,
// P. J. Stuckey and M. Ebrahimi, "Optimal Pathfinding on Weighted Grid Maps", AAAI 2023. A port of Warthog's
// src/jpsw (jpsw_expansion_policy and nbcache, by Mark Carlson) and of what it runs on there: the weighted
// grid's steps (vl_gridmap_expansion_policy), the A* loop (flexible_astar), its order of expansion
// (search_node) and the octile estimate (octile_heuristic). Warthog is MIT, and its notice follows.
//
// Taken as it is: the cost model, a straight step the average of its two tiles and a diagonal the square
// root of 2 times the average of its four, no corner cut; the successors of a tile, from the cheapest ways
// across its neighbourhood, a straight last step kept over a diagonal one; jumps through tiles whose
// neighbourhood is all one cost, straight ones kept in a table and diagonal ones walked, with a straight
// jump tried from each tile of a diagonal; the prospective cost that prunes a successor another tile
// reaches for less, or for as much on a straight step; the order tiles are expanded in, and the order
// their ways are tried in.
//
// Changed:
// - costs are whole numbers (CppRules D1), in loum_path.h's scale, where Warthog's are doubles. Its
//   pruning compares costs for equality, which only whole numbers hold through sums made in two orders:
//   a tie read as a difference drops a successor, and a route comes back costlier than the cheapest.
// - every tile's state says which search it is of, and is set before it's read in another, where Warthog
//   leaves its search number and prospective cost as the memory was.
// - a grid is costs, not terrain labels with a table of costs beside: a tile nothing crosses costs 0.
//   A jump runs through tiles costing the same, whatever their terrain.
// - the grid never changes, so the jump table and each tile's successors are filled once, when it's made,
//   with no version to check; a jump's cost comes from its length, its tiles all costing the same, and
//   the table holds only where it ends. Successors are worked out in their own orientation rather than
//   turned to north and back.
// - a tile reached by a diagonal run then a straight one remembers where it turned: Warthog's route gives
//   only the two ends, which isn't a straight walk.
// - the open list breaks every tie, by the tile's place last, so the same grid and ends give the same
//   route whatever was searched before.
//
// Copyright (c) 2012 Daniel Harabor
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

#include "kernels/jpsw.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <limits>
#include <map>
#include <span>

#include "loum_path.h"

namespace loum::path {

namespace {

constexpr Cost straight_scale = LOUM_PATH_STRAIGHT;
constexpr Cost diagonal_scale = LOUM_PATH_DIAGONAL;
// How many tiles' costs a step adds: the least a step costs is the grid's least cost that many times.
constexpr Cost straight_tiles = 2;
constexpr Cost diagonal_tiles = 4;
constexpr Cost unreached = std::numeric_limits<Cost>::max();

constexpr std::array every_way = {Way::north,      Way::south,      Way::east,       Way::west,
                                  Way::north_east, Way::north_west, Way::south_east, Way::south_west};
// The order a tile's ways are tried in, Warthog's: the straight ones first, since a diagonal's own
// straight jumps follow what they kept.
constexpr std::array straight_ways = {Way::north, Way::west, Way::east, Way::south};
constexpr std::array diagonal_ways = {Way::north_west, Way::north_east, Way::south_west, Way::south_east};

[[nodiscard]] constexpr auto opposite(Way way) noexcept -> Way {
    switch (way) {
        case Way::north:
            return Way::south;
        case Way::south:
            return Way::north;
        case Way::east:
            return Way::west;
        case Way::west:
            return Way::east;
        case Way::north_east:
            return Way::south_west;
        case Way::north_west:
            return Way::south_east;
        case Way::south_east:
            return Way::north_west;
        case Way::south_west:
            return Way::north_east;
    }
    return way;
}

// A diagonal's part up or down a column; a straight way is its own.
[[nodiscard]] constexpr auto upright(Way way) noexcept -> Way {
    switch (way) {
        case Way::north_east:
        case Way::north_west:
            return Way::north;
        case Way::south_east:
        case Way::south_west:
            return Way::south;
        default:
            return way;
    }
}

// A diagonal's part along a row; a straight way is its own.
[[nodiscard]] constexpr auto level(Way way) noexcept -> Way {
    switch (way) {
        case Way::north_east:
        case Way::south_east:
            return Way::east;
        case Way::north_west:
        case Way::south_west:
            return Way::west;
        default:
            return way;
    }
}

// How far apart, in tiles' places, a tile and its neighbour going `way` are, in rows `stride` long.
[[nodiscard]] constexpr auto offset(std::int64_t stride, Way way) noexcept -> std::int64_t {
    switch (way) {
        case Way::north:
            return -stride;
        case Way::south:
            return stride;
        case Way::east:
            return 1;
        case Way::west:
            return -1;
        case Way::north_east:
            return 1 - stride;
        case Way::north_west:
            return -1 - stride;
        case Way::south_east:
            return stride + 1;
        case Way::south_west:
            return stride - 1;
    }
    return 0;
}

[[nodiscard]] constexpr auto without(Directions ways, Way way) noexcept -> Directions {
    return static_cast<Directions>(ways & ~bit(way));
}

// How many steps going `way`, a straight one, lead from `from` to `target`: 0 or less when none does.
[[nodiscard]] auto steps_along(const Field& field, Tile from, Tile target, Way way) noexcept -> std::int64_t {
    const std::int64_t step = offset(field.stride, way);
    const std::int64_t gap = std::int64_t{target} - std::int64_t{from};
    return step != 0 && gap % step == 0 ? gap / step : 0;
}

// The cheapest way from the tile behind to each tile of the neighbourhood, staying inside it: every step
// that makes one cheaper, until none does. A cheapest way crosses each of the nine tiles once at most, so
// that many rounds settle it.
auto settle(const Field& field, std::array<Cost, local_tiles>& reached) noexcept -> void {
    for (std::size_t round = 0; round < local_inner.size(); ++round) {
        bool changed = false;
        for (const Tile tile : local_inner) {
            if (tile >= reached.size() || reached[tile] == unreached) { continue; }
            for (const Way way : every_way) {
                const Cost cost = step_cost(field, tile, way);
                const Tile next = neighbour(field, tile, way);
                if (cost != 0 && next < reached.size() && reached[tile] + cost < reached[next]) {
                    reached[next] = reached[tile] + cost;
                    changed = true;
                }
            }
        }
        if (!changed) { return; }
    }
}

// True when a cheapest way to `tile` ends on a straight step.
[[nodiscard]] auto ends_straight(const Field& field, const std::array<Cost, local_tiles>& reached, Tile tile) noexcept
    -> bool {
    return std::ranges::any_of(straight_ways, [&](Way way) noexcept -> bool {
        const Tile from = neighbour(field, tile, opposite(way));
        const Cost cost = step_cost(field, from, way);
        return cost != 0 && from < reached.size() && tile < reached.size() && reached[from] != unreached &&
               reached[from] + cost == reached[tile];
    });
}

// The ways on from a neighbourhood's middle, for each way of stepping onto it: a tile's row of the table.
using WaysOn = std::array<Directions, way_count>;
[[nodiscard]] auto ways_on(const Neighbourhood& around) noexcept -> WaysOn {
    WaysOn ways{};
    for (const Way way : every_way) {
        const auto slot = static_cast<std::size_t>(way);
        if (slot < ways.size()) { ways[slot] = successors_after(around, way); }
    }
    return ways;
}

// A neighbourhood's nine costs alone, without the ring nothing crosses: what tells two apart.
using NineCosts = std::array<std::uint8_t, local_inner.size()>;
[[nodiscard]] auto nine_of(const Neighbourhood& around) noexcept -> NineCosts {
    NineCosts nine{};
    for (std::size_t i = 0; i < nine.size(); ++i) {
        if (local_inner[i] < around.size()) { nine[i] = around[local_inner[i]]; }
    }
    return nine;
}

}   // namespace

auto cost_at(const Field& field, Tile tile) noexcept -> Cost {
    return tile < field.costs.size() ? Cost{field.costs[tile]} : 0;
}

auto neighbour(const Field& field, Tile tile, Way way) noexcept -> Tile {
    // I2: `tile` is a place in the field's rows (the header's condition), so a step before the first wraps past
    // every field's size, and one past the last is simply out of it: either way a place that costs 0.
    return static_cast<Tile>(std::int64_t{tile} + offset(field.stride, way));
}

auto step_cost(const Field& field, Tile tile, Way way) noexcept -> Cost {
    const Cost here = cost_at(field, tile);
    const Cost there = cost_at(field, neighbour(field, tile, way));
    if (here == 0 || there == 0) { return 0; }
    if (is_straight(way)) { return (here + there) * straight_scale; }
    const Cost above = cost_at(field, neighbour(field, tile, upright(way)));
    const Cost beside = cost_at(field, neighbour(field, tile, level(way)));
    if (above == 0 || beside == 0) { return 0; }
    return (here + there + above + beside) * diagonal_scale;
}

auto successors_after(const Neighbourhood& around, Way arriving) noexcept -> Directions {
    const Field field{.costs = around, .stride = static_cast<std::int64_t>(local_side)};
    const Tile behind = neighbour(field, local_centre, opposite(arriving));
    if (step_cost(field, behind, arriving) == 0 || behind >= local_tiles) { return no_way; }
    std::array<Cost, local_tiles> reached{};
    reached.fill(unreached);
    reached[behind] = 0;
    settle(field, reached);
    Directions ways = no_way;
    for (const Way way : every_way) {
        const Cost cost = step_cost(field, local_centre, way);
        const Tile next = neighbour(field, local_centre, way);
        if (cost == 0 || next >= reached.size() || reached[local_centre] + cost != reached[next]) { continue; }
        // Among cheapest ways, one ending on a straight step is the one kept: a diagonal from the middle
        // goes on only where no straight step does as well.
        if (is_straight(way) || !ends_straight(field, reached, next)) { ways |= bit(way); }
    }
    return ways;
}

Grid::Grid(std::int32_t width, std::int32_t height, std::span<const std::uint8_t> costs)
    : width_{width},
      height_{height},
      stride_{std::int64_t{width} + 2},
      costs_(static_cast<std::size_t>(stride_ * (std::int64_t{height} + 2))),
      uniform_(costs_.size()),
      jumps_(costs_.size()),
      successors_(costs_.size()) {
    for (std::int64_t row = 0; row < height_; ++row) {
        for (std::int64_t column = 0; column < width_; ++column) {
            const auto from = static_cast<std::size_t>((row * width_) + column);
            const auto into = static_cast<std::size_t>(((row + 1) * stride_) + column + 1);
            if (from >= costs.size() || into >= costs_.size() || costs[from] == 0) { continue; }
            costs_[into] = costs[from];
            least_cost_ = least_cost_ == 0 ? Cost{costs[from]} : std::min(least_cost_, Cost{costs[from]});
        }
    }
    mark_uniform();
    for (const Way way : straight_ways) { fill_jumps(way); }
    fill_successors();
}

auto Grid::holds(std::int32_t index) const noexcept -> bool {
    return index >= 0 && index < width_ * height_;
}

auto Grid::tile_at(std::int32_t index) const noexcept -> Tile {
    const std::int64_t row = std::int64_t{index} / width_;
    const std::int64_t column = std::int64_t{index} % width_;
    return static_cast<Tile>(((row + 1) * stride_) + column + 1);   // I2: a place in the padded rows
}

auto Grid::index_of(Tile tile) const noexcept -> std::int32_t {
    const std::int64_t row = (std::int64_t{tile} / stride_) - 1;
    const std::int64_t column = (std::int64_t{tile} % stride_) - 1;
    return static_cast<std::int32_t>((row * width_) + column);   // I2: a place among the grid's own tiles
}

auto Grid::is_own(Tile tile) const noexcept -> bool {
    const std::int64_t column = std::int64_t{tile} % stride_;
    const std::int64_t row = std::int64_t{tile} / stride_;
    return column >= 1 && column <= width_ && row >= 1 && row <= height_;
}

auto Grid::uniform(Tile tile) const noexcept -> bool {
    return tile < uniform_.size() && uniform_[tile] != 0;
}

auto Grid::jump(Tile tile, Way way) const noexcept -> Tile {
    const auto slot = static_cast<std::size_t>(way);
    return tile < jumps_.size() && slot < straight_count ? jumps_[tile][slot] : no_tile;
}

auto Grid::successors(Tile tile, Way arriving) const noexcept -> Directions {
    const auto slot = static_cast<std::size_t>(arriving);
    return tile < successors_.size() && slot < way_count ? successors_[tile][slot] : no_way;
}

auto Grid::least_left(Tile from, Tile goal) const noexcept -> Cost {
    const std::int64_t columns = std::abs((std::int64_t{from} % stride_) - (std::int64_t{goal} % stride_));
    const std::int64_t rows = std::abs((std::int64_t{from} / stride_) - (std::int64_t{goal} / stride_));
    const std::int64_t diagonal = std::min(columns, rows);
    const std::int64_t straight = std::max(columns, rows) - diagonal;
    return least_cost_ * ((diagonal * diagonal_tiles * diagonal_scale) + (straight * straight_tiles * straight_scale));
}

auto Grid::neighbourhood(Tile tile) const noexcept -> Neighbourhood {
    const Field costs = field();
    const Field local{.costs = {}, .stride = static_cast<std::int64_t>(local_side)};
    Neighbourhood around{};
    around[local_centre] = static_cast<std::uint8_t>(cost_at(costs, tile));   // I2: read from a byte
    for (const Way way : every_way) {
        const Tile into = neighbour(local, local_centre, way);
        if (into < around.size()) {
            around[into] = static_cast<std::uint8_t>(cost_at(costs, neighbour(costs, tile, way)));
        }
    }
    return around;
}

auto Grid::mark_uniform() noexcept -> void {
    const Field costs = field();
    for (std::size_t place = 0; place < uniform_.size(); ++place) {
        const auto tile = static_cast<Tile>(place);
        const Cost cost = cost_at(costs, tile);
        const bool same = std::ranges::all_of(
            every_way, [&](Way way) noexcept -> bool { return cost_at(costs, neighbour(costs, tile, way)) == cost; });
        uniform_[place] = is_own(tile) && cost != 0 && same ? 1 : 0;
    }
}

auto Grid::fill_jumps(Way way) noexcept -> void {
    const Field costs = field();
    const auto slot = static_cast<std::size_t>(way);
    // A jump through a uniform tile ends where that tile's own does: the tile ahead is filled first.
    const bool from_the_end = way == Way::south || way == Way::east;
    for (std::size_t count = 0; count < jumps_.size(); ++count) {
        const std::size_t place = from_the_end ? jumps_.size() - 1 - count : count;
        const auto tile = static_cast<Tile>(place);
        const Tile next = neighbour(costs, tile, way);
        if (!is_own(tile) || next >= jumps_.size() || slot >= straight_count) { continue; }
        jumps_[place][slot] = uniform(next) ? jumps_[next][slot] : next;
    }
}

auto Grid::fill_successors() -> void {
    // Through a uniform tile the ways on are plain jump point search's, whatever the cost: worked out once.
    Neighbourhood plain{};
    for (const Tile tile : local_inner) {
        if (tile < plain.size()) { plain[tile] = 1; }
    }
    const WaysOn through = ways_on(plain);
    // The same nine costs give the same ways on: each neighbourhood is worked out once, kept by those nine
    // while the grid is made. D2: looked up, never iterated.
    std::map<NineCosts, WaysOn> seen;
    const Field costs = field();
    for (std::size_t place = 0; place < successors_.size(); ++place) {
        const auto tile = static_cast<Tile>(place);
        if (!is_own(tile) || cost_at(costs, tile) == 0) { continue; }
        if (uniform(tile)) {
            successors_[place] = through;
            continue;
        }
        const Neighbourhood around = neighbourhood(tile);
        const NineCosts nine = nine_of(around);
        auto found = seen.find(nine);
        if (found == seen.end()) { found = seen.emplace(nine, ways_on(around)).first; }
        successors_[place] = found->second;
    }
}

Search::Search(std::size_t tiles) : nodes_(tiles), open_(tiles) {}

auto Search::find(const Grid& grid, Tile from, Tile goal) noexcept -> bool {
    current_ += 1;
    open_count_ = 0;
    expanded_ = 0;
    generated_ = 0;
    goal_ = goal;
    const Field field = grid.field();
    if (cost_at(field, from) == 0 || cost_at(field, goal) == 0) { return false; }
    begin(grid, from);
    while (open_count_ != 0) {
        const Tile tile = pop();
        if (tile == goal) { return true; }
        expand(grid, tile);
    }
    return false;
}

auto Search::cost(Tile goal) const noexcept -> Cost {
    return at(goal).reached;
}

auto Search::first_leg(Tile from, Tile goal) const noexcept -> Tile {
    Tile tile = goal;
    // Back from the goal to the step that left `from`; bounded, so a broken chain can't loop for good.
    for (std::size_t steps = 0; steps < nodes_.size() && tile != from; ++steps) {
        const Node& node = at(tile);
        if (node.parent == from) { return node.turn == from ? tile : node.turn; }
        tile = node.parent;
    }
    return goal;
}

auto Search::route(const Grid& grid, Tile from, Tile goal, std::span<std::int32_t> into) const noexcept
    -> std::int32_t {
    // Read from its end, so counted first: each tile on the way back, and where the way to it turned.
    std::int64_t count = 1;
    Tile tile = goal;
    for (std::size_t steps = 0; steps < nodes_.size() && tile != from; ++steps) {
        const Node& node = at(tile);
        count += node.turn == node.parent ? 1 : 2;
        tile = node.parent;
    }
    std::int64_t place = count - 1;
    const auto write = [&](Tile at_place) noexcept -> void {
        if (place >= 0 && static_cast<std::size_t>(place) < into.size()) {
            into[static_cast<std::size_t>(place)] = grid.index_of(at_place);
        }
        place -= 1;
    };
    write(goal);
    tile = goal;
    for (std::size_t steps = 0; steps < nodes_.size() && tile != from; ++steps) {
        const Node& node = at(tile);
        if (node.turn != node.parent) { write(node.turn); }
        write(node.parent);
        tile = node.parent;
    }
    return static_cast<std::int32_t>(std::min<std::int64_t>(count, std::numeric_limits<std::int32_t>::max()));
}

// Where a search begins: every way a step can be made is a way on, and each neighbour is told what
// that step would cost it (Warthog's generate_start_node).
auto Search::begin(const Grid& grid, Tile from) noexcept -> void {
    const Field field = grid.field();
    Directions ways = no_way;
    for (const Way way : every_way) {
        if (step_cost(field, from, way) != 0) { ways |= bit(way); }
    }
    at(from) = Node{.reached = 0,
                    .estimate = grid.least_left(from, goal_),
                    .prospective = 0,
                    .search = current_,
                    .prospected = current_,
                    .parent = no_tile,
                    .turn = no_tile,
                    .queued_at = 0,
                    .successors = ways,
                    .straight_last = true,
                    .queued = false};
    prospect_successors(grid, from, ways, 0);
    push(from);
}

// Warthog's expand: each way on is taken only if this tile is still the cheapest way to its neighbour,
// and a diagonal only if no straight step gets there for as much.
auto Search::expand(const Grid& grid, Tile tile) noexcept -> void {
    const Field field = grid.field();
    const Cost reached = at(tile).reached;
    Directions kept = at(tile).successors;
    for (const Way way : straight_ways) {
        if ((kept & bit(way)) == no_way) { continue; }
        if (is_prospect(neighbour(field, tile, way), reached + step_cost(field, tile, way))) {
            jump_straight(grid, way, tile, tile, reached, 0);
        } else {
            kept = without(kept, way);
        }
    }
    for (const Way way : diagonal_ways) {
        if ((kept & bit(way)) == no_way) { continue; }
        const Tile next = neighbour(field, tile, way);
        if (is_prospect(next, reached + step_cost(field, tile, way)) && !at(next).straight_last) {
            jump_diagonal(grid, way, tile, reached, kept);
        }
    }
}

// A straight jump from `turn`, which is `from` or a tile of its diagonal run, `so_far` being what getting
// there from `from` cost: to where the table says it ends, or the goal if that's on the way. Its tiles
// all cost what its end does, but `turn` when the jump is one step, so its length gives its cost.
auto Search::jump_straight(const Grid& grid, Way way, Tile from, Tile turn, Cost reached, Cost so_far) noexcept
    -> void {
    const Field field = grid.field();
    Tile end = grid.jump(turn, way);
    std::int64_t steps = steps_along(field, turn, end, way);
    const std::int64_t to_goal = steps_along(field, turn, goal_, way);
    if (to_goal > 0 && to_goal < steps) {
        end = goal_;
        steps = to_goal;
    }
    const Cost last = cost_at(field, end);
    const Cost cost = so_far + ((cost_at(field, turn) + last) * straight_scale) +
                      ((steps - 1) * straight_tiles * straight_scale * last);
    if (end == goal_ || grid.successors(end, way) != no_way) { reach(grid, end, way, from, turn, reached + cost); }
}

// A diagonal jump: through uniform tiles, a straight jump tried from each along the two straight ways
// the tile kept, to the first tile that isn't uniform, or the goal.
auto Search::jump_diagonal(const Grid& grid, Way way, Tile from, Cost reached, Directions kept) noexcept -> void {
    const Field field = grid.field();
    Cost cost = step_cost(field, from, way);
    Tile tile = neighbour(field, from, way);
    while (grid.uniform(tile) && tile != goal_) {
        if ((kept & bit(upright(way))) != no_way) { jump_straight(grid, upright(way), from, tile, reached, cost); }
        if ((kept & bit(level(way))) != no_way) { jump_straight(grid, level(way), from, tile, reached, cost); }
        cost += step_cost(field, tile, way);
        tile = neighbour(field, tile, way);
    }
    reach(grid, tile, way, from, from, reached + cost);
}

// `tile` is reached going `arriving`, for `reached`, from `from` by way of `turn`: Warthog's reach, then
// what its A* loop does with a neighbour. A cheaper way in sets the ways on and tells each what it
// would cost; a way in for as much as the cheapest known keeps only the ways on both have.
auto Search::reach(const Grid& grid, Tile tile, Way arriving, Tile from, Tile turn, Cost reached) noexcept -> void {
    generated_ += 1;
    Node& node = at(tile);
    const bool known = node.search == current_;
    if (known && reached >= node.reached) {
        if (reached == node.prospective) {
            node.successors &= grid.successors(tile, arriving);
            node.straight_last = node.straight_last || is_straight(arriving);
        }
        return;
    }
    node.successors = grid.successors(tile, arriving);
    prospect(tile, reached, is_straight(arriving));
    prospect_successors(grid, tile, node.successors, reached);
    node.reached = reached;
    node.estimate = reached + grid.least_left(tile, goal_);
    node.parent = from;
    node.turn = turn;
    if (!known) {
        node.search = current_;
        node.queued = false;
    }
    if (node.queued) {
        rise(node.queued_at);
    } else {
        push(tile);
    }
}

// `tile` could be reached for `reached`, on a straight step or not: kept when it's the cheapest so far.
auto Search::prospect(Tile tile, Cost reached, bool straight) noexcept -> void {
    Node& node = at(tile);
    if (node.prospected != current_ || reached < node.prospective) {
        node.prospected = current_;
        node.prospective = reached;
        node.straight_last = straight;
    } else if (reached == node.prospective) {
        node.straight_last = node.straight_last || straight;
    }
}

auto Search::prospect_successors(const Grid& grid, Tile tile, Directions successors, Cost reached) noexcept -> void {
    const Field field = grid.field();
    for (const Way way : every_way) {
        if ((successors & bit(way)) != no_way) {
            prospect(neighbour(field, tile, way), reached + step_cost(field, tile, way), is_straight(way));
        }
    }
}

auto Search::is_prospect(Tile tile, Cost reached) const noexcept -> bool {
    const Node& node = at(tile);
    return node.prospected == current_ && node.prospective == reached;
}

// The open list's order, Warthog's: the least estimate first, then the tile furthest along; and then
// the tile's place, so every tie is broken and the order is the same on every build.
auto Search::before(Tile left, Tile right) const noexcept -> bool {
    const Node& first = at(left);
    const Node& second = at(right);
    if (first.estimate != second.estimate) { return first.estimate < second.estimate; }
    if (first.reached != second.reached) { return first.reached > second.reached; }
    return left < right;
}

auto Search::queued(std::size_t place) const noexcept -> Tile {
    return place < open_.size() ? open_[place] : 0;
}

auto Search::put(std::size_t place, Tile tile) noexcept -> void {
    if (place >= open_.size()) { return; }
    open_[place] = tile;
    at(tile).queued_at = static_cast<std::uint32_t>(place);   // I2: a place among tiles, which fit 32 bits
}

auto Search::rise(std::size_t place) noexcept -> void {
    const Tile tile = queued(place);
    while (place > 0) {
        const std::size_t above = (place - 1) / 2;
        if (!before(tile, queued(above))) { break; }
        put(place, queued(above));
        place = above;
    }
    put(place, tile);
}

auto Search::sink(std::size_t place) noexcept -> void {
    const Tile tile = queued(place);
    while (true) {
        std::size_t least = (place * 2) + 1;
        if (least >= open_count_) { break; }
        if (least + 1 < open_count_ && before(queued(least + 1), queued(least))) { least += 1; }
        if (!before(queued(least), tile)) { break; }
        put(place, queued(least));
        place = least;
    }
    put(place, tile);
}

// Each tile is in the open list once at most, so it never holds more than the tiles it was sized for.
auto Search::push(Tile tile) noexcept -> void {
    at(tile).queued = true;
    put(open_count_, tile);
    open_count_ += 1;
    rise(open_count_ - 1);
}

auto Search::pop() noexcept -> Tile {
    expanded_ += 1;
    const Tile first = queued(0);
    open_count_ -= 1;
    if (open_count_ != 0) {
        put(0, queued(open_count_));
        sink(0);
    }
    at(first).queued = false;
    return first;
}

}   // namespace loum::path
