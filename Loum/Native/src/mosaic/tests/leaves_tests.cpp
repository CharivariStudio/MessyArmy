// The Mosaic's sub-tile leaves (m5b, #132; decisions 445 and 453 to 460), against what they must equal: a Dijkstra
// over the leaves found anew from a grid of the finest cells, each step priced by the kernel's one rule, that rule
// checked by hand where two sizes meet; the exact test of a segment against a shape against the same in floating
// point, away from the edge; and a fresh build of the edited map for what an edit leaves. Every map is made in the test
// from a seed: no map file is kept.

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <iterator>
#include <limits>
#include <memory>
#include <queue>
#include <random>
#include <span>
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
using loum::mosaic::Half;
using loum::mosaic::Hierarchy;
using loum::mosaic::Layout;
using loum::mosaic::Leaf;
using loum::mosaic::Piece;
using loum::mosaic::Placed;
using loum::mosaic::Point;
using loum::mosaic::Search;
using loum::mosaic::Shapes;
using loum::mosaic::Spot;
using loum::mosaic::unreached;
using loum::tests::check;

constexpr std::int64_t milli = LOUM_MOSAIC_MILLI;
constexpr std::int64_t twice_milli = 2 * milli;
constexpr std::int32_t messy_sub_tiles = 5;
constexpr std::array<std::int32_t, 4> every_sub_tiles = {2, 4, 5, 8};
constexpr std::int64_t per_tile = LOUM_MOSAIC_LEAVES_PER_TILE;
constexpr std::uint32_t hundred = 100;
// The storage tiles' edge: the last column of the first and the first of the second.
constexpr std::int32_t storage_last = 63;
constexpr std::int32_t storage_next = 64;

// A vertex of a shape, in half milli-tiles from its object's point.
using Vertex = std::array<std::int64_t, 2>;
// A ring of a shape.
using Ring = std::vector<Vertex>;
// A shape, its rings read by the even-odd rule.
using Shape = std::vector<Ring>;
// A kind of map object, its shapes joined.
using Kind = std::vector<Shape>;

// A place in a row-by-row list of `width` a row.
[[nodiscard]] auto place(std::int64_t column, std::int64_t row, std::int64_t width) noexcept -> std::size_t {
    return static_cast<std::size_t>((row * width) + column);   // I2: a place of the tests' own lists
}

// The kinds the tests place, as Messy's are drawn (Tree.tscn's trunk, Boulder.tscn's capsule), and one with a hole.
[[nodiscard]] auto trunk() -> Kind {
    constexpr std::int64_t reach = 240;   // half milli-tiles: a trunk 0.24 tiles wide
    constexpr std::int64_t slant = 170;
    return Kind{Shape{Ring{{reach, 0},
                           {slant, slant},
                           {0, reach},
                           {-slant, slant},
                           {-reach, 0},
                           {-slant, -slant},
                           {0, -reach},
                           {slant, -slant}}}};
}

[[nodiscard]] auto boulder() -> Kind {
    constexpr std::int64_t long_side = 700;
    constexpr std::int64_t short_side = 300;
    return Kind{Shape{
        Ring{{-long_side, -short_side}, {long_side, -short_side}, {long_side, short_side}, {-long_side, short_side}}}};
}

[[nodiscard]] auto ring_of_stones() -> Kind {
    constexpr std::int64_t outer = 900;
    constexpr std::int64_t inner = 450;
    return Kind{Shape{Ring{{-outer, -outer}, {outer, -outer}, {outer, outer}, {-outer, outer}},
                      Ring{{-inner, -inner}, {inner, -inner}, {inner, inner}, {-inner, inner}}}};
}

// `kinds` as loum_mosaic.h's stream takes them.
[[nodiscard]] auto stream_of(const std::vector<Kind>& kinds) -> std::vector<std::int32_t> {
    std::vector<std::int32_t> stream;
    const auto put = [&](std::size_t count) -> void {
        stream.push_back(static_cast<std::int32_t>(count));
    };
    for (const Kind& kind : kinds) {
        put(kind.size());
        for (const Shape& shape : kind) {
            put(shape.size());
            for (const Ring& ring : shape) {
                put(ring.size());
                for (const auto& [across, down] : ring) {
                    stream.push_back(static_cast<std::int32_t>(across));
                    stream.push_back(static_cast<std::int32_t>(down));
                }
            }
        }
    }
    return stream;
}

// A map, and what stands on it, as loum_mosaic_new takes one kind's.
struct Ground {
    std::int32_t width = 0;
    std::int32_t height = 0;
    std::int32_t sub_tiles = messy_sub_tiles;
    std::vector<std::uint8_t> costs;    // one a tile, row by row
    std::vector<Kind> kinds;            // the map objects' kinds
    std::vector<Placed> objects;        // each placed, by its point in milli-tiles
    std::vector<std::uint64_t> masks;   // one a tile, made from the objects (`mask`)
    std::int64_t radius = 0;            // what the kind of movement grows the shapes by, milli-tiles
};

// (b - a) x (p - a), in 64 bits: the points are within a few million half milli-tiles.
[[nodiscard]] auto cross(const Vertex& from, const Vertex& onto, const Vertex& point) noexcept -> std::int64_t {
    return ((onto[0] - from[0]) * (point[1] - from[1])) - ((onto[1] - from[1]) * (point[0] - from[0]));
}

// True when `point` is on the edge from `from` to `onto`, its ends included.
[[nodiscard]] auto on_edge(const Vertex& from, const Vertex& onto, const Vertex& point) noexcept -> bool {
    return cross(from, onto, point) == 0 && point[0] >= std::min(from[0], onto[0]) &&
           point[0] <= std::max(from[0], onto[0]) && point[1] >= std::min(from[1], onto[1]) &&
           point[1] <= std::max(from[1], onto[1]);
}

// True when `point`, half milli-tiles from its shape's object, is covered by `shape`: on an edge of one of its rings,
// or inside an odd number of them (decision 439, as Loum.Values' Footprints.Of has it).
[[nodiscard]] auto covers(const Shape& shape, const Vertex& point) noexcept -> bool {
    bool inside = false;
    for (const Ring& ring : shape) {
        for (std::size_t i = 0; i < ring.size(); ++i) {
            const Vertex& from = ring[i];
            const Vertex& onto = ring[(i + 1) % ring.size()];
            if (on_edge(from, onto, point)) { return true; }
            if ((from[1] > point[1]) == (onto[1] > point[1])) { continue; }
            const std::int64_t rise = onto[1] - from[1];
            const std::int64_t left = (point[0] - from[0]) * rise;
            const std::int64_t right = (point[1] - from[1]) * (onto[0] - from[0]);
            if (rise > 0 ? left < right : left > right) { inside = !inside; }
        }
    }
    return inside;
}

// A box, half milli-tiles: its least and most x and y.
struct Bounds {
    std::int64_t least_x = std::numeric_limits<std::int64_t>::max();
    std::int64_t least_y = std::numeric_limits<std::int64_t>::max();
    std::int64_t most_x = std::numeric_limits<std::int64_t>::min();
    std::int64_t most_y = std::numeric_limits<std::int64_t>::min();
};

// The box round `shape`.
[[nodiscard]] auto box_of(const Shape& shape) noexcept -> Bounds {
    Bounds box;
    for (const Ring& ring : shape) {
        for (const auto& [across, down] : ring) {
            box = Bounds{.least_x = std::min(box.least_x, across),
                         .least_y = std::min(box.least_y, down),
                         .most_x = std::max(box.most_x, across),
                         .most_y = std::max(box.most_y, down)};
        }
    }
    return box;
}

// The sub-tiles of tile (`column`, `row`) at `sides` a side whose centres `shape`, standing at `object`, covers.
[[nodiscard]] auto bits_of(const Shape& shape, const Placed& object, std::int64_t column, std::int64_t row,
                           std::int64_t sides) noexcept -> std::uint64_t {
    std::uint64_t bits = 0;
    for (std::int64_t down = 0; down < sides; ++down) {
        for (std::int64_t across = 0; across < sides; ++across) {
            const Vertex centre{
                (column * twice_milli) + ((((2 * across) + 1) * milli) / sides) - (2 * std::int64_t{object.across}),
                (row * twice_milli) + ((((2 * down) + 1) * milli) / sides) - (2 * std::int64_t{object.down})};
            if (covers(shape, centre)) {
                bits |= std::uint64_t{1} << static_cast<std::uint64_t>((down * sides) + across);
            }
        }
    }
    return bits;
}

// Each tile's mask from the objects standing on `ground`: a sub-tile blocked where a shape covers its centre
// (decisions 437, 439 and 444), the masks of objects sharing a tile joined, those off the map left out.
auto mask(Ground& ground) -> void {
    ground.masks.assign(ground.costs.size(), 0);
    for (const Placed& object : ground.objects) {
        for (const Shape& shape : ground.kinds.at(static_cast<std::size_t>(object.kind))) {
            const Bounds box = box_of(shape);
            const auto tile = [](std::int64_t standing, std::int64_t offset) -> std::int64_t {
                return ((2 * standing) + offset) / twice_milli;
            };
            const std::int64_t first_x = std::max<std::int64_t>(0, tile(object.across, box.least_x) - 1);
            const std::int64_t last_x = std::min<std::int64_t>(ground.width - 1, tile(object.across, box.most_x) + 1);
            const std::int64_t first_y = std::max<std::int64_t>(0, tile(object.down, box.least_y) - 1);
            const std::int64_t last_y = std::min<std::int64_t>(ground.height - 1, tile(object.down, box.most_y) + 1);
            for (std::int64_t row = first_y; row <= last_y; ++row) {
                for (std::int64_t column = first_x; column <= last_x; ++column) {
                    ground.masks.at(place(column, row, ground.width)) |=
                        bits_of(shape, object, column, row, ground.sub_tiles);
                }
            }
        }
    }
}

// The kernel's layout of `ground`. Throws std::bad_alloc.
[[nodiscard]] auto layout_of(const Ground& ground) -> std::shared_ptr<Layout> {
    Shapes shapes;
    const std::vector<std::int32_t> stream = stream_of(ground.kinds);
    const bool read = loum::mosaic::read_shapes(stream, static_cast<std::int32_t>(ground.kinds.size()), shapes);
    check(read, "The test's shapes are as loum_mosaic.h takes them.");
    return std::make_shared<Layout>(ground.width, ground.height, loum::mosaic::box_side, ground.sub_tiles, ground.masks,
                                    std::move(shapes), ground.objects, ground.radius);
}

// What a search of `tables` is sized for, as a mosaic sizes its own (decision 456).
[[nodiscard]] auto sizes_of(const Hierarchy& tables) noexcept -> Search::Sizes {
    const auto cut = static_cast<std::size_t>(tables.layout().most_split());
    const auto squared =
        static_cast<std::size_t>(std::int64_t{tables.layout().sub_tiles()} * tables.layout().sub_tiles());
    return Search::Sizes{.nodes = tables.nodes(),
                         .storage_leaves = tables.most_storage_leaves(),
                         .box_leaves = loum::mosaic::box_tiles + (cut * squared),
                         .box_cut_tiles = cut};
}

// A leaf as the tests find it, apart from the kernel: its square and its cost, and the kernel's number for it.
struct Found {
    std::int64_t left = 0;
    std::int64_t top = 0;
    std::int64_t side = 0;
    Cost cost = 0;
    Leaf leaf = loum::mosaic::no_leaf;
};

// A step of the reference graph: the leaf it leads to and what it costs.
struct Step {
    std::int32_t onto = 0;
    Cost cost = 0;
};

// The leaves of `tables`' map found again from a grid of its finest cells, and every step between them found again
// from which leaves touch: those sharing a stretch of edge, and those touching at a corner alone with both leaves
// beside it crossed; none whose segment, between the centres floored as a walker stands on them (decision 461), the
// layout says cuts a shape, or comes nearer than the radius to a tile the kind can't cross or past the map's edge
// (decision 474), asked of every step, marked or not, rough or not. Priced by
// the kernel's rule (`leaf_step`), which `steps_between_two_sizes_are_priced_by_their_shares` checks by hand. Throws
// std::bad_alloc.
class Reference {
public:
    Reference(const Ground& ground, const Hierarchy& tables)
        : tables_{tables},
          costs_{ground.costs},
          width_{ground.width},
          height_{ground.height},
          cell_{milli / ground.sub_tiles},
          columns_{std::int64_t{ground.width} * ground.sub_tiles},
          rows_{std::int64_t{ground.height} * ground.sub_tiles} {
        const Layout& layout = tables.layout();
        cells_.assign(static_cast<std::size_t>(columns_ * rows_), -1);
        by_leaf_.assign(static_cast<std::size_t>(layout.tiles() * (per_tile + 1)), -1);
        for (std::int64_t tile = 0; tile < layout.tiles(); ++tile) {
            for (std::int64_t sub = 0; sub < layout.leaves_of(tile); ++sub) { add(layout, tile, sub); }
        }
        steps_.resize(found_.size());
        for (std::size_t from = 0; from < found_.size(); ++from) { link(from); }
    }

    [[nodiscard]] auto count() const noexcept -> std::size_t { return found_.size(); }
    // True when every open leaf the kind crosses is closed where the reference's own rule closes it, and only there;
    // and how many leaves a shape closes, and how many a tile the kind can't cross or the map's edge does.
    [[nodiscard]] auto closings_agree() const noexcept -> bool { return closings_agree_; }
    [[nodiscard]] auto shape_closings() const noexcept -> std::int64_t { return shape_closings_; }
    [[nodiscard]] auto terrain_closings() const noexcept -> std::int64_t { return terrain_closings_; }
    [[nodiscard]] auto leaf(std::size_t index) const -> const Found& { return found_.at(index); }
    // The index of the leaf the kernel names `named` across its ABI, tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub.
    [[nodiscard]] auto index_of_named(std::int64_t named) const -> std::int32_t {
        const Leaf leaf = tables_.get().layout().leaf(named / per_tile, named % per_tile);
        return leaf < 0 ? -1 : by_leaf_.at(static_cast<std::size_t>(leaf));
    }
    [[nodiscard]] auto centre(std::size_t index) const -> Half {
        const Found& here = found_.at(index);
        return Half{.across = (2 * here.left) + here.side, .down = (2 * here.top) + here.side};
    }

    // What the cheapest way from `from` to `goal` costs over the steps `allowed` lets through; `unreached` where none.
    [[nodiscard]] auto cheapest(std::size_t from, std::size_t goal,
                                const std::function<bool(std::size_t, std::size_t)>& allowed) const -> Cost {
        std::vector<Cost> reached(found_.size(), unreached);
        using Queued = std::pair<Cost, std::size_t>;
        std::priority_queue<Queued, std::vector<Queued>, std::greater<>> open;
        reached.at(from) = 0;
        open.emplace(0, from);
        while (!open.empty()) {
            const auto [cost, standing] = open.top();
            open.pop();
            if (cost != reached.at(standing)) { continue; }
            if (standing == goal) { return cost; }
            for (const Step& step : steps_.at(standing)) {
                const auto next = static_cast<std::size_t>(step.onto);
                if (cost + step.cost >= reached.at(next) || !allowed(standing, next)) { continue; }
                reached.at(next) = cost + step.cost;
                open.emplace(cost + step.cost, next);
            }
        }
        return unreached;
    }

private:
    auto add(const Layout& layout, std::int64_t tile, std::int64_t sub) -> void {
        const Leaf leaf = layout.leaf(tile, sub);
        const loum::mosaic::Square square = layout.square(leaf);
        const auto index = static_cast<std::int32_t>(found_.size());
        const Cost cost = tables_.get().cost(leaf);
        // Decisions 462 and 474, found anew: an open leaf the kind crosses is closed where its floored centre is within
        // the radius of a shape, touching counting, or nearer than it to a tile the kind can't cross or the map's edge.
        if (costs_.at(static_cast<std::size_t>(tile)) != 0 && !layout.blocked(leaf)) {
            const Half centre = loum::mosaic::floored(
                Half{.across = (2 * square.left) + square.side, .down = (2 * square.top) + square.side});
            const std::int64_t radius = tables_.get().radius();
            const bool by_shape = layout.cuts(centre, centre, radius);
            const bool by_terrain = near_terrain(centre, centre, radius);
            closings_agree_ = closings_agree_ && (by_shape || by_terrain) == (cost == 0);
            shape_closings_ += by_shape ? 1 : 0;
            terrain_closings_ += by_terrain ? 1 : 0;
        }
        found_.push_back(
            Found{.left = square.left, .top = square.top, .side = square.side, .cost = cost, .leaf = leaf});
        by_leaf_.at(static_cast<std::size_t>(leaf)) = index;
        for (std::int64_t down = square.top / cell_; down < (square.top + square.side) / cell_; ++down) {
            for (std::int64_t across = square.left / cell_; across < (square.left + square.side) / cell_; ++across) {
                cells_.at(place(across, down, columns_)) = index;
            }
        }
    }

