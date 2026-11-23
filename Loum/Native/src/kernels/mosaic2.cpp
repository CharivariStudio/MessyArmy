// loum_mosaic2.h: the Mosaic library's routes (decision 478, extern/mosaic) as checked handles, and the searches on
// them (decisions 415 and 429), as loum_mosaic.h's are (src/mosaic/mosaics.cpp). The library starts no thread and
// takes no lock: queries on distinct searches may run at once on one map, and an edit needs it to itself, the
// caller's to see to (mosaic/routes.hpp). So the handles, the pool of search states and an edit's turn are Loum's,
// here, as they were the old kernel's: a mosaic is reached through a table whose lock only the look-up takes, and is
// held for the length of each call, so a free on another thread can't take it away under a search; and an edit holds
// the mosaic's own lock from the moment no search runs until its tables are rebuilt and every state refitted, so none
// reads them meanwhile, whoever calls. The library's public headers are C++20: nothing of its C++23 inside is read.

#include <algorithm>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

#include "loum_mosaic.h"
#include "loum_mosaic2.h"
#include "loum_native.h"
#include "loum_path.h"
#include "mosaic/routes.hpp"
#include "mosaic/types.hpp"
#include "status.hpp"

namespace loum::mosaic2 {

namespace {

namespace library = ::mosaic;

// What loum_mosaic.h says the kernel holds to, the library's own numbers: a change of either is a build error here.
static_assert(LOUM_MOSAIC_MAX_SIDE == library::most_side);
static_assert(LOUM_MOSAIC_MAX_KINDS == library::most_bodies);
static_assert(LOUM_MOSAIC2_MAX_MOVEMENTS == library::most_movements);
static_assert(LOUM_MOSAIC_MAX_RADIUS == library::most_radius);
static_assert(LOUM_MOSAIC_MAX_REACH == library::most_reach);
static_assert(LOUM_MOSAIC_MAX_SPAN == library::most_span);
static_assert(LOUM_MOSAIC_TILE == library::storage_side);
static_assert(LOUM_MOSAIC_PORTAL * LOUM_MOSAIC_MILLI == library::portal_bucket);
static_assert(LOUM_MOSAIC_BOX == library::box_half);
static_assert(LOUM_MOSAIC_LEAVES_PER_TILE == library::leaves_per_tile);
static_assert(LOUM_MOSAIC_NO_PIECE == library::no_piece);
static_assert(LOUM_PATH_MAX_COST == library::most_cost);

// The library's status as the ABI's (loum_mosaic2.h): an argument it refuses, whatever it found wrong with it, is
// bad_argument, as loum_mosaic.h's are; a map whose tables an edit left half rebuilt (broken), or a search state an
// edit couldn't refit (search_unfit), is out_of_memory, the only thing that leaves either. A map that holds none
// (no_map) is never one a handle names: failed, were it ever.
[[nodiscard]] constexpr auto status_of(library::Status status) noexcept -> Status {
    switch (status) {
        case library::Status::ok:
            return Status::ok;
        case library::Status::invalid_argument:
        case library::Status::too_large:
        case library::Status::off_the_map:
        case library::Status::radius_not_in_set:
        case library::Status::no_such_shape:
        case library::Status::already_felled:
        case library::Status::already_standing:
        case library::Status::no_such_body:
            return Status::bad_argument;
        case library::Status::broken:
        case library::Status::search_unfit:
            return Status::out_of_memory;
        case library::Status::no_map:
            return Status::failed;
    }
    return Status::failed;   // a status of a later library, unknown here
}

// The turns a search's state keeps room for without growing (A1): a walker's (Loum's PathSearches.MostTurns, 8) and
// a whole route of 64 (AllocationTests' debug view). A call offering more room grows a state to what the route it asks
// needs, outside any tick (`Held::search`).
constexpr std::size_t kept_turns = 64;

// One search's worth of state (decision 415): the library's, and the room it writes a route's points into, which are
// then handed on as the ABI's numbers, two int32 each.
struct Searching {
    library::Search search;
    std::vector<library::Point> points;
};

// A map's routes and the searches' worth of state that go with them: a search writes one of them, so each takes one
// that's free for its length, and as many searches of one mosaic run at once as it has. The tables are only read,
// but by an edit, which waits until every state is free and keeps the lock the states are taken under until it's
// done and every state is refitted: a search holds a state for as long as it reads the tables, and whatever else
// reads them (`read`) holds that lock. Which state a search runs on changes nothing it gives (mosaic/routes.hpp).
class Held {
public:
    struct Sizes {
        std::int32_t width = 0;
        std::int32_t height = 0;
        std::int32_t movements = 0;
        std::int32_t kinds = 0;
    };

    // Takes `routes`, made, with `searches` states for them, at least 1: checked by the caller. Throws
    // std::bad_alloc: only made inside `boundary`.
    Held(library::Routes routes, Sizes sizes, std::size_t searches) : routes_{std::move(routes)}, sizes_{sizes} {
        searching_.resize(searches);
        free_.reserve(searches);   // A1: giving one back never allocates
        for (std::size_t place = 0; place < searches; ++place) { free_.push_back(place); }
    }

