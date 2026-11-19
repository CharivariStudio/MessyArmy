// layout.cpp: the map's sub-tiles and shapes (layout.hpp), and the exact tests of a segment against the shapes
// (decision 454): the hierarchy lab's (round 5, cpp/round5_w.hpp's `shape_cuts` and `near_point`), written again to
// the rules. A segment comes within r of a shape when one of its ends does, when a vertex of the shape is within r of
// it, or when it crosses an edge; a point does when it's inside the shape by the even-odd rule or within r of an
// edge. Each a comparison of whole numbers.

#include "layout.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <limits>
#include <span>
#include <utility>
#include <vector>

#include "loum_mosaic.h"

namespace loum::mosaic {

namespace {

constexpr std::int64_t milli = LOUM_MOSAIC_MILLI;
constexpr std::int64_t twice_milli = 2 * milli;
constexpr std::int64_t sub_room = LOUM_MOSAIC_LEAVES_PER_TILE;
constexpr std::size_t tested_room = 16;   // the objects a step's test remembers having tested

// I1: as mosaic.cpp's, a place past the end reads a zero.
template <class Value>
[[nodiscard]] auto at(const std::vector<Value>& from, std::size_t index) noexcept -> Value {
    return index < from.size() ? from[index] : Value{};
}

template <class Value>
[[nodiscard]] auto at(std::span<const Value> from, std::size_t index) noexcept -> Value {
    return index < from.size() ? from[index] : Value{};
}

// `numerator / denominator` rounded down, the denominator above 0.
[[nodiscard]] constexpr auto floor_div(std::int64_t numerator, std::int64_t denominator) noexcept -> std::int64_t {
    const std::int64_t quotient = numerator / denominator;
    return (numerator % denominator != 0 && numerator < 0) ? quotient - 1 : quotient;
}

// A 128-bit product of two numbers below 2^63, as two 64-bit halves, high first: what a squared distance or a cross
// product is compared by when a radius is in play. No compiler's 128-bit type: the same on every one.
struct Wide {
    std::uint64_t high = 0;
    std::uint64_t low = 0;
};

[[nodiscard]] constexpr auto multiply(std::uint64_t left, std::uint64_t right) noexcept -> Wide {
    constexpr std::uint64_t half = 0xFFFFFFFFULL;
    constexpr std::uint64_t bits = 32;
    const std::uint64_t left_low = left & half;
    const std::uint64_t left_high = left >> bits;
    const std::uint64_t right_low = right & half;
    const std::uint64_t right_high = right >> bits;
    const std::uint64_t low_low = left_low * right_low;
    const std::uint64_t high_low = left_high * right_low;
    const std::uint64_t low_high = left_low * right_high;
    const std::uint64_t high_high = left_high * right_high;
    const std::uint64_t middle = (low_low >> bits) + (high_low & half) + (low_high & half);
    return Wide{.high = high_high + (high_low >> bits) + (low_high >> bits) + (middle >> bits),
                .low = (middle << bits) | (low_low & half)};
}

[[nodiscard]] constexpr auto no_more(Wide left, Wide right) noexcept -> bool {
    return left.high != right.high ? left.high < right.high : left.low <= right.low;
}

[[nodiscard]] constexpr auto magnitude(std::int64_t value) noexcept -> std::uint64_t {
    return value < 0 ? static_cast<std::uint64_t>(-value) : static_cast<std::uint64_t>(value);
}

// True when `cross` squared is no more than `square` times `length`: a point within the radius of a line, its
// squared distance `cross`² / `length`, without a division. Both of the right side at least 0.
[[nodiscard]] constexpr auto within(std::int64_t cross, std::int64_t square, std::int64_t length) noexcept -> bool {
    if (square == 0) { return cross == 0; }
    const std::uint64_t size = magnitude(cross);
    return no_more(multiply(size, size),
                   multiply(static_cast<std::uint64_t>(square), static_cast<std::uint64_t>(length)));
}

// True when `value` and `other` have strictly opposite signs.
[[nodiscard]] constexpr auto opposite(std::int64_t value, std::int64_t other) noexcept -> bool {
    return (value > 0 && other < 0) || (value < 0 && other > 0);
}

// A point against one edge of a shape: within the radius of it (`square`, the radius doubled, squared), and whether
// a ray from the point toward greater x crosses it.
struct Against {
    bool near = false;
    bool passes = false;
};

[[nodiscard]] auto against(const Shapes::Stroke& stroke, Half vertex, Half point, std::int64_t square) noexcept
    -> Against {
    const std::int64_t from_across = point.across - vertex.across;
    const std::int64_t from_down = point.down - vertex.down;
    const std::int64_t length = (stroke.run_across * stroke.run_across) + (stroke.run_down * stroke.run_down);
    const std::int64_t dot = (from_across * stroke.run_across) + (from_down * stroke.run_down);
    const std::int64_t cross = (from_across * stroke.run_down) - (from_down * stroke.run_across);
    bool near = false;
    if (dot <= 0) {
        near = (from_across * from_across) + (from_down * from_down) <= square;
    } else if (dot >= length) {
        const std::int64_t past_across = from_across - stroke.run_across;
        const std::int64_t past_down = from_down - stroke.run_down;
        near = (past_across * past_across) + (past_down * past_down) <= square;
    } else {
        near = within(cross, square, length);
    }
    const bool between = (vertex.down > point.down) != (vertex.down + stroke.run_down > point.down);
    return Against{.near = near, .passes = between && (stroke.run_down > 0 ? cross < 0 : cross > 0)};
}

// Decision 474's way out against one edge: true when `point`, off the edge from `vertex`, moves along `run` no nearer
// to it. The distance to an edge is convex along a line, so its sign at the start says it for the whole segment: its
// nearest point of the edge `q`, (point − q) · run ≥ 0. Within the edge, `point − q` is `cross / length` times the
// normal (run_down, −run_across), so the sign is the cross product's times the turn's (the normal · run).
[[nodiscard]] auto moves_off(const Shapes::Stroke& stroke, Half vertex, Half point, Half run) noexcept -> bool {
    const std::int64_t from_across = point.across - vertex.across;
    const std::int64_t from_down = point.down - vertex.down;
    const std::int64_t length = (stroke.run_across * stroke.run_across) + (stroke.run_down * stroke.run_down);
    const std::int64_t dot = (from_across * stroke.run_across) + (from_down * stroke.run_down);
    if (dot > 0 && dot < length) {
        const std::int64_t cross = (from_across * stroke.run_down) - (from_down * stroke.run_across);
        const std::int64_t turn = (stroke.run_down * run.across) - (stroke.run_across * run.down);
        return cross != 0 && (turn == 0 || (cross > 0) == (turn > 0));
    }
    const Half off = dot <= 0 ? Half{.across = from_across, .down = from_down}
                              : Half{.across = from_across - stroke.run_across, .down = from_down - stroke.run_down};
    if (off.across == 0 && off.down == 0) { return false; }   // on its end: touching the shape
    return (off.across * run.across) + (off.down * run.down) >= 0;
}

// True when `point` lies within the radius (`square`, squared) of the segment from `start` (`run` from it, `length`
// its square) between its ends.
[[nodiscard]] auto near_between(Half point, Half start, Half run, std::int64_t length, std::int64_t square) noexcept
    -> bool {
    const std::int64_t from_across = point.across - start.across;
    const std::int64_t from_down = point.down - start.down;
    const std::int64_t dot = (from_across * run.across) + (from_down * run.down);
    const std::int64_t cross = (from_across * run.down) - (from_down * run.across);
    return dot > 0 && dot < length && within(cross, square, length);
}

// True when the edge from `vertex` crosses the segment from `start` to `end` (`run` from one to the other, `length`
// its square), or the vertex is within the radius of the segment between its ends.
[[nodiscard]] auto crosses(const Shapes::Stroke& stroke, Half vertex, Half start, Half end, Half run,
                           std::int64_t length, std::int64_t square) noexcept -> bool {
    if (near_between(vertex, start, run, length, square)) { return true; }
    if (length == 0) { return false; }
    const std::int64_t from_across = vertex.across - start.across;   // the vertex from the segment's start
    const std::int64_t from_down = vertex.down - start.down;
    const std::int64_t cross = (from_across * run.down) - (from_down * run.across);
    // The edge: its other end's side of the segment, and the segment's ends' sides of the edge.
    const std::int64_t other = cross + ((stroke.run_across * run.down) - (stroke.run_down * run.across));
    const std::int64_t start_side = (stroke.run_down * from_across) - (stroke.run_across * from_down);
    const std::int64_t end_side =
        (stroke.run_across * (end.down - vertex.down)) - (stroke.run_down * (end.across - vertex.across));
    return opposite(cross, other) && opposite(start_side, end_side);
}

// Reads one number of a shapes' stream at a time, never past its end.
class Stream {
public:
    explicit Stream(std::span<const std::int32_t> numbers) noexcept : numbers_{numbers} {}