    // The leaf whose square holds the point (`across`, `down`), milli-tiles; -1 off the map.
    [[nodiscard]] auto at_point(std::int64_t across, std::int64_t down) const -> std::int32_t {
        if (across < 0 || down < 0 || across >= columns_ * cell_ || down >= rows_ * cell_) { return -1; }
        return cells_.at(place(across / cell_, down / cell_, columns_));
    }

    auto offer(std::size_t from, std::int32_t onto, bool diagonal, Cost beside, Cost other_beside) -> void {
        const Found& here = found_.at(from);
        const Found& there = found_.at(static_cast<std::size_t>(onto));
        if (there.cost == 0) { return; }
        const Half start = centre(from);
        const Half end = centre(static_cast<std::size_t>(onto));
        const Hierarchy& tables = tables_.get();
        if (tables.layout().cuts(loum::mosaic::floored(start), loum::mosaic::floored(end), tables.radius())) { return; }
        if (near_terrain(loum::mosaic::floored(start), loum::mosaic::floored(end), tables.radius())) { return; }
        const std::int64_t side = here.side;
        const std::int64_t other_side = there.side;
        steps_.at(from).push_back(
            Step{.onto = onto,
                 .cost = loum::mosaic::leaf_step(side, here.cost, other_side, there.cost, end.across - start.across,
                                                 end.down - start.down, diagonal, beside, other_beside)});
    }

    // The leaves along each side of `here`, each once.
    [[nodiscard]] auto along_sides(const Found& here) const -> std::vector<std::int32_t> {
        const std::array<std::int64_t, 4> fixed = {here.left + here.side, here.left - 1, here.top + here.side,
                                                   here.top - 1};
        std::vector<std::int32_t> along;
        for (std::size_t side = 0; side < fixed.size(); ++side) {
            const bool upright = side < 2;
            for (std::int64_t step = 0; step < here.side; step += cell_) {
                const std::int32_t next =
                    upright ? at_point(fixed.at(side), here.top + step) : at_point(here.left + step, fixed.at(side));
                if (next >= 0 && std::ranges::find(along, next) == along.end()) { along.push_back(next); }
            }
        }
        return along;
    }

    // The step from `from` across `here`'s corner to the east or west and the south or north, when one is made.
    auto corner(std::size_t from, const Found& here, bool east, bool south, const std::vector<std::int32_t>& along)
        -> void {
        const std::int64_t corner_x = east ? here.left + here.side : here.left;
        const std::int64_t corner_y = south ? here.top + here.side : here.top;
        const std::int64_t past_x = east ? corner_x : corner_x - 1;
        const std::int64_t past_y = south ? corner_y : corner_y - 1;
        const std::int32_t diagonal = at_point(past_x, past_y);
        if (diagonal < 0 || std::ranges::find(along, diagonal) != along.end()) { return; }
        const Found& there = found_.at(static_cast<std::size_t>(diagonal));
        const bool touches = (east ? there.left == corner_x : there.left + there.side == corner_x) &&
                             (south ? there.top == corner_y : there.top + there.side == corner_y);
        const std::int32_t one = at_point(past_x, south ? corner_y - 1 : corner_y);
        const std::int32_t other = at_point(east ? corner_x - 1 : corner_x, past_y);
        if (!touches || one < 0 || other < 0) { return; }
        const Cost beside = found_.at(static_cast<std::size_t>(one)).cost;
        const Cost other_beside = found_.at(static_cast<std::size_t>(other)).cost;
        if (beside != 0 && other_beside != 0) { offer(from, diagonal, true, beside, other_beside); }
    }

    auto link(std::size_t from) -> void {
        const Found here = found_.at(from);
        if (here.cost == 0) { return; }
        const std::vector<std::int32_t> along = along_sides(here);
        for (const std::int32_t next : along) { offer(from, next, false, 0, 0); }
        for (const bool east : {true, false}) {
            for (const bool south : {true, false}) { corner(from, here, east, south, along); }
        }
    }

    // True when the segment from `start` to `end` comes nearer than `radius` to a tile the ground's costs say nothing
    // crosses, or past its edge: every tile round the segment a tile further than the radius reaches, looked at.
    [[nodiscard]] auto near_terrain(Half start, Half end, std::int64_t radius) const -> bool {
        if (radius == 0) { return false; }
        const auto tile_of = [](std::int64_t half) -> std::int64_t {
            return (half >= 0 ? half / twice_milli : ((half + 1) / twice_milli) - 1);
        };
        const std::int64_t first_row = tile_of(std::min(start.down, end.down) - (2 * radius)) - 1;
        const std::int64_t last_row = tile_of(std::max(start.down, end.down) + (2 * radius)) + 1;
        const std::int64_t first_column = tile_of(std::min(start.across, end.across) - (2 * radius)) - 1;
        const std::int64_t last_column = tile_of(std::max(start.across, end.across) + (2 * radius)) + 1;
        for (std::int64_t row = first_row; row <= last_row; ++row) {
            for (std::int64_t column = first_column; column <= last_column; ++column) {
                const bool off = column < 0 || row < 0 || column >= width_ || row >= height_;
                if (!off && costs_.at(place(column, row, width_)) != 0) { continue; }
                const Half low{.across = column * twice_milli, .down = row * twice_milli};
                const Half high{.across = low.across + twice_milli, .down = low.down + twice_milli};
                if (loum::mosaic::nearer_than(start, end, low, high, radius)) { return true; }
            }
        }
        return false;
    }

    std::reference_wrapper<const Hierarchy> tables_;
    std::vector<std::uint8_t> costs_;
    std::int64_t width_;
    std::int64_t height_;
    std::int64_t cell_;
    std::int64_t columns_;
    std::int64_t rows_;
    std::vector<std::int32_t> cells_;
    std::vector<std::int32_t> by_leaf_;
    std::vector<Found> found_;
    std::vector<std::vector<Step>> steps_;
    bool closings_agree_ = true;
    std::int64_t shape_closings_ = 0;
    std::int64_t terrain_closings_ = 0;
};

// The next draw below `bound`: the remainder of the generator's 32 bits, the same on every machine.
[[nodiscard]] auto draw(std::mt19937& random, std::uint32_t bound) -> std::uint32_t {
    return static_cast<std::uint32_t>(random() % bound);
}

// A draw below `bound` as a whole number of the tests' coordinates.
[[nodiscard]] auto draw_below(std::mt19937& random, std::int64_t bound) -> std::int64_t {
    return std::int64_t{draw(random, static_cast<std::uint32_t>(bound))};   // I2: bounds the tests give, below 2^31
}

// How a wooded map is drawn: its sides and sub-tiles, and in a hundred of the tiles something crosses, how many have
// a trunk and how many a boulder.
struct Woods {
    std::int32_t width = 0;
    std::int32_t height = 0;
    std::int32_t sub_tiles = messy_sub_tiles;
    std::uint32_t trunks = 0;
    std::uint32_t boulders = 0;
};

// A map drawn as `woods` says, its costs 1 to 3 in patches, a few tiles nothing crosses, and its objects each at a
// point drawn to the milli-tile in its tile, as Messy's generator places them (decision 444).
[[nodiscard]] auto wooded(const Woods& woods, std::uint32_t seed) -> Ground {
    constexpr std::uint32_t shut = 3;
    constexpr std::uint32_t dearest = 3;
    constexpr std::int64_t patch = 6;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same map on every run
    Ground ground;
    ground.width = woods.width;
    ground.height = woods.height;
    ground.sub_tiles = woods.sub_tiles;
    ground.kinds = {trunk(), boulder()};
    const std::int64_t across = (woods.width / patch) + 1;
    std::vector<std::uint8_t> patches(static_cast<std::size_t>(across * ((woods.height / patch) + 1)));
    for (std::uint8_t& cost : patches) { cost = static_cast<std::uint8_t>(1 + draw(random, dearest)); }
    for (std::int64_t row = 0; row < woods.height; ++row) {
        for (std::int64_t column = 0; column < woods.width; ++column) {
            const bool closed = draw(random, hundred) < shut;
            ground.costs.push_back(closed ? 0 : patches.at(place(column / patch, row / patch, across)));
        }
    }
    for (std::int64_t row = 0; row < woods.height; ++row) {
        for (std::int64_t column = 0; column < woods.width; ++column) {
            if (ground.costs.at(place(column, row, woods.width)) == 0) { continue; }
            const std::uint32_t roll = draw(random, hundred);
            if (roll >= woods.trunks + woods.boulders) { continue; }
            ground.objects.push_back(
                Placed{.across = static_cast<std::int32_t>((column * milli) + draw_below(random, milli)),
                       .down = static_cast<std::int32_t>((row * milli) + draw_below(random, milli)),
                       .kind = roll < woods.trunks ? 0 : 1});
        }
    }
    mask(ground);
    return ground;
}

// A map of one cost, `width` by `height`, at `sub_tiles` a side, nothing standing on it.
[[nodiscard]] auto open_ground(std::int32_t width, std::int32_t height, std::int32_t sub_tiles) -> Ground {
    Ground ground;
    ground.width = width;
    ground.height = height;
    ground.sub_tiles = sub_tiles;
    ground.costs.assign(static_cast<std::size_t>(width) * static_cast<std::size_t>(height), 1);
    ground.masks.assign(ground.costs.size(), 0);
    return ground;
}

// The centre of a leaf, as a point in milli-tiles: whole at 2, 4 and 5 a side, floored half a milli-tile at 8.
[[nodiscard]] auto point_of(const Half& centre) noexcept -> Point {
    // I2: a point of the tests' maps
    return Point{.across = static_cast<std::int32_t>(centre.across / 2),
                 .down = static_cast<std::int32_t>(centre.down / 2)};
}

// Each leaf of every tile, its piece, cost and node, each node's edges, each piece's region and reach, and each
// storage tile's hash, alike in two hierarchies.
[[nodiscard]] auto same_leaves(const Hierarchy& left, const Hierarchy& right) -> bool {
    const Layout& layout = left.layout();
    bool same = left.hash() == right.hash() && left.hashed_again() == right.hashed_again() &&
                left.hash() == left.hashed_again() && left.pieces() == right.pieces() &&
                left.layout().split_count() == right.layout().split_count() &&
                left.layout().most_split() == right.layout().most_split() && left.nodes() == right.nodes() &&
                left.portals() == right.portals() && left.region_count() == right.region_count() &&
                left.tree_nodes() == right.tree_nodes();
    for (std::int64_t tile = 0; same && tile < layout.tiles(); ++tile) {
        same = layout.leaves_of(tile) == right.layout().leaves_of(tile);
        for (std::int64_t sub = 0; same && sub < layout.leaves_of(tile); ++sub) {
            const Leaf leaf = layout.leaf(tile, sub);
            same = left.piece(leaf) == right.piece(leaf) && left.node(leaf) == right.node(leaf) &&
                   left.cost(leaf) == right.cost(leaf);
        }
    }
    for (std::size_t node = 0; same && node < left.nodes(); ++node) {
        const auto number = static_cast<loum::mosaic::Node>(node);
        const std::span<const loum::mosaic::Edge> edges = left.edges(number);
        same = left.leaf(number) == right.leaf(number) && edges.size() == right.edges(number).size();
        // Each edge by the node it leads to and its whole cost, past 32 bits too.
        for (std::size_t index = 0; same && index < edges.size(); ++index) {
            same = edges[index].to == right.edges(number)[index].to &&
                   left.edge_cost(number, index) == right.edge_cost(number, index);
        }
    }
    for (std::size_t piece = 0; same && piece < left.pieces(); ++piece) {
        const auto number = static_cast<Piece>(piece);
        same = left.region(number) == right.region(number) && left.reach(number) == right.reach(number);
    }
    std::vector<std::uint64_t> mine(left.storages());
    std::vector<std::uint64_t> theirs(right.storages());
    left.hashes_into(mine);
    right.hashes_into(theirs);
    return same && mine == theirs;
}

// The ABI's arguments for a mosaic of a map, beside its costs and sides.
struct Asked {
    std::int32_t sub_tiles = messy_sub_tiles;
    std::span<const std::uint64_t> masks;
    std::span<const std::int32_t> shapes;
    std::span<const std::int32_t> objects;
    std::int32_t radius = 0;
    std::int32_t searches = 1;
};

// loum_mosaic_new of `ground`'s map, one kind, as `asked` says.
[[nodiscard]] auto make(const Ground& ground, const Asked& asked, loum_mosaic& made) -> loum_status {
    const std::array<std::int32_t, 1> radii{asked.radius};
    const auto length = static_cast<std::int64_t>(ground.costs.size());
    const auto masks_length = static_cast<std::int64_t>(asked.masks.size());
    const auto shapes_length = static_cast<std::int64_t>(asked.shapes.size());
    const auto objects_length = static_cast<std::int64_t>(asked.objects.size());
    const auto object_kinds = static_cast<std::int32_t>(ground.kinds.size());
    return loum_mosaic_new(ground.width, ground.height, 1, ground.costs.data(), length, asked.sub_tiles,
                           asked.masks.data(), masks_length, object_kinds, asked.shapes.data(), shapes_length,
                           asked.objects.data(), objects_length, radii.data(), asked.searches, &made);
}

// An ask of the map's ground, the rest as it is by default.
[[nodiscard]] auto asked(std::int32_t sub_tiles, std::span<const std::uint64_t> masks = {},
                         std::span<const std::int32_t> shapes = {}, std::span<const std::int32_t> objects = {})
    -> Asked {
    Asked made;
    made.sub_tiles = sub_tiles;
    made.masks = masks;
    made.shapes = shapes;
    made.objects = objects;
    return made;
}

[[nodiscard]] auto refused(loum_status status) noexcept -> bool {
    return status == LOUM_BAD_ARGUMENT;
}

// The cut middle tile of a three by three map, its first sub-tile blocked: its leaves, by the ABI.
auto a_cut_tile_is_its_sub_tiles(loum_mosaic made, std::int32_t sides) -> void {
    const auto squared = static_cast<std::size_t>(sides) * static_cast<std::size_t>(sides);
    std::vector<std::int32_t> pieces(squared);
    std::vector<std::uint8_t> costs(squared);
    std::int32_t count = 0;
    bool fine = loum_mosaic_leaf_pieces(made, 0, 1, 1, pieces.data(), costs.data(), static_cast<std::int32_t>(squared),
                                        &count) == LOUM_OK;
    check(fine && std::cmp_equal(count, squared), "A cut tile is its sub-tiles squared leaves.");
    check(pieces.front() == LOUM_MOSAIC_NO_PIECE && costs.front() == 0, "Its blocked sub-tile is a hole.");
    check(std::ranges::all_of(std::span{pieces}.subspan(1), [](std::int32_t piece) -> bool { return piece >= 0; }) &&
              std::ranges::all_of(std::span{costs}.subspan(1), [](std::uint8_t cost) -> bool { return cost == 1; }),
          "Its other sub-tiles are crossed, at their tile's cost.");
    fine = loum_mosaic_leaf_pieces(made, 0, 0, 0, pieces.data(), costs.data(), 1, &count) == LOUM_OK;
    check(fine && count == 1 && pieces.front() >= 0, "A whole tile is one leaf.");
}