    // Makes each state for the routes it holds, sized to their tables. Throws std::bad_alloc.
    [[nodiscard]] auto ready() -> Status {
        for (Searching& state : searching_) {
            if (const Status made = status_of(library::Search::create(routes_, state.search)); made != Status::ok) {
                return made;
            }
            state.points.resize(kept_turns);
        }
        return Status::ok;
    }

    // What neither an edit changes nor a spoiled map loses: no lock.
    [[nodiscard]] auto sizes() const noexcept -> Sizes { return sizes_; }
    // True for `kind`, a route kind's place, when the mosaic has it.
    [[nodiscard]] auto has(std::int32_t kind) const noexcept -> bool { return kind >= 0 && kind < sizes_.kinds; }
    // True when `point` is on the map.
    [[nodiscard]] auto holds(library::Point point) const noexcept -> bool {
        return point.x >= 0 && point.y >= 0 && point.x / LOUM_MOSAIC_MILLI < sizes_.width &&
               point.y / LOUM_MOSAIC_MILLI < sizes_.height;
    }

    // Runs `use` on the routes, for what only reads the tables, and not for long: under the lock, so no edit rebuilds
    // them meanwhile; out_of_memory, `use` not run, once an edit spoiled them. O2 and O3: lent for the length of the
    // call. Only called inside `boundary`: the lock, when it fails, throws.
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const library::Routes&>
    [[nodiscard]] auto read(Use&& use) -> Status {
        const std::scoped_lock reading{lock_};
        return spoiled_ ? Status::out_of_memory : std::forward<Use>(use)(routes_);   // T1: as `search`'s
    }

    // Runs `use` on the routes' inputs, each kind of movement's costs, the masks and the objects: as `read`, but on a
    // spoiled map too, whose inputs read back as the edit that spoiled it gave them (mosaic#3's Q-B).
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const library::Routes&>
    [[nodiscard]] auto read_inputs(Use&& use) -> Status {
        const std::scoped_lock reading{lock_};
        return std::forward<Use>(use)(routes_);
    }

    // The library's edit, once no search runs, and with none starting before it's done (decision 432), then each
    // state refitted, with nothing remembered. Throws std::bad_alloc, the mosaic then spoiled: only called inside
    // `boundary`. The searches it held back are woken on every path.
    [[nodiscard]] auto edit(library::Rect rect, std::span<const std::uint8_t> costs,
                            std::span<const std::uint64_t> masks, std::span<const library::Placed> placed) -> Status {
        Status status = Status::ok;
        try {
            status = turn(rect, costs, masks, placed);
        } catch (...) {
            freed_.notify_all();
            throw;
        }
        freed_.notify_all();
        return status;
    }

    // Runs `use` on the routes, one of the search states and the room for the points of a route of `kind` from
    // `from` to `goal`, `capacity` of them as the caller offers, no other call's for that long: this waits while every
    // one is taken. The answer hangs on the room (mosaic/routes.hpp), but no room past the whole route's points changes
    // it: the way on is the whole route once that fits, and a route's points are as many of its own as fit. So the
    // room is the caller's but never more than the route has, and a state grows to what a route needs, never to what a
    // caller offers (B2: a room of 2^31 points is no allocation of 16 GB): when the caller offers more than the state
    // keeps, the whole route is searched first, to count its points. O2 and O3: `use` gets the three for the length of
    // the call and keeps none. The state is given back on every path, a throw of the room's growth among them. Only
    // called inside `boundary`: the lock, when it fails, and the room's growth throw.
    template <class Use>
        requires std::is_nothrow_invocable_r_v<Status, Use, const library::Routes&, Searching&,
                                               std::span<library::Point>>
    [[nodiscard]] auto search(std::int32_t kind, library::Point from, library::Point goal, std::size_t capacity,
                              Use&& use) -> Status {
        bool spoiled = false;
        const Taken taken{*this, take(spoiled)};
        // I1: `take` gives places of `searching_` only; any other is refused, never read.
        if (taken.place() >= searching_.size()) { return Status::failed; }
        // T1: no test can make an edit's allocation fail; what a spoiled map answers is the library's own Q-B tests'.
        if (spoiled) { return Status::out_of_memory; }
        Searching& state = searching_[taken.place()];   // the state's alone while taken: nothing else reads it
        std::size_t room = capacity;
        if (capacity > state.points.size()) {
            std::int32_t whole = 0;
            library::Cost cost = 0;
            const Status counted = status_of(routes_.route(state.search, kind, from, goal, state.points, whole, cost));
            if (counted != Status::ok) { return counted; }
            room = std::min(capacity, static_cast<std::size_t>(std::max(whole, 0)));
            if (state.points.size() < room) { state.points.resize(room); }
        }
        return std::forward<Use>(use)(routes_, state,
                                      std::span{state.points}.first(std::min(room, state.points.size())));
    }

private:
    // A state taken, given back when this ends, whatever ends it.
    class Taken {
    public:
        Taken(Held& held, std::size_t taken) noexcept : owner_{held}, place_{taken} {}
        ~Taken() { owner_.give(place_); }
        Taken(const Taken&) = delete;
        Taken(Taken&&) = delete;
        auto operator=(const Taken&) -> Taken& = delete;
        auto operator=(Taken&&) -> Taken& = delete;

