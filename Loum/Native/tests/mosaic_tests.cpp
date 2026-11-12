// The Mosaic's tables and its search (kernels/mosaic), against what they must equal: a plain Dijkstra over the
// leaves for what a route costs, a flood for what a walker reaches, and a search that remembers nothing for what
// one that does answers. C# sees the same through loum_mosaic.h (MosaicTests); here are the maps too large or too
// many to cross the boundary one call at a time, each made in the test from a seed: no map file is kept.

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <functional>
#include <initializer_list>
#include <queue>
#include <random>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

#include "check.hpp"
#include "kernels/mosaic.hpp"
#include "loum_mosaic.h"
#include "loum_native.h"
#include "loum_path.h"

namespace {

using loum::mosaic::Cost;
using loum::mosaic::Heap;
using loum::mosaic::Hierarchy;
using loum::mosaic::Leaf;
using loum::mosaic::no_piece;
using loum::mosaic::Piece;
using loum::mosaic::Point;
using loum::mosaic::Search;
using loum::mosaic::unreached;
using loum::tests::check;

constexpr std::int32_t milli = LOUM_MOSAIC_MILLI;
constexpr std::int32_t half_tile = LOUM_MOSAIC_MILLI / 2;
constexpr std::size_t way_count = 8;

// A map: its sides, and what crossing each tile costs, row by row.
struct Land {
    std::int32_t width = 0;
    std::int32_t height = 0;
    std::vector<std::uint8_t> costs;
};

// What crossing the tile at (`across`, `down`) of `map` costs; 0 for one nothing crosses, and off the map.
[[nodiscard]] auto cost_of(const Land& map, std::int64_t across, std::int64_t down) noexcept -> Cost {
    if (across < 0 || down < 0 || across >= map.width || down >= map.height) { return 0; }
    const auto place = static_cast<std::size_t>((down * map.width) + across);
    return place < map.costs.size() ? Cost{map.costs[place]} : 0;
}

// A map from its rows, a digit a tile: what crossing it costs, 0 for a tile nothing crosses.
[[nodiscard]] auto land(std::initializer_list<const char*> rows) -> Land {
    Land made;
    made.height = static_cast<std::int32_t>(rows.size());
    for (const char* const row : rows) {
        const std::string_view tiles{row};
        made.width = static_cast<std::int32_t>(tiles.size());
        for (const char tile : tiles) { made.costs.push_back(static_cast<std::uint8_t>(tile - '0')); }
    }
    return made;
}

// The centre of the tile at `leaf` of a map `width` wide.
[[nodiscard]] auto centre(std::int32_t width, Leaf leaf) noexcept -> Point {
    return Point{.across = ((leaf % width) * milli) + half_tile, .down = ((leaf / width) * milli) + half_tile};
}

// The eight ways, the four straight ones first, as the kernel has them.
constexpr std::array<std::array<std::int32_t, 2>, way_count> ways = {
    {{1, 0}, {-1, 0}, {0, 1}, {0, -1}, {1, 1}, {-1, 1}, {1, -1}, {-1, -1}}};

// What the step from (`across`, `down`) going `way` costs by loum_path.h's rule, worked out here from the map
// alone; 0 when it can't be made.
[[nodiscard]] auto step(const Land& map, std::int64_t across, std::int64_t down, std::size_t way) noexcept -> Cost {
    if (way >= ways.size()) { return 0; }
    const std::int64_t next_across = across + ways[way][0];
    const std::int64_t next_down = down + ways[way][1];
    const Cost here = cost_of(map, across, down);
    const Cost there = cost_of(map, next_across, next_down);
    if (here == 0 || there == 0) { return 0; }
    constexpr std::size_t straight = 4;
    if (way < straight) { return (here + there) * LOUM_PATH_STRAIGHT; }
    const Cost beside = cost_of(map, next_across, down);
    const Cost above = cost_of(map, across, next_down);
    return beside == 0 || above == 0 ? 0 : (here + there + beside + above) * LOUM_PATH_DIAGONAL;
}

// A plain Dijkstra over the map's tiles from `from`: the cheapest way to each, `unreached` where none leads; it
// stops once `goal` is settled, when that's a tile. `allowed(low, high)` says whether the step between two tiles
// may be made.
[[nodiscard]] auto dijkstra(const Land& map, Leaf from, Leaf goal, const std::function<bool(Leaf, Leaf)>& allowed)
    -> std::vector<Cost> {
    std::vector<Cost> reached(map.costs.size(), unreached);
    using Queued = std::pair<Cost, Leaf>;
    std::priority_queue<Queued, std::vector<Queued>, std::greater<>> open;
    if (static_cast<std::size_t>(from) < reached.size()) { reached[static_cast<std::size_t>(from)] = 0; }
    open.emplace(0, from);
    while (!open.empty()) {
        const auto [cost, tile] = open.top();
        open.pop();
        if (static_cast<std::size_t>(tile) >= reached.size() || cost != reached[static_cast<std::size_t>(tile)]) {
            continue;
        }
        if (tile == goal) { break; }
        for (std::size_t way = 0; way < ways.size(); ++way) {
            const Cost made = step(map, tile % map.width, tile / map.width, way);
            if (made == 0) { continue; }
            const Leaf next = tile + ways[way][0] + (ways[way][1] * map.width);
            const auto place = static_cast<std::size_t>(next);
            if (place >= reached.size() || cost + made >= reached[place]) { continue; }
            if (!allowed(std::min(tile, next), std::max(tile, next))) { continue; }
            reached[place] = cost + made;
            open.emplace(cost + made, next);
        }
    }
    return reached;
}

// What `reached`, a Dijkstra's result, says of `tile`: `unreached` for one it never got to, or none of the map's.
[[nodiscard]] auto cost_to(const std::vector<Cost>& reached, Leaf tile) noexcept -> Cost {
    return tile >= 0 && static_cast<std::size_t>(tile) < reached.size() ? reached[static_cast<std::size_t>(tile)]
                                                                        : unreached;
}

[[nodiscard]] auto anywhere(Leaf /*low*/, Leaf /*high*/) noexcept -> bool {
    return true;
}

// The next draw below `bound`: the remainder of the generator's 32 bits, the same on every machine.
[[nodiscard]] auto draw(std::mt19937& from, std::uint32_t bound) -> std::uint32_t {
    return static_cast<std::uint32_t>(from() % bound);   // I2: below `bound`
}

// A map of `width` by `height` whose tiles each cost 1 but those of a share nothing crosses, `shut` in a hundred.
[[nodiscard]] auto scattered(std::int32_t width, std::int32_t height, std::uint32_t shut, std::uint32_t seed) -> Land {
    constexpr std::uint32_t hundred = 100;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same map on every run
    Land made{.width = width, .height = height, .costs = {}};
    made.costs.resize(static_cast<std::size_t>(width) * static_cast<std::size_t>(height));
    for (std::uint8_t& tile : made.costs) { tile = draw(random, hundred) < shut ? 0 : 1; }
    return made;
}

// Value noise over a map: a random height at each corner of a grid `cell` tiles a side, and between them, each
// tile's from its four corners by where it lies among them; whole numbers only.
auto add_noise(std::vector<std::int64_t>& into, std::int32_t width, std::int32_t height, std::int32_t cell,
               std::mt19937& random) -> void {
    constexpr std::uint32_t top = 1024;
    const std::int32_t across = (width / cell) + 2;
    const std::int32_t down = (height / cell) + 2;
    std::vector<std::int64_t> corners(static_cast<std::size_t>(across) * static_cast<std::size_t>(down));
    for (std::int64_t& corner : corners) { corner = draw(random, top); }
    const auto corner_at = [&](std::int32_t column, std::int32_t row) noexcept -> std::int64_t {
        const auto place =
            (static_cast<std::size_t>(row) * static_cast<std::size_t>(across)) + static_cast<std::size_t>(column);
        return place < corners.size() ? corners[place] : 0;
    };
    for (std::int32_t row = 0; row < height; ++row) {
        for (std::int32_t column = 0; column < width; ++column) {
            const std::int32_t left = column / cell;
            const std::int32_t above = row / cell;
            const std::int64_t along = column % cell;
            const std::int64_t below = row % cell;
            const std::int64_t upper = (corner_at(left, above) * (cell - along)) + (corner_at(left + 1, above) * along);
            const std::int64_t lower =
                (corner_at(left, above + 1) * (cell - along)) + (corner_at(left + 1, above + 1) * along);
            const auto place =
                (static_cast<std::size_t>(row) * static_cast<std::size_t>(width)) + static_cast<std::size_t>(column);
            // Weighted by the cell's side, so a wide octave counts for more: the lab's maps' look.
            if (place < into.size()) { into[place] += ((upper * (cell - below)) + (lower * below)) / cell; }
        }
    }
}

// The value below which `share` in a thousand of `values` lie.
[[nodiscard]] auto level(std::vector<std::int64_t> values, std::size_t share) -> std::int64_t {
    constexpr std::size_t thousand = 1000;
    if (values.empty()) { return 0; }
    const std::size_t place = std::min(values.size() - 1, values.size() * share / thousand);
    std::ranges::nth_element(values, values.begin() + static_cast<std::ptrdiff_t>(place));
    return values[place];
}

// A synthetic map as hierarchy-lab drew its own (RESULTS.md, "Maps"): two fields of value noise, four octaves
// each, the first's widest `cell` tiles a side and the second's half that; water on the lowest 12 % of the first
// and rock on its highest 10 %, which nothing crosses; of the rest, grass, costing 1, on the lower half of the
// second, dirt, 2, on the next 30 %, and mud, 3, above. The lab's own `cell` is 256: regions tens of tiles wide.
[[nodiscard]] auto synthetic(std::int32_t side, std::uint32_t seed, std::int32_t cell) -> Land {
    constexpr std::array<std::int32_t, 4> octaves = {1, 2, 4, 8};
    constexpr std::size_t water = 120;
    constexpr std::size_t rock = 900;
    constexpr std::size_t grass = 500;
    constexpr std::size_t dirt = 800;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same map on every run
    const auto tiles = static_cast<std::size_t>(side) * static_cast<std::size_t>(side);
    std::vector<std::int64_t> high(tiles);
    std::vector<std::int64_t> soil(tiles);
    for (const std::int32_t octave : octaves) { add_noise(high, side, side, cell / octave, random); }
    for (const std::int32_t octave : octaves) { add_noise(soil, side, side, cell / (2 * octave), random); }
    const std::int64_t water_level = level(high, water);
    const std::int64_t rock_level = level(high, rock);
    const std::int64_t grass_level = level(soil, grass);
    const std::int64_t dirt_level = level(soil, dirt);
    Land made{.width = side, .height = side, .costs = {}};
    made.costs.resize(tiles);
    for (std::size_t tile = 0; tile < tiles; ++tile) {
        if (high[tile] < water_level || high[tile] >= rock_level) { continue; }
        constexpr std::uint8_t mud_cost = 3;
        made.costs[tile] = mud_cost;
        if (soil[tile] < dirt_level) { made.costs[tile] = 2; }
        if (soil[tile] < grass_level) { made.costs[tile] = 1; }
    }
    return made;
}

// Two different tiles of `map` something crosses, drawn from `random`.
[[nodiscard]] auto two_tiles(const Land& map, std::mt19937& random) -> std::array<Leaf, 2> {
    const auto tiles = static_cast<std::uint32_t>(map.costs.size());
    while (true) {
        const auto from = static_cast<Leaf>(draw(random, tiles));
        const auto goal = static_cast<Leaf>(draw(random, tiles));
        if (from != goal && cost_of(map, from % map.width, from / map.width) != 0 &&
            cost_of(map, goal % map.width, goal / map.width) != 0) {
            return {from, goal};
        }
    }
}

// What the route from `from` to `goal` costs, by `search`; -1 when it finds none.
[[nodiscard]] auto route_cost(const Hierarchy& tables, Search& search, Leaf from, Leaf goal) -> Cost {
    Cost cost = 0;
    const std::int32_t count =
        search.route(tables, 0, centre(tables.width(), from), centre(tables.width(), goal), {}, cost);
    return count == 0 ? -1 : cost;
}

// On a map of one cost no wider than a storage tile, every tile a walker reaches from another is of its piece, so
// a route is one leg, and costs what a Dijkstra over the tiles says, to the unit.
auto on_one_storage_tile_of_one_cost_a_route_is_the_cheapest() -> void {
    constexpr std::int32_t side = 40;
    constexpr std::uint32_t shut = 25;
    constexpr std::uint32_t seed = 20261112;
    constexpr int pairs = 200;
    const Land map = scattered(side, side, shut, seed);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{tables.nodes()};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool equal = true;
    int routes = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const std::vector<Cost> reached = dijkstra(map, ends[0], ends[1], anywhere);
        const Cost cheapest = cost_to(reached, ends[1]);
        const Cost found = route_cost(tables, search, ends[0], ends[1]);
        equal = equal && found == (cheapest == unreached ? -1 : cheapest);
        routes += cheapest == unreached ? 0 : 1;
    }
    check(tables.portals() == 0, "One cost on one storage tile: no portal.");
    check(equal, "Each route costs what Dijkstra's does, and none is found where there's none.");
    constexpr int most_without = 150;
    check(routes > 0 && routes < pairs && pairs - routes < most_without, "Some pairs have a route and some none.");
}

