// The Mosaic's tables and its search (src/mosaic), against what they must equal: a plain Dijkstra over the
// leaves for what a route costs, a flood for what a walker reaches, a search that remembers nothing for what
// one that does answers, and a fresh build of the edited map for what an edit leaves. C# sees the same through
// loum_mosaic.h (MosaicTests); here are the maps too large or too many to cross the boundary one call at a time,
// each made in the test from a seed: no map file is kept.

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
#include "loum_mosaic.h"
#include "loum_native.h"
#include "loum_path.h"
#include "mosaic/layout.hpp"
#include "mosaic/mosaic.hpp"

namespace {

using loum::mosaic::Cost;
using loum::mosaic::Heap;
using loum::mosaic::Hierarchy;
using loum::mosaic::no_piece;
using loum::mosaic::Piece;
using loum::mosaic::Point;
using loum::mosaic::Search;
using loum::mosaic::Spot;
using loum::mosaic::unreached;
using loum::tests::check;

// A tile of the tests' maps, by its place row by row: a leaf of the kernel's on a map no footprint touches, whose
// leaves are its tiles (layout.hpp).
using Leaf = std::int32_t;
constexpr Leaf no_tile = -1;

// loum_mosaic_new on a map no footprint touches, every kind's radius 0, at Messy's 5 sub-tiles a side.
[[nodiscard]] auto plain_mosaic(std::int32_t width, std::int32_t height, std::int32_t kinds, const std::uint8_t* costs,
                                std::int64_t length, std::int32_t searches, loum_mosaic* out) -> loum_status {
    constexpr std::int32_t sub_tiles = 5;
    const std::vector<std::int32_t> radii(static_cast<std::size_t>(std::max(kinds, 1)), 0);
    return loum_mosaic_new(width, height, kinds, costs, length, sub_tiles, nullptr, 0, 0, nullptr, 0, nullptr, 0,
                           radii.data(), searches, out);
}

// A search sized for `tables`, as a mosaic sizes its own (decision 456).
[[nodiscard]] auto sizes_of(const Hierarchy& tables) noexcept -> Search::Sizes {
    return Search::Sizes{
        .nodes = tables.nodes(), .storage_leaves = tables.most_storage_leaves(), .box_leaves = loum::mosaic::box_tiles};
}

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

// A map whose tiles are each drawn alone among several costs: 1 to `costs`, alike, but on `shut` in a hundred, a
// tile nothing crosses. Pieces are a tile or two wide, so nearly every step between tiles is a portal's: the
// Mosaic's tables at their largest, and its searches at their longest.
[[nodiscard]] auto per_tile_noise(std::int32_t width, std::int32_t height, std::uint32_t costs, std::uint32_t shut,
                                  std::uint32_t seed) -> Land {
    constexpr std::uint32_t hundred = 100;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same map on every run
    Land made{.width = width, .height = height, .costs = {}};
    made.costs.resize(static_cast<std::size_t>(width) * static_cast<std::size_t>(height));
    for (std::uint8_t& tile : made.costs) {
        const bool closed = draw(random, hundred) < shut;
        tile = closed ? 0 : static_cast<std::uint8_t>(1 + draw(random, costs));   // I2: callers pass 4 or 5
    }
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

// Two different tiles of `map` something crosses, no more than `most` and no fewer than `least` apart each way,
// drawn from `random`.
[[nodiscard]] auto two_near_tiles(const Land& map, std::mt19937& random, std::int32_t least, std::int32_t most)
    -> std::array<Leaf, 2> {
    while (true) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const auto span = static_cast<std::uint32_t>((2 * most) + 1);
        const std::int32_t across = (ends[0] % map.width) + static_cast<std::int32_t>(draw(random, span)) - most;
        const std::int32_t down = (ends[0] / map.width) + static_cast<std::int32_t>(draw(random, span)) - most;
        const std::int32_t far =
            std::max(std::abs(across - (ends[0] % map.width)), std::abs(down - (ends[0] / map.width)));
        if (far < least || cost_of(map, across, down) == 0) { continue; }
        const Leaf goal = (down * map.width) + across;
        if (goal != ends[0]) { return {ends[0], goal}; }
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
    Search search{sizes_of(tables)};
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
// only, or, when the start is in the box round the goal (decision 447), what the cheapest inside the box does if
// that's less. A Dijkstra over the tiles says each, allowed the steps inside a piece and the portals' alone, or the
// steps inside the box. So the tables hold every piece's distances, the reduced cliques lose none, the search
// finds the cheapest route over them, and the box's search the cheapest in it.
auto a_route_costs_what_the_cheapest_way_through_the_portals_does(const Land& map, std::uint32_t seed, int pairs)
    -> void {
    const Hierarchy tables{map.width, map.height, map.costs};
    const std::vector<std::pair<Leaf, Leaf>> steps = portal_steps(tables);
    const auto through_portals = [&](Leaf low, Leaf high) -> bool {
        return tables.piece(low) == tables.piece(high) || std::ranges::binary_search(steps, std::pair{low, high});
    };
    Search search{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool equal = true;
    bool never_cheaper = true;
    int routes = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const Cost by_portals = cost_to(dijkstra(map, ends[0], ends[1], through_portals), ends[1]);
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const auto in_box = [&](Leaf low, Leaf high) -> bool {
            const auto near = [&](Leaf leaf) -> bool {
                return std::abs((leaf % map.width) - (ends[1] % map.width)) <= loum::mosaic::box_half &&
                       std::abs((leaf / map.width) - (ends[1] / map.width)) <= loum::mosaic::box_half;
            };
            return near(low) && near(high);
        };
        const Cost by_box =
            in_box(ends[0], ends[0]) ? cost_to(dijkstra(map, ends[0], ends[1], in_box), ends[1]) : unreached;
        const Cost expected = std::min(by_portals, by_box);
        const Cost found = route_cost(tables, search, ends[0], ends[1]);
        equal = equal && found == (expected == unreached ? -1 : expected);
        never_cheaper = never_cheaper && (cheapest == unreached) == (found == -1) && (found == -1 || found >= cheapest);
        routes += found == -1 ? 0 : 1;
    }
    check(tables.portals() > 0, "The map has portals.");
    check(equal, "Each route costs what the cheapest way through the portals does, or in the box when less.");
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

// The same on maps of per-tile noise, each tile's cost drawn alone, so pieces are a tile or two wide: four costs
// and five, across storage tiles, on maps wide enough that many pairs start outside the box round their goal
// (decision 447) and are the portals': most on the 192 by 128 map, nearly half on the 150 by 100 one.
auto routes_cost_what_the_portals_allow_on_per_tile_noise() -> void {
    constexpr std::uint32_t seed = 137;
    constexpr int pairs = 120;
    constexpr std::int32_t wide = 192;
    constexpr std::int32_t tall = 128;
    constexpr std::int32_t wider = 150;
    constexpr std::int32_t shorter = 100;
    constexpr std::uint32_t four = 4;
    constexpr std::uint32_t five = 5;
    constexpr std::uint32_t some_shut = 15;
    constexpr std::uint32_t fewer_shut = 8;
    a_route_costs_what_the_cheapest_way_through_the_portals_does(per_tile_noise(wide, tall, four, some_shut, seed),
                                                                 seed, pairs);
    a_route_costs_what_the_cheapest_way_through_the_portals_does(
        per_tile_noise(wider, shorter, five, fewer_shut, seed + 1), seed, pairs);
}

// Decision 426's go, on a 512 by 512 map as the lab drew its own: routes at least 16 tiles long were to cost 3 %
// more than the cheapest on average at the most (the lab measured 1.3 to 1.4 %, 5.7 % at worst). Here, 200 pairs
// measure 1.8 % on average (the mean of each pair's share, exact; floored to a thousandth a pair, as this test
// sums them, 1.7 %) and 6.3 % at worst (#137), and this test holds them to 2 % and 7 %, so a change that makes routes
// dearer fails here. Other maps' worst goes past 10 % (Docs/Architecture.md, #137's note): the 7 % is this map's guard.
auto on_a_512_map_routes_stay_within_the_labs_bounds() -> void {
    constexpr std::int32_t side = 512;
    constexpr std::uint32_t seed = 20261112;
    constexpr int pairs = 200;
    constexpr std::int64_t apart = 16;
    constexpr std::int64_t most_mean = 20;   // in a thousand
    constexpr std::int64_t most_worst = 70;
    constexpr std::int64_t thousand = 1000;
    constexpr std::int32_t labs_cell = 256;
    const Land map = synthetic(side, seed, labs_cell);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{sizes_of(tables)};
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
    check(sum / pairs <= most_mean, "Routes cost 2 % more than the cheapest on average, at the most.");
    check(worst <= most_worst, "No route costs 7 % more than the cheapest.");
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
// for 1. Every other pair starts outside the box round its goal (decision 447), so the portals' routes are walked
// as much as the box's.
auto a_unit_asking_its_way_on_walks_the_route() -> void {
    constexpr std::int32_t side = 150;
    constexpr std::uint32_t seed = 11;
    constexpr int pairs = 60;
    constexpr std::size_t walker_room = 8;
    constexpr std::int32_t fine = 64;
    const Land map = synthetic(side, seed, fine);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool arrives = true;
    bool never_dearer = true;
    bool short_too = true;
    int routes = 0;
    int by_portals = 0;
    constexpr auto half = static_cast<std::int32_t>(loum::mosaic::box_half);
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends =
            pair % 2 == 0 ? two_tiles(map, random) : two_near_tiles(map, random, half + 1, side - 1);
        const Cost whole = route_cost(tables, search, ends[0], ends[1]);
        if (whole < 0) { continue; }
        ++routes;
        by_portals += search.boxed().right < search.boxed().left ? 1 : 0;
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const Cost by_eight = walked(map, tables, search, ends[0], ends[1], walker_room);
        const Cost by_one = walked(map, tables, search, ends[0], ends[1], 1);
        arrives = arrives && by_eight >= cheapest;
        never_dearer = never_dearer && by_eight <= whole;
        short_too = short_too && by_one >= cheapest && by_one <= whole;
    }
    check(routes > 0 && by_portals >= routes / 2, "Some pairs have a route, half of them at least the portals'.");
    check(arrives, "Asking on from turn to turn, a unit arrives by straight walks, never for less than the cheapest.");
    check(never_dearer, "And for no more than the whole route costs.");
    check(short_too, "The same with room for one turn an answer.");
}

// Every search state answers alike, and remembering changes no answer (decisions 427 and 430): a unit's asks from
// turn to turn, on one state that remembers the route it found, give the turns a state that never searched
// before gives for each. Some of those asks are read from what was remembered: the test says so, or it would
// hold of a search that never remembers. Most pairs start outside the box round their goal (decision 447), so their
// first asks go by the portals and are remembered.
auto every_search_state_answers_alike_whatever_it_remembers() -> void {
    constexpr std::int32_t side = 200;
    constexpr std::uint32_t seed = 5;
    constexpr int pairs = 40;
    constexpr std::size_t room = 8;
    constexpr std::int32_t fine = 64;
    const Land map = synthetic(side, seed, fine);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search remembering{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    bool alike = true;
    std::int64_t remembered = 0;
    std::int64_t asks = 0;
    int first_by_portals = 0;
    constexpr auto half = static_cast<std::int32_t>(loum::mosaic::box_half);
    for (int pair = 0; pair < pairs; ++pair) {
        // Three pairs in four start outside the box round their goal.
        const std::array<Leaf, 2> ends =
            pair % 4 == 0 ? two_tiles(map, random) : two_near_tiles(map, random, half + 1, side - 1);
        Point standing = centre(side, ends[0]);
        const Point end = centre(side, ends[1]);
        for (std::size_t asked = 0; asked < map.costs.size(); ++asked) {
            const std::vector<std::int32_t> turns = way_on(tables, remembering, standing, end, room);
            // An answer the box gave without the portals' search remembers nothing either.
            const bool searched = remembering.expanded() > 0 || !remembering.portals_searched();
            first_by_portals += asked == 0 && remembering.boxed().right < remembering.boxed().left ? 1 : 0;
            Search fresh{sizes_of(tables)};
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
    check(first_by_portals >= pairs / 2, "Half the pairs' first answers at least are the portals'.");
}

// What walkers asking on in turn on one state saw: whether each answer was a fresh state's, whether each walker
// arrived, and how many asks there were and how many of them were read from what was remembered.
struct Shared {
    bool alike = true;
    bool arrived = true;
    std::int64_t asks = 0;
    std::int64_t remembered = 0;
};

// `count` starts of `map` a walker joins to `goal`, outside the box round it (decision 447), so the portals answer;
// fewer when the map has too few.
[[nodiscard]] auto starts_toward(const Land& map, const Hierarchy& tables, Leaf goal, std::size_t count,
                                 std::mt19937& random) -> std::vector<Point> {
    constexpr std::int64_t outside = loum::mosaic::box_half;
    std::vector<Point> starts;
    // Bounded, so a goal on an island too small to start outside its box ends the draws, which the caller checks.
    for (std::size_t drawn = 0; starts.size() < count && drawn < map.costs.size(); ++drawn) {
        const Leaf from = two_tiles(map, random)[0];
        const std::int64_t far = std::max(std::abs((from % map.width) - (goal % map.width)),
                                          std::abs((from / map.width) - (goal / map.width)));
        if (far > outside && tables.reach(tables.piece(from)) == tables.reach(tables.piece(goal))) {
            starts.push_back(centre(map.width, from));
        }
    }
    return starts;
}

// A walker standing at `standing` asks its way on to `end` on the shared state, and a state that never searched is
// asked the same; it goes on to the answer's last turn. False once it's on the goal, or has no way on.
[[nodiscard]] auto ask_on(const Hierarchy& tables, Search& remembering, Point& standing, Point end, Shared& seen)
    -> bool {
    constexpr std::size_t room = 8;
    const std::vector<std::int32_t> turns = way_on(tables, remembering, standing, end, room);
    // An answer the box gave without the portals' search remembers nothing either.
    const bool searched = remembering.expanded() > 0 || !remembering.portals_searched();
    Search fresh{sizes_of(tables)};
    seen.alike = seen.alike && turns == way_on(tables, fresh, standing, end, room);
    if (turns.empty()) {
        seen.arrived = false;   // its start was drawn in the goal's reach: a route joins them
        return false;
    }
    ++seen.asks;
    seen.remembered += searched ? 0 : 1;
    standing = Point{.across = turns[turns.size() - 2], .down = turns[turns.size() - 1]};
    return standing.across != end.across || standing.down != end.down;
}

// Several walkers to one goal, as a group sent to one point, ask on in turn on one state, which adds each route it
// searches through the portals to that goal to what it remembers of it (decision 427, `Search::keep`): every answer is
// the one a state that never searched gives, so what one walker's search left changes no other's turns. Most asks after
// the first come from a portal's side, and some of them are read from what was remembered, which the test says, or it
// would hold of a search that never remembers.
auto several_starts_to_one_goal_answer_alike_on_one_state() -> void {
    constexpr std::int32_t side = 200;
    constexpr std::uint32_t seed = 21;
    constexpr int goals = 6;
    constexpr std::size_t walkers = 8;
    constexpr std::int32_t fine = 64;
    const Land map = synthetic(side, seed, fine);
    const Hierarchy tables{map.width, map.height, map.costs};
    Search remembering{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    Shared seen;
    for (int goal_drawn = 0; goal_drawn < goals; ++goal_drawn) {
        const Leaf goal = two_tiles(map, random)[1];
        const Point end = centre(side, goal);
        std::vector<Point> standing = starts_toward(map, tables, goal, walkers, random);
        seen.arrived = seen.arrived && standing.size() == walkers;
        standing.resize(walkers, end);
        std::vector<bool> walking(walkers, true);
        bool any_walking = true;
        for (std::size_t round = 0; any_walking && round < map.costs.size(); ++round) {
            any_walking = false;
            for (std::size_t walker = 0; walker < walkers; ++walker) {
                if (!walking[walker]) { continue; }
                walking[walker] = ask_on(tables, remembering, standing[walker], end, seen);
                any_walking = any_walking || walking[walker];
            }
        }
        seen.arrived = seen.arrived && !any_walking;
    }
    check(seen.arrived, "Every walker starts outside the goal's box, has a way on to it, and arrives.");
    check(seen.alike, "On one state the walkers share, each ask is answered as by a state that never searched.");
    check(seen.remembered > 0 && seen.remembered < seen.asks,
          "Some asks were read from what was remembered, and some searched.");
}

// A walker that stops at any turn of an answer and asks again from there, as one does whose next waypoint is
// asked early: what its walk costs in all, -1 when a turn isn't a straight walk from the one before, or it never
// arrives. `stopped_short` counts the asks made from a turn before an answer's last.
[[nodiscard]] auto walked_stopping(const Land& map, const Hierarchy& tables, Search& search, Leaf from, Leaf goal,
                                   std::mt19937& random, int& stopped_short) -> Cost {
    constexpr std::size_t walker_room = 8;
    Point standing = centre(map.width, from);
    const Point end = centre(map.width, goal);
    Cost cost = 0;
    for (std::size_t asked = 0; asked < map.costs.size(); ++asked) {
        const std::vector<std::int32_t> turns = way_on(tables, search, standing, end, walker_room);
        if (turns.empty()) { return -1; }
        const std::size_t given = turns.size() / 2;
        const std::size_t walked_to = draw(random, static_cast<std::uint32_t>(given));   // I2: 8 turns at the most
        stopped_short += walked_to + 1 < given ? 1 : 0;
        for (std::size_t i = 0; i <= walked_to; ++i) {
            const Point turn{.across = turns[2 * i], .down = turns[(2 * i) + 1]};
            const Cost leg = walk_cost(map, standing, turn);
            if (leg < 0) { return -1; }
            cost += leg;
            standing = turn;
        }
        if (standing.across == end.across && standing.down == end.down) { return cost; }
    }
    return -1;
}

// Decision 415's contract holds from any turn, not only an answer's last: a walker stopping at a random turn of
// each answer and asking on from there arrives by straight walks, for no more than its first answer's whole route
// promised, since the route on from any of its turns is one the search from there could take. On the lab's kind
// of map and on per-tile noise; every other pair starts outside the box round its goal (decision 447).
auto a_walk_stopping_at_any_turn_arrives_for_no_more(const Land& map, std::uint32_t seed, int pairs) -> void {
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    constexpr auto half = static_cast<std::int32_t>(loum::mosaic::box_half);
    int routes = 0;
    int by_portals = 0;
    int stopped_short = 0;
    bool arrives = true;
    bool never_dearer = true;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends =
            pair % 2 == 0 ? two_near_tiles(map, random, 1, half) : two_near_tiles(map, random, half + 1, map.width - 1);
        const Cost whole = route_cost(tables, search, ends[0], ends[1]);
        if (whole < 0) { continue; }
        ++routes;
        by_portals += search.boxed().right < search.boxed().left ? 1 : 0;
        const Cost cheapest = cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        const Cost walked = walked_stopping(map, tables, search, ends[0], ends[1], random, stopped_short);
        arrives = arrives && walked >= cheapest;
        never_dearer = never_dearer && walked <= whole;
    }
    check(routes > pairs / 2, "Most pairs have a route.");
    constexpr int quarter = 4;
    check(by_portals >= routes / quarter, "A quarter of them at least are the portals' routes.");
    check(stopped_short > routes, "Walkers stopped short of an answer's last turn, more than once a walk.");
    check(arrives, "Stopping at any turn and asking on, a unit arrives by straight walks.");
    check(never_dearer, "And for no more than its first answer's whole route costs.");
}

auto walks_stopping_at_any_turn_arrive_for_no_more() -> void {
    constexpr std::int32_t side = 150;
    constexpr std::uint32_t seed = 31;
    constexpr int pairs = 80;
    constexpr std::int32_t fine = 64;
    constexpr std::uint32_t four = 4;
    constexpr std::uint32_t shut = 10;
    a_walk_stopping_at_any_turn_arrives_for_no_more(synthetic(side, seed, fine), seed, pairs);
    a_walk_stopping_at_any_turn_arrives_for_no_more(per_tile_noise(side, side, four, shut, seed), seed, pairs);
}

// A map whose tiles are each drawn alone, as Messy's throwaway generator draws its own (decision 412): grass,
// costing 1, on 60 in a hundred, dirt, 2, on 25, and on the other 15 a tile nothing crosses. Its pieces are a few
// tiles wide, and its short routes the Mosaic's dearest (decision 436).
[[nodiscard]] auto tile_by_tile(std::int32_t side, std::uint32_t seed) -> Land {
    constexpr std::uint32_t hundred = 100;
    constexpr std::uint32_t grass = 60;
    constexpr std::uint32_t dirt = 85;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same map on every run
    Land made{.width = side, .height = side, .costs = {}};
    made.costs.resize(static_cast<std::size_t>(side) * static_cast<std::size_t>(side));
    for (std::uint8_t& tile : made.costs) {
        const std::uint32_t roll = draw(random, hundred);
        tile = 0;
        if (roll < dirt) { tile = roll < grass ? 1 : 2; }
    }
    return made;
}

// Decision 447 keeps decision 415's contract: a short route searched in its box is still walked turn by turn, and a
// unit asking on from the last turn it was given, or from each, arrives for no more than its first answer's whole
// route promised, never dearer and never lost: every turn of a box's route is in the same box round the goal, so
// asking again searches the same box. So does one that starts outside the box, on the portals' route, and asks on
// once inside it. And where the portals weren't searched, the box's route being sure to cost no more than any
// leaving the box (`outside`), it is the cheapest there is, a plain Dijkstra's.
auto short_routes_are_walked_for_no_more_than_promised(const Land& map, std::uint32_t seed, int pairs) -> void {
    constexpr std::size_t walker_room = 8;
    constexpr auto half = static_cast<std::int32_t>(loum::mosaic::box_half);
    constexpr int across_every = 5;
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp)
    int routes = 0;
    int boxed = 0;
    int skipped = 0;
    bool skipped_cheapest = true;
    int dearer = 0;
    int lost = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        // One pair in five starts outside the box and ends in it.
        const bool across = pair % across_every == across_every - 1;
        const std::array<Leaf, 2> ends =
            across ? two_near_tiles(map, random, half + 1, 2 * half) : two_near_tiles(map, random, 1, half);
        const Cost whole = route_cost(tables, search, ends[0], ends[1]);
        if (whole < 0) { continue; }
        ++routes;
        boxed += search.boxed().right >= search.boxed().left ? 1 : 0;
        if (!search.portals_searched()) {
            ++skipped;
            skipped_cheapest = skipped_cheapest && whole == cost_to(dijkstra(map, ends[0], ends[1], anywhere), ends[1]);
        }
        const Cost by_eight = walked(map, tables, search, ends[0], ends[1], walker_room);
        const Cost by_one = walked(map, tables, search, ends[0], ends[1], 1);
        lost += by_eight < 0 || by_one < 0 ? 1 : 0;
        dearer += by_eight > whole || by_one > whole ? 1 : 0;
    }
    check(routes > pairs / 2 && boxed > routes / 2, "Most pairs have a route, most of them the box's.");
    check(skipped > 0 && skipped < boxed, "The portals are searched for some box answers and not for others.");
    check(skipped_cheapest, "A box answer for which the portals weren't searched is the cheapest route there is.");
    check(lost == 0, "Asking on from turn to turn, a unit arrives by straight walks.");
    check(dearer == 0, "And for no more than its first answer's whole route costs.");
}

// How many short pairs a map's contract run walks: the 10,000 #141 asks for where the build is optimised, a tenth
// under AddressSanitizer and a fiftieth unoptimised, each map's run its own process (main.cpp, NativeTests.cs).
#ifdef __SANITIZE_ADDRESS__
constexpr int contract_pairs = 1000;
#elif defined(__has_feature)
#if __has_feature(address_sanitizer)
constexpr int contract_pairs = 1000;
#elif defined(__OPTIMIZE__)
constexpr int contract_pairs = 10000;
#else
constexpr int contract_pairs = 200;
#endif
#elif defined(__OPTIMIZE__) || (defined(NDEBUG) && defined(_MSC_VER))
constexpr int contract_pairs = 10000;
#else
constexpr int contract_pairs = 200;
#endif
constexpr std::int32_t contract_side = 256;
constexpr std::uint32_t contract_seed = 436;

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

// The hash is the tables' (decisions 428 and 430): the same from two builds of one map, and another's as soon as a
// tile's cost is. (The build is one thread's: the same across thread counts is #166's, once it splits.)
auto two_builds_of_a_map_hash_alike() -> void {
    constexpr std::int32_t side = 200;
    constexpr std::uint32_t seed = 9;
    constexpr std::int32_t fine = 64;
    Land map = synthetic(side, seed, fine);
    const auto length = static_cast<std::int64_t>(map.costs.size());
    // What a mosaic of `costs` hashes to through the ABI; 0 when a call is refused.
    const auto hashed = [&](const std::vector<std::uint8_t>& costs) -> std::uint64_t {
        loum_mosaic made = 0;
        std::uint64_t hash = 0;
        bool held = plain_mosaic(side, side, 1, costs.data(), length, 1, &made) == LOUM_OK;
        held = held && loum_mosaic_tables_hash(made, 0, &hash) == LOUM_OK;
        held = loum_mosaic_free(made) == LOUM_OK && held;
        return held ? hash : 0;
    };
    const std::uint64_t one = hashed(map.costs);
    const std::uint64_t again = hashed(map.costs);
    const std::size_t changed = map.costs.size() / 2;
    map.costs[changed] = map.costs[changed] == 1 ? 2 : 1;
    const std::uint64_t other = hashed(map.costs);
    check(one != 0 && other != 0, "Three mosaics made, hashed and freed.");
    check(one == again, "Two builds of one map hash alike.");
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

// True when two hierarchies hold the same tables: the hash a route's tables are compared by (decision 428), each
// tile's worked out again from the tables as they stand and as each keeps it; and what that hash leaves out,
// being built from what it holds: each leaf's piece, each node's leaf and its edges by the nodes' numbers, each
// piece's region and reach, and the regions' tree.
[[nodiscard]] auto same_tables(const Hierarchy& left, const Hierarchy& right) -> bool {
    const std::uint64_t again = left.hashed_again();
    bool same = left.hash() == right.hash() && again == right.hashed_again() && left.hash() == again &&
                left.storages() == right.storages() && left.pieces() == right.pieces() &&
                left.nodes() == right.nodes() && left.portals() == right.portals() &&
                left.region_count() == right.region_count() && left.tree_nodes() == right.tree_nodes() &&
                left.width() == right.width() && left.height() == right.height();
    constexpr Spot corner{.across = 0, .down = 0};
    constexpr Spot off{.across = 3, .down = 1};
    same = same && left.least_left(corner, off) == right.least_left(corner, off);
    const auto leaves = static_cast<Leaf>(std::int64_t{left.width()} * left.height());
    for (Leaf leaf = 0; same && leaf < leaves; ++leaf) {
        same = left.piece(leaf) == right.piece(leaf) && left.node(leaf) == right.node(leaf) &&
               left.cost(leaf) == right.cost(leaf);
    }
    for (std::size_t node = 0; same && node < left.nodes(); ++node) {
        const auto number = static_cast<loum::mosaic::Node>(node);
        same = left.leaf(number) == right.leaf(number) &&
               std::ranges::equal(left.edges(number), right.edges(number),
                                  [](const loum::mosaic::Edge& one, const loum::mosaic::Edge& other) noexcept -> bool {
                                      return one.to == other.to && one.cost == other.cost;
                                  });
    }
    for (std::size_t piece = 0; same && piece < left.pieces(); ++piece) {
        const auto number = static_cast<Piece>(piece);
        same = left.region(number) == right.region(number) && left.reach(number) == right.reach(number);
    }
    for (std::size_t node = 0; same && node < left.tree_nodes(); ++node) {
        same =
            left.tree_parent(node) == right.tree_parent(node) && left.tree_altitude(node) == right.tree_altitude(node);
    }
    return same;
}

// The tiles of the rectangle `columns` by `rows` from (`across`, `down`) of `map` given `costs`, one each, row by
// row; and the same edit made of `tables`, which were `map`'s.
auto edit(Land& map, Hierarchy& tables, Spot first, std::int32_t columns, std::int32_t rows,
          std::span<const std::uint8_t> costs) -> void {
    for (std::int32_t row = 0; row < rows; ++row) {
        for (std::int32_t column = 0; column < columns; ++column) {
            const auto given =
                (static_cast<std::size_t>(row) * static_cast<std::size_t>(columns)) + static_cast<std::size_t>(column);
            const auto place = (static_cast<std::size_t>(first.down + row) * static_cast<std::size_t>(map.width)) +
                               static_cast<std::size_t>(first.across + column);
            if (given < costs.size() && place < map.costs.size()) { map.costs[place] = costs[given]; }
        }
    }
    tables.edit(first, columns, rows, costs, loum::mosaic::Layout::Changed{});
}

// A stretch of a row of `map`, twenty tiles at the most, with nothing crossed at either end of it, whose walling
// cuts the tile above its middle from the tile below: a corridor a wall seals. Its first tile and its length; no
// tile when the map has none.
struct Corridor {
    Leaf first = no_tile;
    std::int32_t length = 0;
};

// True when straight steps lead from `from` to `goal` over tiles of `map` something crosses: a flood, which is
// what a walker reaches (`reach_labels_are_the_floods_components`), and cheaper here than a search a candidate.
[[nodiscard]] auto joined(const Land& map, Leaf from, Leaf goal) -> bool {
    constexpr std::size_t straight = 4;
    std::vector<std::uint8_t> seen(map.costs.size(), 0);
    std::vector<Leaf> open{from};
    while (!open.empty()) {
        const Leaf tile = open.back();
        open.pop_back();
        if (tile == goal) { return true; }
        for (std::size_t way = 0; way < straight; ++way) {
            const std::int64_t across = (tile % map.width) + ways[way][0];
            const std::int64_t down = (tile / map.width) + ways[way][1];
            const auto next = static_cast<std::size_t>((down * map.width) + across);
            if (cost_of(map, across, down) == 0 || next >= seen.size() || seen[next] != 0) { continue; }
            seen[next] = 1;
            open.push_back(static_cast<Leaf>(next));   // I2: a tile of the map
        }
    }
    return false;
}

[[nodiscard]] auto corridor(const Land& map) -> Corridor {
    constexpr std::int32_t widest = 20;
    constexpr std::int32_t narrowest = 3;
    for (std::int32_t down = 1; down + 1 < map.height; ++down) {
        for (std::int32_t across = 1; across < map.width; ++across) {
            if (cost_of(map, across - 1, down) != 0 || cost_of(map, across, down) == 0) { continue; }
            std::int32_t length = 0;
            while (cost_of(map, across + length, down) != 0) { ++length; }
            const std::int32_t middle = across + (length / 2);
            if (length < narrowest || length > widest || cost_of(map, middle, down - 1) == 0 ||
                cost_of(map, middle, down + 1) == 0) {
                continue;
            }
            const Leaf above = ((down - 1) * map.width) + middle;
            const Leaf below = ((down + 1) * map.width) + middle;
            Land walled = map;
            const Leaf start = (down * map.width) + across;
            for (std::int32_t tile = 0; tile < length; ++tile) {
                const auto place = static_cast<std::size_t>(start) + static_cast<std::size_t>(tile);
                if (place < walled.costs.size()) { walled.costs[place] = 0; }
            }
            if (!joined(walled, above, below)) {
                return Corridor{.first = (down * map.width) + across, .length = length};
            }
        }
    }
    return Corridor{};
}

// A tile in the middle of a piece: it and every tile two or fewer from it cost the same, and all are well inside
// one storage tile. No tile when the map has none.
[[nodiscard]] auto mid_piece(const Land& map) -> Leaf {
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    constexpr std::int32_t margin = 8;
    constexpr std::int32_t around = 2;
    for (std::int32_t down = margin; down + margin < map.height; ++down) {
        for (std::int32_t across = margin; across + margin < map.width; ++across) {
            if (across % storage < margin || across % storage >= storage - margin || down % storage < margin ||
                down % storage >= storage - margin || cost_of(map, across, down) == 0) {
                continue;
            }
            bool level = true;
            for (std::int32_t row = -around; row <= around; ++row) {
                for (std::int32_t column = -around; column <= around; ++column) {
                    level = level && cost_of(map, across + column, down + row) == cost_of(map, across, down);
                }
            }
            if (level) { return (down * map.width) + across; }
        }
    }
    return no_tile;
}

// Decisions 430 and 432, the lab's two edits on a map as the lab drew its own: a wall of twenty tiles at the most
// sealing a corridor, and a trunk in the middle of a piece, each then undone, the wall pulled down and the trunk
// felled. After each the tables are a fresh build's of the map as it then is, and after the undoing the first
// build's own. The wall parts what a walker reaches; the trunk, away from any border, rebuilds its one tile.
auto the_labs_edits_leave_a_fresh_builds_tables() -> void {
    constexpr std::int32_t side = 128;   // two storage tiles by two: small, the debug build runs these unoptimised
    constexpr std::uint32_t seed = 11;
    constexpr std::int32_t cell = 32;
    Land map = synthetic(side, seed, cell);
    const Hierarchy first{side, side, map.costs};
    Hierarchy tables{side, side, map.costs};
    check(same_tables(tables, first) && tables.rebuilt().tiles == 0, "Two builds alike, and nothing rebuilt yet.");

    const Corridor sealed = corridor(map);
    check(sealed.first != no_tile, "The map has a corridor a wall seals.");
    const Spot wall_first{.across = sealed.first % side, .down = sealed.first / side};
    const Leaf above = sealed.first - side + (sealed.length / 2);
    const Leaf below = sealed.first + side + (sealed.length / 2);
    check(tables.reach(tables.piece(above)) == tables.reach(tables.piece(below)), "Open, it joins its two ends.");
    const auto length = static_cast<std::size_t>(sealed.length);
    std::vector<std::uint8_t> open(length);
    for (std::size_t tile = 0; tile < length; ++tile) {
        open[tile] = map.costs[static_cast<std::size_t>(sealed.first) + tile];
    }
    const std::vector<std::uint8_t> shut(length, 0);
    edit(map, tables, wall_first, sealed.length, 1, shut);
    check(same_tables(tables, Hierarchy{side, side, map.costs}), "Walled: a fresh build's tables.");
    check(tables.reach(tables.piece(above)) != tables.reach(tables.piece(below)), "And its two ends are parted.");
    constexpr std::int32_t one_tile_and_those_round_it = 9;
    check(tables.rebuilt().tiles >= 1 && tables.rebuilt().tiles <= one_tile_and_those_round_it,
          "A wall inside one storage tile rebuilds it and no more than the tiles round it.");
    edit(map, tables, wall_first, sealed.length, 1, open);
    check(same_tables(tables, first), "The wall pulled down: the first build's tables.");

    const Leaf trunk = mid_piece(map);
    check(trunk != no_tile, "The map has a tile in the middle of a piece.");
    const Spot trunk_spot{.across = trunk % side, .down = trunk / side};
    const std::array<std::uint8_t, 1> standing = {0};
    const std::array<std::uint8_t, 1> felled = {map.costs[static_cast<std::size_t>(trunk)]};
    edit(map, tables, trunk_spot, 1, 1, standing);
    check(same_tables(tables, Hierarchy{side, side, map.costs}), "A trunk standing: a fresh build's tables.");
    check(tables.rebuilt().tiles == 1 && tables.piece(trunk) == no_piece, "One storage tile rebuilt, for one tile.");
    edit(map, tables, trunk_spot, 1, 1, standing);
    check(tables.rebuilt().tiles == 0, "The same costs again rebuild nothing.");
    edit(map, tables, trunk_spot, 1, 1, felled);
    check(same_tables(tables, first), "The trunk felled: the first build's tables.");
}

// Decision 430: after any sequence of edits the tables are a fresh build's. Rectangles drawn on a map of several
// costs that isn't a whole number of storage tiles, each given one cost or a cost a tile, 0 among them; one in
// two is drawn across a storage tile's edge, where an edit moves portals, and with them the nodes of the tiles on
// both sides and the numbers of every node after them. Then the rectangles a draw seldom gives: across the corner
// four storage tiles meet at, along the map's last row and column, the whole map shut, and the whole map as it
// began. A few edits on a small map, each against a fresh build compared table by table: the many, on larger
// maps, are C#'s (MosaicTests), which compares what the ABI gives and isn't held to this run's minute.
auto edits_one_after_another_leave_a_fresh_builds_tables() -> void {
    constexpr std::int32_t side = 80;   // two storage tiles by two, the second of each 16 tiles: small, as above
    constexpr std::uint32_t seed = 5;
    constexpr std::int32_t cell = 16;
    constexpr int edits = 10;
    constexpr std::uint32_t widest = 10;
    constexpr std::uint32_t costs_drawn = 4;
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    constexpr int quarter = 4;
    Land map = synthetic(side, seed, cell);
    const Land began = map;
    Hierarchy tables{side, side, map.costs};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same edits on every run
    // Where a rectangle `length` long starts along one axis: anywhere, or so that it lies across a storage
    // tile's edge, or against it on either side.
    const auto start = [&](std::int32_t length, bool at_an_edge) -> std::int32_t {
        const auto anywhere_along =
            static_cast<std::int32_t>(draw(random, static_cast<std::uint32_t>(side - length + 1)));
        if (!at_an_edge) { return anywhere_along; }
        const std::int32_t edge = storage;   // the one the map has along each axis
        const auto before = static_cast<std::int32_t>(draw(random, static_cast<std::uint32_t>(length + 1)));
        return std::clamp(edge - before, 0, side - length);
    };
    bool same = true;
    std::int64_t rebuilt = 0;
    std::int64_t renumbered = 0;
    for (int made = 0; made < edits; ++made) {
        const auto columns = static_cast<std::int32_t>(draw(random, widest) + 1);
        const auto rows = static_cast<std::int32_t>(draw(random, widest) + 1);
        const bool on_an_edge = made % 2 == 1;
        const Spot first{.across = start(columns, on_an_edge), .down = start(rows, on_an_edge && made % quarter == 1)};
        std::vector<std::uint8_t> costs(static_cast<std::size_t>(columns) * static_cast<std::size_t>(rows));
        const bool one_cost = draw(random, 2) == 0;
        const auto only = static_cast<std::uint8_t>(draw(random, costs_drawn));
        for (std::uint8_t& cost : costs) {
            cost = one_cost ? only : static_cast<std::uint8_t>(draw(random, costs_drawn));
        }
        const std::size_t nodes_before = tables.nodes();
        edit(map, tables, first, columns, rows, costs);
        rebuilt += tables.rebuilt().tiles;
        renumbered += tables.nodes() != nodes_before ? 1 : 0;
        same = same && same_tables(tables, Hierarchy{side, side, map.costs});
    }
    check(same, "After each of ten edits, a fresh build's tables.");
    check(rebuilt >= edits / 2, "And the edits did rebuild tiles.");
    check(renumbered >= edits / quarter, "One in four at least changed how many nodes there are.");

    constexpr std::int32_t corner = LOUM_MOSAIC_TILE - 2;
    constexpr std::int32_t across_corner = 4;
    const std::vector<std::uint8_t> block(static_cast<std::size_t>(across_corner) * across_corner, 0);
    edit(map, tables, Spot{.across = corner, .down = corner}, across_corner, across_corner, block);
    check(same_tables(tables, Hierarchy{side, side, map.costs}),
          "A block across the corner four storage tiles meet at.");
    check(tables.rebuilt().tiles >= across_corner, "Which rebuilds the four.");
    const std::vector<std::uint8_t> strip(static_cast<std::size_t>(side), 2);
    edit(map, tables, Spot{.across = 0, .down = side - 1}, side, 1, strip);
    check(same_tables(tables, Hierarchy{side, side, map.costs}), "The map's last row.");
    edit(map, tables, Spot{.across = side - 1, .down = 0}, 1, side, strip);
    check(same_tables(tables, Hierarchy{side, side, map.costs}), "Its last column.");
    const std::vector<std::uint8_t> nothing(map.costs.size(), 0);
    edit(map, tables, Spot{.across = 0, .down = 0}, side, side, nothing);
    check(same_tables(tables, Hierarchy{side, side, map.costs}) && tables.pieces() == 0 && tables.nodes() == 0,
          "The whole map shut: no piece, no node.");
    edit(map, tables, Spot{.across = 0, .down = 0}, side, side, began.costs);
    check(same_tables(tables, Hierarchy{side, side, began.costs}), "And the whole map as it began.");
}

// Every table of `left` and `right` alike: what `same_tables` compares, and outright what it reads only through
// the whole hash: each storage tile's hash, worked out again from its tables, and each portal's two leaves.
[[nodiscard]] auto same_every_table(const Hierarchy& left, const Hierarchy& right) -> bool {
    if (!same_tables(left, right)) { return false; }   // the sides and the counts below among them
    std::vector<std::uint64_t> left_hashes(left.storages());
    std::vector<std::uint64_t> right_hashes(right.storages());
    left.hashes_into(left_hashes);
    right.hashes_into(right_hashes);
    std::vector<std::int64_t> left_portals(left.portals() * 2);
    std::vector<std::int64_t> right_portals(right.portals() * 2);
    left.portals_into(left_portals);
    right.portals_into(right_portals);
    return left_hashes == right_hashes && left_portals == right_portals;
}

// A map of `width` by `height` in blotches `blob` tiles a side, each a cost drawn from 0 to 3, 0 crossed by
// nothing, and one tile in `noise` drawn on its own.
[[nodiscard]] auto blotched(std::int32_t width, std::int32_t height, std::int32_t blob, std::uint32_t noise,
                            std::mt19937& random) -> Land {
    constexpr std::uint32_t costs_drawn = 4;
    const std::size_t across = static_cast<std::size_t>(width / blob) + 1;
    const std::size_t down = static_cast<std::size_t>(height / blob) + 1;
    std::vector<std::uint8_t> blotches(across * down);
    for (std::uint8_t& cost : blotches) { cost = static_cast<std::uint8_t>(draw(random, costs_drawn)); }
    Land made{.width = width, .height = height, .costs = {}};
    made.costs.resize(static_cast<std::size_t>(width) * static_cast<std::size_t>(height));
    for (std::int32_t row = 0; row < height; ++row) {
        for (std::int32_t column = 0; column < width; ++column) {
            const std::size_t blotch =
                (static_cast<std::size_t>(row / blob) * across) + static_cast<std::size_t>(column / blob);
            const auto place =
                (static_cast<std::size_t>(row) * static_cast<std::size_t>(width)) + static_cast<std::size_t>(column);
            std::uint8_t cost = blotch < blotches.size() ? blotches[blotch] : std::uint8_t{0};   // I1
            if (draw(random, noise) == 0) { cost = static_cast<std::uint8_t>(draw(random, costs_drawn)); }
            if (place < made.costs.size()) { made.costs[place] = cost; }
        }
    }
    return made;
}

// A rectangle of tiles an edit gives costs to: its first tile and its sides.
struct Rectangle {
    Spot first;
    std::int32_t columns = 0;
    std::int32_t rows = 0;
};

// How long a rectangle drawn at random is along an axis `side` long: up to twelve tiles, or one draw in eight the
// whole axis.
[[nodiscard]] auto length_along(std::int32_t side, std::mt19937& random) -> std::int32_t {
    constexpr std::uint32_t widest = 12;
    constexpr std::uint32_t whole_axis = 8;
    if (draw(random, whole_axis) == 0) { return side; }
    return std::min(side, static_cast<std::int32_t>(draw(random, widest) + 1));   // I2: below 13
}

// Where a rectangle `length` long starts along an axis `side` long: anywhere, or, one draw in two where the axis
// has a storage tile's edge, against one of them or across it.
[[nodiscard]] auto start_along(std::int32_t side, std::int32_t length, std::mt19937& random) -> std::int32_t {
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    if (side > storage && draw(random, 2) == 0) {
        const auto edges = static_cast<std::uint32_t>((side - 1) / storage);
        const auto edge = storage * static_cast<std::int32_t>(draw(random, edges) + 1);   // I2: below the side
        const auto before = static_cast<std::int32_t>(draw(random, static_cast<std::uint32_t>(length + 1)));
        return std::clamp(edge - before, 0, side - length);
    }
    return static_cast<std::int32_t>(draw(random, static_cast<std::uint32_t>(side - length + 1)));
}

// Where a rectangle `length` long starts along an axis to lie against or across the storage tiles' first edge,
// a tile off it at the most: where the steps a diagonal's cost reads cross from one storage tile to another.
[[nodiscard]] auto start_by_edge(std::int32_t side, std::int32_t length, std::mt19937& random) -> std::int32_t {
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    const auto off = static_cast<std::int32_t>(draw(random, static_cast<std::uint32_t>(length + 3)));
    return std::clamp(storage - length - 1 + off, 0, side - length);
}

// A rectangle of `map` drawn at random: one in two, where the map has storage tiles both ways, by the corner
// four storage tiles meet at, where an edit reaches the most tiles round it: one of the four tiles round it alone,
// which tells apart the tiles an edit reads again (as `an_edit_at_a_storage_tiles_corner_reaches_the_tiles_round_it`
// does), or a rectangle of one to three tiles a side beside it.
[[nodiscard]] auto drawn_rectangle(const Land& map, std::mt19937& random) -> Rectangle {
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    constexpr std::uint32_t by_a_corner = 3;
    if (map.width > storage && map.height > storage && draw(random, 2) == 0) {
        if (draw(random, 2) == 0) {
            const auto across = storage - 1 + static_cast<std::int32_t>(draw(random, 2));
            const auto down = storage - 1 + static_cast<std::int32_t>(draw(random, 2));
            return Rectangle{.first = Spot{.across = across, .down = down}, .columns = 1, .rows = 1};
        }
        const auto columns = static_cast<std::int32_t>(draw(random, by_a_corner) + 1);   // I2: below 4
        const auto rows = static_cast<std::int32_t>(draw(random, by_a_corner) + 1);
        const std::int32_t across = start_by_edge(map.width, columns, random);
        const std::int32_t down = start_by_edge(map.height, rows, random);
        return Rectangle{.first = Spot{.across = across, .down = down}, .columns = columns, .rows = rows};
    }
    const std::int32_t columns = length_along(map.width, random);
    const std::int32_t rows = length_along(map.height, random);
    const std::int32_t across = start_along(map.width, columns, random);
    const std::int32_t down = start_along(map.height, rows, random);
    return Rectangle{.first = Spot{.across = across, .down = down}, .columns = columns, .rows = rows};
}

// The costs an edit of `rectangle` gives, row by row, drawn at random: one cost for all, a cost a tile, or those
// `began`, the map as it began, had there.
[[nodiscard]] auto drawn_costs(const Land& began, const Rectangle& rectangle, std::mt19937& random)
    -> std::vector<std::uint8_t> {
    constexpr std::uint32_t costs_drawn = 4;
    constexpr std::uint32_t one_cost = 0;
    constexpr std::uint32_t a_cost_a_tile = 1;
    const std::uint32_t fill = draw(random, 3);
    const auto only = static_cast<std::uint8_t>(draw(random, costs_drawn));
    std::vector<std::uint8_t> costs;
    costs.reserve(static_cast<std::size_t>(rectangle.columns) * static_cast<std::size_t>(rectangle.rows));
    for (std::int32_t row = 0; row < rectangle.rows; ++row) {
        for (std::int32_t column = 0; column < rectangle.columns; ++column) {
            const auto place =
                (static_cast<std::size_t>(rectangle.first.down + row) * static_cast<std::size_t>(began.width)) +
                static_cast<std::size_t>(rectangle.first.across + column);
            if (fill == one_cost) {
                costs.push_back(only);
            } else if (fill == a_cost_a_tile) {
                costs.push_back(static_cast<std::uint8_t>(draw(random, costs_drawn)));
            } else {
                costs.push_back(place < began.costs.size() ? began.costs[place] : std::uint8_t{0});   // I1
            }
        }
    }
    return costs;
}

// Decision 430 at random, so the sanitized build runs through more than the edits chosen by hand above: three
// maps whose sides aren't whole numbers of storage tiles, of two storage tiles by one, one by three and two by
// two, each edited forty times by a rectangle of any size up to a whole row, column or map, anywhere or against or
// across a storage tile's edge, or by the corner four storage tiles meet at, given one cost, a cost a tile or the
// costs it began with; after each edit, every table against a fresh build's of the map as it then is. Seeded, so
// the same edits on every run; small, so the debug build runs it unoptimised in about 2.5 s of `NativeTests`'
// minute (four maps up to three storage tiles by two took 14 s there). With this seed it fails when the
// tiles west, north-west or north are dropped from those an edit reads again, or east or south from those a
// changed portal stands on; the tests above tell the rest apart.
auto random_edits_leave_a_fresh_builds_tables() -> void {
    constexpr std::array<std::array<std::int32_t, 2>, 3> sides = {{{70, 20}, {7, 130}, {66, 66}}};
    constexpr int edits = 40;
    constexpr std::uint32_t seed = 17;
    constexpr std::uint32_t blob_sizes = 3;   // blotches of 4, 8 or 16 tiles a side
    constexpr std::int32_t least_blob = 4;
    constexpr std::uint32_t noise = 40;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same edits on every run
    bool same = true;
    std::int64_t rebuilding = 0;   // the edits that rebuilt a storage tile: those that changed a cost
    std::int64_t made = 0;
    for (const auto& [width, height] : sides) {
        const std::int32_t blob = least_blob << draw(random, blob_sizes);
        Land map = blotched(width, height, blob, noise, random);
        const Land began = map;
        Hierarchy tables{map.width, map.height, map.costs};
        for (int each = 0; each < edits && same; ++each) {
            const Rectangle drawn = drawn_rectangle(map, random);
            const std::vector<std::uint8_t> costs = drawn_costs(began, drawn, random);
            edit(map, tables, drawn.first, drawn.columns, drawn.rows, costs);
            rebuilding += tables.rebuilt().tiles > 0 ? 1 : 0;
            ++made;
            same = same_every_table(tables, Hierarchy{map.width, map.height, map.costs});
        }
    }
    check(same, "After each of a hundred and twenty edits at random, a fresh build's tables, every one.");
    check(made == edits * static_cast<std::int64_t>(sides.size()), "Every edit made, none stopped by a mismatch.");
    check(rebuilding >= made / 2, "And one edit in two at least did rebuild tiles.");
}

// What an edit reaches (mosaic.cpp, `readers`): a diagonal step's cost counts the two tiles beside it, so one
// tile at a storage tile's corner changes steps that neither start nor end in its storage tile, and portals held
// by the tiles round it. On a map of one cost two storage tiles a side, each of the four tiles round the corner
// where the four storage tiles meet is shut, made dear and put back, one at a time: after each, a fresh build's
// tables.
auto an_edit_at_a_storage_tiles_corner_reaches_the_tiles_round_it() -> void {
    constexpr std::int32_t storage = LOUM_MOSAIC_TILE;
    constexpr std::int32_t side = storage + 16;   // two storage tiles by two: the one corner four meet at
    constexpr std::array<std::uint8_t, 3> given = {0, 2, 1};
    constexpr std::int32_t round_a_corner = 4;
    Land map{.width = side, .height = side, .costs = {}};
    map.costs.assign(static_cast<std::size_t>(side) * static_cast<std::size_t>(side), 1);
    const Hierarchy first{side, side, map.costs};
    Hierarchy tables{side, side, map.costs};
    bool same = true;
    for (std::int32_t corner_down = storage; corner_down < side; corner_down += storage) {
        for (std::int32_t corner_across = storage; corner_across < side; corner_across += storage) {
            for (std::int32_t tile = 0; tile < round_a_corner; ++tile) {
                const Spot spot{.across = corner_across - 1 + (tile % 2), .down = corner_down - 1 + (tile / 2)};
                for (const std::uint8_t cost : given) {
                    const std::array<std::uint8_t, 1> one = {cost};
                    edit(map, tables, spot, 1, 1, one);
                    same = same && same_tables(tables, Hierarchy{side, side, map.costs});
                }
            }
        }
    }
    check(same, "After each tile round each corner is shut, made dear and put back, a fresh build's tables.");
    check(same_tables(tables, first), "And at the end, the first build's.");
    // Along an edge, off the corner: a tile of a storage tile's first row, and one of another's last column.
    constexpr std::int32_t along = storage + 8;
    for (const Spot spot : {Spot{.across = along, .down = storage}, Spot{.across = storage - 1, .down = along}}) {
        for (const std::uint8_t cost : given) {
            const std::array<std::uint8_t, 1> one = {cost};
            edit(map, tables, spot, 1, 1, one);
            same = same && same_tables(tables, Hierarchy{side, side, map.costs});
        }
    }
    check(same, "And after each tile against an edge is.");
}

// Decision 432: a search state is made to fit the tables an edit left, with nothing remembered, and then answers
// as a state made for a fresh build does. A map open over two storage tiles and shut elsewhere has the few nodes
// of their one border; scattered all over with tiles nothing crosses it has many times more, so the state grows;
// and the route it remembered before is of nodes numbered otherwise. So after the edit it's asked the same goal
// again from the leaf each of that route's nodes' numbers now names: what a state that still remembered would
// answer from the old route, and a state that fits answers as a fresh one.
auto a_search_state_fits_the_tables_an_edit_left() -> void {
    constexpr std::int32_t side = 130;   // wide: two storage tiles and two columns more
    constexpr std::int32_t tall = 66;    // one storage tile and two rows more
    constexpr std::uint32_t seed = 21;
    constexpr std::uint32_t shut = 18;
    constexpr int pairs = 12;
    constexpr std::size_t room = 8;
    constexpr std::size_t open_columns = std::size_t{2} * LOUM_MOSAIC_TILE;
    constexpr std::size_t open_rows = LOUM_MOSAIC_TILE;
    const Land busy = scattered(side, tall, shut, seed);
    Land map{.width = side, .height = tall, .costs = std::vector<std::uint8_t>(busy.costs.size(), 0)};
    for (std::size_t tile = 0; tile < map.costs.size(); ++tile) {
        const bool open =
            tile % static_cast<std::size_t>(side) < open_columns && tile / static_cast<std::size_t>(side) < open_rows;
        map.costs[tile] = open ? 1 : 0;
    }
    const Land began = map;
    Hierarchy tables{side, tall, map.costs};
    Search search{sizes_of(tables)};
    const std::size_t few = tables.nodes();
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same pairs on every run
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        static_cast<void>(route_cost(tables, search, ends[0], ends[1]));   // E3: asked to be remembered, no more
    }
    // The route remembered when the edit comes: across the two tiles' border, to a goal the edit leaves open.
    constexpr Leaf row = 30;
    constexpr Leaf start_column = 10;
    constexpr Leaf goal_column = 100;
    constexpr Leaf start = (row * side) + start_column;
    Leaf kept_goal = (row * side) + goal_column;
    while (cost_of(busy, kept_goal % side, kept_goal / side) == 0) { ++kept_goal; }
    const std::vector<std::int64_t> remembered =
        whole_route(tables, search, centre(side, start), centre(side, kept_goal));
    std::vector<loum::mosaic::Node> kept;   // the nodes it goes by, as they were numbered
    for (std::size_t turn = 0; turn + 2 < remembered.size(); turn += 2) {
        const auto leaf = static_cast<Leaf>(((remembered[turn + 1] / milli) * side) + (remembered[turn] / milli));
        if (tables.node(leaf) != loum::mosaic::no_node) { kept.push_back(tables.node(leaf)); }
    }
    check(kept.size() >= 2, "The route remembered goes by a portal's two sides.");
    edit(map, tables, Spot{.across = 0, .down = 0}, side, tall, busy.costs);
    check(tables.nodes() > few * 2, "The edit made many more nodes.");
    search.fit(sizes_of(tables));
    const Hierarchy fresh{side, tall, map.costs};
    Search unused{sizes_of(fresh)};
    bool same = true;
    int routes = 0;
    int recalled = 0;
    for (const loum::mosaic::Node node : kept) {
        const auto from = static_cast<Leaf>(tables.leaf(node));   // another leaf's node now; a tile of the map
        if (from == kept_goal || tables.reach(tables.piece(from)) != tables.reach(tables.piece(kept_goal))) {
            continue;
        }
        same = same && whole_route(tables, search, centre(side, from), centre(side, kept_goal)) ==
                           whole_route(fresh, unused, centre(side, from), centre(side, kept_goal));
        ++recalled;
    }
    check(recalled >= 1, "A number of the remembered route's nodes names a leaf the goal is reached from.");
    check(same, "Asked the remembered goal from there, it answers as a fresh state: nothing was remembered.");
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<Leaf, 2> ends = two_tiles(map, random);
        const Point from = centre(side, ends[0]);
        const Point goal = centre(side, ends[1]);
        const std::vector<std::int32_t> edited = way_on(tables, search, from, goal, room);
        same = same && edited == way_on(fresh, unused, from, goal, room) &&
               whole_route(tables, search, from, goal) == whole_route(fresh, unused, from, goal);
        routes += edited.empty() ? 0 : 1;
    }
    check(same, "Every way on and every route as a fresh build's, on a state that fits.");
    check(routes > pairs / 2, "And most pairs have a route.");
    // Back to few nodes: the state keeps its room, and still answers as a fresh one.
    edit(map, tables, Spot{.across = 0, .down = 0}, side, tall, began.costs);
    search.fit(sizes_of(tables));
    const Hierarchy again{side, tall, map.costs};
    Search another{sizes_of(again)};
    const Point from = centre(side, 0);
    const Point goal =
        centre(side, static_cast<Leaf>(((open_rows - 1) * static_cast<std::size_t>(side)) + open_columns - 1));
    check(tables.nodes() == few && whole_route(tables, search, from, goal).size() > 1 &&
              whole_route(tables, search, from, goal) == whole_route(again, another, from, goal),
          "Fewer nodes again: the same route as a fresh build's.");
}

// What a spoiled mosaic answers (mosaic.hpp, loum_mosaic.h), which is what an edit that ran out of memory leaves
// of every kind: no leaf crossed, so no piece, no route and no reach; no portal; its hash and its storage tiles'
// 0; and an edit does nothing more to it. Its costs alone still read as they stand. No test can make an edit run
// out of memory, so the state is made here and each promise checked, kind by kind.
auto a_spoiled_mosaic_is_crossed_by_nothing() -> void {
    constexpr std::int32_t width = 70;   // two storage tiles, so there are portals to lose
    constexpr std::int32_t height = 3;
    constexpr std::int32_t kinds = 2;
    constexpr Leaf last = (width * height) - 1;
    const std::vector<std::uint8_t> costs(static_cast<std::size_t>(width) * height * kinds, 1);
    loum::mosaic::Mosaic mosaic{width, height, kinds, costs};
    const auto whole = [&](std::size_t kind) noexcept -> bool {
        return mosaic.with(kind, [&](const Hierarchy& tables) noexcept -> bool {
            return tables.piece(0) != no_piece && tables.hash() != 0 && tables.portals() > 0 &&
                   tables.reach(tables.piece(0)) == tables.reach(tables.piece(last));
        });
    };
    check(whole(0) && whole(1), "Whole, each kind has pieces, a reach, portals and a hash.");
    mosaic.spoil();
    const std::vector<std::uint8_t> dear(static_cast<std::size_t>(kinds), 2);
    mosaic.edit(Spot{.across = 1, .down = 1}, 1, 1, dear, {}, {});
    for (std::size_t kind = 0; kind < static_cast<std::size_t>(kinds); ++kind) {
        const bool nothing = mosaic.with(kind, [&](const Hierarchy& tables) noexcept -> bool {
            Search search{sizes_of(tables)};
            std::array<std::uint64_t, 2> hashes = {1, 1};
            std::array<std::int64_t, 2> portals = {-1, -1};
            std::array<std::uint8_t, 2> read = {0, 0};
            tables.hashes_into(hashes);
            tables.portals_into(portals);
            tables.costs_into(read);
            return tables.piece(0) == no_piece && tables.piece(last) == no_piece &&
                   tables.reach(tables.piece(0)) == no_piece && route_cost(tables, search, 0, last) == -1 &&
                   tables.portals() == 0 && portals[0] == -1 && tables.hash() == 0 && hashes[0] == 0 &&
                   hashes[1] == 0 && tables.rebuilt().tiles == 0 && read[0] == 1 && read[1] == 1;
        });
        check(
            nothing,
            "Spoiled: no piece, reach, route or portal, no hash, nothing rebuilt by an edit; its costs as they stood.");
    }
}

// loum_mosaic_edit through the ABI: a mosaic of two kinds edited holds what one made anew from the edited costs
// does, by its hash, by each storage tile's own and by its costs read back; the last edit's count is its own;
// and every call that can't be answered is refused, changing nothing.
auto the_abi_edits_a_mosaic_as_one_made_anew() -> void {
    constexpr std::int32_t side = 80;
    constexpr std::uint32_t seed = 3;
    constexpr std::int32_t cell = 32;
    constexpr std::int32_t kinds = 2;
    constexpr std::int32_t across = 60;
    constexpr std::int32_t down = 58;
    constexpr std::int32_t columns = 8;
    constexpr std::int32_t rows = 9;
    constexpr std::int32_t storage_tiles = 4;   // eighty tiles a side: two storage tiles by two
    const Land walk = synthetic(side, seed, cell);
    const Land swim = synthetic(side, seed + 1, cell);
    std::vector<std::uint8_t> costs = walk.costs;
    costs.insert(costs.end(), swim.costs.begin(), swim.costs.end());
    const auto length = static_cast<std::int64_t>(costs.size());
    const auto tiles = static_cast<std::size_t>(side) * static_cast<std::size_t>(side);
    // The rectangle: shut to the first kind, costing 3 to the second.
    constexpr std::uint8_t dear = 3;
    std::vector<std::uint8_t> patch(static_cast<std::size_t>(columns) * rows * kinds, 0);
    std::fill(patch.begin() + (std::ptrdiff_t{columns} * rows), patch.end(), dear);
    const auto patch_length = static_cast<std::int64_t>(patch.size());
    loum_mosaic edited = 0;
    bool fine = plain_mosaic(side, side, kinds, costs.data(), length, 2, &edited) == LOUM_OK;
    std::uint64_t before = 0;
    fine = fine && loum_mosaic_tables_hash(edited, 0, &before) == LOUM_OK;
    std::int32_t rebuilt = -1;
    std::int64_t tiles_ns = -1;
    std::int64_t whole_ns = -1;
    fine = fine && loum_mosaic_rebuilt(edited, 0, &rebuilt, &tiles_ns, &whole_ns) == LOUM_OK;
    check(fine && rebuilt == 0 && tiles_ns == 0 && whole_ns == 0, "Made, hashed, and nothing rebuilt yet.");

    // Refused, each for one thing, and nothing changed by any.
    // A mask whose bits run past a tile's 25 sub-tiles, on each of the rectangle's tiles.
    const std::vector<std::uint64_t> past(static_cast<std::size_t>(columns) * static_cast<std::size_t>(rows),
                                          std::uint64_t{1} << 25U);
    const auto past_length = static_cast<std::int64_t>(past.size());
    const auto refused = [&](loum_status status) noexcept -> bool {
        return status == LOUM_BAD_ARGUMENT;
    };
    bool refusals =
        refused(loum_mosaic_edit(edited, across, down, columns, rows, nullptr, patch_length, nullptr, 0, nullptr, 0)) &&
        refused(loum_mosaic_edit(edited, across, down, columns, rows, patch.data(), patch_length, past.data(),
                                 past_length, nullptr, 0)) &&
        refused(
            loum_mosaic_edit(edited, -1, down, columns, rows, patch.data(), patch_length, nullptr, 0, nullptr, 0)) &&
        refused(
            loum_mosaic_edit(edited, across, -1, columns, rows, patch.data(), patch_length, nullptr, 0, nullptr, 0)) &&
        refused(loum_mosaic_edit(edited, across, down, 0, rows, patch.data(), patch_length, nullptr, 0, nullptr, 0)) &&
        refused(
            loum_mosaic_edit(edited, across, down, columns, 0, patch.data(), patch_length, nullptr, 0, nullptr, 0)) &&
        refused(loum_mosaic_edit(edited, side - columns + 1, down, columns, rows, patch.data(), patch_length, nullptr,
                                 0, nullptr, 0)) &&
        refused(loum_mosaic_edit(edited, across, side - rows + 1, columns, rows, patch.data(), patch_length, nullptr, 0,
                                 nullptr, 0)) &&
        refused(loum_mosaic_edit(edited, across, down, columns, rows, patch.data(), patch_length - 1, nullptr, 0,
                                 nullptr, 0));
    std::uint64_t still = 0;
    refusals = refusals && loum_mosaic_tables_hash(edited, 0, &still) == LOUM_OK && still == before;
    check(refusals,
          "A null pointer, a mask past a tile's sub-tiles, a rectangle off the map and a wrong length are refused "
          "whole.");

    fine = loum_mosaic_edit(edited, across, down, columns, rows, patch.data(), patch_length, nullptr, 0, nullptr, 0) ==
           LOUM_OK;
    for (std::int32_t row = 0; row < rows; ++row) {
        for (std::int32_t column = 0; column < columns; ++column) {
            const auto place = (static_cast<std::size_t>(down + row) * static_cast<std::size_t>(side)) +
                               static_cast<std::size_t>(across + column);
            costs[place] = 0;
            costs[tiles + place] = dear;
        }
    }
    loum_mosaic anew = 0;
    fine = fine && plain_mosaic(side, side, kinds, costs.data(), length, 1, &anew) == LOUM_OK;
    bool same = fine;
    for (std::int32_t kind = 0; kind < kinds; ++kind) {
        std::uint64_t left = 0;
        std::uint64_t right = 0;
        same = same && loum_mosaic_tables_hash(edited, kind, &left) == LOUM_OK &&
               loum_mosaic_tables_hash(anew, kind, &right) == LOUM_OK && left == right && left != before;
        std::int32_t count = 0;
        std::int32_t other_count = 0;
        same =
            same && loum_mosaic_storage_hashes(edited, kind, nullptr, 0, &count) == LOUM_OK && count == storage_tiles;
        std::vector<std::uint64_t> mine(static_cast<std::size_t>(count));
        std::vector<std::uint64_t> other(static_cast<std::size_t>(count));
        same = same && loum_mosaic_storage_hashes(edited, kind, mine.data(), count, &count) == LOUM_OK &&
               loum_mosaic_storage_hashes(anew, kind, other.data(), count, &other_count) == LOUM_OK && mine == other &&
               other_count == count;
        std::vector<std::uint8_t> read(tiles);
        same = same && loum_mosaic_costs(edited, kind, read.data(), static_cast<std::int64_t>(tiles)) == LOUM_OK &&
               std::ranges::equal(read, std::span{costs}.subspan(static_cast<std::size_t>(kind) * tiles, tiles));
        same = same && loum_mosaic_rebuilt(edited, kind, &rebuilt, &tiles_ns, &whole_ns) == LOUM_OK && rebuilt >= 1 &&
               tiles_ns > 0 && whole_ns > 0;
    }
    check(same, "Edited: each kind's hash, its storage tiles' and its costs are a mosaic's made anew.");

    // The other calls' refusals.
    std::int32_t count = 0;
    std::uint64_t hash = 0;
    std::vector<std::uint8_t> read(tiles);
    const auto read_length = static_cast<std::int64_t>(tiles);
    check(refused(loum_mosaic_rebuilt(edited, kinds, &rebuilt, &tiles_ns, &whole_ns)) &&
              refused(loum_mosaic_rebuilt(edited, 0, nullptr, &tiles_ns, &whole_ns)) &&
              refused(loum_mosaic_rebuilt(edited, 0, &rebuilt, nullptr, &whole_ns)) &&
              refused(loum_mosaic_rebuilt(edited, 0, &rebuilt, &tiles_ns, nullptr)) &&
              refused(loum_mosaic_storage_hashes(edited, -1, &hash, 1, &count)) &&
              refused(loum_mosaic_storage_hashes(edited, 0, nullptr, 1, &count)) &&
              refused(loum_mosaic_storage_hashes(edited, 0, &hash, -1, &count)) &&
              refused(loum_mosaic_storage_hashes(edited, 0, &hash, 1, nullptr)) &&
              refused(loum_mosaic_costs(edited, kinds, read.data(), read_length)) &&
              refused(loum_mosaic_costs(edited, 0, nullptr, read_length)) &&
              refused(loum_mosaic_costs(edited, 0, read.data(), read_length - 1)),
          "A kind it hasn't, a null pointer, a room or a length that isn't one: refused.");
    check(loum_mosaic_storage_hashes(edited, 0, &hash, 1, &count) == LOUM_OK && count == storage_tiles && hash != 0,
          "With room for one storage tile's hash: the first written, all counted.");
    fine = loum_mosaic_free(edited) == LOUM_OK;
    fine = loum_mosaic_free(anew) == LOUM_OK && fine;
    check(fine, "Both freed.");
    check(loum_mosaic_edit(edited, across, down, columns, rows, patch.data(), patch_length, nullptr, 0, nullptr, 0) ==
                  LOUM_BAD_MOSAIC &&
              loum_mosaic_rebuilt(edited, 0, &rebuilt, &tiles_ns, &whole_ns) == LOUM_BAD_MOSAIC &&
              loum_mosaic_storage_hashes(edited, 0, &hash, 1, &count) == LOUM_BAD_MOSAIC &&
              loum_mosaic_costs(edited, 0, read.data(), read_length) == LOUM_BAD_MOSAIC,
          "A freed mosaic is no mosaic to any of them.");
}

// A route's turns (loum_mosaic.h): each tile's centre but the last, the goal's own point; one turn, the goal,
// between two points of one tile; none where no route leads, a tile nothing crosses at either end among the
// reasons; and the turns past the room given are counted, not written.
auto a_route_is_given_by_its_turns() -> void {
    const Land map = land({"11111", "10001", "11101", "00001"});
    const Hierarchy tables{map.width, map.height, map.costs};
    Search search{sizes_of(tables)};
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

auto loum::tests::mosaic_routes_tests() -> void {
    on_a_512_map_routes_stay_within_the_labs_bounds();
    routes_cost_what_the_portals_allow_on_per_tile_noise();
    several_starts_to_one_goal_answer_alike_on_one_state();
    walks_stopping_at_any_turn_arrive_for_no_more();
}

auto loum::tests::short_routes_labs_tests() -> void {
    constexpr std::int32_t labs_cell = 256;
    short_routes_are_walked_for_no_more_than_promised(synthetic(contract_side, contract_seed, labs_cell),
                                                      contract_seed + 1, contract_pairs);
}

auto loum::tests::short_routes_tile_by_tile_tests() -> void {
    short_routes_are_walked_for_no_more_than_promised(tile_by_tile(contract_side, contract_seed), contract_seed + 1,
                                                      contract_pairs);
}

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
    a_unit_asking_its_way_on_walks_the_route();
    every_search_state_answers_alike_whatever_it_remembers();
    reach_labels_are_the_floods_components();
    two_builds_of_a_map_hash_alike();
    the_labs_edits_leave_a_fresh_builds_tables();
    edits_one_after_another_leave_a_fresh_builds_tables();
    random_edits_leave_a_fresh_builds_tables();
    an_edit_at_a_storage_tiles_corner_reaches_the_tiles_round_it();
    a_search_state_fits_the_tables_an_edit_left();
    a_spoiled_mosaic_is_crossed_by_nothing();
    the_abi_edits_a_mosaic_as_one_made_anew();
}