// From the cut middle tile's last sub-tile to its second, by the ABI: the turns are sub-tiles' centres.
auto a_way_on_turns_at_sub_tiles_centres(loum_mosaic made, std::int32_t sides) -> void {
    constexpr std::size_t room = 8;
    const std::int64_t sub_side = milli / sides;
    const auto centre_of = [&](std::int64_t across, std::int64_t down) -> std::array<std::int32_t, 2> {
        return {static_cast<std::int32_t>(milli + (across * sub_side) + (sub_side / 2)),
                static_cast<std::int32_t>(milli + (down * sub_side) + (sub_side / 2))};
    };
    const std::array<std::int32_t, 2> from = centre_of(sides - 1, sides - 1);
    const std::array<std::int32_t, 2> goal = centre_of(1, 0);
    std::array<std::int32_t, 2 * room> turns{};
    std::int32_t count = 0;
    const bool fine = loum_mosaic_way_on(made, 0, from[0], from[1], goal[0], goal[1], turns.data(),
                                         static_cast<std::int32_t>(room), &count) == LOUM_OK;
    const auto turn_at = [&](std::int32_t turn, std::size_t axis) -> std::int64_t {
        return turns.at((static_cast<std::size_t>(turn) * 2) + axis);
    };
    check(fine && count >= 1 && turn_at(count - 1, 0) == goal[0] && turn_at(count - 1, 1) == goal[1],
          "A way on between two sub-tiles ends on the goal.");
    bool centred = true;
    for (std::int32_t turn = 0; turn + 1 < count; ++turn) {
        const std::int64_t across = turn_at(turn, 0) - milli;
        const std::int64_t down = turn_at(turn, 1) - milli;
        centred = centred && across >= 0 && across < milli && down >= 0 && down < milli &&
                  across % sub_side == sub_side / 2 && down % sub_side == sub_side / 2;
    }
    check(centred, "Its turns are the centres of the cut tile's sub-tiles, floored to the milli-tile.");
}

// Decisions 445 and 457: a tile no footprint touches is one leaf, a tile one does `sub_tiles` squared, blocked ones
// holes; a way on's turns are the sub-tiles' centres. At each size a tile can be cut into.
auto the_leaves_are_numbered_by_tile_and_sub_tile() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::size_t middle = 4;
    for (const std::int32_t sides : every_sub_tiles) {
        Ground ground = open_ground(side, side, sides);
        ground.masks.at(middle) = 1;
        loum_mosaic made = 0;
        check(make(ground, asked(sides, ground.masks), made) == LOUM_OK, "Made.");
        a_cut_tile_is_its_sub_tiles(made, sides);
        a_way_on_turns_at_sub_tiles_centres(made, sides);
        check(loum_mosaic_free(made) == LOUM_OK, "Freed.");
    }
}

// Decision 457's numbering at a storage tile's edge, where portals stand on sub-tiles: each portal's leaves are
// named tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub, a sub-tile's sub below its tile's count, a whole tile's 0.
auto portals_on_sub_tiles_are_named_by_tile_and_sub_tile() -> void {
    constexpr std::int32_t width = 70;
    constexpr std::int32_t height = 6;
    for (const std::int32_t sides : every_sub_tiles) {
        Ground ground = open_ground(width, height, sides);
        // A cut column astride the storage tiles' edge, each cut tile's last sub-tile blocked.
        const std::uint64_t last = std::uint64_t{1} << static_cast<std::uint64_t>((sides * sides) - 1);
        for (std::int32_t row = 0; row < height; ++row) {
            ground.masks.at(place(storage_last, row, width)) = last;
            ground.masks.at(place(storage_next, row, width)) = last;
        }
        loum_mosaic made = 0;
        std::int32_t count = 0;
        bool fine = make(ground, asked(sides, ground.masks), made) == LOUM_OK &&
                    loum_mosaic_portals(made, 0, nullptr, 0, &count) == LOUM_OK && count > 0;
        std::vector<std::int64_t> leaves(static_cast<std::size_t>(count) * 2);
        fine = fine && loum_mosaic_portals(made, 0, leaves.data(), count, &count) == LOUM_OK;
        bool named = fine;
        bool on_sub_tiles = false;
        for (const std::int64_t leaf : leaves) {
            const std::int64_t tile = leaf / per_tile;
            const std::int64_t sub = leaf % per_tile;
            const bool cut = tile % width == storage_last || tile % width == storage_next;
            named = named && tile >= 0 && std::cmp_less(tile, ground.costs.size()) &&
                    (cut ? sub < std::int64_t{sides} * sides : sub == 0);
            on_sub_tiles = on_sub_tiles || cut;
        }
        check(named && on_sub_tiles, "Portals across the cut column are named by its tiles and their sub-tiles.");
        check(loum_mosaic_free(made) == LOUM_OK, "Freed.");
    }
}

// The step between two whole tiles: exactly as loum_path.h prices it.
auto steps_between_whole_tiles_are_priced_as_before() -> void {
    constexpr Cost one = 1;
    constexpr Cost two = 2;
    constexpr Cost three = 3;
    constexpr std::int64_t side = milli;
    constexpr std::int64_t other_side = milli;
    constexpr Cost two_and_three = (two + three) * LOUM_PATH_STRAIGHT;
    constexpr Cost four_costs = (two + three + one + two) * LOUM_PATH_DIAGONAL;
    check(loum::mosaic::leaf_step(side, two, other_side, three, twice_milli, 0, false, 0, 0) == two_and_three,
          "Two whole tiles side by side: their costs added, times LOUM_PATH_STRAIGHT.");
    check(loum::mosaic::leaf_step(side, two, other_side, three, twice_milli, twice_milli, true, one, two) == four_costs,
          "Two whole tiles corner to corner: the four costs added, times LOUM_PATH_DIAGONAL.");
}

// Decision 458: a step between leaves of two sizes is priced by its centre-to-centre segment's octile length, each
// leaf's part at its own cost, a diagonal's with the two leaves beside the corner as between tiles, rounded up.
// Worked out by hand at 5 a side, where a sub-tile is 200 milli-tiles.
auto steps_between_two_sizes_are_priced_by_their_shares() -> void {
    constexpr Cost one = 1;
    constexpr Cost two = 2;
    constexpr Cost three = 3;
    constexpr std::int64_t whole = milli;   // a whole tile's side
    constexpr std::int64_t sub = 200;       // a sub-tile's
    steps_between_whole_tiles_are_priced_as_before();
    // A whole tile and the first sub-tile of the tile east of it: centres 600 across and 400 up, the octile length
    // 200 + 400 * 1.414 = 765.6 milli-tiles, the two leaves' parts 1,000 to 200. At cost 1 both, 2 a milli-tile:
    // 1531.2, rounded up.
    constexpr std::int64_t across = 1200;   // half milli-tiles
    constexpr std::int64_t rise = -800;
    constexpr Cost oblique = 1532;
    check(loum::mosaic::leaf_step(whole, one, sub, one, across, rise, false, 0, 0) == oblique,
          "A whole tile to an oblique sub-tile at cost 1: its octile length's price, rounded up.");
    // At costs 2 and 3: (1000 * 2 + 200 * 3) / 1200 a milli-tile's cost, times 765.6 * 2: 3317.6, rounded up.
    constexpr Cost oblique_dear = 3318;
    check(loum::mosaic::leaf_step(whole, two, sub, three, across, rise, false, 0, 0) == oblique_dear,
          "The same at costs 2 and 3: each part at its own leaf's cost.");
    check(loum::mosaic::leaf_step(sub, three, whole, two, -across, -rise, false, 0, 0) == oblique_dear,
          "A step costs the same both ways.");
    // Corner to corner, a whole tile and the north-west sub-tile of the tile south-east of it: 600 * 1.414 * 2 at cost
    // 1 everywhere, 1696.8, rounded up.
    constexpr Cost corner = 1697;
    check(loum::mosaic::leaf_step(whole, one, sub, one, across, across, true, one, one) == corner,
          "A whole tile to a sub-tile across a corner: its octile length's price, rounded up.");
    // Two sub-tiles side by side: 200 milli-tiles at 2 a milli-tile and cost 1.
    constexpr Cost apart = 2 * sub;
    check(loum::mosaic::leaf_step(sub, one, sub, one, 2 * sub, 0, false, 0, 0) == apart,
          "Two sub-tiles side by side: a fifth of two tiles' step.");
    // The route from a whole tile's centre to that oblique sub-tile's on a map: the one step, nothing cheaper.
    constexpr std::uint64_t far_corner = std::uint64_t{1} << 24U;   // the cut tile's last sub-tile, far from the step
    constexpr std::int32_t half_tile = LOUM_MOSAIC_MILLI / 2;
    constexpr std::int32_t sub_centre = 100;
    Ground ground = open_ground(2, 1, messy_sub_tiles);
    ground.masks.at(1) = far_corner;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const Hierarchy tables{layout, ground.costs, 0};
    Search search{sizes_of(tables)};
    std::vector<std::int32_t> points(2);
    Cost cost = 0;
    const std::int32_t count =
        search.route(tables, 0, Point{.across = half_tile, .down = half_tile},
                     Point{.across = LOUM_MOSAIC_MILLI + sub_centre, .down = sub_centre}, points, cost);
    check(count == 1 && cost == oblique, "On a map, that step is the route, at that price.");
}

// No step cuts a corner past a blocked sub-tile: the two sub-tiles diagonal across its corner are two straight steps
// apart, through the third sub-tile beside it.
auto no_step_cuts_a_corner_past_a_blocked_sub_tile() -> void {
    for (const std::int32_t sides : every_sub_tiles) {
        Ground ground = open_ground(1, 1, sides);
        // Blocked: the sub-tile at (1, 1). The step between (0, 1) and (1, 0) passes its corner.
        ground.masks.at(0) = std::uint64_t{1} << static_cast<std::uint64_t>(sides + 1);
        const std::shared_ptr<Layout> layout = layout_of(ground);
        const Hierarchy tables{layout, ground.costs, 0};
        Search search{sizes_of(tables)};
        const std::int64_t side = milli / sides;
        const auto near = static_cast<std::int32_t>(side / 2);
        const auto far = static_cast<std::int32_t>(side + (side / 2));
        std::vector<std::int32_t> points(std::size_t{2} * 2);
        Cost cost = 0;
        const std::int32_t count = search.route(tables, 0, Point{.across = near, .down = far},
                                                Point{.across = far, .down = near}, points, cost);
        // Two straight steps of a sub-tile each: 2 * side milli-tiles at 2 a milli-tile.
        check(count == 2 && cost == side * 2 * 2, "Round the blocked sub-tile's corner by two straight steps.");
    }
}

// A point in doubles, half milli-tiles: the floating-point side of the shape test's check.
struct Plane {
    double across = 0;
    double down = 0;
};

[[nodiscard]] auto plane_of(const Half& point) noexcept -> Plane {
    return Plane{.across = static_cast<double>(point.across), .down = static_cast<double>(point.down)};
}

// The distance from `point` to the segment from `one` to `other`, in doubles.
[[nodiscard]] auto to_segment(const Plane& point, const Plane& one, const Plane& other) noexcept -> double {
    const double run_across = other.across - one.across;
    const double run_down = other.down - one.down;
    const double length = (run_across * run_across) + (run_down * run_down);
    const double dot = ((point.across - one.across) * run_across) + ((point.down - one.down) * run_down);
    const double along = length == 0 ? 0 : std::clamp(dot / length, 0.0, 1.0);
    return std::hypot(point.across - (one.across + (along * run_across)), point.down - (one.down + (along * run_down)));
}

// Which side of the line from `one` to `other` `point` is on, in doubles: its sign.
[[nodiscard]] auto side_of(const Plane& one, const Plane& other, const Plane& point) noexcept -> double {
    return ((other.across - one.across) * (point.down - one.down)) -
           ((other.down - one.down) * (point.across - one.across));
}

// Decision 474's way out in doubles: whether a segment starting `start_off` from what it's tested against, `reach`
// being the radius in half milli-tiles, leaves it: off it, nearer than the radius (`touching` counting as nearer), and
// `heading` (the cosine between the segment and the way from its nearest point to its start) not below nought. `tie`
// when doubles can't tell.
enum class Leaving : std::uint8_t {
    no,
    yes,
    tie
};

// A cosine nearer nought than these is a tie. Off a square the nearest point is exact, and the least cosine not nought
// is about 10^-8, so 10^-9 calls true noughts alone ties. Off a shape's edge doubles place the nearest point within a
// few parts in 10^12, a cosine wrong by a few in 10^9 at the least distance tested, a thousandth: 10^-6 is far past
// that, and skips too the few true headings under it, about 8 in 10^8 at the least.
constexpr double off_a_square = 1e-9;
constexpr double off_an_edge = 1e-6;

[[nodiscard]] auto leaving_in_doubles(double start_off, double heading, double reach, bool touching) noexcept
    -> Leaving {
    constexpr double near = 1e-3;
    if (std::abs(start_off - reach) < near) { return Leaving::tie; }
    if (touching ? start_off > reach : start_off >= reach) { return Leaving::no; }
    if (start_off < near || std::abs(heading) < (touching ? off_an_edge : off_a_square)) { return Leaving::tie; }
    return heading > 0 ? Leaving::yes : Leaving::no;
}

// The cosine between the segment from `first` to `last` and the way from `nearest` to `first`: 0 when either is none.
[[nodiscard]] auto heading_of(const Plane& first, const Plane& last, const Plane& nearest) noexcept -> double {
    const double off_across = first.across - nearest.across;
    const double off_down = first.down - nearest.down;
    const double run_across = last.across - first.across;
    const double run_down = last.down - first.down;
    const double lengths = std::hypot(off_across, off_down) * std::hypot(run_across, run_down);
    return lengths == 0 ? 0 : ((off_across * run_across) + (off_down * run_down)) / lengths;
}

// The point of the segment from `one` to `other` nearest `point`, in doubles.
[[nodiscard]] auto nearest_on(const Plane& point, const Plane& one, const Plane& other) noexcept -> Plane {
    const double run_across = other.across - one.across;
    const double run_down = other.down - one.down;
    const double length = (run_across * run_across) + (run_down * run_down);
    const double dot = ((point.across - one.across) * run_across) + ((point.down - one.down) * run_down);
    const double along = length == 0 ? 0 : std::clamp(dot / length, 0.0, 1.0);
    return Plane{.across = one.across + (along * run_across), .down = one.down + (along * run_down)};
}

// What the shape test says of a segment, in doubles: clear, cut, or too near the edge to tell.
enum class Verdict : std::uint8_t {
    clear,
    cut,
    tie
};

// The way out against one edge in doubles, from `from` to `onto`: whether the segment from `first` to `last` is cut by
// it, coming within `reach` (half milli-tiles) of it, touching counting, but where it leaves it (Leaving). `left` is
// set when it leaves an edge it comes within the radius of: the way out at work.
[[nodiscard]] auto edge_cut_in_doubles(const Plane& from, const Plane& onto, const Plane& first, const Plane& last,
                                       double reach, bool& left) noexcept -> Verdict {
    constexpr double near = 1e-3;
    const bool crossed = side_of(first, last, from) * side_of(first, last, onto) < 0 &&
                         side_of(from, onto, first) * side_of(from, onto, last) < 0;
    const double least = crossed ? 0
                                 : std::min({to_segment(from, first, last), to_segment(onto, first, last),
                                             to_segment(first, from, onto), to_segment(last, from, onto)});
    const Leaving leaving = leaving_in_doubles(to_segment(first, from, onto),
                                               heading_of(first, last, nearest_on(first, from, onto)), reach, true);
    if (leaving == Leaving::tie) { return Verdict::tie; }
    if (leaving == Leaving::yes) {
        left = true;   // within the radius at its start, so of the edge
        return Verdict::clear;
    }
    if (std::abs(least - reach) < near) { return Verdict::tie; }
    return least <= reach ? Verdict::cut : Verdict::clear;
}