// The portals of `tables` as steps, each the lower tile then the higher, sorted.
[[nodiscard]] auto portal_steps(const Hierarchy& tables) -> std::vector<std::pair<Leaf, Leaf>> {
    std::vector<std::int64_t> leaves(tables.portals() * 2);
    tables.portals_into(leaves);
    std::vector<std::pair<Leaf, Leaf>> steps;
    for (std::size_t i = 0; i + 1 < leaves.size(); i += 2) {
        steps.emplace_back(static_cast<Leaf>(leaves[i] / LOUM_MOSAIC_LEAVES_PER_TILE),
                           static_cast<Leaf>(leaves[i + 1] / LOUM_MOSAIC_LEAVES_PER_TILE));
    }
    std::ranges::sort(steps);
    return steps;
}

// What the Mosaic promises exactly: a route costs what the cheapest way does that leaves a piece by a portal
// only. A Dijkstra over the tiles says it, allowed the steps inside a piece and the portals' alone. So the tables
// hold every piece's distances, the reduced cliques lose none, and the search finds the cheapest route over them.
auto a_route_costs_what_the_cheapest_way_through_the_portals_does(const Land& map, std::uint32_t seed, int pairs)
    -> void {
    const Hierarchy tables{map.width, map.height, map.costs};
    const std::vector<std::pair<Leaf, Leaf>> steps = portal_steps(tables);
    const auto through_portals = [&](Leaf low, Leaf high) -> bool {
        return tables.piece(low) == tables.piece(high) || std::ranges::binary_search(steps, std::pair{low, high});
    };
    Search search{tables.nodes()};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool equal = true;
    bool never_cheaper = true;
    int routes = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const Cost by_portals = cost_to(dijkstra(map, ends[0], ends[1], through_portals), ends[1]);
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const Cost found = route_cost(tables, search, ends[0], ends[1]);
        equal = equal && found == (by_portals == unreached ? -1 : by_portals);
        never_cheaper = never_cheaper && (cheapest == unreached) == (found == -1) && (found == -1 || found >= cheapest);
        routes += found == -1 ? 0 : 1;
    }
    check(tables.portals() > 0, "The map has portals.");
    check(equal, "Each route costs what the cheapest way through the portals does.");
    check(never_cheaper, "A route is found exactly where one is, and never costs less than the cheapest.");
    check(routes > 0, "Some pairs have a route.");
}