        [[nodiscard]] auto place() const noexcept -> std::size_t { return place_; }

    private:
        Held& owner_;   // NOLINT(cppcoreguidelines-avoid-const-or-ref-data-members): a scope's, never stored
        std::size_t place_;
    };

    // The edit's turn: from the moment it asks, no search takes a state, so its wait for those running to end is no
    // longer than they are, however many threads search; then it keeps the lock a state is taken under until the
    // tables are rebuilt and every state fits them. A refused edit changes nothing (the library checks all before it
    // changes anything), and leaves every state fitted.
    [[nodiscard]] auto turn(library::Rect rect, std::span<const std::uint8_t> costs,
                            std::span<const std::uint64_t> masks, std::span<const library::Placed> placed) -> Status {
        std::unique_lock waiting{lock_};
        ++editors_;
        freed_.wait(waiting, [this]() -> bool { return free_.size() == searching_.size(); });
        --editors_;
        if (spoiled_) { return Status::out_of_memory; }   // T1: as `search`'s
        bool refitting = false;
        try {
            const Status edited = status_of(routes_.edit(rect, costs, masks, placed));
            if (edited != Status::ok) { return edited; }
            refitting = true;
            for (Searching& state : searching_) {
                if (const Status fitted = status_of(state.search.refit(routes_)); fitted != Status::ok) {
                    spoiled_ = true;   // unreachable: a map just edited is one a state refits to, or the edit threw
                    return fitted;
                }
            }
        } catch (...) {
            // Out of memory. Before the library put the edit's inputs in place nothing changed, and the map is as it
            // was (mosaic/routes.hpp); after, its tables may be half rebuilt (the library's `broken`), or a state not
            // refitted: spoiled then, nothing reads the tables again, while the inputs read back as the edit gave them.
            // T1: as `search`'s.
            library::BodyStats probe{};
            spoiled_ = refitting || routes_.stats(0, probe) == library::Status::broken;
            throw;
        }
        return Status::ok;
    }

    // A free state's place, `spoiled` set to whether an edit spoiled the map (written under the lock, read here under
    // it, and not written again while this holds a state).
    [[nodiscard]] auto take(bool& spoiled) -> std::size_t {
        std::unique_lock waiting{lock_};
        // Not while an edit waits its turn: a search asked after an edit runs after it (loum_mosaic.h).
        freed_.wait(waiting, [this]() -> bool { return editors_ == 0 && !free_.empty(); });
        const std::size_t place = free_.back();
        free_.pop_back();
        spoiled = spoiled_;
        return place;
    }

    // E2: noexcept on purpose, as path.cpp's: a mutex that locked in `take` and can't be locked here is a broken
    // process, and stopping it beats losing a search for good.
    auto give(std::size_t place) noexcept -> void {
        {
            const std::scoped_lock giving{lock_};
            free_.push_back(place);   // A1: room for every place was reserved
        }
        freed_.notify_all();   // a search waits for one state, an edit for them all
    }

    library::Routes routes_;
    Sizes sizes_;
    std::vector<Searching> searching_;   // each written by one search at a time
    std::vector<std::size_t> free_;      // the places in `searching_` no search holds
    std::mutex lock_;                    // guards `free_`, `editors_` and `spoiled_`, and the tables against an edit
    std::condition_variable freed_;      // a search given back, or an edit done
    std::size_t editors_ = 0;            // the edits waiting their turn: no search starts while there's one
    bool spoiled_ = false;               // an edit ran out of memory: the tables are read no more
};

// Every live mosaic. A handle is never used twice, its own generation: so a stale one can't reach another's memory.
class Mosaics {
public:
    [[nodiscard]] auto add(std::shared_ptr<Held> held) -> loum_mosaic2 {
        const std::scoped_lock lock{mutex_};
        const loum_mosaic2 handle = next_;
        live_.emplace(handle, std::move(held));
        ++next_;
        return handle;
    }

    [[nodiscard]] auto remove(loum_mosaic2 handle) -> Status {
        std::shared_ptr<Held> last;   // declared before the lock: the memory goes after it's released
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        if (found == live_.end()) { return Status::bad_mosaic; }
        last = std::move(found->second);
        live_.erase(found);
        return Status::ok;
    }

