// What C# can't see of the path search (kernels/jpsw): the ways a route goes on from a tile, worked out from its
// neighbourhood, and where a straight jump ends. C# sees routes and their costs only (PathGridTests), against the
// reference; here are the rules that make them, each on a neighbourhood small enough to check by hand.

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <random>
#include <vector>

#include "check.hpp"
#include "kernels/jpsw.hpp"

namespace {

using loum::path::bit;
using loum::path::Cost;
using loum::path::Directions;
using loum::path::Grid;
using loum::path::Neighbourhood;
using loum::path::no_tile;
using loum::path::no_way;
using loum::path::Search;
using loum::path::successors_after;
using loum::path::Tile;
using loum::path::Way;
using loum::tests::check;

// A neighbourhood from its nine costs, row by row: north-west, north, north-east, west, the middle, and on.
constexpr std::size_t nine = 9;
[[nodiscard]] auto around(const std::array<std::uint8_t, nine>& costs) -> Neighbourhood {
    Neighbourhood made{};
    for (std::size_t i = 0; i < costs.size() && i < loum::path::local_inner.size(); ++i) {
        const Tile into = loum::path::local_inner[i];
        if (into < made.size()) { made[into] = costs[i]; }
    }
    return made;
}

[[nodiscard]] auto ways(std::initializer_list<Way> list) -> Directions {
    Directions set = no_way;
    for (const Way way : list) { set |= bit(way); }
    return set;
}

// Open ground: plain jump point search's natural neighbours. Straight on from a straight step; on, and each
// of its two parts, from a diagonal one.
auto on_open_ground_a_route_goes_on_as_plain_jump_point_search_says() -> void {
    const Neighbourhood open = around({1, 1, 1, 1, 1, 1, 1, 1, 1});
    check(successors_after(open, Way::north) == ways({Way::north}), "Going north, on north.");
    check(successors_after(open, Way::east) == ways({Way::east}), "Going east, on east.");
    check(successors_after(open, Way::south) == ways({Way::south}), "Going south, on south.");
    check(successors_after(open, Way::west) == ways({Way::west}), "Going west, on west.");
    check(successors_after(open, Way::north_west) == ways({Way::north_west, Way::north, Way::west}),
          "Going north-west: on, north and west.");
    check(successors_after(open, Way::north_east) == ways({Way::north_east, Way::north, Way::east}),
          "Going north-east: on, north and east.");
    check(successors_after(open, Way::south_west) == ways({Way::south_west, Way::south, Way::west}),
          "Going south-west: on, south and west.");
    check(successors_after(open, Way::south_east) == ways({Way::south_east, Way::south, Way::east}),
          "Going south-east: on, south and east.");
    // Whatever the cost, when it's the same all round: a jump runs through such tiles.
    constexpr std::uint8_t dear = 255;
    const Neighbourhood all_dear = around({dear, dear, dear, dear, dear, dear, dear, dear, dear});
    check(successors_after(all_dear, Way::north_east) == successors_after(open, Way::north_east),
          "The same ways on at any one cost.");
}

// Where two cheapest ways reach a tile, one ending on a straight step is the one kept. Going north on open
// ground, the north-west costs 4,828 from the west, straight, and as much from the middle, diagonally: it's left
// to the west, so the middle goes on north alone.
auto a_straight_last_step_is_kept_over_a_diagonal_one() -> void {
    const Neighbourhood open = around({1, 1, 1, 1, 1, 1, 1, 1, 1});
    check((successors_after(open, Way::north) & bit(Way::north_west)) == no_way,
          "The diagonal is left to the tile that ends straight.");
}

// No corner is cut: with the tile behind and to the west shut, the west is reached only through the middle,
// and the north-west too.
auto a_tile_shut_beside_the_way_in_forces_the_ways_round_it() -> void {
    const Neighbourhood shut = around({1, 1, 1, 1, 1, 1, 0, 1, 1});
    check(successors_after(shut, Way::north) == ways({Way::north, Way::west, Way::north_west}),
          "Going north past a shut south-west: on, west and north-west.");
}

// An arrival that can't be made has no way on: from a shut tile, onto one, or diagonally past one.
auto an_arrival_that_cant_be_made_goes_nowhere() -> void {
    const Neighbourhood shut_behind = around({1, 1, 1, 1, 1, 1, 1, 0, 1});
    check(successors_after(shut_behind, Way::north) == no_way, "From a shut tile: nowhere.");
    const Neighbourhood shut_beside = around({1, 1, 1, 1, 1, 0, 1, 1, 1});
    check(successors_after(shut_beside, Way::north_west) == no_way,
          "Diagonally past a shut tile: nowhere, no corner is cut.");
    const Neighbourhood shut_middle = around({1, 1, 1, 1, 0, 1, 1, 1, 1});
    check(successors_after(shut_middle, Way::north) == no_way, "Onto a shut tile: nowhere.");
}

// Costs decide. Going north with a tile costing 3 ahead: through the middle is 2,000 + 4,000, by the west's
// diagonal 2,828 + 4,242, so north is still the way on. Costing 9: 12,000 through the middle and 11,312 by the
// west, so the middle goes on nowhere: every neighbour is reached for less another way.
auto a_dear_tile_ahead_is_the_way_on_only_while_nothing_gets_there_for_less() -> void {
    constexpr std::uint8_t dearer = 3;
    constexpr std::uint8_t dearest = 9;
    check(successors_after(around({1, dearer, 1, 1, 1, 1, 1, 1, 1}), Way::north) == ways({Way::north}),
          "Costing 3: still on north.");
    check(successors_after(around({1, dearest, 1, 1, 1, 1, 1, 1, 1}), Way::north) == no_way,
          "Costing 9: round it, from the tiles beside.");
}

// A straight jump ends at the first tile whose neighbourhood isn't all one cost. On a grid 9 by 5 costing 1 but
// for (6, 0), which costs 3: the tiles by the edge see it, and (5, 1), (6, 1) and (7, 1) see the dear tile.
auto a_jump_ends_where_the_neighbourhood_changes() -> void {
    constexpr std::int32_t width = 9;
    constexpr std::int32_t height = 5;
    constexpr std::int32_t last_column = width - 1;
    constexpr std::int32_t last_row = height - 1;
    constexpr std::int32_t dear_column = 6;
    constexpr std::int32_t open_column = 3;   // its tile of row 1 sees only tiles costing 1
    constexpr std::uint8_t dear = 3;
    std::vector<std::uint8_t> costs(static_cast<std::size_t>(width) * height, 1);
    if (static_cast<std::size_t>(dear_column) < costs.size()) { costs[static_cast<std::size_t>(dear_column)] = dear; }
    const Grid grid{width, height, costs};
    const auto tile = [&](std::int32_t column, std::int32_t row) -> Tile {
        return grid.tile_at((row * width) + column);
    };

    check(grid.holds(0) && grid.holds((width * height) - 1), "The grid holds its own tiles.");
    check(!grid.holds(-1) && !grid.holds(width * height), "And no other.");
    check(grid.index_of(tile(open_column, last_row)) == (last_row * width) + open_column, "A tile's place comes back.");
    check(grid.uniform(tile(2, 2)), "Away from the edge and the dear tile: all one cost.");
    check(!grid.uniform(tile(0, 2)), "By the edge: not.");
    check(!grid.uniform(tile(dear_column - 1, 1)), "Beside the dear tile: not.");
    check(grid.jump(tile(1, 2), Way::east) == tile(last_column, 2), "Along row 2: to the tile by the edge.");
    check(grid.jump(tile(open_column, 1), Way::east) == tile(dear_column - 1, 1),
          "Along row 1: to the first tile that sees the dear one.");
    check(grid.jump(tile(2, 2), Way::north) == tile(2, 0), "Up column 2: to the top row.");
    check(grid.jump(tile(last_column - 1, last_row - 1), Way::west) == tile(0, last_row - 1),
          "Back along row 3: to the first column.");
    check(grid.jump(tile(open_column, 1), Way::south) == tile(open_column, last_row),
          "Down column 3: to the bottom row.");
    check(grid.jump(tile(0, 2), Way::east) == tile(last_column, 2), "From the edge itself: the same run.");
    check(grid.jump(tile(1, 2), Way::north_east) == no_tile, "The table holds straight jumps only.");
}

// A search leaves nothing the next one reads: the same search again, after others, finds the same route.
auto a_search_leaves_nothing_for_the_next() -> void {
    constexpr std::int32_t side = 6;
    std::vector<std::uint8_t> costs(static_cast<std::size_t>(side) * side, 1);
    constexpr std::array<std::int32_t, 4> wall = {8, 14, 20, 26};   // down column 2, rows 1 to 4
    for (const std::int32_t place : wall) {
        if (static_cast<std::size_t>(place) < costs.size()) { costs[static_cast<std::size_t>(place)] = 0; }
    }
    const Grid grid{side, side, costs};
    Search search{grid.tiles()};
    constexpr std::int32_t goal_place = 22;         // (4, 3), past the wall
    const Tile one_side = grid.tile_at(side + 1);   // (1, 1)
    const Tile other_side = grid.tile_at(goal_place);
    check(search.find(grid, one_side, other_side), "A route round the wall.");
    const Cost first = search.cost(other_side);
    const Tile leg = search.first_leg(one_side, other_side);
    check(search.find(grid, other_side, one_side) && search.cost(one_side) == first, "The same back.");
    check(!search.find(grid, one_side, grid.tile_at(wall.front())), "None into the wall.");
    check(!search.find(grid, grid.tile_at(wall.front()), other_side), "None out of it.");
    check(search.find(grid, one_side, other_side) && search.cost(other_side) == first &&
              search.first_leg(one_side, other_side) == leg,
          "And the first again, as it was.");
    check(search.find(grid, one_side, one_side) && search.cost(one_side) == 0 &&
              search.first_leg(one_side, one_side) == one_side,
          "A tile to itself: nothing to walk.");
    std::array<std::int32_t, 2> two{};
    check(search.find(grid, one_side, other_side) && search.route(grid, one_side, other_side, two) > 2,
          "A route longer than the room.");
    check(two.front() == grid.index_of(one_side), "Its first tiles are given, the start first.");
}

// The grid of the benchmark that chose JPSW (decision 420), drawn as it drew it: 64 by 64, rock on a tenth of
// the tiles from mt19937(12345), its 20,000 pairs of open tiles next from the same stream, and dirt, costing 2,
// from mt19937(777): 45 tiles in 100, then smoothed four times by the majority of each 3 by 3 when `patches`.
struct Benchmark {
    std::vector<std::uint8_t> costs;
    std::vector<std::array<std::int32_t, 2>> pairs;
};

constexpr std::int32_t benchmark_side = 64;

// A tile's place row by row on the benchmark's grid.
[[nodiscard]] constexpr auto benchmark_place(std::int32_t column, std::int32_t row) noexcept -> std::size_t {
    return (static_cast<std::size_t>(row) * static_cast<std::size_t>(benchmark_side)) +
           static_cast<std::size_t>(column);
}

[[nodiscard]] auto smoothed(const std::vector<std::uint8_t>& dirt) -> std::vector<std::uint8_t> {
    constexpr std::int32_t majority = 5;
    std::vector<std::uint8_t> next(dirt.size());
    for (std::int32_t row = 0; row < benchmark_side; ++row) {
        for (std::int32_t column = 0; column < benchmark_side; ++column) {
            std::int32_t count = 0;
            for (std::int32_t down = -1; down <= 1; ++down) {
                for (std::int32_t across = -1; across <= 1; ++across) {
                    const std::int32_t near_row = std::clamp(row + down, 0, benchmark_side - 1);
                    const std::int32_t near_column = std::clamp(column + across, 0, benchmark_side - 1);
                    const std::size_t near = benchmark_place(near_column, near_row);
                    if (near < dirt.size()) { count += dirt[near]; }
                }
            }
            const std::size_t place = benchmark_place(column, row);
            if (place < next.size()) { next[place] = count >= majority ? 1 : 0; }
        }
    }
    return next;
}

// The next draw below `bound`, as the benchmark took it: the remainder of the generator's 32 bits.
[[nodiscard]] auto draw(std::mt19937& from, std::uint32_t bound) -> std::uint32_t {
    return static_cast<std::uint32_t>(from() % bound);   // I2: below `bound`
}

[[nodiscard]] auto benchmark(bool patches) -> Benchmark {
    constexpr std::uint32_t rock_seed = 12345;
    constexpr std::uint32_t dirt_seed = 777;
    constexpr std::uint32_t hundred = 100;
    constexpr std::uint32_t side = 64;
    constexpr std::uint32_t rock_share = 10;
    constexpr std::uint32_t dirt_share = 45;
    constexpr std::size_t pair_count = 20000;
    constexpr int rounds = 4;
    constexpr auto tiles = static_cast<std::size_t>(benchmark_side) * benchmark_side;
    // The benchmark's own seeds: the same grid on every run and every machine, std::mt19937 being exact.
    std::mt19937 rock{rock_seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    std::mt19937 soil{dirt_seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    std::vector<std::uint8_t> blocked(tiles);
    for (std::uint8_t& tile : blocked) { tile = draw(rock, hundred) < rock_share ? 1 : 0; }
    Benchmark made;
    while (made.pairs.size() < pair_count) {
        // From x, from y, to x, to y: in the order the benchmark drew them.
        const auto from_column = static_cast<std::int32_t>(draw(rock, side));
        const auto from_row = static_cast<std::int32_t>(draw(rock, side));
        const auto goal_column = static_cast<std::int32_t>(draw(rock, side));
        const auto goal_row = static_cast<std::int32_t>(draw(rock, side));
        const std::size_t from_place = benchmark_place(from_column, from_row);
        const std::size_t goal_place = benchmark_place(goal_column, goal_row);
        if (from_place < tiles && goal_place < tiles && blocked[from_place] == 0 && blocked[goal_place] == 0) {
            made.pairs.push_back({static_cast<std::int32_t>(from_place), static_cast<std::int32_t>(goal_place)});
        }
    }
    std::vector<std::uint8_t> dirt(tiles);
    for (std::uint8_t& tile : dirt) { tile = draw(soil, hundred) < dirt_share ? 1 : 0; }
    for (int round = 0; patches && round < rounds; ++round) { dirt = smoothed(dirt); }
    made.costs.resize(tiles);
    for (std::size_t place = 0; place < tiles; ++place) {
        made.costs[place] = blocked[place] != 0 ? 0 : static_cast<std::uint8_t>(1 + dirt[place]);
    }
    return made;
}

// The grid's first `most` pairs searched: how many have a route, how many tiles those searches expanded, and how
// many they generated, reaching a tile, kept or not.
struct Expanded {
    std::int64_t routes = 0;
    std::int64_t tiles = 0;
    std::int64_t generated = 0;
};

[[nodiscard]] auto expanded_on(const Benchmark& map, std::size_t most) -> Expanded {
    const Grid grid{benchmark_side, benchmark_side, map.costs};
    Search search{grid.tiles()};
    Expanded seen;
    for (std::size_t i = 0; i < most && i < map.pairs.size(); ++i) {
        if (search.find(grid, grid.tile_at(map.pairs[i][0]), grid.tile_at(map.pairs[i][1]))) {
            seen.routes += 1;
            seen.tiles += search.expanded();
            seen.generated += search.generated();
        }
    }
    return seen;
}

// The port prunes as Warthog's JPSW does. On the benchmark's grid with dirt in patches, 19,985 of the pairs have
// a route, as it counted, and their searches expand 257 tiles each on average, the mean it printed. The totals
// are the port's own, to the tile, both of them: the tiles expanded, and the tiles generated, the times a search
// reached a tile, kept or not. The rules that only prune change no route's cost, and each moves the totals when
// taken out: a way dropped where another tile gets there for less, a diagonal let go where a straight step does
// as well, successors narrowed on a tie, and a dead end not kept move both; a straight way so dropped, no longer
// tried from the diagonal's tiles either, moves only the tiles generated. With dirt tile by tile, where every
// tile is a jump point, the first 5,000 pairs are enough to hold them, and keep the debug build's run short: all
// 20,000 expand 10,292,995 tiles, Warthog's 515 each.
auto the_search_expands_as_many_tiles_as_warthogs() -> void {
    constexpr std::size_t every_pair = 20000;
    constexpr std::int64_t routes = 19985;
    constexpr std::int64_t warthog_mean = 257;
    constexpr std::int64_t tiles_in_patches = 5139727;
    constexpr std::int64_t generated_in_patches = 7396463;
    const Expanded in_patches = expanded_on(benchmark(true), every_pair);
    check(in_patches.routes == routes, "In patches: the benchmark's count of pairs with a route.");
    check(in_patches.tiles == tiles_in_patches, "In patches: the tiles expanded, to the tile.");
    check(in_patches.generated == generated_in_patches, "In patches: the tiles generated, to the tile.");
    check((in_patches.tiles + (routes / 2)) / routes == warthog_mean, "In patches: Warthog's mean.");
    constexpr std::size_t first_pairs = 5000;
    constexpr std::int64_t first_routes = 4996;
    constexpr std::int64_t tiles_tile_by_tile = 2545146;
    constexpr std::int64_t generated_tile_by_tile = 3084576;
    const Expanded tile_by_tile = expanded_on(benchmark(false), first_pairs);
    check(tile_by_tile.routes == first_routes, "Tile by tile: the pairs with a route among the first 5,000.");
    check(tile_by_tile.tiles == tiles_tile_by_tile, "Tile by tile: the tiles expanded, to the tile.");
    check(tile_by_tile.generated == generated_tile_by_tile, "Tile by tile: the tiles generated, to the tile.");
}

}   // namespace

auto loum::tests::path_tests() -> void {
    the_search_expands_as_many_tiles_as_warthogs();
    on_open_ground_a_route_goes_on_as_plain_jump_point_search_says();
    a_straight_last_step_is_kept_over_a_diagonal_one();
    a_tile_shut_beside_the_way_in_forces_the_ways_round_it();
    an_arrival_that_cant_be_made_goes_nowhere();
    a_dear_tile_ahead_is_the_way_on_only_while_nothing_gets_there_for_less();
    a_jump_ends_where_the_neighbourhood_changes();
    a_search_leaves_nothing_for_the_next();
}