auto routes_cost_what_the_portals_allow_on_maps_of_several_costs() -> void {
    constexpr std::uint32_t seed = 7;
    constexpr int pairs = 120;
    constexpr std::int32_t small = 48;
    constexpr std::int32_t fine = 64;   // regions a few tiles wide: many pieces on a small map
    constexpr std::int32_t wide = 150;
    constexpr std::int32_t tall = 100;
    // Within one storage tile, pieces of three costs; then across storage tiles, on sides that aren't multiples
    // of their 64.
    a_route_costs_what_the_cheapest_way_through_the_portals_does(synthetic(small, seed, fine), seed, pairs);
    Land across = synthetic(wide, seed + 1, fine);
    across.height = tall;
    across.costs.resize(static_cast<std::size_t>(wide) * static_cast<std::size_t>(tall));
    a_route_costs_what_the_cheapest_way_through_the_portals_does(across, seed, pairs);
    // And one cost across storage tiles, where the tiles' borders alone cut the pieces.
    constexpr std::uint32_t shut = 20;
    a_route_costs_what_the_cheapest_way_through_the_portals_does(scattered(wide, tall, shut, seed), seed, pairs);
}

// Decision 426's go: on a 512 by 512 map as the lab drew its own, routes at least 16 tiles long cost 3 % more
// than the cheapest on average at the most, and none 10 % more (the lab measured 1.3 to 1.4 %, 5.7 % at worst).
auto on_a_512_map_routes_stay_within_the_labs_bounds() -> void {
    constexpr std::int32_t side = 512;
    constexpr std::uint32_t seed = 20261112;
    constexpr int pairs = 40;
    constexpr std::int64_t apart = 16;
    constexpr std::int64_t most_mean = 30;   // in a thousand
    constexpr std::int64_t most_worst = 100;
    constexpr std::int64_t thousand = 1000;
    constexpr std::int32_t labs_cell = 256;
    const Land map = synthetic(side, seed, labs_cell);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{tables.nodes()};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    std::int64_t sum = 0;
    std::int64_t worst = 0;
    int routes = 0;
    bool found_all = true;
    while (routes < pairs) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const std::int64_t columns = std::abs((ends[0] % side) - (ends[1] % side));
        const std::int64_t rows = std::abs((ends[0] / side) - (ends[1] / side));
        if (std::max(columns, rows) < apart ||
            tables.reach(tables.piece(ends[0])) != tables.reach(tables.piece(ends[1]))) {
            continue;
        }
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const Cost found = route_cost(tables, search, ends[0], ends[1]);
        found_all = found_all && cheapest != unreached && found >= cheapest;
        const std::int64_t over = cheapest > 0 ? (found - cheapest) * thousand / cheapest : 0;
        sum += over;
        worst = std::max(worst, over);
        ++routes;
    }
    check(found_all, "Every pair a walker joins has a route, none cheaper than the cheapest.");
    check(sum / pairs <= most_mean, "Routes cost 3 % more than the cheapest on average, at the most.");
    check(worst <= most_worst, "No route costs 10 % more than the cheapest.");
    constexpr std::size_t some_pieces = 100;
    check(tables.pieces() > some_pieces && tables.portals() > some_pieces, "The map is cut into pieces, with portals.");
}