    // The mosaic, or null for a handle that isn't live. A1: a look-up and a count, no allocation.
    [[nodiscard]] auto find(loum_mosaic2 handle) -> std::shared_ptr<Held> {
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        return found == live_.end() ? nullptr : found->second;
    }

private:
    std::mutex mutex_;
    std::map<loum_mosaic2, std::shared_ptr<Held>> live_;
    loum_mosaic2 next_ = 1;   // no handle is 0
};

// Never freed: another thread may still be in a call as the process exits. Throws std::bad_alloc the first time,
// so it's only called inside `boundary`.
auto mosaics() -> Mosaics& {
    // O1: owned by nothing on purpose
    static auto* const kept = new Mosaics{};   // NOLINT(cppcoreguidelines-owning-memory)
    return *kept;
}

[[nodiscard]] constexpr auto is_side(std::int32_t side) noexcept -> bool {
    return side >= 1 && side <= LOUM_MOSAIC_MAX_SIDE;
}

// A pointer and its length as the ABI gives them: a span, or none when the length is 0, whatever the pointer; false
// for a null pointer with a length, or a length below 0 (B2).
template <class Value>
[[nodiscard]] auto spanned(const Value* data, std::int64_t length, std::span<const Value>& into) noexcept -> bool {
    if (length == 0) {
        into = {};
        return true;
    }
    if (data == nullptr || length < 0) { return false; }
    into = std::span{data, static_cast<std::size_t>(length)};
    return true;
}

// The object kinds' shapes the library takes, each ring's vertices a span of the stream they were read from: the
// rings, then the shapes over them, then the kinds over the shapes, each list made whole before the next points
// into it.
struct Kinds {
    std::vector<library::Ring> rings;
    std::vector<library::Shape> shapes;
    std::vector<library::ObjectKind> kinds;
};

// A shape stream as loum_mosaic_new takes it, read number by number: where each ring's vertices lie in it, which
// rings each shape has and which shapes each kind, by place.
class Stream {
public:
    struct Run {
        std::size_t first;
        std::size_t length;
    };

    explicit Stream(std::span<const std::int32_t> numbers) noexcept : numbers_{numbers} {}

    // A kind's count of shapes, then each shape: false when the stream isn't so. Throws std::bad_alloc.
    [[nodiscard]] auto read_kind() -> bool {
        std::int32_t shapes = 0;
        if (!next(shapes)) { return false; }
        kinds_.push_back(Run{.first = shapes_.size(), .length = static_cast<std::size_t>(shapes)});
        for (std::int32_t shape = 0; shape < shapes; ++shape) {
            if (!read_shape()) { return false; }
        }
        return true;
    }

    // True once every number was read.
    [[nodiscard]] auto done() const noexcept -> bool { return place_ == numbers_.size(); }
    [[nodiscard]] auto rings() const noexcept -> std::span<const Run> { return rings_; }
    [[nodiscard]] auto shapes() const noexcept -> std::span<const Run> { return shapes_; }
    [[nodiscard]] auto kinds() const noexcept -> std::span<const Run> { return kinds_; }
    [[nodiscard]] auto numbers() const noexcept -> std::span<const std::int32_t> { return numbers_; }

private:
    // The next number, a count, into `value`: false when none is left, or it's below 0.
    [[nodiscard]] auto next(std::int32_t& value) noexcept -> bool {
        if (place_ >= numbers_.size()) { return false; }
        value = numbers_[place_];
        ++place_;
        return value >= 0;
    }

    // A shape's count of rings, then each ring's count of vertices and its vertices, x then y.
    [[nodiscard]] auto read_shape() -> bool {
        std::int32_t rings = 0;
        if (!next(rings)) { return false; }
        shapes_.push_back(Run{.first = rings_.size(), .length = static_cast<std::size_t>(rings)});
        for (std::int32_t ring = 0; ring < rings; ++ring) {
            std::int32_t vertices = 0;
            if (!next(vertices)) { return false; }
            const auto numbers = 2 * static_cast<std::size_t>(vertices);
            if (numbers > numbers_.size() - place_) { return false; }
            rings_.push_back(Run{.first = place_, .length = numbers});
            place_ += numbers;
        }
        return true;
    }