// The way out against shapes in doubles: whether the segment from `start` to `end` comes within `reach` (half
// milli-tiles) of a shape of `ground`'s objects, touching counting, but where it leaves an edge, or starts inside one.
// `left` as `edge_cut_in_doubles` sets it.
[[nodiscard]] auto shape_cut_in_doubles(const Ground& ground, const Half& start, const Half& end, double reach,
                                        bool& left) -> Verdict {
    Verdict verdict = Verdict::clear;
    for (const Placed& object : ground.objects) {
        const Vertex origin{2 * std::int64_t{object.across}, 2 * std::int64_t{object.down}};
        for (const Shape& shape : ground.kinds.at(static_cast<std::size_t>(object.kind))) {
            if (covers(shape, Vertex{start.across - origin[0], start.down - origin[1]})) { return Verdict::cut; }
            for (const Ring& ring : shape) {
                for (std::size_t i = 0; i < ring.size(); ++i) {
                    const Vertex& next = ring[(i + 1) % ring.size()];
                    const Plane from{.across = static_cast<double>(ring[i][0] + origin[0]),
                                     .down = static_cast<double>(ring[i][1] + origin[1])};
                    const Plane onto{.across = static_cast<double>(next[0] + origin[0]),
                                     .down = static_cast<double>(next[1] + origin[1])};
                    const Verdict edge = edge_cut_in_doubles(from, onto, plane_of(start), plane_of(end), reach, left);
                    if (edge == Verdict::tie) { return Verdict::tie; }
                    verdict = edge == Verdict::cut ? Verdict::cut : verdict;
                }
            }
        }
    }
    return verdict;
}

// One map of three objects, one of each kind, and segments drawn on it against them: the exact test says what doubles
// say wherever they aren't within a thousandth of a half milli-tile of the edge.
auto the_shape_test_agrees_for(std::int64_t radius, std::mt19937& random) -> void {
    constexpr std::int32_t side = 8;
    constexpr int segments = 4000;
    constexpr std::int64_t inset = 2000;   // milli-tiles: the objects stand two tiles in from the map's edge
    constexpr std::int64_t spread = 4000;
    constexpr int long_every = 4;
    constexpr std::int64_t long_reach = 6000;   // half milli-tiles
    constexpr std::int64_t short_reach = 1200;
    constexpr int seen_share = 100;   // past a radius, a line leaving a shape it starts near is no cut (decision 474)
    Ground ground = open_ground(side, side, messy_sub_tiles);
    ground.kinds = {trunk(), boulder(), ring_of_stones()};
    ground.radius = radius;
    for (std::size_t kind = 0; kind < ground.kinds.size(); ++kind) {
        ground.objects.push_back(Placed{.across = static_cast<std::int32_t>(inset + draw_below(random, spread)),
                                        .down = static_cast<std::int32_t>(inset + draw_below(random, spread)),
                                        .kind = static_cast<std::int32_t>(kind)});
    }
    mask(ground);
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const std::int64_t extent = milli * side * 2;
    int agreed = 0;
    int cut = 0;
    bool same = true;
    for (int segment = 0; segment < segments; ++segment) {
        const Half start{.across = draw_below(random, extent), .down = draw_below(random, extent)};
        const std::int64_t reach = segment % long_every == 0 ? long_reach : short_reach;
        const auto ahead = [&](std::int64_t from) -> std::int64_t {
            return std::clamp<std::int64_t>(from + draw_below(random, 2 * reach) - reach, 0, extent - 1);
        };
        const std::int64_t end_across = ahead(start.across);
        const Half end{.across = end_across, .down = ahead(start.down)};
        bool left = false;
        const Verdict expected = shape_cut_in_doubles(ground, start, end, static_cast<double>(2 * radius), left);
        if (expected == Verdict::tie) { continue; }
        const bool exact = layout->cuts(start, end, radius);
        same = same && exact == (expected == Verdict::cut);
        ++agreed;
        cut += exact ? 1 : 0;
    }
    check(same, "The exact test says what doubles say, away from the edge.");
    check(agreed > segments / 2 && cut > segments / seen_share && agreed - cut > segments / seen_share,
          "Both answers are seen often.");
}

// Decision 454's arithmetic, against floating point away from the edge (the lab's segtest, ported small): segments
// against shapes standing at points drawn to the milli-tile, grown by a radius or not.
auto the_shape_test_agrees_with_floating_point() -> void {
    constexpr std::uint32_t seed = 454;
    constexpr std::int64_t grown = 150;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same draws on every run
    the_shape_test_agrees_for(0, random);
    the_shape_test_agrees_for(grown, random);
}

// Two leaves of `reference` something crosses, drawn.
[[nodiscard]] auto two_leaves(const Reference& reference, std::mt19937& random) -> std::array<std::size_t, 2> {
    while (true) {
        const auto from = static_cast<std::size_t>(draw_below(random, static_cast<std::int64_t>(reference.count())));
        const auto goal = static_cast<std::size_t>(draw_below(random, static_cast<std::int64_t>(reference.count())));
        if (from != goal && reference.leaf(from).cost != 0 && reference.leaf(goal).cost != 0) { return {from, goal}; }
    }
}

// The portals of `tables` as pairs of `reference`'s leaves, the lower first, sorted.
[[nodiscard]] auto portal_pairs(const Hierarchy& tables, const Reference& reference)
    -> std::vector<std::pair<std::int32_t, std::int32_t>> {
    std::vector<std::int64_t> named(tables.portals() * 2);
    tables.portals_into(named);
    std::vector<std::pair<std::int32_t, std::int32_t>> portals;
    for (std::size_t i = 0; i + 1 < named.size(); i += 2) {
        const std::int32_t low = reference.index_of_named(named[i]);
        const std::int32_t high = reference.index_of_named(named[i + 1]);
        portals.emplace_back(std::min(low, high), std::max(low, high));
    }
    std::ranges::sort(portals);
    return portals;
}

// True when a walker walks every leg of the route `points` holds, `count` turns from `from`, as the kernel wrote them:
// from `from` to the first turn and from each turn to the next, the last too, through leaves its kind crosses and clear
// of every shape grown by its radius, as loum_mosaic_clear says (decisions 454, 459 and 461). `from` and the goal are
// leaves' centres, floored as the turns are.
[[nodiscard]] auto walked(const Hierarchy& tables, Point from, std::span<const std::int32_t> points, std::int32_t count)
    -> bool {
    Point before = from;
    for (std::int32_t turn = 0; turn < count; ++turn) {
        const auto slot = static_cast<std::size_t>(turn) * 2;
        if (slot + 1 >= points.size()) { break; }
        const Point next{.across = points[slot], .down = points[slot + 1]};
        if (!tables.clear(before, next)) { return false; }
        before = next;
    }
    return true;
}

// What a route on a wooded map is checked against: the cheapest through the portals, in the box, and anywhere.
struct Expected {
    Cost by_portals = unreached;
    Cost by_box = unreached;
    Cost cheapest = unreached;
};

[[nodiscard]] auto expected_of(const Hierarchy& tables, const Reference& reference,
                               const std::vector<std::pair<std::int32_t, std::int32_t>>& portals,
                               const std::array<std::size_t, 2>& ends) -> Expected {
    const auto through_portals = [&](std::size_t low, std::size_t high) -> bool {
        const auto key =
            std::pair{static_cast<std::int32_t>(std::min(low, high)), static_cast<std::int32_t>(std::max(low, high))};
        return tables.piece(reference.leaf(low).leaf) == tables.piece(reference.leaf(high).leaf) ||
               std::ranges::binary_search(portals, key);
    };
    const Spot goal_tile = tables.spot(reference.leaf(ends[1]).leaf);
    const auto near = [&](std::size_t index) -> bool {
        const Spot here = tables.spot(reference.leaf(index).leaf);
        return std::abs(here.across - goal_tile.across) <= loum::mosaic::box_half &&
               std::abs(here.down - goal_tile.down) <= loum::mosaic::box_half;
    };
    const auto in_box = [&](std::size_t low, std::size_t high) -> bool {
        return near(low) && near(high);
    };
    return Expected{
        .by_portals = reference.cheapest(ends[0], ends[1], through_portals),
        .by_box = near(ends[0]) ? reference.cheapest(ends[0], ends[1], in_box) : unreached,
        .cheapest = reference.cheapest(ends[0], ends[1], [](std::size_t, std::size_t) -> bool { return true; })};
}

// On a wooded map, every route costs what the cheapest way through the portals does over the leaves found anew, or in
// the box round the goal when that's less (decisions 427, 447 and 453); none is found where none is, nor cheaper than
// the cheapest; and none of its legs cuts a shape grown by the radius (decision 454): 0 cuts.
auto routes_on_a_wooded_map(const Ground& ground, std::uint32_t seed, int pairs) -> void {
    constexpr std::size_t room = 8192;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const Hierarchy tables{layout, ground.costs, ground.radius};
    const Reference reference{ground, tables};
    const std::vector<std::pair<std::int32_t, std::int32_t>> portals = portal_pairs(tables, reference);
    Search search{sizes_of(tables)};
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same pairs on every run
    std::vector<std::int32_t> points(2 * room);
    bool equal = true;
    bool never_cheaper = true;
    bool clear = true;
    int routes = 0;
    for (int pair = 0; pair < pairs; ++pair) {
        const std::array<std::size_t, 2> ends = two_leaves(reference, random);
        const Expected expected = expected_of(tables, reference, portals, ends);
        const Cost least = std::min(expected.by_portals, expected.by_box);
        Cost found = 0;
        const std::int32_t count = search.route(tables, 0, point_of(reference.centre(ends[0])),
                                                point_of(reference.centre(ends[1])), points, found);
        found = count == 0 ? -1 : found;
        equal = equal && found == (least == unreached ? -1 : least);
        never_cheaper = never_cheaper && (expected.cheapest == unreached) == (found == -1) &&
                        (found == -1 || found >= expected.cheapest);
        clear = clear && walked(tables, point_of(reference.centre(ends[0])), points, count);
        routes += count == 0 ? 0 : 1;
    }
    check(tables.portals() > 0 && layout->split_count() > 0, "The map has portals and cut tiles.");
    check(equal, "Each route costs what the cheapest way through the portals does, or in the box when less.");
    check(never_cheaper, "A route is found exactly where one is, and never costs less than the cheapest.");
    check(clear, "A walker walks every leg of every route, clear of every shape: 0 cuts.");
    check(routes > pairs / 2, "Most pairs have a route.");
    check(reference.closings_agree() &&
              (ground.radius == 0 || (reference.shape_closings() > 0 && reference.terrain_closings() > 0)),
          "Every leaf is closed where the shapes and the tiles the kind can't cross, grown by its radius, close it, "
          "and some by each.");
}

auto routes_on_wooded_maps_cut_no_shape() -> void {
    constexpr std::int32_t width = 100;   // two storage tiles each way
    constexpr std::int32_t height = 70;
    constexpr std::uint32_t trunks = 5;
    constexpr std::uint32_t boulders = 1;
    constexpr std::uint32_t thick = 25;
    constexpr std::int64_t grown = 150;
    constexpr int pairs = 20;
    constexpr std::uint32_t first_seed = 132;
    std::uint32_t seed = first_seed;
    for (const std::int32_t sides : every_sub_tiles) {
        const Woods woods{.width = width, .height = height, .sub_tiles = sides, .trunks = trunks, .boulders = boulders};
        routes_on_a_wooded_map(wooded(woods, seed), seed, pairs);
        ++seed;
    }
    // Thick woods, a radius growing every shape (decision 429's hook), and the tiles nothing crosses and the map's
    // edge (decision 474); and a body past half a tile, where whole tiles close too.
    Ground thicket = wooded(Woods{.width = width, .height = height, .trunks = thick, .boulders = boulders}, seed);
    thicket.radius = grown;
    routes_on_a_wooded_map(thicket, seed, pairs);
    ++seed;
    for (const std::int64_t body : {std::int64_t{400}, std::int64_t{650}}) {
        Ground wood = wooded(Woods{.width = width, .height = height, .trunks = trunks, .boulders = boulders}, seed);
        wood.radius = body;
        routes_on_a_wooded_map(wood, seed, pairs);
        ++seed;
    }
}

// A rectangle of tiles: its first and last column and row, both in.
struct Rectangle {
    std::int32_t left = 0;
    std::int32_t top = 0;
    std::int32_t right = 0;
    std::int32_t bottom = 0;
};

[[nodiscard]] auto holds(const Rectangle& area, const Placed& object) noexcept -> bool {
    return object.across / milli >= area.left && object.across / milli <= area.right &&
           object.down / milli >= area.top && object.down / milli <= area.bottom;
}

// `area` grown to every tile of `ground` whose mask isn't what `before` held.
[[nodiscard]] auto grown_to_masks(const Ground& ground, const std::vector<std::uint64_t>& before, Rectangle area)
    -> Rectangle {
    for (std::int32_t row = 0; row < ground.height; ++row) {
        for (std::int32_t column = 0; column < ground.width; ++column) {
            if (ground.masks.at(place(column, row, ground.width)) == before.at(place(column, row, ground.width))) {
                continue;
            }
            area = Rectangle{.left = std::min(area.left, column),
                             .top = std::min(area.top, row),
                             .right = std::max(area.right, column),
                             .bottom = std::max(area.bottom, row)};
        }
    }
    return area;
}

// What an edit changes: its costs, its objects, its masks, or all three, as Messy's would (the masks made again from
// the objects). Objects alone leave the masks as they were, and masks alone the objects: a caller's masks needn't be
// the objects', and an edit must leave a fresh build's tables whatever they are.
enum class Redrawn : std::uint8_t {
    costs,
    objects,
    masks,
    all
};

// `ground` changed in `area` as `what` says: its objects there gone and a few new ones drawn in it, its costs drawn
// again, its masks drawn at random or made again from the objects. Returns the rectangle grown to every tile whose
// mask changed.
[[nodiscard]] auto redraw(Ground& ground, const Rectangle& area, Redrawn what, std::mt19937& random) -> Rectangle {
    constexpr std::uint32_t most_added = 4;
    constexpr std::int64_t costs = 4;
    constexpr std::uint32_t kinds = 2;
    constexpr std::uint32_t masked_share = 3;    // one tile in three given a mask, when masks alone are drawn
    constexpr std::uint32_t blocked_share = 4;   // and one sub-tile in four blocked in it
    const std::vector<std::uint64_t> before = ground.masks;
    const std::int64_t columns = area.right - area.left + 1;
    const std::int64_t rows = area.bottom - area.top + 1;
    if (what == Redrawn::objects || what == Redrawn::all) {
        std::erase_if(ground.objects, [&](const Placed& object) -> bool { return holds(area, object); });
        const std::uint32_t added = draw(random, most_added);
        for (std::uint32_t object = 0; object < added; ++object) {
            ground.objects.push_back(
                Placed{.across = static_cast<std::int32_t>((area.left * milli) + draw_below(random, columns * milli)),
                       .down = static_cast<std::int32_t>((area.top * milli) + draw_below(random, rows * milli)),
                       .kind = static_cast<std::int32_t>(draw(random, kinds))});
        }
    }
    for (std::int64_t row = area.top; row <= area.bottom; ++row) {
        for (std::int64_t column = area.left; column <= area.right; ++column) {
            const std::size_t tile = place(column, row, ground.width);
            if (what == Redrawn::costs || what == Redrawn::all) {
                ground.costs.at(tile) = static_cast<std::uint8_t>(draw_below(random, costs));
            }
            if (what != Redrawn::masks) { continue; }
            std::uint64_t bits = 0;
            const bool masked = draw(random, masked_share) == 0;
            for (std::int64_t sub = 0; masked && sub < std::int64_t{ground.sub_tiles} * ground.sub_tiles; ++sub) {
                if (draw(random, blocked_share) == 0) { bits |= std::uint64_t{1} << static_cast<std::uint64_t>(sub); }
            }
            ground.masks.at(tile) = bits;
        }
    }
    if (what == Redrawn::all) { mask(ground); }
    return grown_to_masks(ground, before, area);
}

// The edit of `area` made of `layout` and `tables` as loum_mosaic_edit makes it: the rectangle's costs and masks, and
// the objects whose point lies in it.
auto edit(const Ground& ground, Layout& layout, Hierarchy& tables, const Rectangle& area) -> void {
    std::vector<std::uint8_t> costs;
    std::vector<std::uint64_t> masks;
    for (std::int64_t row = area.top; row <= area.bottom; ++row) {
        for (std::int64_t column = area.left; column <= area.right; ++column) {
            costs.push_back(ground.costs.at(place(column, row, ground.width)));
            masks.push_back(ground.masks.at(place(column, row, ground.width)));
        }
    }
    std::vector<Placed> placed;
    std::ranges::copy_if(ground.objects, std::back_inserter(placed),
                         [&](const Placed& object) -> bool { return holds(area, object); });
    const std::int32_t columns = area.right - area.left + 1;
    const std::int32_t rows = area.bottom - area.top + 1;
    const Layout::Changed changed = layout.edit(area.left, area.top, columns, rows, masks, placed);
    tables.edit(Spot{.across = area.left, .down = area.top}, columns, rows, costs, changed);
}