// A route as its turns, each two numbers.
[[nodiscard]] auto way_on(const Hierarchy& tables, Search& search, Point from, Point goal, std::size_t room)
    -> std::vector<std::int32_t> {
    std::vector<std::int32_t> turns(room * 2);
    const std::int32_t count = search.way_on(tables, 0, from, goal, turns);
    turns.resize(static_cast<std::size_t>(count) * 2);
    return turns;
}

// A whole route as its turns, each two numbers, and its cost after them.
[[nodiscard]] auto whole_route(const Hierarchy& tables, Search& search, Point from, Point goal)
    -> std::vector<std::int64_t> {
    Cost cost = 0;
    std::vector<std::int32_t> points(static_cast<std::size_t>(search.route(tables, 0, from, goal, {}, cost)) * 2);
    static_cast<void>(search.route(tables, 0, from, goal, points, cost));   // counted above: the same again
    std::vector<std::int64_t> whole(points.begin(), points.end());
    whole.push_back(cost);
    return whole;
}

// What walking straight from `from` to `turn` costs, tile centre to tile centre along a row, a column or a
// diagonal, by the map's steps; -1 when the two aren't so in line, or a step between them can't be made.
[[nodiscard]] auto walk_cost(const Land& map, Point from, Point turn) -> Cost {
    std::int64_t across = from.across / milli;
    std::int64_t down = from.down / milli;
    const std::int64_t columns = (turn.across / milli) - across;
    const std::int64_t rows = (turn.down / milli) - down;
    if (columns != 0 && rows != 0 && std::abs(columns) != std::abs(rows)) { return -1; }
    const auto going_across = static_cast<std::int32_t>((columns > 0 ? 1 : 0) - (columns < 0 ? 1 : 0));
    const auto going_down = static_cast<std::int32_t>((rows > 0 ? 1 : 0) - (rows < 0 ? 1 : 0));
    std::size_t way = ways.size();
    for (std::size_t i = 0; i < ways.size(); ++i) {
        if (ways[i][0] == going_across && ways[i][1] == going_down) { way = i; }
    }
    Cost cost = 0;
    for (std::int64_t left = std::max(std::abs(columns), std::abs(rows)); left > 0; --left) {
        const Cost made = step(map, across, down, way);
        if (made == 0) { return -1; }
        cost += made;
        across += going_across;
        down += going_down;
    }
    return cost;
}

// A unit that asks the way on from the last turn it was given, until it's on its goal, as a walker does: what
// its walk costs in all, -1 when a turn isn't a straight walk from the one before, or it never arrives.
[[nodiscard]] auto walked(const Land& map, const Hierarchy& tables, Search& search, Leaf from, Leaf goal,
                          std::size_t room) -> Cost {
    Point standing = centre(map.width, from);
    const Point end = centre(map.width, goal);
    Cost cost = 0;
    for (std::size_t asked = 0; asked < map.costs.size(); ++asked) {
        const std::vector<std::int32_t> turns = way_on(tables, search, standing, end, room);
        if (turns.empty()) { return -1; }
        for (std::size_t i = 0; i + 1 < turns.size(); i += 2) {
            const Point turn{.across = turns[i], .down = turns[i + 1]};
            const Cost leg = walk_cost(map, standing, turn);
            if (leg < 0) { return -1; }
            cost += leg;
            standing = turn;
        }
        if (standing.across == end.across && standing.down == end.down) { return cost; }
    }
    return -1;
}