    std::span<const std::int32_t> numbers_;
    std::size_t place_ = 0;
    std::vector<Run> rings_;
    std::vector<Run> shapes_;
    std::vector<Run> kinds_;
};

// The shapes of `count` object kinds as loum_mosaic_new takes them, one stream (a kind's count of shapes, each
// shape's of rings, each ring's of vertices, then its vertices), into `into`: false when the stream isn't so, a count
// below 0, or more or fewer numbers than its counts say. What the vertices are, the library checks. Throws
// std::bad_alloc.
[[nodiscard]] auto read_kinds(std::span<const std::int32_t> numbers, std::int32_t count, Kinds& into) -> bool {
    Stream stream{numbers};
    for (std::int32_t kind = 0; kind < count; ++kind) {
        if (!stream.read_kind()) { return false; }
    }
    if (!stream.done()) { return false; }
    into = Kinds{};
    into.rings.reserve(stream.rings().size());
    for (const Stream::Run& ring : stream.rings()) {
        into.rings.push_back(library::Ring{.vertices = numbers.subspan(ring.first, ring.length)});
    }
    into.shapes.reserve(stream.shapes().size());
    for (const Stream::Run& shape : stream.shapes()) {
        into.shapes.push_back(
            library::Shape{.rings = std::span{std::as_const(into.rings)}.subspan(shape.first, shape.length)});
    }
    into.kinds.reserve(stream.kinds().size());
    for (const Stream::Run& kind : stream.kinds()) {
        into.kinds.push_back(
            library::ObjectKind{.shapes = std::span{std::as_const(into.shapes)}.subspan(kind.first, kind.length)});
    }
    return true;
}

// The placed objects `numbers` hold, three each (x, y, kind), as the library takes them: false when they aren't
// three each. Where they stand and their kinds, the library checks. Throws std::bad_alloc.
[[nodiscard]] auto read_objects(std::span<const std::int32_t> numbers, std::vector<library::Placed>& placed) -> bool {
    constexpr std::size_t each = 3;
    if (numbers.size() % each != 0) { return false; }
    placed.reserve(numbers.size() / each);
    for (std::size_t first = 0; first + 2 < numbers.size(); first += each) {
        placed.push_back(
            library::Placed{.at = {.x = numbers[first], .y = numbers[first + 1]}, .kind = numbers[first + 2]});
    }
    return true;
}

// The two ends of a route as the ABI gives them, with the room for its turns.
struct Asked {
    library::Point from{};
    library::Point goal{};
    std::int32_t* into = nullptr;
    std::int32_t capacity = 0;
};

// `asked` checked against `held`'s map: both points on it, and the room for the turns what it says. B2: before a
// search's state is taken, which may wait for one, so a call that can't be answered is refused at once; and without
// the lock, a map's sides never changing.
[[nodiscard]] auto check(const Held& held, const Asked& asked) noexcept -> Status {
    const bool fine = asked.capacity >= 0 && (asked.into != nullptr || asked.capacity == 0) && held.holds(asked.from) &&
                      held.holds(asked.goal);
    return fine ? Status::ok : Status::bad_argument;
}

// The first `count` of `points`, the room the library wrote, as many as both it and `asked`'s room hold, into the
// caller's, two int32 each: the rest of `points` holds nothing of the answer (mosaic/routes.hpp).
auto hand_on(std::span<const library::Point> points, std::int32_t count, const Asked& asked) noexcept -> void {
    // B2: the caller's room checked by `check`; `count` taken as 0 below it, and what's copied held to both rooms
    const auto given = std::min(static_cast<std::size_t>(std::max(count, 0)), static_cast<std::size_t>(asked.capacity));
    const std::span<std::int32_t> room{asked.into, static_cast<std::size_t>(asked.capacity) * 2};
    for (std::size_t point = 0; point < given && point < points.size(); ++point) {
        room[2 * point] = points[point].x;
        room[(2 * point) + 1] = points[point].y;
    }
}

}   // namespace

}   // namespace loum::mosaic2