// True when `edited` and `fresh` answer the same routes and ways on between points drawn on `ground`, each on a search
// of its own: the whole of decision 430's rule, what the tables are read for.
[[nodiscard]] auto same_routes(const Ground& ground, const Hierarchy& edited, Search& search, const Hierarchy& fresh,
                               std::mt19937& random) -> bool {
    constexpr int pairs = 6;
    constexpr std::int32_t room = 2048;
    constexpr std::size_t way_room = 8;
    constexpr std::int64_t near = 30 * milli;
    Search other{sizes_of(fresh)};
    std::vector<std::int32_t> one(2 * static_cast<std::size_t>(room));
    std::vector<std::int32_t> two(2 * static_cast<std::size_t>(room));
    bool same = true;
    for (int pair = 0; pair < pairs; ++pair) {
        const Point from{.across = static_cast<std::int32_t>(draw_below(random, ground.width * milli)),
                         .down = static_cast<std::int32_t>(draw_below(random, ground.height * milli))};
        const Point goal{
            .across =
                static_cast<std::int32_t>(std::min(ground.width * milli - 1, from.across + draw_below(random, near))),
            .down =
                static_cast<std::int32_t>(std::min(ground.height * milli - 1, from.down + draw_below(random, near)))};
        Cost cost = 0;
        Cost other_cost = 0;
        const std::int32_t count = search.route(edited, 0, from, goal, one, cost);
        const std::int32_t other_count = other.route(fresh, 0, from, goal, two, other_cost);
        const std::ptrdiff_t written = 2 * static_cast<std::ptrdiff_t>(std::min(count, room));
        same = same && count == other_count && cost == other_cost &&
               std::equal(one.begin(), one.begin() + written, two.begin());
        const std::int32_t ways = search.way_on(edited, 0, from, goal, std::span{one}.first(2 * way_room));
        const std::int32_t other_ways = other.way_on(fresh, 0, from, goal, std::span{two}.first(2 * way_room));
        same = same && ways == other_ways &&
               std::equal(one.begin(), one.begin() + (2 * static_cast<std::ptrdiff_t>(ways)), two.begin());
    }
    return same;
}

// Decision 430's rule with objects: after each edit, of its costs, objects or masks alone or all three (decision 457),
// the tables are a fresh build's of the map as it then is, leaf by leaf, node by node, to each storage tile's hash, and
// answer the same routes; at every size a tile is cut into, for kinds with a radius and without (decisions 445 and
// 462). Rectangles drawn at random, one in two astride a storage tile's edge, the rectangle grown to every tile whose
// mask changed. `radii` by size, 2, 4, 5 and 8 a side.
auto edits_leave_a_fresh_builds_tables(const std::array<std::int64_t, every_sub_tiles.size()>& radii,
                                       std::uint32_t first_seed) -> void {
    constexpr std::int32_t width = 100;
    constexpr std::int32_t height = 70;
    constexpr std::uint32_t trunks = 6;
    constexpr std::uint32_t boulders = 2;
    constexpr int edits = 8;
    constexpr std::int64_t most = 9;
    constexpr std::array<Redrawn, 4> kinds_of_edit = {Redrawn::costs, Redrawn::objects, Redrawn::masks, Redrawn::all};
    std::uint32_t seed = first_seed;
    bool same = true;
    bool routes = true;
    int rebuilt = 0;
    for (std::size_t size = 0; size < every_sub_tiles.size(); ++size) {
        std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same edits every run
        Ground ground = wooded(Woods{.width = width,
                                     .height = height,
                                     .sub_tiles = every_sub_tiles.at(size),
                                     .trunks = trunks,
                                     .boulders = boulders},
                               seed);
        ground.radius = radii.at(size);
        const std::shared_ptr<Layout> layout = layout_of(ground);
        Hierarchy tables{layout, ground.costs, ground.radius};
        Search search{sizes_of(tables)};
        for (int number = 0; number < edits; ++number) {
            const auto columns = static_cast<std::int32_t>(1 + draw_below(random, most));
            const auto rows = static_cast<std::int32_t>(1 + draw_below(random, most));
            auto left = static_cast<std::int32_t>(draw_below(random, width - columns + 1));
            const auto top = static_cast<std::int32_t>(draw_below(random, height - rows + 1));
            if (number % 2 == 0) { left = std::clamp(storage_next - (columns / 2), 0, width - columns); }
            const Rectangle drawn{.left = left, .top = top, .right = left + columns - 1, .bottom = top + rows - 1};
            const Redrawn what = kinds_of_edit.at(static_cast<std::size_t>(number) % kinds_of_edit.size());
            edit(ground, *layout, tables, redraw(ground, drawn, what, random));
            search.fit(sizes_of(tables));
            rebuilt += tables.rebuilt().tiles;
            // The objects in the order the edit left them: a fresh build of the same map keeps no other.
            Ground now = ground;
            now.objects.assign(layout->placed().begin(), layout->placed().end());
            const std::shared_ptr<Layout> fresh_layout = layout_of(now);
            const Hierarchy fresh{fresh_layout, now.costs, now.radius};
            same = same && same_leaves(tables, fresh);
            routes = routes && same_routes(now, tables, search, fresh, random);
        }
        ++seed;
    }
    check(same, "After each edit, the tables are a fresh build's of the edited map.");
    check(routes, "And they answer a fresh build's routes and ways on.");
    check(rebuilt > edits, "The edits rebuilt storage tiles.");
}

// Decision 474's radii grow the tiles nothing crosses too, so a cost edit reaches the leaves and steps round it: with
// radii past half a tile as well, where whole tiles close.
auto edits_with_objects_leave_a_fresh_builds_tables() -> void {
    constexpr std::array<std::int64_t, 4> radii = {150, 0, 400, 150};       // by size, 2, 4, 5 and 8 a side
    constexpr std::array<std::int64_t, 4> bodies = {600, 500, 250, 1000};   // past half a tile at 2 and 8
    constexpr std::uint32_t seed = 457;
    constexpr std::uint32_t bodies_seed = 474;
    edits_leave_a_fresh_builds_tables(radii, seed);
    edits_leave_a_fresh_builds_tables(bodies, bodies_seed);
}

// Decision 459 on a three by three map at 5 a side, the middle tile's middle sub-tile blocked, the square from 1,400
// to 1,600 milli-tiles each way: a line is clear through leaves the kind crosses alone; through the blocked sub-tile,
// along its edge or through its corner it isn't; ending on its far edges from the open side it is, the point lying on
// the open leaf beyond.
auto a_line_is_clear_through_crossed_leaves_alone() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::size_t middle = 4;
    constexpr std::uint64_t middle_sub_tile = std::uint64_t{1} << 12U;
    constexpr std::int32_t hole_near = 1400;   // the blocked sub-tile's near edges
    constexpr std::int32_t hole_far = 1600;    // and far ones
    constexpr std::int32_t hole_middle = 1500;
    constexpr std::int32_t west = 100;
    constexpr std::int32_t east = 2900;
    constexpr std::int32_t above = 1300;
    constexpr std::int32_t open_middle = 500;
    Ground ground = open_ground(side, side, messy_sub_tiles);
    ground.masks.at(middle) = middle_sub_tile;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const Hierarchy tables{layout, ground.costs, 0};
    const auto line = [&](std::int32_t from_x, std::int32_t from_y, std::int32_t to_x, std::int32_t to_y) -> bool {
        return tables.clear(Point{.across = from_x, .down = from_y}, Point{.across = to_x, .down = to_y});
    };
    check(!line(west, hole_middle, east, hole_middle), "Through the blocked sub-tile: not clear.");
    check(line(west, above, east, above), "Past it, above: clear.");
    check(!line(west, hole_near, east, hole_near), "Along its edge: not clear, the leaf beside it being blocked.");
    check(!line(above, hole_middle, hole_middle, above), "Through its corner alone: not clear.");
    check(line(east, hole_middle, hole_far, hole_middle) && line(hole_middle, east, hole_middle, hole_far),
          "Ending on its far edges from the open side: clear, a point there lying on the open leaf beyond.");
    check(!line(west, hole_middle, hole_near, hole_middle), "Ending on its near edge: not clear, the point on it.");
    check(!line(hole_middle, hole_middle, hole_middle, east), "From inside it: not clear.");
    check(line(open_middle, open_middle, open_middle, open_middle), "A point on an open leaf: clear.");
}

// Decision 459 against a trunk at the middle of the first tile: a line through it is cut, one 80 milli-tiles past it
// clear, but not for a kind whose radius grows the trunk by 200. A line of one point inside the trunk, on an open
// sub-tile beside the one it blocks, isn't clear either (PR #169's review), and one just outside it is.
auto a_line_is_clear_of_shapes_grown_by_the_radius() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::int64_t grown = 200;
    constexpr std::int32_t middle = 500;   // the trunk's point
    constexpr std::int32_t near = 100;
    constexpr std::int32_t far = 900;
    constexpr std::int32_t past = 300;   // 80 milli-tiles past the trunk's edge, 200 from its point
    Ground wood = open_ground(side, side, messy_sub_tiles);
    wood.kinds = {trunk()};
    wood.objects = {Placed{.across = middle, .down = middle, .kind = 0}};
    mask(wood);
    const std::shared_ptr<Layout> bare_layout = layout_of(wood);
    const Hierarchy bare{bare_layout, wood.costs, 0};
    wood.radius = grown;
    const std::shared_ptr<Layout> grown_layout = layout_of(wood);
    const Hierarchy thick{grown_layout, wood.costs, grown};
    const auto clear_of = [](const Hierarchy& map, std::int32_t from_x, std::int32_t from_y, std::int32_t to_x,
                             std::int32_t to_y) -> bool {
        return map.clear(Point{.across = from_x, .down = from_y}, Point{.across = to_x, .down = to_y});
    };
    check(!clear_of(bare, near, far, far, near), "A diagonal through the trunk's middle: cut.");
    check(clear_of(bare, near, past, far, past), "A line passing 80 milli-tiles above the trunk: clear.");
    check(!clear_of(thick, near, past, far, past), "The same line, the trunk grown by 200: cut.");
    constexpr std::int32_t inside = 390;    // 110 milli-tiles west of the trunk's point, on the sub-tile west of it
    constexpr std::int32_t outside = 370;   // 130
    check(!clear_of(bare, inside, middle, inside, middle), "A point inside the trunk, on an open sub-tile: not clear.");
    check(clear_of(bare, outside, middle, outside, middle), "A point just outside it: clear.");
}

// A shape of one rectangle, its corners in half milli-tiles from its object's point.
[[nodiscard]] auto slab(std::int64_t left, std::int64_t top, std::int64_t right, std::int64_t bottom) -> Kind {
    return Kind{Shape{Ring{{left, top}, {right, top}, {right, bottom}, {left, bottom}}}};
}

// Decision 461 at 8 a side, where a sub-tile's centre is 62.5 milli-tiles into it and a walker stands on 62: a slab
// whose lower edge runs along the row the walker's points lie on, between two of them, 0.5 milli-tiles above the
// exact centres, touches the line the walker walks and not the one between the exact centres. No route takes that
// step, so every leg the walker walks is clear.
auto a_step_is_tested_where_the_walker_stands() -> void {
    constexpr std::int32_t sides = 8;
    constexpr std::size_t room = 16;
    constexpr std::uint64_t far_corner = std::uint64_t{1} << 63U;   // cuts the tile, far from the slab
    constexpr std::int64_t row = 187;                               // the walker's points of the second row
    constexpr std::int64_t west = 62;
    constexpr std::int64_t east = 187;
    constexpr std::int64_t slab_west = 70;   // milli-tiles: between the two points along the row
    constexpr std::int64_t slab_east = 180;
    constexpr std::int64_t slab_top = 100;
    Ground ground = open_ground(1, 1, sides);
    ground.kinds = {slab(2 * slab_west, 2 * slab_top, 2 * slab_east, 2 * row)};
    ground.objects = {Placed{.across = 0, .down = 0, .kind = 0}};
    ground.masks.at(0) = far_corner;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const Hierarchy tables{layout, ground.costs, 0};
    Search search{sizes_of(tables)};
    std::array<std::int32_t, 2 * room> points{};
    Cost cost = 0;
    const Point from{.across = static_cast<std::int32_t>(west), .down = static_cast<std::int32_t>(row)};
    const Point goal{.across = static_cast<std::int32_t>(east), .down = static_cast<std::int32_t>(row)};
    const std::int32_t count = search.route(tables, 0, from, goal, points, cost);
    check(!tables.clear(from, goal), "The line between the walker's points is cut.");
    check(count > 1 && walked(tables, from, points, count), "The route goes round it, every leg walked clear.");
}

// Decision 461: the way a route's turns are written by is the floored centres'. A sub-tile at 8 a side on a tile's
// corner, then two whole tiles on the diagonal away from it: one line between the exact centres, a bend between the
// floored ones, at the first whole tile, which is written.
auto a_turn_is_written_where_the_floored_way_bends() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::int32_t sides = 8;
    constexpr std::size_t tiles = 9;
    constexpr std::int64_t south_west = 6;   // the tile cut, (0, 2)
    constexpr std::int64_t north_east_sub = 7;
    constexpr std::int64_t middle = 4;            // tile (1, 1)
    constexpr std::int64_t north_east = 2;        // tile (2, 0)
    constexpr std::int32_t whole_centre = 1500;   // tile (1, 1)'s
    constexpr std::int32_t goal_across = 2500;    // tile (2, 0)'s
    constexpr std::int32_t goal_down = 500;
    constexpr std::size_t room = 4;
    std::vector<std::uint64_t> masks(tiles, 0);
    masks.at(south_west) = 1;
    const Layout layout{side, side, loum::mosaic::box_side, sides, masks, Shapes{}, {}, 0};
    std::array<std::int32_t, 2 * room> into{};
    loum::mosaic::Turns turns{into, layout, layout.leaf(south_west, north_east_sub)};
    turns.step(layout.leaf(middle, 0));
    turns.step(layout.leaf(north_east, 0));
    turns.finish(Point{.across = goal_across, .down = goal_down});
    const std::array<std::int32_t, 2 * room> written = {whole_centre, whole_centre, goal_across, goal_down, 0, 0, 0, 0};
    check(turns.count() == 2 && into == written,
          "A turn is written at the first whole tile, where the floored way bends.");
}

// Decision 462 for a kind with a radius: a leaf whose centre is within it of a shape is closed to that kind, a sub-tile
// or a whole tile alike, and open to a kind of radius 0. Before, such a leaf was open, and every step from it cut.
auto a_leaf_near_a_grown_shape_is_closed() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::int32_t middle = 1500;   // the trunk's point
    constexpr std::int64_t grown = 200;
    constexpr std::int64_t wide = 900;
    constexpr std::int32_t beside = 1300;   // a sub-tile's centre 80 milli-tiles from the trunk's edge
    constexpr std::int32_t whole = 500;     // the whole tile (0, 1)'s centre, 880 from it
    Ground wood = open_ground(side, side, messy_sub_tiles);
    wood.kinds = {trunk()};
    wood.objects = {Placed{.across = middle, .down = middle, .kind = 0}};
    mask(wood);
    wood.radius = wide;
    const std::shared_ptr<Layout> layout = layout_of(wood);
    const Hierarchy bare{layout, wood.costs, 0};
    const Hierarchy thick{layout, wood.costs, grown};
    const Hierarchy thicker{layout, wood.costs, wide};
    const auto cost_of = [](const Hierarchy& map, std::int32_t across, std::int32_t down) -> Cost {
        return map.cost(map.leaf_at(Point{.across = across, .down = down}));
    };
    constexpr std::int64_t trunk_tile = 4;
    constexpr std::int64_t whole_tile = 3;
    check(layout->split(trunk_tile) && !layout->split(whole_tile), "The trunk's tile is cut, the one beside it whole.");
    check(cost_of(bare, beside, middle) != 0 && cost_of(thick, beside, middle) == 0,
          "A sub-tile whose centre is within the radius of the trunk is closed to that kind alone.");
    check(
        cost_of(bare, whole, middle) != 0 && cost_of(thick, whole, middle) != 0 && cost_of(thicker, whole, middle) == 0,
        "A whole tile is closed alike, to a kind whose radius reaches its centre.");
    check(!thick.clear(Point{.across = beside, .down = middle}, Point{.across = beside, .down = middle}),
          "A point on a closed leaf isn't clear.");
}