// Decision 415's contract: a way on is the next turns of the route, each a straight walk from the one before, and
// a unit that asks again from the last one arrives, for no more than the whole route costs: asked from a portal's
// side it is the route's own end, and from a turn inside a piece it's at least as cheap. With room for 8 turns or
// for 1.
auto a_unit_asking_its_way_on_walks_the_route() -> void {
    constexpr std::int32_t side = 150;
    constexpr std::uint32_t seed = 11;
    constexpr int pairs = 60;
    constexpr std::size_t walker_room = 8;
    constexpr std::int32_t fine = 64;
    const Land map = synthetic(side, seed, fine);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{tables.nodes()};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool arrives = true;
    bool never_dearer = true;
    bool short_too = true;
    int routes = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const Cost whole = route_cost(tables, search, ends[0], ends[1]);
        if (whole < 0) { continue; }
        ++routes;
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const Cost by_eight = walked(map, tables, search, ends[0], ends[1], walker_room);
        const Cost by_one = walked(map, tables, search, ends[0], ends[1], 1);
        arrives = arrives && by_eight >= cheapest;
        never_dearer = never_dearer && by_eight <= whole;
        short_too = short_too && by_one >= cheapest && by_one <= whole;
    }
    check(routes > 0, "Some pairs have a route.");
    check(arrives, "Asking on from turn to turn, a unit arrives by straight walks, never for less than the cheapest.");
    check(never_dearer, "And for no more than the whole route costs.");
    check(short_too, "The same with room for one turn an answer.");
}

// Every search state answers alike, and remembering changes no answer (decisions 427 and 430): a unit's asks from
// turn to turn, on one state that remembers the route it found, give the turns a state that never searched
// before gives for each. Some of those asks are read from what was remembered: the test says so, or it would
// hold of a search that never remembers.
auto every_search_state_answers_alike_whatever_it_remembers() -> void {
    constexpr std::int32_t side = 200;
    constexpr std::uint32_t seed = 5;
    constexpr int pairs = 40;
    constexpr std::size_t room = 8;
    constexpr std::int32_t fine = 64;
    const Land map = synthetic(side, seed, fine);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search remembering{tables.nodes()};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool alike = true;
    std::int64_t remembered = 0;
    std::int64_t asks = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        Point standing = centre(side, ends[0]);
        const Point end = centre(side, ends[1]);
        for (std::size_t asked = 0; asked < map.costs.size(); ++asked) {
            const std::vector<std::int32_t> turns = way_on(tables, remembering, standing, end, room);
            const bool searched = remembering.expanded() > 0;
            Search fresh{tables.nodes()};
            alike = alike && turns == way_on(tables, fresh, standing, end, room);
            // And the whole route from there, its turns and its cost, read back or searched.
            alike =
                alike && whole_route(tables, remembering, standing, end) == whole_route(tables, fresh, standing, end);
            if (turns.empty()) { break; }
            ++asks;
            remembered += searched ? 0 : 1;
            standing = Point{.across = turns[turns.size() - 2], .down = turns[turns.size() - 1]};
            if (standing.across == end.across && standing.down == end.down) { break; }
        }
    }
    check(alike, "A state that remembers answers each ask as one that never searched does.");
    check(remembered > 0 && remembered < asks, "Some asks were read from what was remembered, and some searched.");
}

// A walker reaches a tile from another exactly when a flood by straight steps does: a diagonal joins nothing two
// straight steps don't (no corner is cut). Every tile's label compared with every flood's.
auto reach_labels_are_the_floods_components() -> void {
    constexpr std::int32_t wide = 150;
    constexpr std::int32_t tall = 90;
    constexpr std::uint32_t shut = 42;
    constexpr std::uint32_t seed = 3;
    const Land map = scattered(wide, tall, shut, seed);
    const Hierarchy tables{map.width, map.height, map.costs};
    std::vector<std::int32_t> flood(map.costs.size(), -1);
    std::vector<Piece> label_of_flood;   // each flood's reach label, from its first tile
    bool same = true;
    for (std::size_t first = 0; first < map.costs.size(); ++first) {
        const Piece piece = tables.piece(static_cast<Leaf>(first));
        same = same && (piece == no_piece) == (map.costs[first] == 0);
        if (map.costs[first] == 0 || flood[first] >= 0) { continue; }
        const auto number = static_cast<std::int32_t>(label_of_flood.size());
        label_of_flood.push_back(tables.reach(piece));
        std::vector<std::size_t> open{first};
        flood[first] = number;
        while (!open.empty()) {
            const std::size_t tile = open.back();
            open.pop_back();
            constexpr std::size_t straight = 4;
            for (std::size_t way = 0; way < straight; ++way) {
                const auto across = static_cast<std::int64_t>(tile % static_cast<std::size_t>(wide)) + ways[way][0];
                const auto down = static_cast<std::int64_t>(tile / static_cast<std::size_t>(wide)) + ways[way][1];
                const auto next = static_cast<std::size_t>((down * wide) + across);
                if (cost_of(map, across, down) == 0 || next >= flood.size() || flood[next] >= 0) { continue; }
                flood[next] = number;
                open.push_back(next);
            }
        }
    }
    for (std::size_t tile = 0; tile < map.costs.size(); ++tile) {
        if (flood[tile] < 0) { continue; }
        same = same && tables.reach(tables.piece(static_cast<Leaf>(tile))) ==
                           label_of_flood[static_cast<std::size_t>(flood[tile])];
    }
    // Two floods never share a label.
    std::vector<Piece> sorted = label_of_flood;
    std::ranges::sort(sorted);
    same = same && std::ranges::adjacent_find(sorted) == sorted.end();
    constexpr std::size_t several = 10;
    check(label_of_flood.size() > several, "The map has several parts a walker can't leave.");
    check(same, "Each tile's reach is its flood's, and no two floods share one.");
}

