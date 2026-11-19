// layout.hpp: what stands on a mosaic's map, every kind of movement alike (decisions 444, 445, 453 and 454): which
// tiles are cut into sub-tiles and which of those a footprint blocks, the map objects' shapes, and the exact tests a
// step or a walker's line is held to against them. The Mosaic's leaves are read here: a tile no footprint touches is
// one leaf, a tile one does is `sub_tiles` a side of them, its blocked ones holes (m5b, #132).
//
// Every number is whole (CppRules D1): positions in milli-tiles, the shapes and the tests on the half milli-tile
// lattice, where every leaf's centre lies at every size, 62.5 milli-tiles at 8 a side among them (h1's lattice, the
// hierarchy lab's round 5). A segment against a shape is decided by 64-bit products, and 128-bit ones where a
// square is compared, never by a float: the same answer on every machine (decision 430).

#ifndef LOUM_MOSAIC_LAYOUT_HPP
#define LOUM_MOSAIC_LAYOUT_HPP

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

#include "loum_mosaic.h"

namespace loum::mosaic {

// A leaf, the least thing a route steps between: a whole tile by its place row by row in the map, `tile`; a
// sub-tile after every tile, `tiles + tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub`, `sub` its place row by row in its
// tile. So a map with no sub-tile numbers its leaves as tiles, and every number is the same build to build.
using Leaf = std::int64_t;
inline constexpr Leaf no_leaf = -1;

// A point, in milli-tiles.
struct Point {
    std::int32_t across = 0;
    std::int32_t down = 0;
};

// A point of the half milli-tile lattice: twice its milli-tiles.
struct Half {
    std::int64_t across = 0;
    std::int64_t down = 0;
};

// The point a walker stands on for `centre`, a leaf's centre, the milli-tile it lies in (decision 461): `centre`
// itself at 2, 4 and 5 a side, half a milli-tile less each way at 8, where a centre is 62.5 into its sub-tile. What a
// route's turns are written as, and so what a step's shape test and a leaf's closing are asked at, so the walker's
// line test passes wherever a route goes. A centre is never below 0.
[[nodiscard]] constexpr auto floored(Half centre) noexcept -> Half {
    return Half{.across = (centre.across / 2) * 2, .down = (centre.down / 2) * 2};
}

// A leaf's square, in milli-tiles: its first corner and its side.
struct Square {
    std::int64_t left = 0;
    std::int64_t top = 0;
    std::int64_t side = 0;
};

// A map object kind's shapes, as loum_mosaic.h takes them: each a list of closed rings in half milli-tiles from the
// object's origin, read by the even-odd rule. Kept as the edges of each shape, one after another.
struct Shapes {
    // An edge: from (`across`, `down`) by (`run_across`, `run_down`), half milli-tiles.
    struct Stroke {
        std::int64_t across = 0;
        std::int64_t down = 0;
        std::int64_t run_across = 0;
        std::int64_t run_down = 0;
    };
    // A shape's box, half milli-tiles from its kind's origin.
    struct Box {
        std::int64_t left = 0;
        std::int64_t top = 0;
        std::int64_t right = 0;
        std::int64_t bottom = 0;
    };
    std::vector<Stroke> strokes;               // every shape's edges, a shape's after another's
    std::vector<std::uint32_t> shape_firsts;   // each shape's first edge, and one past the last
    std::vector<Box> boxes;                    // each shape's box
    std::vector<std::uint32_t> kind_firsts;    // each kind's first shape, and one past the last
};

// A placed map object: its point, milli-tiles, and its kind's place among the shapes' kinds.
struct Placed {
    std::int32_t across = 0;
    std::int32_t down = 0;
    std::int32_t kind = 0;
};
// `stream`, the shapes of `kinds` kinds of map object as loum_mosaic.h's `shapes` gives them, read into `shapes`: false
// when they aren't as it says. Throws std::bad_alloc.
[[nodiscard]] auto read_shapes(std::span<const std::int32_t> stream, std::int32_t kinds, Shapes& shapes) -> bool;

// True when the segment from `start` to `end`, its ends in (a point when they're one), meets the closed square from
// `low` to `high`, half milli-tiles, or comes nearer to it than `radius` milli-tiles: a tile a kind can't cross, or one
// past the map's edge, grown by the kind's radius (decision 474), where a body may touch it and never come nearer.
// Never at a radius of 0 or less. Exact, in whole numbers, for a radius up to LOUM_MOSAIC_MAX_RADIUS and every
// coordinate under 2^27 half milli-tiles either way: a map's side and a tile past it.
[[nodiscard]] auto nearer_than(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool;

// Decision 474's way out (PR #198's review): true when the segment from `start` to `end`, apart, starts off the closed
// square from `low` to `high` but nearer to it than `radius`, and moves no nearer to it from there. A walker's points
// are rounded to the milli-tile off the lines it walks, so one can stand a few milli-tiles inside its radius; the
// distance to a square is convex along a segment, so where it doesn't fall at the start, the start is the segment's
// nearest point and the rest is no nearer, never on the square. One sign test: (start − its nearest point) · run ≥ 0.
[[nodiscard]] auto leaves_square(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool;

// `nearer_than`, but a segment that leaves the square from where it starts too near it (`leaves_square`) isn't: what a
// tile a kind can't cross, or one past the map's edge, cuts of a line (decision 474).
[[nodiscard]] auto square_cuts(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool;

// The map's sub-tiles and shapes. Nothing changes once it's made, but by `edit`, which no search runs beside.
class Layout {
public:
    // A map with no sub-tile and no shape, `box_side` tiles a side a search's box (decision 447). Throws
    // std::bad_alloc: only made inside `boundary`.
    Layout(std::int32_t width, std::int32_t height, std::int64_t box_side);
    // `masks` holds a tile's mask, `width * height` of them row by row, or none for a map with no footprint: bit
    // `sub_tiles * sy + sx` set where the footprints block that sub-tile (decision 445), `sub_tiles` 2, 4, 5 or 8.
    // `placed` stand on the map, each a kind of `shapes`. `reach` is the most a kind of movement grows a shape by,
    // milli-tiles: how far round a shape its tiles list it. All checked by the caller. A tile is cut where its mask
    // has a bit, or where a shape covers its centre (decision 465), its sub-tiles then all open but those its
    // mask blocks: a mask can't say so, its 0 meaning a whole tile and every bit at 8 a sub-tile's. Throws
    // std::bad_alloc.
    Layout(std::int32_t width, std::int32_t height, std::int64_t box_side, std::int32_t sub_tiles,
           std::span<const std::uint64_t> masks, Shapes shapes, std::span<const Placed> placed, std::int64_t reach);

    [[nodiscard]] auto width() const noexcept -> std::int32_t { return width_; }
    [[nodiscard]] auto height() const noexcept -> std::int32_t { return height_; }
    [[nodiscard]] auto tiles() const noexcept -> std::int64_t { return tiles_; }
    [[nodiscard]] auto sub_tiles() const noexcept -> std::int32_t { return sub_tiles_; }
    // How many kinds of map object the shapes are of.
    [[nodiscard]] auto object_kinds() const noexcept -> std::int32_t {
        // I2: read from a 32-bit count
        return shapes_.kind_firsts.empty() ? 0 : static_cast<std::int32_t>(shapes_.kind_firsts.size() - 1);
    }
    // How many tiles are cut into sub-tiles: none on a map no footprint touches.
    [[nodiscard]] auto split_count() const noexcept -> std::int64_t { return split_count_; }
    // The least side a leaf has, milli-tiles: a sub-tile's when some tile is cut, a tile's otherwise.
    [[nodiscard]] auto least_side() const noexcept -> std::int64_t;

    // `tile`'s mask, as given; 0 for a tile no footprint touches, for one cut where a shape covers its centre alone
    // (decision 465), and for none of the map's. The look-ups below are read as often as a search steps, so they're
    // here, where every caller sees them whole, and divide by no number of the map's but its width.
    [[nodiscard]] auto mask(std::int64_t tile) const noexcept -> std::uint64_t {
        if (tile < 0 || static_cast<std::size_t>(tile) >= mask_places_.size()) { return 0; }
        const std::uint32_t place = mask_places_[static_cast<std::size_t>(tile)];
        return place == 0 || place > masks_.size() ? 0 : masks_[place - 1];
    }
    // True when `tile` is cut into its sub-tiles: its mask has a bit, or a shape covers its centre (decision 465).
    [[nodiscard]] auto split(std::int64_t tile) const noexcept -> bool {
        return tile >= 0 && static_cast<std::size_t>(tile) < mask_places_.size() &&
               mask_places_[static_cast<std::size_t>(tile)] != 0;
    }
    // How many leaves `tile` is: 1, or `sub_tiles` squared.
    [[nodiscard]] auto leaves_of(std::int64_t tile) const noexcept -> std::int64_t {
        return split(tile) ? std::int64_t{sub_tiles_} * sub_tiles_ : 1;
    }
    // How many tiles are cut in the rectangle of tiles from (`left`, `top`) to (`right`, `bottom`), both in, clipped
    // to the map: a look-up, whatever its size.
    [[nodiscard]] auto split_in(std::int64_t left, std::int64_t top, std::int64_t right,
                                std::int64_t bottom) const noexcept -> std::int64_t;
    // The most cut tiles any square of `box_side` tiles a side holds, wherever it lies on the map: what a search's
    // box is sized for (decision 456). Counted when the masks change, never when a search asks.
    [[nodiscard]] auto most_split() const noexcept -> std::int64_t { return most_split_; }

    // The tile `leaf` is of, and its place in it: 0 for a whole tile.
    [[nodiscard]] auto tile_of(Leaf leaf) const noexcept -> std::int64_t {
        return leaf < tiles_ ? leaf : (leaf - tiles_) / room;
    }
    [[nodiscard]] auto sub_of(Leaf leaf) const noexcept -> std::int64_t {
        return leaf < tiles_ ? 0 : (leaf - tiles_) % room;
    }
    // The leaf of `tile` at `sub`; `tile` itself when it's whole.
    [[nodiscard]] auto leaf(std::int64_t tile, std::int64_t sub) const noexcept -> Leaf {
        return split(tile) ? tiles_ + (tile * room) + sub : tile;
    }
    // The leaf the point (`across`, `down`), milli-tiles of the map, lies on. A sub-tile's side is a tile's over
    // `sub_tiles` exactly (2, 4, 5 or 8), so a point's sub-tile is its milli-tiles into its tile times `sub_tiles`
    // over a tile's.
    [[nodiscard]] auto leaf_at(std::int64_t across, std::int64_t down) const noexcept -> Leaf {
        const std::int64_t tile = ((down / tile_side) * width_) + (across / tile_side);
        if (!split(tile)) { return tile; }
        return tiles_ + (tile * room) + sub_at(across, down);
    }
    // The place in its tile of the sub-tile the point (`across`, `down`) lies on, were its tile cut.
    [[nodiscard]] auto sub_at(std::int64_t across, std::int64_t down) const noexcept -> std::int64_t {
        return ((((down % tile_side) * sub_tiles_) / tile_side) * sub_tiles_) +
               (((across % tile_side) * sub_tiles_) / tile_side);
    }
    [[nodiscard]] auto square(Leaf leaf) const noexcept -> Square {
        const std::int64_t tile = tile_of(leaf);
        const std::int64_t left = (tile % width_) * tile_side;
        const std::int64_t top = (tile / width_) * tile_side;
        if (leaf < tiles_) { return Square{.left = left, .top = top, .side = tile_side}; }
        const auto sub = static_cast<std::size_t>(sub_of(leaf));   // I2: below `room`
        const Corner corner = sub < corners_.size() ? corners_[sub] : Corner{};
        return Square{.left = left + corner.across, .top = top + corner.down, .side = sub_side_};
    }
    // Its centre, on the half milli-tile lattice.
    [[nodiscard]] auto centre(Leaf leaf) const noexcept -> Half {
        const Square here = square(leaf);
        return Half{.across = (2 * here.left) + here.side, .down = (2 * here.top) + here.side};
    }
    // True when a footprint blocks `leaf`, a sub-tile.
    [[nodiscard]] auto blocked(Leaf leaf) const noexcept -> bool {
        if (leaf < tiles_) { return false; }
        return ((mask(tile_of(leaf)) >> static_cast<std::uint64_t>(sub_of(leaf))) & 1U) != 0;
    }
    // `leaf` in loum_mosaic.h's numbering: tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub.
    [[nodiscard]] auto named(Leaf leaf) const noexcept -> std::int64_t;

    // Each tile's mask into `masks`, as many as it holds, row by row.
    auto masks_into(std::span<std::uint64_t> masks) const noexcept -> void;
    // The placed objects, in the order kept: as loum_mosaic_objects gives them.
    [[nodiscard]] auto placed() const noexcept -> std::span<const Placed> { return placed_; }

    // True when some shape stands near `tile`: its box grown by the reach meets the tile.
    [[nodiscard]] auto listed(std::int64_t tile) const noexcept -> bool {
        if (tile < 0 || static_cast<std::size_t>(tile) + 1 >= list_firsts_.size()) { return false; }
        const auto place = static_cast<std::size_t>(tile);
        return list_firsts_[place] != list_firsts_[place + 1];
    }
    // True when `tile`, one of the map's, is whole and every step from it is to a whole tile no shape is near: no
    // tile of the three by three round it is cut or has a shape listed. A step from it is then priced from the costs
    // alone and never tested against a shape, as before m5b, whatever the kind.
    [[nodiscard]] auto plain(std::int64_t tile) const noexcept -> bool {
        return near_.empty() || (tile >= 0 && static_cast<std::size_t>(tile) < near_.size() &&
                                 near_[static_cast<std::size_t>(tile)] == 0);
    }
    // True when a shape listed on `square`'s tile has its box, grown by `radius` milli-tiles and one, meeting the
    // square: a leaf's mark (decision 454). A segment through leaves none of which is marked is clear of every
    // shape grown by `radius`.
    [[nodiscard]] auto marked(Square square, std::int64_t radius) const noexcept -> bool;
    // True when the segment from `from` to `to`, its ends in, comes within `radius` milli-tiles of a shape of an
    // object listed on any tile of `tiles` (decision 454): touching counts (decision 437's rule). Past a radius of 0,
    // an edge a segment of two points starts within the radius of, off it, and moves no nearer to is no cut (decision
    // 474's way out), edge by edge, never the shape whole; the segment starting inside the shape always is. Exact.
    [[nodiscard]] auto cuts(Half start, Half end, std::int64_t radius,
                            std::span<const std::int64_t> tiles) const noexcept -> bool;
    // The same, against every object listed on a tile the segment's box, grown by the radius, meets: for a step,
    // whose segment is short.
    [[nodiscard]] auto cuts(Half start, Half end, std::int64_t radius) const noexcept -> bool;

    // The tiles of the rectangle `columns` by `rows` from (`left`, `top`) given `masks` (none: every one 0), and the
    // objects standing in it, by their point, replaced by `placed`. True when either changed; then `changed` is the
    // rectangle of tiles where a leaf or a mark may differ, the objects' shapes as they stood and as they stand,
    // grown by the reach. Throws std::bad_alloc, with the caller then spoiling the mosaic.
    struct Changed {
        std::int64_t left = 0;
        std::int64_t top = 0;
        std::int64_t right = -1;
        std::int64_t bottom = -1;
    };
    [[nodiscard]] auto edit(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                            std::span<const std::uint64_t> masks, std::span<const Placed> placed) -> Changed;

private:
    static constexpr std::int64_t tile_side = LOUM_MOSAIC_MILLI;
    static constexpr std::int64_t room = LOUM_MOSAIC_LEAVES_PER_TILE;
    // A sub-tile's first corner from its tile's, milli-tiles.
    struct Corner {
        std::int64_t across = 0;
        std::int64_t down = 0;
    };

    auto lay_corners() noexcept -> void;
    // The tiles an object's shapes, grown by the reach, meet: its box in tiles, clipped to the map.
    [[nodiscard]] auto reach_of(const Placed& placed) const noexcept -> Changed;
    [[nodiscard]] auto same_masks(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                                  std::span<const std::uint64_t> masks) const noexcept -> bool;
    [[nodiscard]] auto write_masks(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                                   std::span<const std::uint64_t> masks) -> bool;
    auto count_split() -> void;
    [[nodiscard]] auto covers_centre(std::int64_t tile) const noexcept -> bool;
    [[nodiscard]] auto cut_bare(Changed tiles) -> bool;
    auto lay_near() -> void;
    [[nodiscard]] auto count_most_split() const noexcept -> std::int64_t;
    auto list() -> void;
    [[nodiscard]] auto shape_meets(std::size_t shape, Half origin, Half start, Half end,
                                   std::int64_t radius) const noexcept -> bool;
    [[nodiscard]] auto object_cuts(std::uint32_t object, Half start, Half end, std::int64_t radius) const noexcept
        -> bool;

    std::int32_t width_;
    std::int32_t height_;
    std::int64_t tiles_;
    std::int32_t sub_tiles_ = 1;
    std::int64_t sub_side_ = tile_side;
    std::array<Corner, room> corners_{};   // each sub-tile's corner, by its place in its tile
    std::int64_t reach_ = 0;
    std::vector<std::uint32_t> mask_places_;   // each tile's mask's place in `masks_` and one; 0 for a whole tile
    std::vector<std::uint64_t> masks_;
    std::vector<std::uint32_t> freed_;        // the places in `masks_` an edit left to no tile, taken again first
    std::vector<std::uint32_t> split_sums_;   // cut tiles above and left of each corner: (width + 1) a row
    std::int64_t split_count_ = 0;
    std::int64_t box_side_;
    std::int64_t most_split_ = 0;
    Shapes shapes_;
    std::vector<Placed> placed_;
    std::vector<std::uint32_t> list_firsts_;   // each tile's objects in `list_`, and one past the last; empty: none
    std::vector<std::uint32_t> list_;
    std::vector<std::uint8_t> near_;   // each tile: 1 when it isn't `plain`; empty when every tile is
};

}   // namespace loum::mosaic

#endif   // LOUM_MOSAIC_LAYOUT_HPP