    // The next number into `value`: false when none is left.
    [[nodiscard]] auto next(std::int32_t& value) noexcept -> bool {
        if (place_ >= numbers_.size()) { return false; }
        value = numbers_[place_];
        ++place_;
        return true;
    }
    [[nodiscard]] auto done() const noexcept -> bool { return place_ == numbers_.size(); }

private:
    std::span<const std::int32_t> numbers_;
    std::size_t place_ = 0;
};

// One ring of `count` vertices read from `stream` into `shapes`' edges, `box` grown round them: false when they
// aren't as loum_mosaic.h says.
[[nodiscard]] auto read_ring(Stream& stream, std::int32_t count, Shapes& shapes, Shapes::Box& box) -> bool {
    constexpr std::int32_t least_vertices = 3;
    constexpr std::int64_t reach = LOUM_MOSAIC_MAX_REACH;
    if (count < least_vertices) { return false; }
    const std::size_t first = shapes.strokes.size();
    for (std::int32_t vertex = 0; vertex < count; ++vertex) {
        std::int32_t across = 0;
        std::int32_t down = 0;
        if (!stream.next(across) || !stream.next(down) || std::abs(std::int64_t{across}) > reach ||
            std::abs(std::int64_t{down}) > reach) {
            return false;
        }
        shapes.strokes.push_back(Shapes::Stroke{.across = across, .down = down});
        box = Shapes::Box{.left = std::min(box.left, std::int64_t{across}),
                          .top = std::min(box.top, std::int64_t{down}),
                          .right = std::max(box.right, std::int64_t{across}),
                          .bottom = std::max(box.bottom, std::int64_t{down})};
    }
    // Each edge runs to the next vertex, the last back to the first.
    const std::size_t end = shapes.strokes.size();
    for (std::size_t edge = first; edge < end; ++edge) {
        const Shapes::Stroke next = shapes.strokes[edge + 1 < end ? edge + 1 : first];
        shapes.strokes[edge].run_across = next.across - shapes.strokes[edge].across;
        shapes.strokes[edge].run_down = next.down - shapes.strokes[edge].down;
    }
    return true;
}

// One shape of `stream` into `shapes`: false when it isn't as loum_mosaic.h says. `kind_box` grows round it.
[[nodiscard]] auto read_shape(Stream& stream, Shapes& shapes, Shapes::Box& kind_box) -> bool {
    std::int32_t rings = 0;
    if (!stream.next(rings) || rings < 0) { return false; }
    constexpr std::int64_t none = std::numeric_limits<std::int64_t>::max();
    Shapes::Box box{.left = none, .top = none, .right = -none, .bottom = -none};
    // I2: fewer edges than 32 bits count, each two numbers of the stream at least
    shapes.shape_firsts.push_back(static_cast<std::uint32_t>(shapes.strokes.size()));
    for (std::int32_t ring = 0; ring < rings; ++ring) {
        std::int32_t count = 0;
        if (!stream.next(count) || !read_ring(stream, count, shapes, box)) { return false; }
    }
    if (rings == 0) { box = Shapes::Box{}; }   // no edge: a box nothing meets but its own point, never tested
    shapes.boxes.push_back(box);
    kind_box = Shapes::Box{.left = std::min(kind_box.left, box.left),
                           .top = std::min(kind_box.top, box.top),
                           .right = std::max(kind_box.right, box.right),
                           .bottom = std::max(kind_box.bottom, box.bottom)};
    return true;
}

}   // namespace

auto read_shapes(std::span<const std::int32_t> stream, std::int32_t kinds, Shapes& shapes) -> bool {
    Stream numbers{stream};
    shapes = Shapes{};
    constexpr std::int64_t none = std::numeric_limits<std::int64_t>::max();
    for (std::int32_t kind = 0; kind < kinds; ++kind) {
        std::int32_t count = 0;
        if (!numbers.next(count) || count < 0) { return false; }
        // I2: fewer shapes than 32 bits count, each a number of the stream at least
        shapes.kind_firsts.push_back(static_cast<std::uint32_t>(shapes.boxes.size()));
        Shapes::Box box{.left = none, .top = none, .right = -none, .bottom = -none};
        for (std::int32_t shape = 0; shape < count; ++shape) {
            if (!read_shape(numbers, shapes, box)) { return false; }
        }
        // Decision 446's limit, held by the kernel too: what a tile's list holds of a shape stays small.
        if (count > 0 &&
            (box.right - box.left >= LOUM_MOSAIC_MAX_SPAN || box.bottom - box.top >= LOUM_MOSAIC_MAX_SPAN)) {
            return false;
        }
    }
    shapes.kind_firsts.push_back(static_cast<std::uint32_t>(shapes.boxes.size()));
    shapes.shape_firsts.push_back(static_cast<std::uint32_t>(shapes.strokes.size()));
    return numbers.done();
}

// A segment and a square, both convex: apart, they're nearest at an end of the segment or at a corner of the square.
// So the segment is nearer than the radius when it meets the square, an end is nearer to it, or a corner is nearer
// to the segment between its ends. Every coordinate is under 2^27 half milli-tiles (a map's side and a tile past it),
// so a squared distance, a dot or a cross product fits 64 bits, and a cross product squared against the radius
// squared times a length is compared in 128.
auto nearer_than(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool {
    if (radius <= 0) { return false; }
    const std::int64_t reach = 2 * radius;   // half milli-tiles
    const std::int64_t square = reach * reach;
    // A point's squared distance to the square, 0 on it.
    const auto from_point = [&](Half point) noexcept -> std::int64_t {
        const std::int64_t across = std::max({low.across - point.across, std::int64_t{0}, point.across - high.across});
        const std::int64_t down = std::max({low.down - point.down, std::int64_t{0}, point.down - high.down});
        return (across * across) + (down * down);
    };
    if (from_point(start) < square || from_point(end) < square) { return true; }
    const Half run{.across = end.across - start.across, .down = end.down - start.down};
    const std::int64_t length = (run.across * run.across) + (run.down * run.down);
    if (length == 0) { return false; }
    const std::array<Half, 4> corners = {
        Half{.across = low.across, .down = low.down}, Half{.across = high.across, .down = low.down},
        Half{.across = high.across, .down = high.down}, Half{.across = low.across, .down = high.down}};
    // Its ends both off the square: it meets it when their boxes meet and its line has corners on both sides, or on it.
    const bool boxes_meet = std::max(start.across, end.across) >= low.across &&
                            std::min(start.across, end.across) <= high.across &&
                            std::max(start.down, end.down) >= low.down && std::min(start.down, end.down) <= high.down;
    bool left = false;
    bool right = false;
    for (const Half corner : corners) {
        const std::int64_t from_across = corner.across - start.across;
        const std::int64_t from_down = corner.down - start.down;
        const std::int64_t cross = (from_across * run.down) - (from_down * run.across);
        left = left || cross <= 0;
        right = right || cross >= 0;
        const std::int64_t dot = (from_across * run.across) + (from_down * run.down);
        if (dot <= 0 || dot >= length) { continue; }   // nearest an end, which was asked above
        const std::uint64_t size = magnitude(cross);
        if (!no_more(multiply(static_cast<std::uint64_t>(square), static_cast<std::uint64_t>(length)),
                     multiply(size, size))) {
            return true;   // cross² < square × length: nearer than the radius
        }
    }
    return boxes_meet && left && right;
}

auto leaves_square(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool {
    if (radius <= 0 || (start.across == end.across && start.down == end.down)) { return false; }
    const Half off{.across = start.across - std::clamp(start.across, low.across, high.across),
                   .down = start.down - std::clamp(start.down, low.down, high.down)};
    const std::int64_t square = (off.across * off.across) + (off.down * off.down);
    const std::int64_t reach = 2 * radius;   // half milli-tiles
    if (square == 0 || square >= reach * reach) { return false; }
    // Both of `off` under the radius: the dot product fits 64 bits.
    return (off.across * (end.across - start.across)) + (off.down * (end.down - start.down)) >= 0;
}

auto square_cuts(Half start, Half end, Half low, Half high, std::int64_t radius) noexcept -> bool {
    return nearer_than(start, end, low, high, radius) && !leaves_square(start, end, low, high, radius);
}

Layout::Layout(std::int32_t width, std::int32_t height, std::int64_t box_side)
    : width_{width}, height_{height}, tiles_{std::int64_t{width} * height}, box_side_{box_side} {
    lay_corners();
}

Layout::Layout(std::int32_t width, std::int32_t height, std::int64_t box_side, std::int32_t sub_tiles,
               std::span<const std::uint64_t> masks, Shapes shapes, std::span<const Placed> placed, std::int64_t reach)
    : width_{width},
      height_{height},
      tiles_{std::int64_t{width} * height},
      sub_tiles_{sub_tiles},
      reach_{reach},
      box_side_{box_side},
      shapes_{std::move(shapes)},
      placed_(placed.begin(), placed.end()) {
    lay_corners();
    if (!masks.empty()) {
        mask_places_.assign(static_cast<std::size_t>(tiles_), 0);
        for (std::size_t tile = 0; tile < mask_places_.size() && tile < masks.size(); ++tile) {
            if (masks[tile] == 0) { continue; }
            masks_.push_back(masks[tile]);
            mask_places_[tile] = static_cast<std::uint32_t>(masks_.size());   // I2: fewer masks than tiles, 32 bits
        }
    }
    list();
    static_cast<void>(   // the cut tiles are counted below whatever it changed, the first time
        cut_bare(Changed{.left = 0, .top = 0, .right = std::int64_t{width} - 1, .bottom = std::int64_t{height} - 1}));
    count_split();
    lay_near();
}

auto Layout::lay_corners() noexcept -> void {
    sub_side_ = milli / sub_tiles_;
    std::int64_t place = 0;
    for (Corner& corner : corners_) {
        corner = Corner{.across = (place % sub_tiles_) * sub_side_, .down = (place / sub_tiles_) * sub_side_};
        ++place;
    }
}

auto Layout::least_side() const noexcept -> std::int64_t {
    return split_count_ > 0 ? milli / sub_tiles_ : milli;
}

auto Layout::masks_into(std::span<std::uint64_t> masks) const noexcept -> void {
    for (std::size_t tile = 0; tile < masks.size(); ++tile) { masks[tile] = mask(static_cast<std::int64_t>(tile)); }
}

// The cut tiles counted above and left of each tile corner, so that a rectangle's count is four look-ups, and the
// most a box holds. None kept on a map no footprint touches. Throws std::bad_alloc.
auto Layout::count_split() -> void {
    split_count_ = 0;
    split_sums_.clear();
    most_split_ = 0;
    for (const std::uint32_t place : mask_places_) { split_count_ += place != 0 ? 1 : 0; }
    if (split_count_ == 0) { return; }
    // I2: a map's sides are at least 1.
    const auto columns = static_cast<std::size_t>(width_);
    const auto rows = static_cast<std::size_t>(height_);
    const std::size_t stride = columns + 1;
    split_sums_.assign(stride * (rows + 1), 0);
    for (std::size_t row = 0; row < rows; ++row) {
        std::uint32_t along = 0;
        for (std::size_t column = 0; column < columns; ++column) {
            along += at(mask_places_, (row * columns) + column) != 0 ? 1U : 0U;
            const std::size_t below = ((row + 1) * stride) + column + 1;
            if (below < split_sums_.size()) { split_sums_[below] = split_sums_[below - stride] + along; }
        }
    }
    most_split_ = count_most_split();
}

// True when a shape listed on `tile` covers the tile's centre, touching counting (decisions 439 and 465). Every shape
// that does is listed there.
auto Layout::covers_centre(std::int64_t tile) const noexcept -> bool {
    if (!listed(tile)) { return false; }
    const Half centre{.across = ((tile % width_) * twice_milli) + milli,
                      .down = ((tile / width_) * twice_milli) + milli};
    const std::array<std::int64_t, 1> listed_on{tile};
    return cuts(centre, centre, 0, listed_on);
}

// The tiles of `tiles` whose mask is 0 cut where a shape covers their centre and whole again where none does any more
// (decision 465), each cut one a mask of 0, a room freed taken again first. True when a tile's cut changed: the cut
// tiles are then to count again. Throws std::bad_alloc.
auto Layout::cut_bare(Changed tiles) -> bool {
    bool moved = false;
    for (std::int64_t row = std::max<std::int64_t>(0, tiles.top);
         row <= std::min<std::int64_t>(height_ - 1, tiles.bottom); ++row) {
        for (std::int64_t column = std::max<std::int64_t>(0, tiles.left);
             column <= std::min<std::int64_t>(width_ - 1, tiles.right); ++column) {
            const std::int64_t tile = (row * width_) + column;
            if (mask(tile) != 0) { continue; }   // cut by its mask
            const bool covered = covers_centre(tile);
            if (covered == split(tile)) { continue; }
            if (mask_places_.empty()) { mask_places_.assign(static_cast<std::size_t>(tiles_), 0); }
            const auto place = static_cast<std::size_t>(tile);
            if (place >= mask_places_.size()) { continue; }   // I1: never, it holds one a tile
            moved = true;
            if (!covered) {
                freed_.push_back(mask_places_[place]);   // its room taken by the next tile cut
                mask_places_[place] = 0;
            } else if (!freed_.empty() && freed_.back() - 1 < masks_.size()) {
                masks_[freed_.back() - 1] = 0;
                mask_places_[place] = freed_.back();
                freed_.pop_back();
            } else {
                masks_.push_back(0);
                mask_places_[place] = static_cast<std::uint32_t>(masks_.size());   // I2: fewer masks than tiles
            }
        }
    }
    return moved;
}

auto Layout::split_in(std::int64_t left, std::int64_t top, std::int64_t right, std::int64_t bottom) const noexcept
    -> std::int64_t {
    if (split_sums_.empty()) { return 0; }
    const std::int64_t first_column = std::max<std::int64_t>(left, 0);
    const std::int64_t first_row = std::max<std::int64_t>(top, 0);
    const std::int64_t last_column = std::min<std::int64_t>(right, width_ - 1);
    const std::int64_t last_row = std::min<std::int64_t>(bottom, height_ - 1);
    if (first_column > last_column || first_row > last_row) { return 0; }
    const std::int64_t stride = std::int64_t{width_} + 1;
    const auto sum = [&](std::int64_t column, std::int64_t row) noexcept -> std::int64_t {
        return at(split_sums_, static_cast<std::size_t>((row * stride) + column));
    };
    return sum(last_column + 1, last_row + 1) - sum(first_column, last_row + 1) - sum(last_column + 1, first_row) +
           sum(first_column, first_row);
}

// Every square's first corner, those reaching past the map's edge counted to it: four look-ups a square.
auto Layout::count_most_split() const noexcept -> std::int64_t {
    std::int64_t most = 0;
    for (std::int64_t top = 0; top < std::max<std::int64_t>(1, height_ - box_side_ + 1); ++top) {
        for (std::int64_t left = 0; left < std::max<std::int64_t>(1, width_ - box_side_ + 1); ++left) {
            most = std::max(most, split_in(left, top, left + box_side_ - 1, top + box_side_ - 1));
        }
    }
    return most;
}

auto Layout::named(Leaf leaf) const noexcept -> std::int64_t {
    return (tile_of(leaf) * sub_room) + sub_of(leaf);
}

// Each tile's flag for `plain`: the three by three round every cut tile and every tile with a shape listed. None kept
// when there are neither. Throws std::bad_alloc.
auto Layout::lay_near() -> void {
    near_.clear();
    if (split_count_ == 0 && list_.empty()) { return; }
    near_.assign(static_cast<std::size_t>(tiles_), 0);
    for (std::int64_t row = 0; row < height_; ++row) {
        for (std::int64_t column = 0; column < width_; ++column) {
            const std::int64_t tile = (row * width_) + column;
            if (!split(tile) && !listed(tile)) { continue; }
            for (std::int64_t down = std::max<std::int64_t>(0, row - 1);
                 down <= std::min<std::int64_t>(height_ - 1, row + 1); ++down) {
                for (std::int64_t along = std::max<std::int64_t>(0, column - 1);
                     along <= std::min<std::int64_t>(width_ - 1, column + 1); ++along) {
                    near_[static_cast<std::size_t>((down * width_) + along)] = 1;   // I1: within the map
                }
            }
        }
    }
}

auto Layout::reach_of(const Placed& placed) const noexcept -> Changed {
    Changed tiles;
    if (placed.kind < 0 || static_cast<std::size_t>(placed.kind) + 1 >= shapes_.kind_firsts.size()) { return tiles; }
    const std::size_t first = shapes_.kind_firsts[static_cast<std::size_t>(placed.kind)];
    const std::size_t end = shapes_.kind_firsts[static_cast<std::size_t>(placed.kind) + 1];
    if (first >= end) { return tiles; }
    std::int64_t left = std::numeric_limits<std::int64_t>::max();
    std::int64_t top = left;
    std::int64_t right = std::numeric_limits<std::int64_t>::min();
    std::int64_t bottom = right;
    for (std::size_t shape = first; shape < end && shape < shapes_.boxes.size(); ++shape) {
        const Shapes::Box& box = shapes_.boxes[shape];
        left = std::min(left, box.left);
        top = std::min(top, box.top);
        right = std::max(right, box.right);
        bottom = std::max(bottom, box.bottom);
    }
    // The reach and a milli-tile more, half milli-tiles: a shape that just touches a tile's edge is listed on it.
    const std::int64_t grown = (2 * reach_) + 2;
    tiles.left = std::max<std::int64_t>(0, floor_div((2 * std::int64_t{placed.across}) + left - grown, twice_milli));
    tiles.top = std::max<std::int64_t>(0, floor_div((2 * std::int64_t{placed.down}) + top - grown, twice_milli));
    tiles.right =
        std::min<std::int64_t>(width_ - 1, floor_div((2 * std::int64_t{placed.across}) + right + grown, twice_milli));
    tiles.bottom =
        std::min<std::int64_t>(height_ - 1, floor_div((2 * std::int64_t{placed.down}) + bottom + grown, twice_milli));
    return tiles;
}

// Each tile's list of the objects whose shapes, grown by the reach, can meet it, in the objects' order. None kept
// when no object stands on the map.
auto Layout::list() -> void {
    list_firsts_.clear();
    list_.clear();
    if (placed_.empty()) { return; }
    list_firsts_.assign(static_cast<std::size_t>(tiles_) + 1, 0);
    const auto each = [&](const auto& visit) -> void {
        for (std::size_t object = 0; object < placed_.size(); ++object) {
            const Changed tiles = reach_of(placed_[object]);
            for (std::int64_t row = tiles.top; row <= tiles.bottom; ++row) {
                for (std::int64_t column = tiles.left; column <= tiles.right; ++column) {
                    visit(static_cast<std::size_t>((row * width_) + column), object);
                }
            }
        }
    };
    each([&](std::size_t tile, std::size_t) noexcept -> void {
        if (tile + 1 < list_firsts_.size()) { ++list_firsts_[tile + 1]; }
    });
    for (std::size_t tile = 1; tile < list_firsts_.size(); ++tile) { list_firsts_[tile] += list_firsts_[tile - 1]; }
    list_.assign(list_firsts_.back(), 0);
    std::vector<std::uint32_t> next(list_firsts_.begin(), list_firsts_.end() - 1);
    each([&](std::size_t tile, std::size_t object) noexcept -> void {
        if (tile < next.size() && next[tile] < list_.size()) {
            list_[next[tile]] = static_cast<std::uint32_t>(object);   // I2: fewer objects than 32 bits count
            ++next[tile];
        }
    });
}

auto Layout::marked(Square square, std::int64_t radius) const noexcept -> bool {
    const std::int64_t tile = ((square.top / milli) * width_) + (square.left / milli);
    if (!listed(tile)) { return false; }
    const std::int64_t grown = (2 * radius) + 2;
    const std::int64_t left = (2 * square.left) - grown;
    const std::int64_t top = (2 * square.top) - grown;
    const std::int64_t right = (2 * (square.left + square.side)) + grown;
    const std::int64_t bottom = (2 * (square.top + square.side)) + grown;
    const auto place = static_cast<std::size_t>(tile);
    for (std::uint32_t i = at(list_firsts_, place); i < at(list_firsts_, place + 1); ++i) {
        const Placed object = at(placed_, at(list_, i));
        if (object.kind < 0 || static_cast<std::size_t>(object.kind) + 1 >= shapes_.kind_firsts.size()) { continue; }
        const Half origin{.across = 2 * std::int64_t{object.across}, .down = 2 * std::int64_t{object.down}};
        for (std::size_t shape = shapes_.kind_firsts[static_cast<std::size_t>(object.kind)];
             shape < shapes_.kind_firsts[static_cast<std::size_t>(object.kind) + 1] && shape < shapes_.boxes.size();
             ++shape) {
            const Shapes::Box& box = shapes_.boxes[shape];
            if (origin.across + box.left <= right && origin.across + box.right >= left &&
                origin.down + box.top <= bottom && origin.down + box.bottom >= top) {
                return true;
            }
        }
    }
    return false;
}

// True when the segment from `start` to `end` comes within `radius` of shape `shape` standing at `origin`, or lies
// inside it, in one pass over its edges: an end within the radius of an edge (h1's distance, in whole numbers, an
// edge's squared length times the radius squared against a cross product squared), a vertex within it of the
// segment, or an edge crossed (two segments that don't cross are nearest at an end of one). Past them the segment
// meets no edge, so it lies all inside the shape or all outside, as its start does: the even-odd rule, the edges a
// ray from the start toward greater x crosses. Past a radius of 0, a segment that starts within the radius of an
// edge, off it, and moves no nearer to it (`moves_off`) is clear of that edge, never crossing it (decision 474's way
// out); every other edge is tested whole, both its ends, as one passed over no longer tests its far end for it.
auto Layout::shape_meets(std::size_t shape, Half origin, Half start, Half end, std::int64_t radius) const noexcept
    -> bool {
    if (shape + 1 >= shapes_.shape_firsts.size()) { return false; }
    const std::int64_t square = (2 * radius) * (2 * radius);
    const Half run{.across = end.across - start.across, .down = end.down - start.down};
    const std::int64_t length = (run.across * run.across) + (run.down * run.down);
    const bool leaving = radius > 0 && length > 0;   // a line, which decision 474's way out may let leave an edge
    bool odd = false;
    for (std::size_t i = shapes_.shape_firsts[shape]; i < shapes_.shape_firsts[shape + 1] && i < shapes_.strokes.size();
         ++i) {
        const Shapes::Stroke& stroke = shapes_.strokes[i];
        const Half vertex{.across = origin.across + stroke.across, .down = origin.down + stroke.down};
        const Against from_start = against(stroke, vertex, start, square);
        odd = odd != from_start.passes;
        if (leaving && from_start.near && moves_off(stroke, vertex, start, run)) { continue; }
        if (from_start.near || against(stroke, vertex, end, square).near) { return true; }
        if (crosses(stroke, vertex, start, end, run, length, square)) { return true; }
        const Half far{.across = vertex.across + stroke.run_across, .down = vertex.down + stroke.run_down};
        if (leaving && near_between(far, start, run, length, square)) { return true; }
    }
    return odd;
}

auto Layout::object_cuts(std::uint32_t object, Half start, Half end, std::int64_t radius) const noexcept -> bool {
    const Placed placed = at(placed_, object);
    if (placed.kind < 0 || static_cast<std::size_t>(placed.kind) + 1 >= shapes_.kind_firsts.size()) { return false; }
    const Half origin{.across = 2 * std::int64_t{placed.across}, .down = 2 * std::int64_t{placed.down}};
    const std::int64_t grown = 2 * radius;
    const std::int64_t left = std::min(start.across, end.across) - grown;
    const std::int64_t right = std::max(start.across, end.across) + grown;
    const std::int64_t top = std::min(start.down, end.down) - grown;
    const std::int64_t bottom = std::max(start.down, end.down) + grown;
    for (std::size_t shape = shapes_.kind_firsts[static_cast<std::size_t>(placed.kind)];
         shape < shapes_.kind_firsts[static_cast<std::size_t>(placed.kind) + 1] && shape < shapes_.boxes.size();
         ++shape) {
        const Shapes::Box& box = shapes_.boxes[shape];
        if (origin.across + box.left > right || origin.across + box.right < left || origin.down + box.top > bottom ||
            origin.down + box.bottom < top) {
            continue;
        }
        if (shape_meets(shape, origin, start, end, radius)) { return true; }
    }
    return false;
}

auto Layout::cuts(Half start, Half end, std::int64_t radius, std::span<const std::int64_t> tiles) const noexcept
    -> bool {
    if (list_firsts_.empty()) { return false; }
    std::uint32_t last = std::numeric_limits<std::uint32_t>::max();   // the object tested last: a line's next tile
    for (const std::int64_t tile : tiles) {                           // often lists it again
        if (tile < 0 || tile >= tiles_) { continue; }
        const auto place = static_cast<std::size_t>(tile);
        for (std::uint32_t i = at(list_firsts_, place); i < at(list_firsts_, place + 1); ++i) {
            const std::uint32_t object = at(list_, i);
            if (object == last) { continue; }
            last = object;
            if (object_cuts(object, start, end, radius)) { return true; }
        }
    }
    return false;
}

auto Layout::cuts(Half start, Half end, std::int64_t radius) const noexcept -> bool {
    if (list_firsts_.empty()) { return false; }
    const std::int64_t grown = 2 * radius;
    const std::int64_t left =
        std::max<std::int64_t>(0, floor_div(std::min(start.across, end.across) - grown, twice_milli));
    const std::int64_t right =
        std::min<std::int64_t>(width_ - 1, floor_div(std::max(start.across, end.across) + grown, twice_milli));
    const std::int64_t top = std::max<std::int64_t>(0, floor_div(std::min(start.down, end.down) - grown, twice_milli));
    const std::int64_t bottom =
        std::min<std::int64_t>(height_ - 1, floor_div(std::max(start.down, end.down) + grown, twice_milli));
    // A step's segment is under two tiles long: its box meets few tiles, and an object listed on several of them is
    // tested once, the first few tested kept to be passed over (one past them is tested again, the same answer).
    std::array<std::uint32_t, tested_room> tested{};
    std::size_t count = 0;
    for (std::int64_t row = top; row <= bottom; ++row) {
        for (std::int64_t column = left; column <= right; ++column) {
            const auto place = static_cast<std::size_t>((row * width_) + column);
            for (std::uint32_t i = at(list_firsts_, place); i < at(list_firsts_, place + 1); ++i) {
                const std::uint32_t object = at(list_, i);
                const auto kept = std::span{tested}.first(count);
                if (std::ranges::find(kept, object) != kept.end()) { continue; }
                if (object_cuts(object, start, end, radius)) { return true; }
                if (count < tested.size()) {
                    tested[count] = object;   // I1: checked above
                    ++count;
                }
            }
        }
    }
    return false;
}

// True when the tiles of the rectangle `columns` by `rows` from (`left`, `top`) have `masks` already (none: every one
// 0).
auto Layout::same_masks(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                        std::span<const std::uint64_t> masks) const noexcept -> bool {
    for (std::int64_t row = 0; row < rows; ++row) {
        for (std::int64_t column = 0; column < columns; ++column) {
            const std::uint64_t given =
                masks.empty() ? 0 : at(masks, static_cast<std::size_t>((row * columns) + column));
            if (given != mask(((top + row) * width_) + left + column)) { return false; }
        }
    }
    return true;
}

// The rectangle's tiles given `masks`. True when a tile was cut or made whole: the cut tiles are then to count again.
// Throws std::bad_alloc.
auto Layout::write_masks(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                         std::span<const std::uint64_t> masks) -> bool {
    bool moved = false;
    if (mask_places_.empty()) { mask_places_.assign(static_cast<std::size_t>(tiles_), 0); }
    for (std::int64_t row = 0; row < rows; ++row) {
        for (std::int64_t column = 0; column < columns; ++column) {
            const std::uint64_t given =
                masks.empty() ? 0 : at(masks, static_cast<std::size_t>((row * columns) + column));
            const auto tile = static_cast<std::size_t>(((top + row) * width_) + left + column);
            if (tile >= mask_places_.size()) { continue; }
            const std::uint32_t place = mask_places_[tile];
            moved = moved || (given == 0) != (place == 0);
            if (given == 0) {
                if (place != 0) { freed_.push_back(place); }   // its room taken by the next tile cut
                mask_places_[tile] = 0;
            } else if (place != 0 && place - 1 < masks_.size()) {
                masks_[place - 1] = given;
            } else if (!freed_.empty() && freed_.back() - 1 < masks_.size()) {
                masks_[freed_.back() - 1] = given;
                mask_places_[tile] = freed_.back();
                freed_.pop_back();
            } else {
                masks_.push_back(given);
                // I2: no more masks than tiles cut at once, a room freed being taken again first
                mask_places_[tile] = static_cast<std::uint32_t>(masks_.size());
            }
        }
    }
    return moved;
}

auto Layout::edit(std::int64_t left, std::int64_t top, std::int64_t columns, std::int64_t rows,
                  std::span<const std::uint64_t> masks, std::span<const Placed> placed) -> Changed {
    const auto inside = [&](const Placed& object) noexcept -> bool {
        return object.across / milli >= left && object.across / milli < left + columns && object.down / milli >= top &&
               object.down / milli < top + rows;
    };
    // The objects: those standing in the rectangle replaced, kept in their order, the new ones after.
    std::vector<Placed> kept;
    std::vector<Placed> gone;
    for (const Placed& object : placed_) { (inside(object) ? gone : kept).push_back(object); }
    const bool same_objects =
        std::ranges::equal(gone, placed, [](const Placed& one, const Placed& other) noexcept -> bool {
            return one.across == other.across && one.down == other.down && one.kind == other.kind;
        });
    const bool masks_kept = same_masks(left, top, columns, rows, masks);
    if (same_objects && masks_kept) { return Changed{}; }
    Changed changed{.left = left, .top = top, .right = left + columns - 1, .bottom = top + rows - 1};
    // Whether a tile was cut or made whole, by its mask or by its centre (decision 465): the cut tiles' sums, O(the
    // map), counted again then alone.
    bool moved = false;
    if (!masks_kept) { moved = write_masks(left, top, columns, rows, masks); }
    if (!same_objects) {
        const auto grow = [&](const Placed& object) noexcept -> void {
            const Changed tiles = reach_of(object);
            if (tiles.right < tiles.left) { return; }
            changed.left = std::min(changed.left, tiles.left);
            changed.top = std::min(changed.top, tiles.top);
            changed.right = std::max(changed.right, tiles.right);
            changed.bottom = std::max(changed.bottom, tiles.bottom);
        };
        std::ranges::for_each(gone, grow);
        std::ranges::for_each(placed, grow);
        kept.insert(kept.end(), placed.begin(), placed.end());
        placed_ = std::move(kept);
        list();
    }
    if (cut_bare(changed)) { moved = true; }
    if (moved) { count_split(); }
    lay_near();
    return changed;
}

}   // namespace loum::mosaic