// The hash is the tables' (decisions 428 and 430): the same from two builds of one map, whatever the number of
// searches it was made for, and another's as soon as a tile's cost is.
auto two_builds_of_a_map_hash_alike() -> void {
    constexpr std::int32_t side = 200;
    constexpr std::uint32_t seed = 9;
    constexpr std::int32_t many_searches = 8;
    constexpr std::int32_t fine = 64;
    Land map = synthetic(side, seed, fine);
    const auto length = static_cast<std::int64_t>(map.costs.size());
    // What a mosaic of `costs` hashes to through the ABI, made for `searches` of them; 0 when a call is refused.
    const auto hashed = [&](const std::vector<std::uint8_t>& costs, std::int32_t searches) -> std::uint64_t {
        loum_mosaic made = 0;
        std::uint64_t hash = 0;
        bool held = loum_mosaic_new(side, side, 1, costs.data(), length, nullptr, searches, &made) == LOUM_OK;
        held = held && loum_mosaic_tables_hash(made, 0, &hash) == LOUM_OK;
        held = loum_mosaic_free(made) == LOUM_OK && held;
        return held ? hash : 0;
    };
    const std::uint64_t one = hashed(map.costs, 1);
    const std::uint64_t again = hashed(map.costs, many_searches);
    const std::size_t changed = map.costs.size() / 2;
    map.costs[changed] = map.costs[changed] == 1 ? 2 : 1;
    const std::uint64_t other = hashed(map.costs, 1);
    check(one != 0 && other != 0, "Three mosaics made, hashed and freed.");
    check(one == again, "Two builds of one map hash alike, whatever their searches.");
    check(one != other, "A tile's cost changed: another hash.");
    const Hierarchy first{side, side, map.costs};
    const Hierarchy second{side, side, map.costs};
    check(first.hash() == second.hash() && first.hash() == other, "And the kernel's own two builds as the ABI's.");
}

// A border of one stretch has one portal, the step nearest its middle, the first by its leaves of those as near
// (decision 430). Sixteen columns by four rows, the left eight costing 1 and the right eight 2: ten steps cross
// the border, all in one square of the portal grid, their middle between rows 1 and 2; the two diagonals there
// are as near, and the one from the lower tile, (7, 1) to (8, 2), is kept.
auto a_stretch_of_border_has_one_portal_at_its_middle() -> void {
    const Land map = land({"1111111122222222", "1111111122222222", "1111111122222222", "1111111122222222"});
    const Hierarchy tables{map.width, map.height, map.costs};
    constexpr Leaf low = 23;
    constexpr Leaf high = 40;
    check(tables.pieces() == 2 && tables.portals() == 1 && tables.nodes() == 2, "Two pieces, one portal, two nodes.");
    const std::vector<std::pair<Leaf, Leaf>> steps = portal_steps(tables);
    check(steps.size() == 1 && steps.front() == std::pair{low, high}, "The portal is the middle diagonal.");
    check(tables.node(low) == 0 && tables.node(high) == 1 && tables.leaf(1) == high, "Its two sides are the nodes.");
    constexpr std::uint32_t across = 6 * LOUM_PATH_DIAGONAL;   // the four tiles' costs: 1, 2, 1 and 2
    check(tables.edges(0).size() == 1 && tables.edges(0).front().to == 1 && tables.edges(0).front().cost == across,
          "One edge each way, costing the step.");
    std::vector<std::int32_t> pieces(map.costs.size());
    std::vector<std::uint8_t> costs(map.costs.size());
    tables.pieces_into(pieces, costs);
    check(pieces.front() == 0 && pieces.back() == 1 && costs.front() == 1 && costs.back() == 2,
          "Each tile's piece and its cost.");
}

// A border along a storage tile's edge is cut into stretches once, whichever of the two tiles each step across it
// starts in (decision 427). The left 64 columns cost 1 and the right 64 cost 2, so the border is the edge between
// two storage tiles: over 8 rows its 22 steps, 8 east, 7 down and east, and 7 down and west, these from the east
// tile's leaves, are one stretch, with one portal at its middle, the diagonal from (63, 3) to (64, 4); over 20
// rows it crosses three squares of the portal grid, and has three.
auto a_border_on_a_storage_tiles_edge_has_one_portal_a_stretch() -> void {
    constexpr std::int32_t wide = 128;
    constexpr std::int32_t half = 64;
    const auto strips = [](std::int32_t rows) -> Land {
        Land made{.width = wide, .height = rows, .costs = {}};
        made.costs.resize(static_cast<std::size_t>(wide) * static_cast<std::size_t>(rows));
        for (std::size_t tile = 0; tile < made.costs.size(); ++tile) {
            made.costs[tile] = tile % static_cast<std::size_t>(wide) < static_cast<std::size_t>(half) ? 1 : 2;
        }
        return made;
    };
    constexpr std::int32_t one_square = 8;
    constexpr std::int32_t three_squares = 20;
    const Land low_map = strips(one_square);
    const Hierarchy low{low_map.width, low_map.height, low_map.costs};
    constexpr Leaf near_side = (3 * wide) + half - 1;
    constexpr Leaf far_side = (4 * wide) + half;
    check(low.pieces() == 2 && low.portals() == 1 && low.nodes() == 2, "Two pieces, one portal, two nodes.");
    const std::vector<std::pair<Leaf, Leaf>> steps = portal_steps(low);
    check(steps.size() == 1 && steps.front() == std::pair{near_side, far_side}, "The portal is the middle diagonal.");
    const Land tall_map = strips(three_squares);
    const Hierarchy tall{tall_map.width, tall_map.height, tall_map.costs};
    constexpr std::size_t three = 3;
    check(tall.pieces() == 2 && tall.portals() == three, "Three squares of the grid along the edge: three portals.");
}