extern "C" {

auto loum_mosaic2_new(std::int32_t width, std::int32_t height, std::int32_t movements, const std::uint8_t* costs,
                      std::int64_t length, std::int32_t kinds, const std::int32_t* kind_movements,
                      const std::int32_t* radii, std::int32_t sub_tiles, const std::uint64_t* masks,
                      std::int64_t masks_length, std::int32_t object_kinds, const std::int32_t* shapes,
                      std::int64_t shapes_length, const std::int32_t* objects, std::int64_t objects_length,
                      std::int32_t searches, loum_mosaic2* out) -> loum_status {
    namespace mosaic2 = loum::mosaic2;
    namespace library = ::mosaic;
    return loum::boundary([&]() -> loum::Status {
        std::span<const std::uint8_t> given_costs;
        std::span<const std::uint64_t> given_masks;
        std::span<const std::int32_t> given_shapes;
        std::span<const std::int32_t> given_objects;
        // B2: what the spans below are cut from; the rest of the map, the library checks.
        if (out == nullptr || kind_movements == nullptr || radii == nullptr || !mosaic2::is_side(width) ||
            !mosaic2::is_side(height) || movements < 1 || movements > LOUM_MOSAIC2_MAX_MOVEMENTS || kinds < 1 ||
            kinds > LOUM_MOSAIC_MAX_KINDS || searches < 1 || searches > LOUM_MOSAIC_MAX_SEARCHES || object_kinds < 0 ||
            length != std::int64_t{width} * height * movements || !mosaic2::spanned(costs, length, given_costs) ||
            !mosaic2::spanned(masks, masks_length, given_masks) ||
            !mosaic2::spanned(shapes, shapes_length, given_shapes) ||
            !mosaic2::spanned(objects, objects_length, given_objects)) {
            return loum::Status::bad_argument;
        }
        const auto tiles = static_cast<std::size_t>(std::int64_t{width} * height);   // both checked above
        std::vector<std::span<const std::uint8_t>> each_costs;
        each_costs.reserve(static_cast<std::size_t>(movements));
        for (std::int32_t movement = 0; movement < movements; ++movement) {
            each_costs.push_back(given_costs.subspan(static_cast<std::size_t>(movement) * tiles, tiles));
        }
        const std::span<const std::int32_t> given_movements{kind_movements, static_cast<std::size_t>(kinds)};
        const std::span<const std::int32_t> given_radii{radii, static_cast<std::size_t>(kinds)};
        std::vector<library::BodyDesc> bodies;
        bodies.reserve(given_movements.size());
        for (std::size_t kind = 0; kind < given_movements.size(); ++kind) {
            bodies.push_back(library::BodyDesc{.movement = given_movements[kind], .radius = given_radii[kind]});
        }
        mosaic2::Kinds read;
        std::vector<library::Placed> placed;
        if (!mosaic2::read_kinds(given_shapes, object_kinds, read) || !mosaic2::read_objects(given_objects, placed)) {
            return loum::Status::bad_argument;
        }
        const library::RoutesDesc desc{.width = width,
                                       .height = height,
                                       .costs = each_costs,
                                       .bodies = bodies,
                                       .sub_tiles = sub_tiles,
                                       .masks = given_masks,
                                       .object_kinds = read.kinds,
                                       .objects = placed};
        library::Routes routes;
        if (const loum::Status made = mosaic2::status_of(library::Routes::create(desc, routes));
            made != loum::Status::ok) {
            return made;
        }
        auto held = std::make_shared<mosaic2::Held>(
            std::move(routes),
            mosaic2::Held::Sizes{.width = width, .height = height, .movements = movements, .kinds = kinds},
            static_cast<std::size_t>(searches));
        if (const loum::Status ready = held->ready(); ready != loum::Status::ok) { return ready; }
        *out = mosaic2::mosaics().add(std::move(held));
        return loum::Status::ok;
    });
}

auto loum_mosaic2_free(loum_mosaic2 mosaic) -> loum_status {
    return loum::boundary([&]() -> loum::Status { return loum::mosaic2::mosaics().remove(mosaic); });
}

auto loum_mosaic2_edit(loum_mosaic2 mosaic, std::int32_t left, std::int32_t top, std::int32_t width,
                       std::int32_t height, const std::uint8_t* costs, std::int64_t length, const std::uint64_t* masks,
                       std::int64_t masks_length, const std::int32_t* objects, std::int64_t objects_length)
    -> loum_status {
    namespace mosaic2 = loum::mosaic2;
    return loum::boundary([&]() -> loum::Status {
        const auto held = mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        const mosaic2::Held::Sizes sizes = held->sizes();
        std::span<const std::uint8_t> given_costs;
        std::span<const std::uint64_t> given_masks;
        std::span<const std::int32_t> given_objects;
        // B2: the rectangle whole on the map, each sum in 64 bits, as the spans are cut to it; the masks and the
        // objects, the library checks before it changes anything.
        if (left < 0 || top < 0 || width < 1 || height < 1 || std::int64_t{left} + width > sizes.width ||
            std::int64_t{top} + height > sizes.height || length != std::int64_t{width} * height * sizes.movements ||
            !mosaic2::spanned(costs, length, given_costs) || !mosaic2::spanned(masks, masks_length, given_masks) ||
            !mosaic2::spanned(objects, objects_length, given_objects)) {
            return loum::Status::bad_argument;
        }
        std::vector<::mosaic::Placed> placed;
        if (!mosaic2::read_objects(given_objects, placed)) { return loum::Status::bad_argument; }
        return held->edit(::mosaic::Rect{.left = left, .top = top, .width = width, .height = height}, given_costs,
                          given_masks, placed);
    });
}

auto loum_mosaic2_rebuilt(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t* tiles, std::int64_t* tiles_ns,
                          std::int64_t* whole_ns) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (tiles == nullptr || tiles_ns == nullptr || whole_ns == nullptr || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            ::mosaic::BodyStats stats{};
            if (const loum::Status read = loum::mosaic2::status_of(routes.stats(kind, stats));
                read != loum::Status::ok) {
                return read;
            }
            *tiles = static_cast<std::int32_t>(stats.rebuilt_tiles);   // I2: a map's storage tiles, 512 a side at most
            *tiles_ns = stats.rebuilt_tiles_ns;
            *whole_ns = stats.rebuilt_whole_ns;
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic2_way_on(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                         std::int32_t goal_x, std::int32_t goal_y, std::int32_t* turns, std::int32_t capacity,
                         std::int32_t* count) -> loum_status {
    namespace mosaic2 = loum::mosaic2;
    return loum::boundary([&]() -> loum::Status {
        const auto held = mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const mosaic2::Asked asked{.from = {.x = from_x, .y = from_y},
                                   .goal = {.x = goal_x, .y = goal_y},
                                   .into = turns,
                                   .capacity = capacity};
        if (const loum::Status checked = mosaic2::check(*held, asked); checked != loum::Status::ok) { return checked; }
        return held->search(kind, asked.from, asked.goal, static_cast<std::size_t>(capacity),
                            [&](const ::mosaic::Routes& routes, mosaic2::Searching& state,
                                std::span<::mosaic::Point> room) noexcept -> loum::Status {
                                std::int32_t given = 0;
                                const loum::Status status = mosaic2::status_of(
                                    routes.way_on(state.search, kind, asked.from, asked.goal, room, given));
                                if (status != loum::Status::ok) { return status; }
                                mosaic2::hand_on(room, given, asked);
                                *count = given;
                                return loum::Status::ok;
                            });
    });
}

auto loum_mosaic2_route(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                        std::int32_t goal_x, std::int32_t goal_y, std::int32_t* points, std::int32_t capacity,
                        std::int32_t* count, std::int64_t* cost) -> loum_status {
    namespace mosaic2 = loum::mosaic2;
    return loum::boundary([&]() -> loum::Status {
        const auto held = mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || cost == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const mosaic2::Asked asked{.from = {.x = from_x, .y = from_y},
                                   .goal = {.x = goal_x, .y = goal_y},
                                   .into = points,
                                   .capacity = capacity};
        if (const loum::Status checked = mosaic2::check(*held, asked); checked != loum::Status::ok) { return checked; }
        return held->search(kind, asked.from, asked.goal, static_cast<std::size_t>(capacity),
                            [&](const ::mosaic::Routes& routes, mosaic2::Searching& state,
                                std::span<::mosaic::Point> room) noexcept -> loum::Status {
                                std::int32_t turns = 0;
                                ::mosaic::Cost costing = 0;
                                const loum::Status status = mosaic2::status_of(
                                    routes.route(state.search, kind, asked.from, asked.goal, room, turns, costing));
                                if (status != loum::Status::ok) { return status; }
                                mosaic2::hand_on(room, turns, asked);
                                *count = turns;
                                *cost = costing;
                                return loum::Status::ok;
                            });
    });
}

auto loum_mosaic2_box(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                      std::int32_t goal_x, std::int32_t goal_y, std::int32_t* left, std::int32_t* top,
                      std::int32_t* right, std::int32_t* bottom) -> loum_status {
    namespace mosaic2 = loum::mosaic2;
    return loum::boundary([&]() -> loum::Status {
        const auto held = mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (left == nullptr || top == nullptr || right == nullptr || bottom == nullptr || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        const mosaic2::Asked asked{.from = {.x = from_x, .y = from_y}, .goal = {.x = goal_x, .y = goal_y}};
        if (const loum::Status checked = mosaic2::check(*held, asked); checked != loum::Status::ok) { return checked; }
        return held->search(kind, asked.from, asked.goal, 0,
                            [&](const ::mosaic::Routes& routes, mosaic2::Searching& state,
                                std::span<::mosaic::Point> /*room*/) noexcept -> loum::Status {
                                ::mosaic::Box box{};
                                const loum::Status status =
                                    mosaic2::status_of(routes.box(state.search, kind, asked.from, asked.goal, box));
                                if (status != loum::Status::ok) { return status; }
                                *left = box.left;
                                *top = box.top;
                                *right = box.right;
                                *bottom = box.bottom;
                                return loum::Status::ok;
                            });
    });
}

auto loum_mosaic2_reaches(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                          std::int32_t goal_x, std::int32_t goal_y, std::int32_t* reaches) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (reaches == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const ::mosaic::Point from{.x = from_x, .y = from_y};
        const ::mosaic::Point goal{.x = goal_x, .y = goal_y};
        if (!held->holds(from) || !held->holds(goal)) { return loum::Status::bad_argument; }
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            bool joined = false;
            const loum::Status status = loum::mosaic2::status_of(routes.reaches(kind, from, goal, joined));
            if (status != loum::Status::ok) { return status; }
            *reaches = joined ? 1 : 0;
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic2_clear(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t from_x, std::int32_t from_y,
                        std::int32_t to_x, std::int32_t to_y, std::int32_t* clear) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (clear == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        const ::mosaic::Point from{.x = from_x, .y = from_y};
        const ::mosaic::Point onto{.x = to_x, .y = to_y};
        if (!held->holds(from) || !held->holds(onto)) { return loum::Status::bad_argument; }
        // Under the lock, as a reach: a line's few cells, no search state taken, so it never waits for a search.
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            bool open = false;
            const loum::Status status = loum::mosaic2::status_of(routes.clear(kind, from, onto, open));
            if (status != loum::Status::ok) { return status; }
            *clear = open ? 1 : 0;
            return loum::Status::ok;
        });
    });
}