// Decision 465, the review's repro: a small square round the middle tile's centre, the point (1,500, 1,500), on a
// three by three map. At 2, 4 and 8 a side it covers the centre and no sub-tile's, so its mask is 0: the tile is cut
// all the same, every sub-tile open, and a unit on it reaches the map's far corner; at 5 the middle sub-tile is the
// centre's, blocked. Before, at 2, 4 and 8, the tile stayed whole, its centre inside the square, and nothing left it.
auto a_tile_whose_centre_a_shape_covers_is_cut() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::int32_t middle_point = 1500;
    constexpr std::int32_t start = 1100;   // on the middle tile, clear of the square
    constexpr std::int32_t goal = 2500;
    constexpr std::size_t middle = 4;
    constexpr std::size_t room = 16;
    constexpr std::array<std::int64_t, 4> halves = {300, 200, 80, 80};   // half milli-tiles, by size: 2, 4, 5, 8
    for (std::size_t size = 0; size < every_sub_tiles.size(); ++size) {
        const std::int32_t sides = every_sub_tiles.at(size);
        const std::int64_t half = halves.at(size);
        Ground ground = open_ground(side, side, sides);
        ground.kinds = {slab(-half, -half, half, half)};
        ground.objects = {Placed{.across = middle_point, .down = middle_point, .kind = 0}};
        mask(ground);
        const std::vector<std::int32_t> shapes = stream_of(ground.kinds);
        const std::vector<std::int32_t> objects = {middle_point, middle_point, 0};
        loum_mosaic made = 0;
        check(make(ground, asked(sides, ground.masks, shapes, objects), made) == LOUM_OK, "Made.");
        const auto squared = static_cast<std::size_t>(sides) * static_cast<std::size_t>(sides);
        std::vector<std::int32_t> pieces(squared);
        std::vector<std::uint8_t> costs(squared);
        std::int32_t count = 0;
        std::int32_t reaches = 0;
        std::int32_t turns = 0;
        std::array<std::int32_t, 2 * room> way{};
        const bool fine = loum_mosaic_leaf_pieces(made, 0, 1, 1, pieces.data(), costs.data(),
                                                  static_cast<std::int32_t>(squared), &count) == LOUM_OK &&
                          loum_mosaic_reaches(made, 0, start, start, goal, goal, &reaches) == LOUM_OK &&
                          loum_mosaic_way_on(made, 0, start, start, goal, goal, way.data(),
                                             static_cast<std::int32_t>(room), &turns) == LOUM_OK;
        const auto open =
            static_cast<std::size_t>(std::ranges::count_if(costs, [](std::uint8_t cost) -> bool { return cost != 0; }));
        const std::size_t blocked = sides % 2 == 0 ? 0 : 1;
        check(fine && std::cmp_equal(count, squared) && open == squared - blocked,
              "The middle tile is cut, its sub-tiles open but the one whose centre the square covers.");
        check(reaches == 1 && turns > 0, "A unit on it reaches the far corner, and is given its way there.");
        check((ground.masks.at(middle) == 0) == (sides % 2 == 0), "Its mask is 0 at an even size alone.");
        check(loum_mosaic_free(made) == LOUM_OK, "Freed.");
    }
}

// The distance from the segment from `first` to `last` to the closed square from `low` to `high`, in doubles: 0 where
// they meet.
[[nodiscard]] auto to_square(const Plane& first, const Plane& last, const Plane& low, const Plane& high) -> double {
    const auto inside = [&](const Plane& point) -> bool {
        return point.across >= low.across && point.across <= high.across && point.down >= low.down &&
               point.down <= high.down;
    };
    if (inside(first) || inside(last)) { return 0; }
    const std::array<Plane, 4> corners = {low, Plane{.across = high.across, .down = low.down}, high,
                                          Plane{.across = low.across, .down = high.down}};
    double least = std::numeric_limits<double>::max();
    for (std::size_t i = 0; i < corners.size(); ++i) {
        const Plane& from = corners.at(i);
        const Plane& onto = corners.at((i + 1) % corners.size());
        if (side_of(first, last, from) * side_of(first, last, onto) <= 0 &&
            side_of(from, onto, first) * side_of(from, onto, last) <= 0) {
            return 0;
        }
        least = std::min(
            {least, to_segment(from, first, last), to_segment(first, from, onto), to_segment(last, from, onto)});
    }
    return least;
}

// Decision 474's arithmetic, against floating point away from the edge: segments, short and long, and points, against
// squares a tile a side, nearer than a radius or not.
auto the_square_test_agrees_with_floating_point() -> void {
    constexpr std::uint32_t seed = 474;
    constexpr int segments = 20000;
    constexpr double near = 1e-3;
    constexpr std::int64_t extent = 12 * twice_milli;
    constexpr std::int64_t reach = 3 * twice_milli;
    constexpr int long_every = 5;
    constexpr int point_every = 7;
    constexpr std::int64_t most_radius = milli;
    constexpr std::int64_t squares = 4;   // the square's tile drawn among four each way
    constexpr std::int64_t first_square = 4;
    constexpr int seen_share = 20;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same draws on every run
    int agreed = 0;
    int nearer = 0;
    bool same = true;
    for (int segment = 0; segment < segments; ++segment) {
        const Half low{.across = (draw_below(random, squares) + first_square) * twice_milli,
                       .down = (draw_below(random, squares) + first_square) * twice_milli};
        const Half high{.across = low.across + twice_milli, .down = low.down + twice_milli};
        const Half start{.across = draw_below(random, extent), .down = draw_below(random, extent)};
        const std::int64_t far = segment % long_every == 0 ? extent : reach;
        const Half end =
            segment % point_every == 0
                ? start
                : Half{.across = std::clamp<std::int64_t>(start.across + draw_below(random, 2 * far) - far, 0, extent),
                       .down = std::clamp<std::int64_t>(start.down + draw_below(random, 2 * far) - far, 0, extent)};
        const std::int64_t radius = 1 + draw_below(random, most_radius);
        const double apart =
            to_square(plane_of(start), plane_of(end), plane_of(low), plane_of(high)) - static_cast<double>(2 * radius);
        if (std::abs(apart) < near) { continue; }
        const bool exact = loum::mosaic::nearer_than(start, end, low, high, radius);
        same = same && exact == (apart < 0);
        ++agreed;
        nearer += exact ? 1 : 0;
    }
    constexpr std::int64_t apart_by = 300;   // the point's milli-tiles past the square's edge
    const Half low{.across = 0, .down = 0};
    const Half high{.across = twice_milli, .down = twice_milli};
    const Half touching{.across = twice_milli + (2 * apart_by), .down = milli};
    const Half on_it{.across = 1, .down = 1};
    const Half further_on{.across = 3, .down = 3};
    check(same, "The exact test says what doubles say, away from the edge.");
    check(nearer > segments / seen_share && agreed - nearer > segments / seen_share, "Both answers are seen often.");
    check(!loum::mosaic::nearer_than(touching, touching, low, high, apart_by) &&
              loum::mosaic::nearer_than(touching, touching, low, high, apart_by + 1),
          "A point exactly the radius off is no nearer: touching is allowed.");
    check(!loum::mosaic::nearer_than(touching, touching, low, high, 0) &&
              loum::mosaic::nearer_than(on_it, further_on, low, high, 1),
          "Nothing is nearer than a radius of 0, and a segment on the square is nearer than any other.");
}

// A ground of grass at 5 a side, `width` by `height`, with the tiles at `water` nothing crosses and the tile at `cut`
// cut by a mask blocking its first sub-tile alone.
[[nodiscard]] auto ground_with_water(std::int32_t width, std::int32_t height, std::span<const std::size_t> water,
                                     std::size_t cut) -> Ground {
    Ground ground = open_ground(width, height, messy_sub_tiles);
    for (const std::size_t tile : water) { ground.costs.at(tile) = 0; }
    ground.masks.at(cut) = 1;
    return ground;
}

// Decision 474: on a three by three map, water at tile (2, 1) and tile (1, 1) cut beside it, its sub-tiles' centres
// 100, 300, 500, 700 and 900 milli-tiles from the water. A sub-tile is closed to a kind whose radius is more than its
// distance, and open to one whose radius is that distance, touching allowed. The whole tile (0, 1), its centre half a
// tile from the map's edge, is open up to a radius of half a tile and closed past it.
auto a_leaf_nearer_a_tile_it_cant_cross_than_its_radius_is_closed() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::array<std::size_t, 1> water = {5};
    constexpr std::size_t cut = 4;
    constexpr std::int32_t row = 1500;
    constexpr std::int32_t nearest = 1900;   // the cut tile's last sub-tile column: 100 from the water
    constexpr std::int32_t next = 1700;      // 300 from it
    constexpr std::int32_t whole = 500;      // the whole tile (0, 1)'s centre: 500 from the map's edge
    constexpr std::int64_t nearest_off = 100;
    constexpr std::int64_t next_off = 300;
    constexpr std::int64_t whole_off = 500;
    const Ground ground = ground_with_water(side, side, water, cut);
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const auto cost_of = [&](std::int64_t radius, std::int32_t across) -> Cost {
        const Hierarchy tables{layout, ground.costs, radius};
        return tables.cost(tables.leaf_at(Point{.across = across, .down = row}));
    };
    check(cost_of(0, nearest) != 0 && cost_of(nearest_off, nearest) != 0 && cost_of(nearest_off + 1, nearest) == 0,
          "A sub-tile 100 from the water is open at a radius of 0 and 100, closed at 101.");
    check(cost_of(next_off, next) != 0 && cost_of(next_off + 1, next) == 0,
          "One 300 from it is open at 300, closed at 301.");
    check(cost_of(whole_off, whole) != 0 && cost_of(whole_off + 1, whole) == 0 && cost_of(milli, whole) == 0,
          "A whole tile half a tile from the map's edge is open at half a tile, closed past it.");
}

// Decision 474's line test: on a five by three map, water at tile (2, 0), a line along y = 1,300, 300 from the water,
// is clear to a kind of radius 300 and not to one of 301; a point 150 from it alike at 150 and 151; and a line 200 in
// from the map's top edge, at 200 and 201.
auto a_line_keeps_the_radius_off_tiles_it_cant_cross_and_the_maps_edge() -> void {
    constexpr std::int32_t width = 5;
    constexpr std::int32_t height = 3;
    constexpr std::array<std::size_t, 1> water = {2};
    constexpr std::size_t cut = 14;   // far from the water
    const Ground ground = ground_with_water(width, height, water, cut);
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const auto clear = [&](std::int64_t radius, Point from, Point onto) -> bool {
        const Hierarchy tables{layout, ground.costs, radius};
        return tables.clear(from, onto);
    };
    constexpr std::int64_t line_off = 300;
    constexpr std::int64_t point_off = 150;
    constexpr std::int64_t edge_off = 200;
    const Point west{.across = 500, .down = 1300};
    const Point east{.across = 4500, .down = 1300};
    check(clear(0, west, east) && clear(line_off, west, east) && !clear(line_off + 1, west, east),
          "A line 300 from the water is clear at 300, touching, and not at 301.");
    const Point below{.across = 2500, .down = 1150};
    check(clear(point_off, below, below) && !clear(point_off + 1, below, below),
          "A point 150 from it, at 150 and 151.");
    const Point left{.across = 3500, .down = 200};
    const Point right{.across = 4500, .down = 200};
    check(clear(edge_off, left, right) && !clear(edge_off + 1, left, right),
          "A line 200 from the map's edge, at 200 and 201.");
}

// Decision 474's step test: a whole tile (0, 0) and the sub-tile of the cut tile (1, 0) at its last row's first
// column, centres (500, 500) and (1,100, 900), share an edge; water at tile (0, 1) has its corner (1,000, 1,000) 141
// from the sub-tile's centre and about 139 from the step between them. A kind of radius 140 has the sub-tile open and
// no step to it from the whole tile, its route going round; one of 130 has the step, its route that one step.
auto a_step_keeps_the_radius_off_a_corner_it_passes() -> void {
    constexpr std::int32_t side = 3;
    constexpr std::array<std::size_t, 1> water = {3};
    constexpr std::size_t cut = 1;
    constexpr Point whole{.across = 500, .down = 500};
    constexpr Point beside{.across = 1100, .down = 900};
    constexpr std::size_t room = 8;
    constexpr std::uint64_t far_sub_tile = std::uint64_t{1} << 4U;   // its first row's last: far from the step
    constexpr std::int64_t stepped = 130;
    constexpr std::int64_t passing = 140;
    constexpr std::int64_t closing = 142;
    Ground ground = ground_with_water(side, side, water, cut);
    ground.masks.at(cut) = far_sub_tile;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    // Whether the sub-tile is open, and how many turns the route to it from the whole tile's centre has.
    const auto route_of = [&](std::int64_t radius) -> std::pair<bool, std::int32_t> {
        const Hierarchy tables{layout, ground.costs, radius};
        Search search{sizes_of(tables)};
        std::vector<std::int32_t> points(2 * room);
        Cost cost = 0;
        const std::int32_t count = search.route(tables, 0, whole, beside, points, cost);
        return {tables.cost(tables.leaf_at(beside)) != 0, count};
    };
    check(route_of(stepped) == std::pair{true, 1}, "At 130, the sub-tile is open and one step away.");
    const auto [open, turns] = route_of(passing);
    check(open && turns > 1, "At 140, it's open, and the step passing the corner is none: its route goes round.");
    check(!route_of(closing).first, "At 142, it's closed.");
}

// Decision 474's way out against squares, against floating point away from the edge: segments starting within a
// radius of a tile, or near it, and moving every way, short and long.
auto the_way_out_of_a_square_agrees_with_floating_point() -> void {
    constexpr std::uint32_t seed = 198;
    constexpr int segments = 20000;
    constexpr double near = 1e-3;
    constexpr std::int64_t square_at = 8 * twice_milli;
    constexpr std::int64_t most_radius = milli;
    constexpr std::int64_t reach = 4 * twice_milli;
    constexpr int long_every = 5;
    constexpr int seen_share = 20;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same draws on every run
    const Half low{.across = square_at, .down = square_at};
    const Half high{.across = square_at + twice_milli, .down = square_at + twice_milli};
    int agreed = 0;
    int left = 0;
    int cut = 0;
    bool same = true;
    for (int segment = 0; segment < segments; ++segment) {
        const std::int64_t radius = 1 + draw_below(random, most_radius);
        const std::int64_t band = (4 * radius) + 2;   // starts drawn round the square, out to twice the radius
        const Half start{.across = low.across - band + draw_below(random, twice_milli + (2 * band)),
                         .down = low.down - band + draw_below(random, twice_milli + (2 * band))};
        const std::int64_t far = segment % long_every == 0 ? 4 * reach : reach;
        const Half end{.across = start.across + draw_below(random, 2 * far) - far,
                       .down = start.down + draw_below(random, 2 * far) - far};
        if (end.across == start.across && end.down == start.down) { continue; }
        const double start_off = to_square(plane_of(start), plane_of(start), plane_of(low), plane_of(high));
        const double least = to_square(plane_of(start), plane_of(end), plane_of(low), plane_of(high));
        const auto grown = static_cast<double>(2 * radius);
        const Plane nearest{.across = std::clamp(plane_of(start).across, plane_of(low).across, plane_of(high).across),
                            .down = std::clamp(plane_of(start).down, plane_of(low).down, plane_of(high).down)};
        const Leaving expected =
            leaving_in_doubles(start_off, heading_of(plane_of(start), plane_of(end), nearest), grown, false);
        if (expected == Leaving::tie || std::abs(least - grown) < near) { continue; }
        const bool leaves = loum::mosaic::leaves_square(start, end, low, high, radius);
        const bool cuts = loum::mosaic::square_cuts(start, end, low, high, radius);
        same = same && leaves == (expected == Leaving::yes) && cuts == (least < grown && expected == Leaving::no);
        ++agreed;
        left += leaves ? 1 : 0;
        cut += cuts ? 1 : 0;
    }
    check(same, "The way out says what doubles say, away from the edge, and a square cuts the rest nearer.");
    check(left > segments / seen_share && cut > segments / seen_share && agreed - left - cut > segments / seen_share,
          "Lines leaving, cut and clear are each seen often.");
    const Half beside{.across = low.across - 2, .down = low.down + milli};   // a milli-tile west of the square
    const Half west{.across = beside.across - twice_milli, .down = beside.down};
    const Half north{.across = beside.across, .down = beside.down - twice_milli};
    const Half east{.across = beside.across + 1, .down = beside.down};
    check(loum::mosaic::leaves_square(beside, west, low, high, 2) &&
              loum::mosaic::leaves_square(beside, north, low, high, 2),
          "A milli-tile off it, moving away or along it, it leaves.");
    check(!loum::mosaic::leaves_square(beside, east, low, high, 2) &&
              !loum::mosaic::leaves_square(beside, beside, low, high, 2) &&
              !loum::mosaic::leaves_square(Half{.across = low.across, .down = beside.down}, west, low, high, 2) &&
              !loum::mosaic::leaves_square(beside, west, low, high, 0),
          "Toward it, a point, a start on it and a radius of 0 never do.");
}