// The regions' tree (decision 432): three strips costing 1, 2 and 4, with a wall across the first. The four
// regions are its leaves; grass and dirt become one when a gap of 1 is allowed, and that and the last strip when
// a gap of 2 is; the walled-off corner joins nothing. Reach says the same.
auto the_regions_tree_joins_them_as_the_gap_grows() -> void {
    const Land map = land({"101224", "001224", "111224"});
    const Hierarchy tables{map.width, map.height, map.costs};
    constexpr std::size_t regions = 4;
    constexpr std::size_t nodes = 6;
    check(tables.region_count() == regions && tables.tree_nodes() == nodes, "Four regions, and two nodes over them.");
    const Piece corner = tables.region(tables.piece(0));
    const Piece grass = tables.region(tables.piece(2));
    const Piece dirt = tables.region(tables.piece(3));
    constexpr Leaf last = 5;
    const Piece dear = tables.region(tables.piece(last));
    const std::int32_t first_node = tables.tree_parent(static_cast<std::size_t>(grass));
    const std::int32_t second_node = tables.tree_parent(static_cast<std::size_t>(dear));
    check(first_node >= 0 && tables.tree_parent(static_cast<std::size_t>(dirt)) == first_node &&
              tables.tree_altitude(static_cast<std::size_t>(first_node)) == 1,
          "Grass and dirt under one node, at a gap of 1.");
    check(second_node >= 0 && tables.tree_parent(static_cast<std::size_t>(first_node)) == second_node &&
              tables.tree_altitude(static_cast<std::size_t>(second_node)) == 2 &&
              tables.tree_parent(static_cast<std::size_t>(second_node)) == -1,
          "That node and the dear strip under the root, at a gap of 2.");
    check(tables.tree_parent(static_cast<std::size_t>(corner)) == -1 &&
              tables.tree_altitude(static_cast<std::size_t>(corner)) == 0,
          "The walled-off corner under nothing.");
    check(tables.reach(tables.piece(2)) == tables.reach(tables.piece(last)) &&
              tables.reach(tables.piece(0)) != tables.reach(tables.piece(2)) && tables.piece(1) == no_piece,
          "A walker reaches the dear strip from the grass, and nothing from the corner.");
}

// What a heap must give next: of `queued`, each number's key while it's queued and `unreached` else, the number of
// the least key, the first of those alike; as many as there are numbers when none is queued.
[[nodiscard]] auto next_out(const std::vector<Cost>& queued) noexcept -> std::uint32_t {
    const auto none = static_cast<std::uint32_t>(queued.size());   // I2: a test's few hundred numbers
    std::uint32_t best = none;
    for (std::uint32_t number = 0; number < none; ++number) {
        if (queued[number] != unreached && (best == none || queued[number] < queued[best])) { best = number; }
    }
    return best;
}

// The heap's order (decision 430), against a list of what's queued searched whole each time: the least key comes
// out first, and of the keys alike the lower number, whatever was queued, moved up or taken out before. Few keys
// for many numbers, so most comparisons are ties; and as many queued as a few hundred down to none, so a slot has
// four children, fewer, and none.
auto the_heap_gives_the_least_key_first_and_the_lower_number_of_those_alike() -> void {
    constexpr std::uint32_t numbers = 700;
    constexpr std::uint32_t keys = 12;
    constexpr std::uint32_t rounds = 40;
    constexpr std::uint32_t puts_a_round = 400;
    constexpr std::uint32_t taken_one_in = 3;    // a take among the puts, one put in three
    constexpr std::uint32_t emptied_every = 4;   // rounds, the last of which takes everything out
    constexpr std::uint32_t seed = 138;
    Heap heap{numbers};
    std::vector<Cost> queued(numbers, unreached);   // each number's key while it's queued, as the test has it
    std::mt19937 random{seed};                      // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed
    check(heap.empty() && heap.least() == unreached, "A new heap holds nothing.");
    bool ordered = true;
    bool least_told = true;
    const auto take_one = [&]() -> void {
        const std::uint32_t next = next_out(queued);
        if (next >= numbers) { return; }
        least_told = least_told && heap.least() == queued[next];
        ordered = ordered && heap.take() == next;
        queued[next] = unreached;
    };
    for (std::uint32_t round = 0; round < rounds; ++round) {
        // Queued, or queued again: with a lesser key it moves up, with a greater one it stays as it is.
        for (std::uint32_t i = 0; i < puts_a_round; ++i) {
            const std::uint32_t number = draw(random, numbers);
            const Cost key = Cost{draw(random, keys)};
            heap.put(number, key);
            queued[number] = std::min(queued[number], key);
            if (draw(random, taken_one_in) == 0) { take_one(); }
        }
        // Then taken out: all of it every fourth round, a part of it the others.
        const bool emptied = round % emptied_every == emptied_every - 1;
        const std::uint32_t takes = emptied ? numbers : draw(random, numbers);
        for (std::uint32_t i = 0; i < takes; ++i) { take_one(); }
        ordered = ordered && (!emptied || (heap.empty() && heap.least() == unreached));
    }
    check(ordered, "Every number came out in its turn: by key, then by number.");
    check(least_told, "And the least key was told before each.");
}