auto loum_mosaic2_tables_hash(loum_mosaic2 mosaic, std::int32_t kind, std::uint64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (out == nullptr || !held->has(kind)) { return loum::Status::bad_argument; }
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.tables_hash(kind, *out));
        });
    });
}

auto loum_mosaic2_storage_hashes(loum_mosaic2 mosaic, std::int32_t kind, std::uint64_t* hashes, std::int32_t capacity,
                                 std::int32_t* count) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || capacity < 0 || (hashes == nullptr && capacity != 0) || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        const std::span<std::uint64_t> room{hashes, hashes == nullptr ? 0 : static_cast<std::size_t>(capacity)};
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.storage_hashes(kind, room, *count));
        });
    });
}

auto loum_mosaic2_costs(loum_mosaic2 mosaic, std::int32_t movement, std::uint8_t* costs, std::int64_t length)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        const loum::mosaic2::Held::Sizes sizes = held->sizes();
        if (costs == nullptr || movement < 0 || movement >= sizes.movements ||
            length != std::int64_t{sizes.width} * sizes.height) {
            return loum::Status::bad_argument;
        }
        const std::span<std::uint8_t> into{costs, static_cast<std::size_t>(length)};
        return held->read_inputs([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.costs(movement, into));
        });
    });
}

auto loum_mosaic2_masks(loum_mosaic2 mosaic, std::uint64_t* masks, std::int64_t length) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        const loum::mosaic2::Held::Sizes sizes = held->sizes();
        if (masks == nullptr || length != std::int64_t{sizes.width} * sizes.height) {
            return loum::Status::bad_argument;
        }
        const std::span<std::uint64_t> into{masks, static_cast<std::size_t>(length)};
        return held->read_inputs([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.masks(into));
        });
    });
}