// Decision 474's way out against shapes, against floating point away from the edge: segments starting near a trunk, a
// boulder and a ring of stones, within a radius of them or not, moving every way.
auto the_way_out_of_a_shape_agrees_for(std::int64_t radius, std::mt19937& random) -> void {
    constexpr std::int32_t side = 8;
    constexpr int segments = 6000;
    constexpr std::int64_t inset = 2500;
    constexpr std::int64_t spread = 3000;
    constexpr std::int64_t around = 2400;   // half milli-tiles round an object's point a start is drawn in
    constexpr std::int64_t short_reach = 1200;
    constexpr int long_every = 4;
    constexpr int seen_share = 50;
    Ground ground = open_ground(side, side, messy_sub_tiles);
    ground.kinds = {trunk(), boulder(), ring_of_stones()};
    ground.radius = radius;
    for (std::size_t kind = 0; kind < ground.kinds.size(); ++kind) {
        ground.objects.push_back(Placed{.across = static_cast<std::int32_t>(inset + draw_below(random, spread)),
                                        .down = static_cast<std::int32_t>(inset + draw_below(random, spread)),
                                        .kind = static_cast<std::int32_t>(kind)});
    }
    mask(ground);
    const std::shared_ptr<Layout> layout = layout_of(ground);
    int agreed = 0;
    int cut = 0;
    int exempted = 0;
    bool same = true;
    for (int segment = 0; segment < segments; ++segment) {
        const Placed& near = ground.objects.at(static_cast<std::size_t>(segment) % ground.objects.size());
        const Half start{.across = (2 * std::int64_t{near.across}) + draw_below(random, 2 * around) - around,
                         .down = (2 * std::int64_t{near.down}) + draw_below(random, 2 * around) - around};
        const std::int64_t reach = segment % long_every == 0 ? 4 * short_reach : short_reach;
        const Half end{.across = start.across + draw_below(random, 2 * reach) - reach,
                       .down = start.down + draw_below(random, 2 * reach) - reach};
        if (end.across == start.across && end.down == start.down) { continue; }
        bool left = false;
        const Verdict expected = shape_cut_in_doubles(ground, start, end, static_cast<double>(2 * radius), left);
        if (expected == Verdict::tie) { continue; }
        const bool exact = layout->cuts(start, end, radius);
        same = same && exact == (expected == Verdict::cut);
        ++agreed;
        cut += exact ? 1 : 0;
        exempted += left && !exact ? 1 : 0;   // within the radius of an edge it leaves, and cut by nothing else
    }
    check(same, "The shape test with its way out says what doubles say, away from the edge.");
    check(cut > segments / seen_share && agreed - cut > segments / seen_share, "Both answers are seen often.");
    check(exempted > segments / seen_share, "Lines the way out leaves clear are seen often.");
}

auto the_way_out_of_a_shape_agrees_with_floating_point() -> void {
    constexpr std::uint32_t seed = 1980;
    constexpr std::int64_t small = 200;
    constexpr std::int64_t large = 400;
    std::mt19937 random{seed};   // NOLINT(cert-msc32-c,cert-msc51-cpp): a test's seed, the same draws on every run
    the_way_out_of_a_shape_agrees_for(small, random);
    the_way_out_of_a_shape_agrees_for(large, random);
}

// Decision 474's way out in the line test, on a five by three map with water at tile (2, 0) and a kind of radius 300:
// from 200 below the water, a line moving away or along it is clear, one moving toward it isn't, nor the point alone,
// nor a line from the water's very edge; one moving away that comes within the radius of the map's edge, which it
// didn't start near, is cut. And from 190 off a trunk's lowest vertex, on an open sub-tile, at a radius of 200: away
// or along it clear, toward it and the point alone not.
auto a_line_leaves_what_it_starts_too_near() -> void {
    constexpr std::int32_t width = 5;
    constexpr std::int32_t height = 3;
    constexpr std::array<std::size_t, 1> water = {2};
    constexpr std::size_t cut = 14;
    constexpr std::int64_t radius = 300;
    constexpr Point start{.across = 2500, .down = 1200};         // 200 below the water
    constexpr Point away{.across = 2500, .down = 2500};          // 500 from the map's bottom edge
    constexpr Point along{.across = 4500, .down = 1200};         // 500 from its right edge
    constexpr Point back{.across = 500, .down = 1300};           // west, a little away
    constexpr Point toward{.across = 2600, .down = 1100};        // up and east, nearer it
    constexpr Point on_it{.across = 2500, .down = 1000};         // on the water's edge
    constexpr Point by_the_edge{.across = 3900, .down = 2900};   // 100 from the bottom edge
    const Ground ground = ground_with_water(width, height, water, cut);
    const Hierarchy tables{layout_of(ground), ground.costs, radius};
    check(tables.clear(start, away) && tables.clear(start, along) && tables.clear(start, back),
          "200 below the water, a line moving away from it, or along it, is clear.");
    check(!tables.clear(start, toward) && !tables.clear(start, start),
          "One moving toward it isn't, nor the point alone.");
    check(!tables.clear(on_it, away), "Nor one from the water's very edge, moving away.");
    check(!tables.clear(start, by_the_edge),
          "One moving away that comes within the radius of the map's edge is cut by it.");
    constexpr std::int32_t side = 3;
    constexpr std::int32_t middle = 1500;
    constexpr std::int64_t thick = 200;
    constexpr Point below{.across = middle, .down = 1810};   // 190 below the trunk's lowest vertex, (1,500, 1,620)
    constexpr Point down{.across = middle, .down = 2500};
    constexpr Point beside{.across = 2500, .down = 1810};
    constexpr Point nearer{.across = middle, .down = 1750};
    Ground wood = open_ground(side, side, messy_sub_tiles);
    wood.kinds = {trunk()};
    wood.objects = {Placed{.across = middle, .down = middle, .kind = 0}};
    wood.radius = thick;
    mask(wood);
    const Hierarchy woods{layout_of(wood), wood.costs, thick};
    check(woods.cost(woods.leaf_at(below)) != 0, "Its sub-tile is open: its centre is 280 from the trunk.");
    check(woods.clear(below, down) && woods.clear(below, beside),
          "From 190 off the trunk, a line moving away from it, or along it, is clear.");
    check(!woods.clear(below, nearer) && !woods.clear(below, below),
          "One moving toward it isn't, nor the point alone.");
}

// The way out is the review's rule, obstacle by obstacle, never the union of them: a five by three map with water at
// tiles (1, 0) and (2, 0), a kind of radius 300. From 200 below the first tile and 538 from the second, a line straight
// away from the wall is clear, but one along it is cut by the second tile, which it didn't start within the radius
// of. The map's edge alike, the tiles past it one by one: from 200 above the bottom edge, along it cut by the next one,
// away from it clear. And a boulder at (2,500, 1,500), a kind of radius 200, its long side along y = 1,650: from 160
// below the side's middle, on an open sub-tile, a line away from it is clear (the edge's inside), one along it a little
// way too, keeping 219 off its corner; one along it further is cut by the corner, the next edge's far end, which it
// passes 160 off, every leaf it meets open; and one toward it is cut.
auto the_way_out_is_obstacle_by_obstacle() -> void {
    constexpr std::int32_t width = 5;
    constexpr std::int32_t height = 3;
    constexpr std::array<std::size_t, 2> water = {1, 2};
    constexpr std::size_t cut = 14;
    constexpr std::int64_t radius = 300;
    constexpr Point start{.across = 1500, .down = 1200};
    constexpr Point away{.across = 1500, .down = 2500};
    constexpr Point along{.across = 3500, .down = 1200};
    const Ground ground = ground_with_water(width, height, water, cut);
    const Hierarchy tables{layout_of(ground), ground.costs, radius};
    check(tables.clear(start, away), "Straight away from a wall of two tiles: clear.");
    check(!tables.clear(start, along), "Along it: cut by the tile it didn't start near.");
    constexpr Point by_the_edge{.across = 3500, .down = 2800};   // 200 above the bottom edge, 538 from (2, 3)
    constexpr Point on_along{.across = 1500, .down = 2800};
    constexpr Point off_the_edge{.across = 3500, .down = 1500};
    check(!tables.clear(by_the_edge, on_along) && tables.clear(by_the_edge, off_the_edge),
          "Along the map's edge from within the radius of it: cut by the next tile past it; away from it: clear.");
    constexpr std::int32_t middle_x = 2500;
    constexpr std::int32_t middle_y = 1500;
    constexpr std::int64_t thick = 200;
    // 160 below the long side, from (2,150, 1,650) to (2,850, 1,650).
    constexpr Point under{.across = middle_x, .down = 1810};
    constexpr Point down{.across = middle_x, .down = 2600};
    constexpr Point beside{.across = 2700, .down = 1810};   // 219 from the corner (2,850, 1,650)
    constexpr Point past{.across = 3500, .down = 1810};
    constexpr Point upward{.across = middle_x, .down = 1805};
    Ground rocky = open_ground(width, height, messy_sub_tiles);
    rocky.kinds = {boulder()};
    rocky.objects = {Placed{.across = middle_x, .down = middle_y, .kind = 0}};
    rocky.radius = thick;
    mask(rocky);
    const Hierarchy boulders{layout_of(rocky), rocky.costs, thick};
    check(boulders.cost(boulders.leaf_at(under)) != 0, "Its sub-tile is open: its centre is 250 from the side.");
    check(boulders.clear(under, down) && boulders.clear(under, beside),
          "From 160 below a boulder's long side, a line away from it is clear, and one along it a little way.");
    check(!boulders.clear(under, past), "One along it further is cut by the corner it passes 160 off.");
    check(!boulders.clear(under, upward), "One toward it is cut.");
}

// The edge of `tables` from `from` to `onto`, two nodes: its place among `from`'s edges, or none.
[[nodiscard]] auto edge_between(const Hierarchy& tables, loum::mosaic::Node from, loum::mosaic::Node onto)
    -> std::size_t {
    const std::span<const loum::mosaic::Edge> edges = tables.edges(from);
    for (std::size_t index = 0; index < edges.size(); ++index) {
        if (edges[index].to == onto) { return index; }
    }
    return edges.size();
}

// Lanes in the 64 by 64 tiles from column `first` of `ground`, at 8 a side: every odd row of sub-tiles blocked but for
// a gap at its end on the side the lanes leave by when it's 1 past a multiple of 4, at the other end else, so one
// winding way runs from the first lane to the last. In the first and last rows of tiles the lanes' column on that side
// is blocked but on the first lane and the last, those gaps a column further in: so the open tile beyond each end
// touches that one lane alone.
auto lay_lanes(Ground& ground, std::int32_t first, bool east) -> void {
    constexpr std::int64_t sides = 8;
    constexpr std::int32_t block = 64;
    constexpr std::int64_t rows_of_four = 4;
    constexpr std::int64_t last = (block * sides) - 1;   // the lanes' last column of sub-tiles, and the last lane's
    constexpr std::int64_t last_lane = last - 1;
    const auto blocked = [&](std::int64_t lane, std::int64_t along, bool end_row) -> bool {
        const std::int64_t from_side = east ? last - along : along;   // sub-tiles from the side the lanes leave by
        if (lane % 2 == 0) { return end_row && from_side == 0 && lane != 0 && lane != last_lane; }
        const std::int64_t near_gap = end_row ? 1 : 0;
        return from_side != (lane % rows_of_four == 1 ? near_gap : last);
    };
    for (std::int32_t row = 0; row < block; ++row) {
        const bool end_row = row == 0 || row + 1 == block;
        for (std::int32_t column = 0; column < block; ++column) {
            std::uint64_t bits = 0;
            for (std::int64_t sub = 0; sub < sides * sides; ++sub) {
                const std::int64_t lane = (std::int64_t{row} * sides) + (sub / sides);
                const std::int64_t along = (std::int64_t{column} * sides) + (sub % sides);
                if (blocked(lane, along, end_row)) { bits |= std::uint64_t{1} << static_cast<std::uint64_t>(sub); }
            }
            ground.masks.at(place(first + column, row, ground.width)) = bits;
        }
    }
}

// The nodes of `tables` on tiles from column `first` to `last`.
[[nodiscard]] auto nodes_in(const Hierarchy& tables, std::int32_t first, std::int32_t last)
    -> std::vector<loum::mosaic::Node> {
    std::vector<loum::mosaic::Node> found;
    for (std::size_t node = 0; node < tables.nodes(); ++node) {
        const auto number = static_cast<loum::mosaic::Node>(node);
        const std::int32_t column = tables.spot(tables.leaf(number)).across;
        if (column >= first && column <= last) { found.push_back(number); }
    }
    return found;
}

// What the edge between the two nodes of `ends` costs whole, and whether it holds `wide_edge`; none without two.
[[nodiscard]] auto wide_between(const Hierarchy& tables, const std::vector<loum::mosaic::Node>& ends)
    -> std::pair<Cost, bool> {
    if (ends.size() != 2) { return {0, false}; }
    const std::size_t index = edge_between(tables, ends[0], ends[1]);
    const std::span<const loum::mosaic::Edge> edges = tables.edges(ends[0]);
    return {tables.edge_cost(ends[0], index), index < edges.size() && edges[index].cost == loum::mosaic::wide_edge};
}

// Two edits of the lanes' map of `a_way_past_32_bits_is_kept_whole`, each leaving a fresh build's tables, whole
// costs and all (decision 430): one of a tile of the corridor, whose storage tile alone is worked out again, the lanes'
// edges numbered again where they lie; and one of the dearer lanes' whole block, 255 to 254, its one piece's edges
// found again, the way along them still past 32 bits.
auto edits_keep_the_whole_costs(Ground& ground, const std::shared_ptr<Layout>& layout, Hierarchy& tables) -> void {
    constexpr std::int32_t corridor_tile = 100;   // on the corridor's first row
    constexpr std::uint8_t dearer = 2;
    constexpr std::uint8_t cheaper = 254;
    const std::array<std::pair<Rectangle, std::uint8_t>, 2> edits = {
        std::pair{Rectangle{.left = corridor_tile, .top = 0, .right = corridor_tile, .bottom = 0}, dearer},
        std::pair{Rectangle{.left = 0, .top = 0, .right = storage_last, .bottom = storage_last}, cheaper}};
    bool same = true;
    for (const auto& [area, cost] : edits) {
        for (std::int32_t row = area.top; row <= area.bottom; ++row) {
            for (std::int32_t column = area.left; column <= area.right; ++column) {
                ground.costs.at(place(column, row, ground.width)) = cost;
            }
        }
        edit(ground, *layout, tables, area);
        const std::shared_ptr<Layout> fresh_layout = layout_of(ground);
        const Hierarchy fresh{fresh_layout, ground.costs, 0};
        same = same && same_leaves(tables, fresh);
    }
    check(same, "After an edit of the corridor or of the lanes, the tables are a fresh build's, whole costs and all.");
    check(wide_between(tables, nodes_in(tables, 0, storage_last)).second,
          "The dearer lanes' edge is still past 32 bits.");
}