// What a heap leaves out and forgets: a number past those it was sized for, and everything once it's cleared, each
// number then queued again as if for the first time.
auto a_heap_cleared_holds_nothing() -> void {
    constexpr std::uint32_t numbers = 700;
    Heap heap{numbers};
    heap.put(numbers, 0);
    check(heap.empty(), "A number past those it was sized for isn't queued.");
    constexpr std::array<std::uint32_t, 6> some = {5, 3, 699, 0, 4, 300};
    for (const std::uint32_t number : some) { heap.put(number, 1); }
    heap.clear();
    check(heap.empty() && heap.least() == unreached, "Cleared, it holds nothing.");
    for (const std::uint32_t number : some) { heap.put(number, Cost{number % 2}); }
    constexpr std::array<std::uint32_t, 6> in_turn = {0, 4, 300, 3, 5, 699};
    bool again = true;
    for (const std::uint32_t number : in_turn) { again = again && heap.take() == number; }
    check(again && heap.empty(), "What was queued before the clear comes out by its new key, then by number.");
}

// The order holds at both ends of what a key can be: no cost, and the greatest a Cost holds, which `unreached` is,
// each tied and not. The heap's one comparison takes one off a key (mosaic.cpp, `before`): here it does so from 0.
auto the_heap_orders_the_greatest_keys_and_the_least_as_any_other() -> void {
    constexpr std::uint32_t numbers = 16;
    constexpr std::uint32_t first_greatest = 7;
    constexpr std::uint32_t second_greatest = 2;
    constexpr std::uint32_t first_next = 9;
    constexpr std::uint32_t second_next = 5;
    constexpr std::uint32_t first_least = 4;
    constexpr std::uint32_t second_least = 1;
    Heap heap{numbers};
    heap.put(first_greatest, unreached);
    heap.put(first_next, unreached - 1);
    heap.put(first_least, 0);
    heap.put(second_greatest, unreached);
    heap.put(second_next, unreached - 1);
    heap.put(second_least, 0);
    check(heap.least() == 0, "The least key queued is none at all.");
    constexpr std::array<std::uint32_t, 6> in_turn = {second_least, first_least,     second_next,
                                                      first_next,   second_greatest, first_greatest};
    bool ordered = true;
    for (const std::uint32_t number : in_turn) { ordered = ordered && heap.take() == number; }
    check(ordered && heap.empty(), "From no cost to the greatest key there is: by key, then by number.");
}

// A route's turns (loum_mosaic.h): each tile's centre but the last, the goal's own point; one turn, the goal,
// between two points of one tile; none where no route leads, a tile nothing crosses at either end among the
// reasons; and the turns past the room given are counted, not written.
auto a_route_is_given_by_its_turns() -> void {
    const Land map = land({"11111", "10001", "11101", "00001"});
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{tables.nodes()};
    constexpr Point from{.across = 2100, .down = 2900};   // on (2, 2)
    constexpr Point goal{.across = 4999, .down = 3001};   // on (4, 3)
    constexpr std::size_t room = 16;
    std::array<std::int32_t, room> points{};
    Cost cost = 0;
    // Round the wall, no corner cut: west along the row to (0, 2), up to (0, 0), east to (4, 0), down to the goal.
    constexpr std::array<std::int32_t, 8> expected = {500, 2500, 500, 500, 4500, 500, 4999, 3001};
    constexpr std::int32_t turns = 4;
    check(search.route(tables, 0, from, goal, points, cost) == turns, "Four turns round the wall.");
    check(std::ranges::equal(std::span{points}.first(expected.size()), expected),
          "Each a tile's centre, the last the goal's own point.");
    constexpr Cost steps = Cost{11} * 2 * LOUM_PATH_STRAIGHT;
    check(cost == steps, "Its cost: eleven straight steps, tile centre to tile centre.");
    constexpr std::size_t room_for_two = 4;
    std::array<std::int32_t, room_for_two> two{};
    check(search.route(tables, 0, from, goal, two, cost) == turns &&
              std::ranges::equal(two, std::span{expected}.first(two.size())),
          "With room for two: all four counted, the first two written.");
    check(search.way_on(tables, 0, from, goal, two) == 2, "The way on writes what fits, and counts that.");
    constexpr Point same_tile{.across = 2999, .down = 2000};
    check(search.route(tables, 0, from, same_tile, points, cost) == 1 && points[0] == same_tile.across &&
              points[1] == same_tile.down && cost == 0,
          "Two points of one tile: the goal alone, at no cost.");
    constexpr Point wall{.across = 1500, .down = 1500};
    check(search.route(tables, 0, from, wall, points, cost) == 0 && cost == 0, "None into the wall.");
    check(search.way_on(tables, 0, wall, goal, points) == 0, "None out of it.");
    constexpr Point before{.across = -1, .down = 0};
    constexpr Point past_width{.across = 5000, .down = 0};
    constexpr Point past_height{.across = 0, .down = 4000};
    check(!tables.holds(before) && !tables.holds(past_width) && !tables.holds(past_height) && tables.holds(goal),
          "A point is on the map or off it.");
}

}   // namespace

auto loum::tests::mosaic_tests() -> void {
    the_heap_gives_the_least_key_first_and_the_lower_number_of_those_alike();
    a_heap_cleared_holds_nothing();
    the_heap_orders_the_greatest_keys_and_the_least_as_any_other();
    a_stretch_of_border_has_one_portal_at_its_middle();
    a_border_on_a_storage_tiles_edge_has_one_portal_a_stretch();
    the_regions_tree_joins_them_as_the_gap_grows();
    a_route_is_given_by_its_turns();
    on_one_storage_tile_of_one_cost_a_route_is_the_cheapest();
    routes_cost_what_the_portals_allow_on_maps_of_several_costs();
    on_a_512_map_routes_stay_within_the_labs_bounds();
    a_unit_asking_its_way_on_walks_the_route();
    every_search_state_answers_alike_whatever_it_remembers();
    reach_labels_are_the_floods_components();
    two_builds_of_a_map_hash_alike();
}