auto loum_mosaic2_objects(loum_mosaic2 mosaic, std::int32_t* objects, std::int32_t capacity, std::int32_t* count)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || capacity < 0 || (objects == nullptr && capacity != 0)) {
            return loum::Status::bad_argument;
        }
        // The library's objects, as many as the room holds, read into a list made here first, the size of what the
        // last read counted: not a tick's call, so it may allocate. Read again until the list held all the room takes,
        // as an edit between two reads may have added some.
        std::vector<::mosaic::Placed> placed;
        std::int32_t held_count = 0;
        while (true) {
            const loum::Status status = held->read_inputs([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
                return loum::mosaic2::status_of(routes.objects(placed, held_count));
            });
            if (status != loum::Status::ok) { return status; }
            const auto wanted = static_cast<std::size_t>(std::min(capacity, held_count));   // both at least 0
            if (placed.size() >= wanted) { break; }
            placed.resize(wanted);
        }
        constexpr std::size_t each = 3;
        const std::span<std::int32_t> into{objects, objects == nullptr ? 0 : static_cast<std::size_t>(capacity) * each};
        const auto given = std::min(placed.size(), static_cast<std::size_t>(held_count));
        for (std::size_t object = 0; object < given && (object * each) + 2 < into.size(); ++object) {
            into[object * each] = placed[object].at.x;
            into[(object * each) + 1] = placed[object].at.y;
            into[(object * each) + 2] = placed[object].kind;
        }
        *count = held_count;
        return loum::Status::ok;
    });
}

auto loum_mosaic2_pieces(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t* pieces, std::uint8_t* costs,
                         std::int64_t length) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        const loum::mosaic2::Held::Sizes sizes = held->sizes();
        if (pieces == nullptr || costs == nullptr || !held->has(kind) ||
            length != std::int64_t{sizes.width} * sizes.height) {
            return loum::Status::bad_argument;
        }
        const auto tiles = static_cast<std::size_t>(length);
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.pieces(kind, std::span{pieces, tiles}, std::span{costs, tiles}));
        });
    });
}

auto loum_mosaic2_leaf_pieces(loum_mosaic2 mosaic, std::int32_t kind, std::int32_t column, std::int32_t row,
                              std::int32_t* pieces, std::uint8_t* costs, std::int32_t capacity, std::int32_t* count)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        const loum::mosaic2::Held::Sizes sizes = held->sizes();
        if (count == nullptr || capacity < 0 || ((pieces == nullptr || costs == nullptr) && capacity != 0) ||
            !held->has(kind) || column < 0 || row < 0 || column >= sizes.width || row >= sizes.height) {
            return loum::Status::bad_argument;
        }
        const auto room = static_cast<std::size_t>(capacity);
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.leaf_pieces(kind, column, row,
                                                               std::span{pieces, pieces == nullptr ? 0 : room},
                                                               std::span{costs, costs == nullptr ? 0 : room}, *count));
        });
    });
}

auto loum_mosaic2_portals(loum_mosaic2 mosaic, std::int32_t kind, std::int64_t* leaves, std::int32_t capacity,
                          std::int32_t* count) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::mosaic2::mosaics().find(mosaic);
        if (!held) { return loum::Status::bad_mosaic; }
        if (count == nullptr || capacity < 0 || (leaves == nullptr && capacity != 0) || !held->has(kind)) {
            return loum::Status::bad_argument;
        }
        const std::span<std::int64_t> room{leaves, leaves == nullptr ? 0 : static_cast<std::size_t>(capacity) * 2};
        return held->read([&](const ::mosaic::Routes& routes) noexcept -> loum::Status {
            return loum::mosaic2::status_of(routes.portals(kind, room, *count));
        });
    });
}

}   // extern "C"