// PR #169's review: an edge through a piece whose way winds past 2^32 - 1 is kept whole. Two storage tiles of lanes
// at 8 a side, 256 lanes of 512 sub-tiles each, one at cost 255 (about 8.3e9 along them) and one at cost 180 (about
// 5.9e9), and between them a corridor of whole tiles at cost 1, from the first lanes' ends to the second's, a column
// of it going on south past the box round the goal. Each lanes' piece has a node at each end, and the edge between
// them is the way along the lanes, past 32 bits. A route from the corridor's north end to its south takes the
// cheaper lanes; before, both edges were held at 2^32 - 1 and it took the dearer.
auto a_way_past_32_bits_is_kept_whole() -> void {
    constexpr std::int32_t width = 192;
    constexpr std::int32_t height = 134;
    constexpr std::int32_t sides = 8;
    constexpr std::int32_t block = 64;
    constexpr std::int32_t corridor = 64;       // the corridor's column, and its rows' first
    constexpr std::int32_t cheap_first = 128;   // the cheaper lanes' first column
    constexpr std::uint8_t dear = LOUM_PATH_MAX_COST;
    constexpr std::uint8_t cheap = 180;
    constexpr std::size_t room = 1024;
    Ground ground = open_ground(width, height, sides);
    std::ranges::fill(ground.costs, std::uint8_t{0});
    for (std::int32_t row = 0; row < block; ++row) {
        for (std::int32_t column = 0; column < block; ++column) {
            ground.costs.at(place(column, row, width)) = dear;
            ground.costs.at(place(cheap_first + column, row, width)) = cheap;
        }
    }
    for (std::int32_t column = corridor; column < cheap_first; ++column) {
        ground.costs.at(place(column, 0, width)) = 1;
        ground.costs.at(place(column, block - 1, width)) = 1;
    }
    for (std::int32_t row = block - 1; row < height; ++row) { ground.costs.at(place(corridor, row, width)) = 1; }
    lay_lanes(ground, 0, true);
    lay_lanes(ground, cheap_first, false);
    const std::shared_ptr<Layout> layout = layout_of(ground);
    Hierarchy tables{layout, ground.costs, 0};
    const auto [dear_way, dear_wide] = wide_between(tables, nodes_in(tables, 0, block - 1));
    const auto [cheap_way, cheap_wide] = wide_between(tables, nodes_in(tables, cheap_first, width - 1));
    check(dear_wide && cheap_wide, "Each lanes' piece has a node at each end, their edge marked past 32 bits.");
    check(cheap_way > Cost{loum::mosaic::wide_edge} && dear_way > cheap_way,
          "Each edge costs its lanes whole, the dearer more.");
    Search search{sizes_of(tables)};
    std::vector<std::int32_t> points(2 * room);
    Cost across = 0;
    constexpr std::int32_t corridor_middle = (corridor * LOUM_MOSAIC_MILLI) + (LOUM_MOSAIC_MILLI / 2);
    constexpr std::int32_t south = (height * LOUM_MOSAIC_MILLI) - (LOUM_MOSAIC_MILLI / 2);
    const std::int32_t count = search.route(tables, 0, Point{.across = corridor_middle, .down = LOUM_MOSAIC_MILLI / 2},
                                            Point{.across = corridor_middle, .down = south}, points, across);
    check(count > 0 && across > cheap_way && across < dear_way, "The route takes the cheaper lanes.");
    check(tables.hash() == tables.hashed_again(), "Its hash is its tables', the whole costs among them.");
    edits_keep_the_whole_costs(ground, layout, tables);
}

// What loum_mosaic_new refuses: each argument not as loum_mosaic.h says, one at a time.
auto the_abi_refuses_a_ground_not_as_said(const Ground& ground, std::span<const std::int32_t> shapes) -> void {
    constexpr std::int32_t not_a_side = 3;
    constexpr std::uint64_t sub_tile_past = 25;   // a bit past 5 by 5
    constexpr std::int32_t inside = 500;
    constexpr std::int32_t far_vertex = LOUM_MOSAIC_MAX_REACH + 1;
    constexpr std::int32_t span = LOUM_MOSAIC_MAX_SPAN;
    constexpr std::int32_t small = 10;
    constexpr std::int32_t three = 3;
    loum_mosaic none = 0;
    std::vector<std::uint64_t> past = ground.masks;
    past.front() = std::uint64_t{1} << sub_tile_past;
    const std::span<const std::uint64_t> masks = ground.masks;
    // A ring of two vertices, a vertex too far, and a kind spanning too wide.
    // The ground's two kinds: the first of one shape of one ring, the second of none.
    const std::vector<std::int32_t> two_vertices = {1, 1, 2, 0, 0, small, 0, 0};
    const std::vector<std::int32_t> far = {1, 1, three, 0, 0, far_vertex, 0, 0, small, 0};
    const std::vector<std::int32_t> wide = {1, 1, three, 0, 0, span, 0, 0, small, 0};
    const std::vector<std::int32_t> narrow = {1, 1, three, 0, 0, span - 1, 0, 0, small, 0};
    std::vector<std::int32_t> trailing{shapes.begin(), shapes.end()};
    trailing.push_back(0);
    const std::vector<std::int32_t> off_map = {0, ground.height * LOUM_MOSAIC_MILLI, 0};
    const std::vector<std::int32_t> no_kind = {inside, inside, static_cast<std::int32_t>(ground.kinds.size())};
    const std::vector<std::int32_t> short_object = {inside, inside};
    const bool refusals = refused(make(ground, asked(not_a_side), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, past), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, masks.first(masks.size() - 1)), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, two_vertices), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, far), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, wide), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, trailing), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, shapes, off_map), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, shapes, no_kind), none)) &&
                          refused(make(ground, asked(messy_sub_tiles, {}, shapes, short_object), none));
    Asked too_wide = asked(messy_sub_tiles);
    too_wide.radius = LOUM_MOSAIC_MAX_RADIUS + 1;
    Asked below = asked(messy_sub_tiles);
    below.radius = -1;
    const bool radii = refused(make(ground, too_wide, none)) && refused(make(ground, below, none));
    const std::int32_t radius = 0;
    const auto length = static_cast<std::int64_t>(ground.costs.size());
    const auto masks_length = length;
    const bool nulls =
        refused(loum_mosaic_new(ground.width, ground.height, 1, ground.costs.data(), length, messy_sub_tiles, nullptr,
                                masks_length, 0, nullptr, 0, nullptr, 0, &radius, 1, &none)) &&
        refused(loum_mosaic_new(ground.width, ground.height, 1, ground.costs.data(), length, messy_sub_tiles, nullptr,
                                0, 0, nullptr, 0, nullptr, 0, nullptr, 1, &none));
    check(refusals && radii && nulls && none == 0,
          "Sub-tiles, masks, shapes, objects and radii not as loum_mosaic.h says are refused.");
    // Each of those shapes refused for what it's said to be: the same just inside the span is taken.
    loum_mosaic taken = 0;
    check(make(ground, asked(messy_sub_tiles, {}, narrow), taken) == LOUM_OK && loum_mosaic_free(taken) == LOUM_OK,
          "Shapes spanning just under LOUM_MOSAIC_MAX_SPAN are taken.");
}

// What a mosaic made with objects refuses of an edit.
auto the_abi_refuses_edits_not_as_said(loum_mosaic made) -> void {
    constexpr std::uint64_t sub_tile_past = 25;
    constexpr std::int32_t outside = 5 * LOUM_MOSAIC_MILLI;
    constexpr std::int64_t tiles = std::int64_t{2} * 2;
    constexpr std::int64_t one_object = 2 + 1;
    const std::array<std::uint8_t, tiles> patch = {1, 1, 1, 1};
    const std::array<std::int32_t, one_object> elsewhere = {outside, outside, 0};
    const std::array<std::uint64_t, tiles> past = {std::uint64_t{1} << sub_tile_past, 0, 0, 0};
    std::uint64_t before = 0;
    std::uint64_t still = 0;
    const bool edits =
        loum_mosaic_tables_hash(made, 0, &before) == LOUM_OK &&
        refused(loum_mosaic_edit(made, 0, 0, 2, 2, patch.data(), tiles, nullptr, 0, elsewhere.data(), one_object)) &&
        refused(loum_mosaic_edit(made, 0, 0, 2, 2, patch.data(), tiles, past.data(), tiles, nullptr, 0)) &&
        loum_mosaic_tables_hash(made, 0, &still) == LOUM_OK && still == before;
    check(edits, "An edit's objects outside its rectangle, or masks past its sub-tiles, are refused whole.");
}

// What a mosaic refuses of its line test and of its leaves' pieces.
auto the_abi_refuses_asks_not_as_said(loum_mosaic made, const Ground& ground) -> void {
    constexpr std::int32_t point = 100;
    std::int32_t clear = -1;
    std::int32_t count = 0;
    const std::int32_t off = ground.height * LOUM_MOSAIC_MILLI;
    const bool lines = loum_mosaic_clear(made, 0, point, point, point, point, &clear) == LOUM_OK &&
                       refused(loum_mosaic_clear(made, 1, point, point, point, point, &clear)) &&
                       refused(loum_mosaic_clear(made, 0, -1, point, point, point, &clear)) &&
                       refused(loum_mosaic_clear(made, 0, point, point, point, off, &clear)) &&
                       refused(loum_mosaic_clear(made, 0, point, point, point, point, nullptr)) &&
                       loum_mosaic_clear(0, 0, point, point, point, point, &clear) == LOUM_BAD_MOSAIC;
    check(lines, "The line test answers, and refuses a kind, a point or a pointer not as said.");
    const bool leaves = refused(loum_mosaic_leaf_pieces(made, 0, ground.width, 0, nullptr, nullptr, 0, &count)) &&
                        refused(loum_mosaic_leaf_pieces(made, 0, 0, 0, nullptr, nullptr, 1, &count)) &&
                        refused(loum_mosaic_leaf_pieces(made, 0, 0, 0, nullptr, nullptr, -1, &count)) &&
                        refused(loum_mosaic_leaf_pieces(made, 0, 0, 0, nullptr, nullptr, 0, nullptr)) &&
                        loum_mosaic_leaf_pieces(0, 0, 0, 0, nullptr, nullptr, 0, &count) == LOUM_BAD_MOSAIC &&
                        loum_mosaic_leaf_pieces(made, 0, 0, 0, nullptr, nullptr, 0, &count) == LOUM_OK && count >= 1;
    check(leaves, "The leaves' pieces answer, and refuse a tile, a room or a pointer not as said.");
}

// What a mosaic holds of its ground reads back as it was given (the Dev check's, decision 430), and what the reads
// refuse.
auto the_ground_reads_back_as_given(loum_mosaic made, const Ground& ground, std::span<const std::int32_t> objects)
    -> void {
    const auto length = static_cast<std::int64_t>(ground.masks.size());
    std::vector<std::uint64_t> masks(ground.masks.size());
    std::int32_t count = 0;
    bool fine = loum_mosaic_masks(made, masks.data(), length) == LOUM_OK && masks == ground.masks &&
                loum_mosaic_objects(made, nullptr, 0, &count) == LOUM_OK &&
                std::cmp_equal(count, ground.objects.size());
    std::vector<std::int32_t> read(objects.size());
    fine =
        fine && loum_mosaic_objects(made, read.data(), count, &count) == LOUM_OK && std::ranges::equal(read, objects);
    check(fine, "Its masks and objects read back as they were given.");
    const bool refusals = refused(loum_mosaic_masks(made, masks.data(), length - 1)) &&
                          refused(loum_mosaic_masks(made, nullptr, length)) &&
                          loum_mosaic_masks(0, masks.data(), length) == LOUM_BAD_MOSAIC &&
                          refused(loum_mosaic_objects(made, nullptr, 1, &count)) &&
                          refused(loum_mosaic_objects(made, read.data(), -1, &count)) &&
                          refused(loum_mosaic_objects(made, read.data(), 1, nullptr)) &&
                          loum_mosaic_objects(0, read.data(), 1, &count) == LOUM_BAD_MOSAIC;
    check(refusals, "The reads refuse a length, a room or a pointer not as said.");
}

// Decisions 456 and 457 across the ABI: a mosaic made with its masks, shapes and objects gives the kernel's own
// build's hash, whatever the searches it's made for; and what the ABI refuses.
auto the_abi_takes_the_ground_and_refuses_what_isnt_so() -> void {
    constexpr std::int32_t width = 70;
    constexpr std::int32_t height = 40;
    constexpr std::uint32_t trunks = 6;
    constexpr std::uint32_t boulders = 2;
    constexpr std::uint32_t seed = 459;
    constexpr std::int32_t many = 8;
    const Ground ground = wooded(Woods{.width = width, .height = height, .trunks = trunks, .boulders = boulders}, seed);
    const std::vector<std::int32_t> shapes = stream_of(ground.kinds);
    std::vector<std::int32_t> objects;
    for (const Placed& object : ground.objects) {
        objects.insert(objects.end(), {object.across, object.down, object.kind});
    }
    const Asked whole = asked(messy_sub_tiles, ground.masks, shapes, objects);
    Asked more = whole;
    more.searches = many;
    loum_mosaic one = 0;
    loum_mosaic several = 0;
    std::uint64_t first = 0;
    std::uint64_t second = 0;
    const bool fine = make(ground, whole, one) == LOUM_OK && make(ground, more, several) == LOUM_OK &&
                      loum_mosaic_tables_hash(one, 0, &first) == LOUM_OK &&
                      loum_mosaic_tables_hash(several, 0, &second) == LOUM_OK;
    const std::shared_ptr<Layout> layout = layout_of(ground);
    const Hierarchy tables{layout, ground.costs, 0};
    check(fine && first == second && first == tables.hash() && first != 0,
          "The same hash whatever the searches, the kernel's own build's.");
    the_abi_refuses_a_ground_not_as_said(ground, shapes);
    the_abi_refuses_edits_not_as_said(one);
    the_abi_refuses_asks_not_as_said(one, ground);
    the_ground_reads_back_as_given(one, ground, objects);
    check(loum_mosaic_free(one) == LOUM_OK && loum_mosaic_free(several) == LOUM_OK, "Freed.");
}

}   // namespace

auto loum::tests::mosaic_leaves_tests() -> void {
    the_leaves_are_numbered_by_tile_and_sub_tile();
    portals_on_sub_tiles_are_named_by_tile_and_sub_tile();
    steps_between_two_sizes_are_priced_by_their_shares();
    no_step_cuts_a_corner_past_a_blocked_sub_tile();
    the_shape_test_agrees_with_floating_point();
    a_line_is_clear_through_crossed_leaves_alone();
    a_line_is_clear_of_shapes_grown_by_the_radius();
    a_step_is_tested_where_the_walker_stands();
    a_turn_is_written_where_the_floored_way_bends();
    a_leaf_near_a_grown_shape_is_closed();
    a_tile_whose_centre_a_shape_covers_is_cut();
    the_square_test_agrees_with_floating_point();
    a_leaf_nearer_a_tile_it_cant_cross_than_its_radius_is_closed();
    a_line_keeps_the_radius_off_tiles_it_cant_cross_and_the_maps_edge();
    a_step_keeps_the_radius_off_a_corner_it_passes();
    the_way_out_of_a_square_agrees_with_floating_point();
    the_way_out_of_a_shape_agrees_with_floating_point();
    a_line_leaves_what_it_starts_too_near();
    the_way_out_is_obstacle_by_obstacle();
    the_abi_takes_the_ground_and_refuses_what_isnt_so();
}

auto loum::tests::mosaic_woods_tests() -> void {
    edits_with_objects_leave_a_fresh_builds_tables();
    routes_on_wooded_maps_cut_no_shape();
    a_way_past_32_bits_is_kept_whole();
}
