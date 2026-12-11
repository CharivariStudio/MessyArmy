// loum_ecs.h's functions. Each one is a thin noexcept shim: it checks every argument, in every
// build (Flecs' own asserts are compiled out in Release), then calls Flecs. A bad call returns a
// status; it never reaches Flecs. Inside, statuses are the typed loum::Status; each function's
// body runs in `boundary`, the one place that turns it into the C loum_status.

#include "loum_ecs.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "allocations.hpp"
#include "explorer.hpp"
#include "iterations.hpp"
#include "links.hpp"
#include "loum_native.h"
#include "status.hpp"
#include "world_registry.hpp"
#include "world_state.hpp"

// The sizes C# expects (Loum/Interop/Native.Ecs.cs), each tested there too (B6).
constexpr std::size_t csharp_term_size = 40;
constexpr std::size_t csharp_chunk_size = 224;
static_assert(sizeof(bool) == 1, "C# reads a bool out-parameter as one byte");
static_assert(sizeof(loum_world) == sizeof(std::uint64_t));
static_assert(sizeof(loum_term) == csharp_term_size, "C#'s LoumTerm has the same layout");
static_assert(sizeof(loum_chunk) == csharp_chunk_size, "C#'s LoumChunk has the same layout");
static_assert(LOUM_MAX_TERMS <= std::numeric_limits<decltype(loum_chunk::set_mask)>::digits,
              "set_mask and self_mask hold one bit per term");
static_assert(LOUM_MAX_COMPONENT_ALIGNMENT <= alignof(std::max_align_t),
              "Flecs allocates columns with malloc, which guarantees max_align_t only");
static_assert(LOUM_MAX_TERMS <= FLECS_TERM_COUNT_MAX && LOUM_MAX_VARS <= FLECS_QUERY_VARIABLE_COUNT_MAX);

namespace {

using loum::boundary;
using loum::Status;
using loum::ecs::may_derive;
using loum::ecs::may_link;
using loum::ecs::may_link_new;
using loum::ecs::OwnedQuery;
using loum::ecs::registry;
using loum::ecs::var_names;
using loum::ecs::WorldState;

// Runs `use(ecs_world_t&, WorldState&)` on the world behind `handle`, as an extern "C" function's
// whole body: Status::bad_world for a handle that isn't a live world, and `boundary` around it (B4).
template <class Fn>
[[nodiscard]] auto with_world(loum_world handle, Fn&& use) noexcept -> loum_status {
    return boundary([&]() -> Status { return registry().with(handle, std::forward<Fn>(use)); });
}

// Whether `entity` is under Flecs' own `flecs` scope: its built-in tags and components, the
// wildcards and `this`. C# never names one, so it is never touched (B2).
[[nodiscard]] auto is_flecs_builtin(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    for (std::uint64_t scope = entity; scope != 0; scope = ecs_get_parent(&world, scope)) {
        if (scope == EcsFlecs) { return true; }
    }
    return false;
}

// An entity C# may use: alive, a plain id (no pair or other flag bits) and not one of Flecs' own:
// not under its `flecs` scope (our entities have no parent, decision 44, so the walk ends at once),
// and not one of its observers.
[[nodiscard]] auto is_ours(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return entity != 0 && (entity & ECS_ID_FLAGS_MASK) == 0 && ecs_is_alive(&world, entity) &&
           !is_flecs_builtin(world, entity) && !ecs_has_pair(&world, entity, ecs_id(EcsPoly), EcsObserver);
}

// An entity that may be a component id or a pair half: one of ours that isn't a query. A query
// isn't a component or a target, and one freed while loops run lingers until they end (its delete
// is queued): as a pair half then, Flecs would queue an add after its delete and abort, or bring
// it back alive in Release.
[[nodiscard]] auto is_id_part(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    // Nor a Singleton: Flecs aborts adding one to a second entity (a backstop: with flat names,
    // nothing of ours becomes one).
    return is_ours(world, entity) && ecs_query_get(&world, entity) == nullptr &&
           !ecs_has_id(&world, entity, EcsSingleton);
}

// A component or a tag made by component_new: each carries an (OnInstantiate, *) rule, which
// plain entities and prefabs don't.
[[nodiscard]] auto is_component_or_tag(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return ecs_has_pair(&world, entity, EcsOnInstantiate, EcsWildcard);
}

// A component or pair id C# may use: one of our entities, or a pair of two (B2). Checked before any
// Flecs call, because Flecs' own id checks abort on some made-up ids, in every build.
[[nodiscard]] auto is_data_id(const ecs_world_t& world, std::uint64_t component_id) noexcept -> bool {
    const std::uint64_t flags = component_id & ECS_ID_FLAGS_MASK;
    if (flags == 0) { return is_id_part(world, component_id); }
    if (flags != ECS_PAIR) { return false; }
    return is_id_part(world, ecs_get_alive(&world, ECS_PAIR_FIRST(component_id))) &&
           is_id_part(world, ecs_get_alive(&world, ECS_PAIR_SECOND(component_id)));
}

// Whether a component or pair id names an entity deleted while loops run (decision 37): Flecs still finds it alive, but
// would crash applying an add queued after its delete. Called after is_data_id, so a pair's halves are alive.
[[nodiscard]] auto is_pending_delete(const ecs_world_t& world, const WorldState& state,
                                     std::uint64_t component_id) noexcept -> bool {
    if ((component_id & ECS_ID_FLAGS_MASK) == 0) { return state.deletes.contains(component_id); }
    return state.deletes.contains(ecs_get_alive(&world, ECS_PAIR_FIRST(component_id))) ||
           state.deletes.contains(ecs_get_alive(&world, ECS_PAIR_SECOND(component_id)));
}

// A component or pair id C# may use now: Status::unknown_component if it isn't one,
// Status::dead_entity if it awaits its delete.
[[nodiscard]] auto check_id(const ecs_world_t& world, const WorldState& state, std::uint64_t component_id) noexcept
    -> Status {
    if (!is_data_id(world, component_id)) { return Status::unknown_component; }
    return is_pending_delete(world, state, component_id) ? Status::dead_entity : Status::ok;
}

// A component or pair of this world that holds data, and whose size is `size`.
[[nodiscard]] auto check_data(const ecs_world_t& world, const WorldState& state, std::uint64_t component_id,
                              std::int32_t size) noexcept -> Status {
    if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
    if (!ecs_id_is_valid(&world, component_id)) { return Status::unknown_component; }
    const ecs_type_info_t* info = ecs_get_type_info(&world, component_id);
    if (info == nullptr) { return Status::unknown_component; }
    return info->size == size ? Status::ok : Status::wrong_size;
}

// Where loum_ecs_entity_type writes, as long as its capacity.
struct TypeRows {
    std::span<std::uint64_t> firsts;
    std::span<std::uint64_t> seconds;
    std::span<std::int32_t> sizes;
};

// Writes the rows of `type` C# may name, what fits; returns how many there are.
[[nodiscard]] auto write_type_rows(const ecs_world_t& world, const ecs_type_t* type, const TypeRows& rows) noexcept
    -> std::int32_t {
    if (type == nullptr) { return 0; }
    std::size_t found = 0;
    for (const ecs_id_t held : std::span<const ecs_id_t>{type->array, static_cast<std::size_t>(type->count)}) {
        const std::uint64_t flags = held & ECS_ID_FLAGS_MASK;
        if (flags != 0 && flags != ECS_PAIR) { continue; }
        const std::uint64_t first = flags == 0 ? held : ecs_get_alive(&world, ECS_PAIR_FIRST(held));
        const std::uint64_t second = flags == 0 ? 0 : ecs_get_alive(&world, ECS_PAIR_SECOND(held));
        if (!is_id_part(world, first) || (flags != 0 && !is_id_part(world, second))) { continue; }   // Flecs' own
        if (found < rows.firsts.size() && found < rows.seconds.size() && found < rows.sizes.size()) {
            const ecs_type_info_t* info = ecs_get_type_info(&world, held);
            rows.firsts[found] = first;
            rows.seconds[found] = second;
            rows.sizes[found] = info == nullptr ? 0 : static_cast<std::int32_t>(info->size);
        }
        ++found;
    }
    return static_cast<std::int32_t>(found);
}

// Where loum_ecs_sparse_holders writes.
struct SparseRows {
    std::span<std::uint64_t> holders;
    std::span<unsigned char> values;
    std::size_t width;
};

// Writes the query's rows, what fits; returns how many there are, which fits an int32: one id's holders are
// one sparse set's, whose count is one. A sparse term is handed row by row, Flecs' field being no column.
[[nodiscard]] auto write_sparse_rows(const ecs_world_t& world, const ecs_query_t& query,
                                     const SparseRows& rows) noexcept -> std::int32_t {
    std::size_t found = 0;
    ecs_iter_t walk = ecs_query_iter(&world, &query);
    while (ecs_query_next(&walk)) {
        const std::span<const ecs_entity_t> entities{walk.entities, static_cast<std::size_t>(walk.count)};
        for (std::size_t row = 0; row < entities.size(); ++row, ++found) {
            if (found >= rows.holders.size() || (found + 1) * rows.width > rows.values.size()) { continue; }
            rows.holders[found] = entities[row];
            std::memcpy(rows.values.subspan(found * rows.width, rows.width).data(),
                        ecs_field_at_w_size(&walk, rows.width, 0, static_cast<std::int32_t>(row)), rows.width);
        }
    }
    return static_cast<std::int32_t>(found);
}

// Writes the id alive at each index `words` has a bit for, what fits; returns how many there are. A pair goes with
// its target, so a dead one is done with, and what took its index is asked of too, having no pair if it never was
// one. What no pair can name, a query's own entity, is forgotten as well: its index speaks again when it's noted.
[[nodiscard]] auto write_sparse_targets(const ecs_world_t& world, std::span<std::uint64_t> words,
                                        std::span<std::uint64_t> targets) noexcept -> std::size_t {
    std::size_t found = 0;
    std::uint64_t first_of_word = 0;
    for (std::uint64_t& word : words) {
        for (std::uint64_t bits = word; bits != 0; bits &= bits - 1) {
            const auto bit = static_cast<std::uint64_t>(std::countr_zero(bits));
            const std::uint64_t alive = ecs_get_alive(&world, first_of_word + bit);
            if (alive == 0 || !is_id_part(world, alive)) {
                word &= ~(std::uint64_t{1} << bit);
                continue;
            }
            if (found < targets.size()) { targets[found] = alive; }
            ++found;
        }
        first_of_word += loum::ecs::SparseTargets::bits_per_word;
    }
    return found;
}

[[nodiscard]] constexpr auto is_power_of_two(std::int32_t value) noexcept -> bool {
    return value > 0 && (value & (value - 1)) == 0;
}

// A component id itself, or a pair's first, alive. Called after is_data_id.
[[nodiscard]] auto first_of(const ecs_world_t& world, std::uint64_t component_id) noexcept -> std::uint64_t {
    return (component_id & ECS_ID_FLAGS_MASK) == ECS_PAIR ? ecs_get_alive(&world, ECS_PAIR_FIRST(component_id))
                                                          : component_id;
}

// Whether a pair takes its storage from a sparse target: when its first holds no data, Flecs gives the pair the
// target's type and storage. It would be in no table, under no list of its first's targets, and so in no save:
// set and spawn's column refuse it, as a query does. Called after is_data_id, so a pair's halves are alive. The
// list of sparse components first: few, so a pair of anything else pays one small lookup.
[[nodiscard]] auto is_sparse_by_target(const ecs_world_t& world, const WorldState& state,
                                       std::uint64_t component_id) noexcept -> bool {
    if ((component_id & ECS_ID_FLAGS_MASK) != ECS_PAIR) { return false; }
    return state.targets.contains(ecs_get_alive(&world, ECS_PAIR_SECOND(component_id))) &&
           ecs_get_type_info(&world, ecs_get_alive(&world, ECS_PAIR_FIRST(component_id))) == nullptr;
}

// Whether a component or pair id is inherited from prefabs ((OnInstantiate, Inherit): a
// [SharedFixed] or [SharedState], decision 42): its first's rule, for a pair. Called after
// is_data_id, so a pair's first is alive.
[[nodiscard]] auto is_inherited(const ecs_world_t& world, std::uint64_t component_id) noexcept -> bool {
    return ecs_has_pair(&world, first_of(world, component_id), EcsOnInstantiate, EcsInherit);
}

// An entity a value may go on: one of ours that isn't a query (a tag or data on a query's entity
// would make it a row of other queries).
[[nodiscard]] auto is_holder(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return is_ours(world, entity) && ecs_query_get(&world, entity) == nullptr;
}

[[nodiscard]] auto is_prefab(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return is_ours(world, entity) && ecs_has_id(&world, entity, EcsPrefab);
}

// The relationship traits loum_ecs_relationship_new knows (decision 269): each new one is a flag here.
constexpr std::int32_t known_relationship_flags = LOUM_RELATIONSHIP_EXCLUSIVE;

// A relationship of ours (loum_ecs_relationship_new): the only traversable entities C# may name;
// Flecs' own (IsA, ChildOf) aren't ours.
[[nodiscard]] auto is_relationship(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return is_ours(world, entity) && ecs_has_id(&world, entity, EcsTraversable);
}

// A live query of this world: made by query_new or query_new_transient and not freed yet (a freed query's
// entity may linger until the loops end).
[[nodiscard]] auto is_query(const ecs_world_t& world, const WorldState& state, std::uint64_t query) noexcept -> bool {
    return state.uses.contains(query) &&
           (state.transients.contains(query) || (is_ours(world, query) && ecs_query_get(&world, query) != nullptr));
}

// Returns `use(const ecs_query_t&)` for a live query of this world, or Status::not_a_query. The
// query is lent for the call only (O2).
template <class Fn>
[[nodiscard]] auto with_query(const ecs_world_t& world, const WorldState& state, std::uint64_t query, Fn&& use)
    -> Status {
    if (!state.uses.contains(query)) { return Status::not_a_query; }
    if (state.transients.contains(query)) { return state.transients.with(query, std::forward<Fn>(use)); }
    const ecs_query_t* found = is_ours(world, query) ? ecs_query_get(&world, query) : nullptr;
    return found == nullptr ? Status::not_a_query : std::forward<Fn>(use)(*found);
}

[[nodiscard]] constexpr auto in_range(std::int32_t value, std::int32_t first, std::int32_t last) noexcept -> bool {
    return value >= first && value <= last;
}

// Checks one term and fills Flecs' version of it.
[[nodiscard]] auto to_flecs(const ecs_world_t& world, const loum_term& term, ecs_term_t& out) noexcept -> Status {
    if (!in_range(term.inout, LOUM_INOUT_DEFAULT, LOUM_INOUT_INOUT) ||
        !in_range(term.oper, LOUM_OPER_AND, LOUM_OPER_NOT) ||
        !in_range(term.source, LOUM_SOURCE_DEFAULT, LOUM_SOURCE_UP) ||
        !in_range(term.second_var, LOUM_NO_VAR, LOUM_MAX_VARS - 1) ||
        (term.second_var != LOUM_NO_VAR && term.second != 0) ||
        ((term.source == LOUM_SOURCE_UP) != (term.trav != 0))) {   // a relationship exactly when read up
        return Status::bad_argument;
    }
    if (term.trav != 0 && !is_relationship(world, term.trav)) { return Status::bad_argument; }
    if (!is_ours(world, term.first) || (term.second != 0 && !is_ours(world, term.second))) {
        return Status::dead_entity;
    }
    // A query isn't a component or a tag; as a term, freeing it would leave this query a dead id.
    // A Singleton (what Flecs makes a component's scope) as a term matches only itself, never our
    // entities: refused rather than silently empty. A prefab as a term's component means nothing
    // (C# can't name IsA), and Flecs locks a queried id: a later spawn of it aborts (debug builds).
    // A prefab as a pair's target is fine.
    // A sparse component (loum_ecs_component_sparse) is in no table: Flecs would hand its field
    // row by row, which a chunk doesn't read. Refused as either half of a pair: one whose first is
    // a tag keeps its target's storage, and a component's own pair with a sparse target means nothing.
    if (ecs_query_get(&world, term.first) != nullptr ||
        (term.second != 0 && ecs_query_get(&world, term.second) != nullptr) ||
        ecs_has_id(&world, term.first, EcsSingleton) || ecs_has_id(&world, term.first, EcsPrefab) ||
        ecs_has_id(&world, term.first, EcsDontFragment) ||
        (term.second != 0 && ecs_has_id(&world, term.second, EcsDontFragment))) {
        return Status::bad_argument;
    }

    constexpr std::array inouts{EcsInOutDefault, EcsIn, EcsOut, EcsInOut};
    constexpr std::array opers{EcsAnd, EcsOptional, EcsNot};
    out.first.id = term.first;
    if (term.second_var != LOUM_NO_VAR) {
        out.second.id = EcsIsVariable;
        out.second.name = var_names[static_cast<std::size_t>(term.second_var)];
    } else if (term.second != 0) {
        out.second.id = term.second;
    }
    if (term.source == LOUM_SOURCE_SELF) { out.src.id = EcsThis | EcsSelf; }
    if (term.source == LOUM_SOURCE_UP) {   // the value on the target of the entity's (trav, target) pair
        out.src.id = EcsUp;
        out.trav = term.trav;
    }
    out.inout = static_cast<std::int16_t>(inouts[static_cast<std::size_t>(term.inout)]);
    out.oper = static_cast<std::int16_t>(opers[static_cast<std::size_t>(term.oper)]);
    return Status::ok;
}

// Checks a query's terms and fills Flecs' version of them.
[[nodiscard]] auto read_terms(const ecs_world_t& world, std::span<const loum_term> input,
                              ecs_query_desc_t& desc) noexcept -> Status {
    // At least one And term: with only Not and Optional ones, Flecs matches its root table (the
    // entities with no component), which entity_new appends to at once, even during a loop,
    // under a chunk's feet; and Flecs' own entities, which C# never sees.
    if (std::ranges::none_of(input, [](const loum_term& term) -> bool { return term.oper == LOUM_OPER_AND; })) {
        return Status::bad_argument;
    }
    const std::span terms{desc.terms};
    for (std::size_t i = 0; i < input.size() && i < terms.size(); ++i) {   // I1: both bounds
        if (const Status status = to_flecs(world, input[i], terms[i]); status != Status::ok) { return status; }
    }
    return Status::ok;
}

// A name passed as pointer + length: NULL with length 0 is no name.
[[nodiscard]] constexpr auto is_valid_name(const char* name, std::int32_t length) noexcept -> bool {
    return length >= 0 && (name != nullptr || length == 0);
}

// The characters a name may hold: ASCII letters, digits, '_' and '-'. An allow-list, because
// Flecs' path parser gives meaning to many others ('#' for an id, a backslash for an escape, '<' and '>'
// for nesting, '.' and ':' for separators, '*' and '$' for wildcards, NUL for the end), and any
// of them would make Flecs read another name than the one checked.
[[nodiscard]] constexpr auto is_name_char(char character) noexcept -> bool {
    return (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z') ||
           (character >= '0' && character <= '9') || character == '_' || character == '-';
}

// One segment of a "::" path: not empty, only name characters, and not "_" or "this" (Flecs'
// "any" and "this").
[[nodiscard]] constexpr auto is_plain_segment(std::string_view segment) noexcept -> bool {
    constexpr std::array<std::string_view, 2> tokens{"_", "this"};
    return !segment.empty() && std::ranges::all_of(segment, is_name_char) &&
           std::ranges::find(tokens, segment) == tokens.end();
}

// A path C# may give: empty (no name), or plain segments joined by "::" (B2).
[[nodiscard]] constexpr auto is_valid_path(std::string_view path) noexcept -> bool {
    constexpr std::string_view separator{"::"};
    for (std::size_t start = 0;;) {
        const std::size_t end = path.find(separator, start);
        if (!path.empty() && !is_plain_segment(path.substr(start, end - start))) { return false; }
        if (end == std::string_view::npos) { return true; }
        start = end + separator.size();
    }
}

// Flecs wants a NUL-terminated name, or nullptr for none.
[[nodiscard]] auto to_path(const char* name, std::int32_t length) -> std::string {
    return std::string{std::string_view{name == nullptr ? "" : name, static_cast<std::size_t>(length)}};
}

// A new named or anonymous entity, never an existing one: Flecs' ecs_entity_init returns whatever
// a name resolves to, so a name in use is Status::already_exists and a bad one Status::bad_argument.
// Names are only for debugging, and flat (decision 44): "Messy::Game::NeedValue" is one name on one
// root entity. Flecs splits names on its separator, '.' by default, which a name never holds
// (is_name_char), so no scope entity is made: none can become a module, a Singleton or the parent
// a delete cascades from.
[[nodiscard]] auto new_entity(ecs_world_t& world, const std::string& path, ecs_entity_t& out) -> Status {
    if (!is_valid_path(path)) { return Status::bad_argument; }
    if (!path.empty() && ecs_lookup_path_w_sep(&world, 0, path.c_str(), ".", nullptr, false) != 0) {
        return Status::already_exists;
    }
    ecs_entity_desc_t desc{};
    desc.name = path.empty() ? nullptr : path.c_str();
    out = ecs_entity_init(&world, &desc);
    return out == 0 ? Status::failed : Status::ok;
}

// Ends `query`'s loop. Once no loop is left, every queued delete has been applied, so the pending
// ones are forgotten.
[[nodiscard]] auto end_loop(ecs_world_t& world, WorldState& state, std::uint64_t query) noexcept -> Status {
    const Status status = state.loops.end(world, query);
    if (!state.loops.any()) { state.deletes.clear(); }
    return status;
}

// Frees a query: ends its loop if one runs, forgets what it uses, deletes its entity (deferred
// while other loops run; is_id_part keeps it out of reach meanwhile), if it has one. E3:
// Status::not_iterating from the end is fine, most queries aren't running.
void free_query(ecs_world_t& world, WorldState& state, std::uint64_t query) noexcept {
    (void)end_loop(world, state, query);
    state.uses.release(query);
    if (!state.transients.remove(query)) { ecs_delete(&world, query); }
}

// Whether a pair's first is a sparse component. Called after is_data_id, so a pair's halves are alive. A plain
// component pays a bit test.
[[nodiscard]] auto is_sparse_pair(const ecs_world_t& world, const WorldState& state,
                                  std::uint64_t component_id) noexcept -> bool {
    return (component_id & ECS_ID_FLAGS_MASK) == ECS_PAIR &&
           state.targets.contains(ecs_get_alive(&world, ECS_PAIR_FIRST(component_id)));
}

// A pair given a value by any route: its target is known to a save before the pair exists, so running out of
// memory here leaves no pair a save can't find. Called after check_data, so a pair's halves are alive. Throws
// std::bad_alloc: only called inside `boundary`.
void note_sparse_target(const ecs_world_t& world, WorldState& state, std::uint64_t component_id) {
    if ((component_id & ECS_ID_FLAGS_MASK) != ECS_PAIR) { return; }
    state.targets.note(ecs_get_alive(&world, ECS_PAIR_FIRST(component_id)),
                       ecs_get_alive(&world, ECS_PAIR_SECOND(component_id)));
}

// Whether `id` may be added to or removed from `entity`: a prefab that has spawned keeps its list
// of per-unit components (decision 45), since Flecs keeps building its instances with the list it
// had at their first spawn; one added later would never reach them. Values change freely (later
// spawns copy the new one), shared components too (SetShared), and anything goes on a prefab not
// yet spawned or a unit.
// Marks `prefab` and every base above it as built from (decision 45): its first spawn or the first
// prefab derived from it, since Flecs caches the component list of both kinds of instance then.
void fix_chain(ecs_world_t& world, const WorldState& state, std::uint64_t prefab) noexcept {
    for (std::uint64_t base = prefab; base != 0 && !ecs_has_id(&world, base, state.spawned);
         base = ecs_get_target(&world, base, EcsIsA, 0)) {
        ecs_add_id(&world, base, state.spawned);
    }
}

[[nodiscard]] auto may_add_or_remove(const ecs_world_t& world, const WorldState& state, std::uint64_t entity,
                                     std::uint64_t component_id) noexcept -> bool {
    return !ecs_has_id(&world, entity, state.spawned) || is_inherited(world, component_id);
}

// A relationship's pair is a link of a chain Flecs walks (links.hpp), checked before it's added:
// Status::bad_argument for a loop or too long a chain. Set and spawn's column can't make one: a
// relationship's pairs hold no data (EcsPairIsTag, loum_ecs_relationship_new). Checked against the
// links there are, so Status::iterating during a loop, when one added would wait unseen. Called
// after check_id, so a pair's halves are alive. Throws std::bad_alloc: only called inside `boundary`.
[[nodiscard]] auto check_link(const ecs_world_t& world, const WorldState& state, std::uint64_t entity,
                              std::uint64_t component_id) -> Status {
    const std::uint64_t first = first_of(world, component_id);
    if (component_id == first || !is_relationship(world, first)) { return Status::ok; }
    if (state.loops.any()) { return Status::iterating; }
    const std::uint64_t target = ecs_get_alive(&world, ECS_PAIR_SECOND(component_id));
    return may_link(world, first, entity, target) ? Status::ok : Status::bad_argument;
}

// A spawn's value column (decision 140): none (`component` 0, nothing else given), or a per-unit
// component whose buffer holds all `count` values. Flecs copies `count * size` bytes from it,
// counted here in 64 bits so the product can't wrap.
[[nodiscard]] auto check_column(const ecs_world_t& world, const WorldState& state, std::int32_t count,
                                std::uint64_t component, std::int32_t size, const void* values,
                                std::int32_t values_length) noexcept -> Status {
    if (component == 0) {
        return size == 0 && values == nullptr && values_length == 0 ? Status::ok : Status::bad_argument;
    }
    if (values == nullptr || size < 0 || static_cast<std::int64_t>(count) * size > values_length) {
        return Status::bad_argument;
    }
    if (const Status status = check_data(world, state, component, size); status != Status::ok) { return status; }
    if (is_sparse_by_target(world, state, component)) { return Status::bad_argument; }
    return is_inherited(world, component) ? Status::bad_argument : Status::ok;   // shared: it lives on the prefab
}

// An id loum_ecs_spawn_shaped adds to each instance: a tag or a pair as loum_ecs_add checks one, a relationship's
// as a link from an entity nothing links to yet, or a per-unit component or pair holding data as loum_ecs_set does,
// neither inherited nor sparse. Throws std::bad_alloc (a relationship's walk): only called inside `boundary`.
[[nodiscard]] auto check_shaped_add(const ecs_world_t& world, const WorldState& state, std::uint64_t component_id)
    -> Status {
    if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
    if (!ecs_id_is_valid(&world, component_id)) { return Status::unknown_component; }
    const std::uint64_t first = first_of(world, component_id);
    // A tag, a component or a relationship: not any entity that happens to hold no data.
    if (!is_component_or_tag(world, first)) { return Status::bad_argument; }
    // Shared: it lives on the prefab (decision 42). Sparse: in no table, so no part of one.
    if (is_inherited(world, component_id) || state.targets.contains(first) ||
        is_sparse_by_target(world, state, component_id)) {
        return Status::bad_argument;
    }
    if (component_id == first || !is_relationship(world, first)) { return Status::ok; }
    return may_link_new(world, first, ecs_get_alive(&world, ECS_PAIR_SECOND(component_id))) ? Status::ok
                                                                                            : Status::bad_argument;
}

// loum_ecs_spawn_shaped's lists, checked before any table is made from them: each id one of ours (check_id), none
// twice in its list, a removed one held by `instance` and never the column, an added one checked by
// check_shaped_add and not held once the removed ones are gone. Throws std::bad_alloc: only called inside `boundary`.
[[nodiscard]] auto check_shape(const ecs_world_t& world, const WorldState& state, const ecs_table_t& instance,
                               std::uint64_t component, std::span<const std::uint64_t> removes,
                               std::span<const std::uint64_t> adds) -> Status {
    for (std::size_t i = 0; i < removes.size(); ++i) {
        const std::uint64_t removed = removes[i];
        if (const Status status = check_id(world, state, removed); status != Status::ok) { return status; }
        if (removed == component || !ecs_table_has_id(&world, &instance, removed) ||
            std::ranges::find(removes.first(i), removed) != removes.first(i).end()) {
            return Status::bad_argument;
        }
    }
    for (std::size_t i = 0; i < adds.size(); ++i) {
        const std::uint64_t added = adds[i];
        if (const Status status = check_shaped_add(world, state, added); status != Status::ok) { return status; }
        const bool held =
            ecs_table_has_id(&world, &instance, added) && std::ranges::find(removes, added) == removes.end();
        if (held || std::ranges::find(adds.first(i), added) != adds.first(i).end()) { return Status::bad_argument; }
    }
    return Status::ok;
}

// A prefab loum_ecs_spawn_shaped can spawn: Status::not_a_prefab for anything else, Status::bad_argument for one that,
// or a base above it, has children. Filled straight into its final table, an instance gets the chain's per-unit
// values (the table's copies of its bases' columns) but none of what Flecs' instantiate does when IsA is added: a
// child isn't made for it. Our names are flat, so none of ours has one; a refusal keeps it so.
[[nodiscard]] auto check_shaped_prefab(const ecs_world_t& world, std::uint64_t prefab) noexcept -> Status {
    if (!is_prefab(world, prefab)) { return Status::not_a_prefab; }
    for (std::uint64_t base = prefab; base != 0; base = ecs_get_target(&world, base, EcsIsA, 0)) {
        ecs_iter_t children = ecs_children(&world, base);
        if (ecs_children_next(&children)) {
            ecs_iter_fini(&children);   // stopped before its end (O5)
            return Status::bad_argument;
        }
    }
    return Status::ok;
}

// The table a plain spawn of `prefab` fills, with `component` if not 0: the prefab's per-unit components and pairs,
// which Flecs adds with the IsA pair. Null if Flecs makes none.
[[nodiscard]] auto instance_table(ecs_world_t& world, std::uint64_t prefab, std::uint64_t component) noexcept
    -> ecs_table_t* {
    ecs_table_t* table = ecs_table_add_id(&world, nullptr, ecs_pair(EcsIsA, prefab));
    return component == 0 || table == nullptr ? table : ecs_table_add_id(&world, table, component);
}

// The table loum_ecs_spawn_shaped fills: `instance` less `removes`, then plus `adds`, all checked by check_shape;
// null if Flecs makes none.
[[nodiscard]] auto shaped_table(ecs_world_t& world, ecs_table_t* instance, std::span<const std::uint64_t> removes,
                                std::span<const std::uint64_t> adds) noexcept -> ecs_table_t* {
    ecs_table_t* table = instance;
    for (const std::uint64_t removed : removes) {
        if (table == nullptr) { return nullptr; }
        table = ecs_table_remove_id(&world, table, removed);
    }
    for (const std::uint64_t added : adds) {
        if (table == nullptr) { return nullptr; }
        table = ecs_table_add_id(&world, table, added);
    }
    return table;
}

// Zeros in each column of `adds` over the rows `spawned` took in `table`, one run at its end: an added column no prefab
// gives has no value yet (our components have no constructor), and gets what a set of zeros would give.
// Status::failed, the rows deleted, if they aren't where Flecs said it puts them.
[[nodiscard]] auto zero_added(ecs_world_t& world, ecs_table_t& table, std::span<const std::uint64_t> spawned,
                              std::span<const std::uint64_t> adds) noexcept -> Status {
    if (spawned.empty() || adds.empty()) { return Status::ok; }
    // Where the run starts, checked: Flecs ran no hook or observer that moved one (we have none), so it's all there.
    const ecs_record_t* record = ecs_record_find(&world, spawned.front());
    if (record == nullptr || record->table != &table ||
        std::cmp_greater(static_cast<std::size_t>(ECS_RECORD_TO_ROW(record->row)) + spawned.size(),
                         ecs_table_count(&table))) {
        for (const std::uint64_t made : spawned) { ecs_delete(&world, made); }   // none left half made
        return Status::failed;
    }
    const std::int32_t row = ECS_RECORD_TO_ROW(record->row);
    for (const std::uint64_t added : adds) {
        const std::int32_t column = ecs_table_get_column_index(&world, &table, added);
        if (column < 0) { continue; }   // a tag or a relationship's pair: no value
        const std::size_t width = ecs_table_get_column_size(&table, column);
        std::memset(ecs_table_get_column(&table, column, row), 0, width * spawned.size());
    }
    return Status::ok;
}

// Reflection's name lists (loum_ecs_meta_bits, loum_ecs_meta_struct): `count` names (at most
// LOUM_META_MAX_MEMBERS), each `name_lengths[i]` bytes of `names` in turn, every byte used, each a
// plain segment, empty only where `empty` allows it, none twice. Throws std::bad_alloc: only
// called inside `boundary`.
[[nodiscard]] auto read_names(const char* names, std::int32_t names_length, const std::int32_t* name_lengths,
                              std::int32_t count, bool empty, std::vector<std::string>& out) -> Status {
    if (!in_range(count, 0, LOUM_META_MAX_MEMBERS) || !is_valid_name(names, names_length) ||
        (count > 0 && name_lengths == nullptr)) {
        return Status::bad_argument;
    }
    const std::string_view all{names == nullptr ? "" : names, static_cast<std::size_t>(names_length)};
    const std::span lengths{name_lengths, static_cast<std::size_t>(count)};
    std::size_t offset = 0;
    for (const std::int32_t length : lengths) {
        if (length < 0 || static_cast<std::size_t>(length) > all.size() - offset) { return Status::bad_argument; }
        const std::string_view name = all.substr(offset, static_cast<std::size_t>(length));
        offset += name.size();
        if (name.empty() ? !empty : !is_plain_segment(name)) { return Status::bad_argument; }
        if (!name.empty() && std::ranges::find(out, name) != out.end()) { return Status::bad_argument; }
        out.emplace_back(name);
    }
    return offset == all.size() ? Status::ok : Status::bad_argument;
}

// The type entity of a primitive (LOUM_META_*), 0 for no such kind.
[[nodiscard]] auto primitive_of(std::int32_t kind) noexcept -> ecs_entity_t {
    switch (kind) {
        case LOUM_META_BOOL:
            return ecs_id(ecs_bool_t);
        case LOUM_META_I8:
            return ecs_id(ecs_i8_t);
        case LOUM_META_U8:
            return ecs_id(ecs_u8_t);
        case LOUM_META_I16:
            return ecs_id(ecs_i16_t);
        case LOUM_META_U16:
            return ecs_id(ecs_u16_t);
        case LOUM_META_I32:
            return ecs_id(ecs_i32_t);
        case LOUM_META_U32:
            return ecs_id(ecs_u32_t);
        case LOUM_META_I64:
            return ecs_id(ecs_i64_t);
        case LOUM_META_U64:
            return ecs_id(ecs_u64_t);
        case LOUM_META_F32:
            return ecs_id(ecs_f32_t);
        case LOUM_META_F64:
            return ecs_id(ecs_f64_t);
        case LOUM_META_ENTITY:
            return ecs_id(ecs_entity_t);
        default:
            return 0;
    }
}

// A member's type: a primitive's (Flecs' own) or one reflection made here, with a size.
[[nodiscard]] auto is_meta_type(const ecs_world_t& world, std::uint64_t type) noexcept -> bool {
    constexpr std::int32_t first = LOUM_META_BOOL;
    constexpr std::int32_t last = LOUM_META_ENTITY;
    for (std::int32_t kind = first; kind <= last; ++kind) {
        if (primitive_of(kind) == type) { return true; }
    }
    if (!is_ours(world, type) || !ecs_has(&world, type, EcsType)) { return false; }
    const EcsComponent* component = ecs_get(&world, type, EcsComponent);
    return component != nullptr && component->size > 0;
}

// loum_ecs_meta_struct's members, and the component it describes in place (0 for a new type):
// each member's type one reflection knows, 1 to 65535 of it; the component one of ours with data,
// not described yet.
[[nodiscard]] auto check_members(const ecs_world_t& world, std::uint64_t component,
                                 std::span<const std::uint64_t> types, std::span<const std::int32_t> counts) noexcept
    -> Status {
    constexpr std::int32_t most = std::numeric_limits<std::uint16_t>::max();   // an array's elements
    // Laid out as C does, in 64 bits: Flecs multiplies a member's size by its count in 32, which
    // nested arrays would overflow; past the largest component, refused.
    std::int64_t size = 0;
    for (std::size_t i = 0; i < types.size() && i < counts.size(); ++i) {   // I1: both bounds
        if (!is_meta_type(world, types[i]) || !in_range(counts[i], 1, most)) { return Status::bad_argument; }
        const EcsComponent* member = ecs_get(&world, types[i], EcsComponent);   // is_meta_type: one with a size
        const std::int64_t alignment = member->alignment > 0 ? member->alignment : 1;
        size = ((size + alignment - 1) / alignment * alignment) + (std::int64_t{member->size} * counts[i]);
        if (size > LOUM_MAX_COMPONENT_SIZE) { return Status::bad_argument; }
    }
    if (component == 0) { return Status::ok; }
    if (!is_ours(world, component) || !is_component_or_tag(world, component)) { return Status::unknown_component; }
    if (ecs_get_type_info(&world, component) == nullptr) { return Status::bad_argument; }   // a tag
    return ecs_has(&world, component, EcsStruct) ? Status::already_exists : Status::ok;
}

// A struct's description for ecs_struct_init, its members' names held by `names`.
[[nodiscard]] auto struct_desc(std::span<const std::string> names, std::span<const std::uint64_t> types,
                               std::span<const std::int32_t> counts) noexcept -> ecs_struct_desc_t {
    ecs_struct_desc_t desc{};
    const std::span members{desc.members};
    for (std::size_t i = 0; i < names.size() && i < members.size(); ++i) {   // I1: both bounds
        members[i].name = names[i].c_str();
        members[i].type = types[i];
        members[i].count = counts[i] == 1 ? 0 : counts[i];   // Flecs reads 0 as one value, 1 as an array of one
    }
    return desc;
}

// Describes `component` with `desc`'s members once they're known to fit it. Flecs deletes the type
// whose description fails, a component with every value of it: so the same members are laid out
// on a scratch type first, by Flecs' own rule, and the component only described when their size is
// exactly its own and their alignment at most its own (Status::wrong_size otherwise, untouched).
[[nodiscard]] auto describe_component(ecs_world_t& world, std::uint64_t component, ecs_struct_desc_t desc) noexcept
    -> Status {
    const ecs_type_info_t* info = ecs_get_type_info(&world, component);
    desc.entity = ecs_new(&world);   // an ordinary id: 0 would take one of the few kept for components
    const ecs_entity_t scratch = ecs_struct_init(&world, &desc);
    if (scratch == 0) { return Status::bad_argument; }   // Flecs deleted it
    const EcsComponent* laid = ecs_get(&world, scratch, EcsComponent);
    const bool fits = laid != nullptr && laid->size == info->size && laid->alignment <= info->alignment;
    ecs_delete(&world, scratch);
    if (!fits) { return Status::wrong_size; }
    desc.entity = component;
    return ecs_struct_init(&world, &desc) == component ? Status::ok : Status::failed;
}

// An id whose column loum_ecs_iter_columns may hand out (B2): a component or pair of ours holding data, kept in tables.
// A tag or a relationship's pair has no column (ecs_get_id on one the rows hold would read a column before the first
// in Release); a sparse one has a value a row, never one its rows share; Flecs' own ids are refused by check_id, and
// one deleted during the loop is a dead entity.
[[nodiscard]] auto check_column_id(const ecs_world_t& world, const WorldState& state,
                                   std::uint64_t component_id) noexcept -> Status {
    if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
    if (!ecs_id_is_valid(&world, component_id)) { return Status::unknown_component; }
    if (ecs_get_type_info(&world, component_id) == nullptr) { return Status::bad_argument; }
    const bool pair = (component_id & ECS_ID_FLAGS_MASK) == ECS_PAIR;
    if (ecs_has_id(&world, first_of(world, component_id), EcsDontFragment) ||
        (pair && ecs_has_id(&world, ecs_get_alive(&world, ECS_PAIR_SECOND(component_id)), EcsDontFragment))) {
        return Status::bad_argument;   // sparse: in no table, as query_new refuses it
    }
    return Status::ok;
}

}   // namespace

extern "C" {

auto loum_ecs_world_new(std::int32_t max_loops, std::int32_t max_pending_deletes, loum_world* out) -> loum_status {
    return boundary([&]() -> Status {
        if (out == nullptr || !in_range(max_loops, 0, LOUM_MAX_LOOPS) ||
            !in_range(max_pending_deletes, 0, LOUM_MAX_PENDING_DELETES)) {
            return Status::bad_argument;
        }
        return registry().create(max_loops == 0 ? LOUM_DEFAULT_LOOPS : max_loops,
                                 max_pending_deletes == 0 ? LOUM_DEFAULT_PENDING_DELETES : max_pending_deletes, *out);
    });
}

auto loum_ecs_world_free(loum_world world) -> loum_status {
    return boundary([&]() -> Status { return registry().destroy(world); });
}

auto loum_ecs_allocations(std::int64_t* out) -> loum_status {
    return boundary([&]() -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        *out = loum::flecs_allocations();
        return Status::ok;
    });
}

auto loum_ecs_component_new(loum_world handle, const char* name, std::int32_t name_length, std::int32_t size,
                            std::int32_t alignment, std::int32_t on_instantiate, std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length)) { return Status::bad_argument; }
        const bool tag = size == 0 && alignment == 0;
        if (!tag && (!in_range(size, 1, LOUM_MAX_COMPONENT_SIZE) || !is_power_of_two(alignment) ||
                     alignment > LOUM_MAX_COMPONENT_ALIGNMENT || size % alignment != 0)) {
            return Status::bad_argument;
        }
        if (on_instantiate != LOUM_INSTANTIATE_OVERRIDE && on_instantiate != LOUM_INSTANTIATE_INHERIT) {
            return Status::bad_argument;
        }
        if (state.loops.any()) { return Status::iterating; }

        ecs_entity_t entity = 0;
        if (const Status status = new_entity(world, to_path(name, name_length), entity); status != Status::ok) {
            return status;
        }
        ecs_entity_t component = entity;   // a tag is a plain entity: Flecs gives it no data
        if (!tag) {
            ecs_component_desc_t component_desc{};
            component_desc.entity = entity;
            component_desc.type.size = size;
            component_desc.type.alignment = alignment;
            component = ecs_component_init(&world, &component_desc);
            if (component == 0) { return Status::failed; }
        }

        ecs_add_pair(&world, component, EcsOnInstantiate,
                     on_instantiate == LOUM_INSTANTIATE_INHERIT ? EcsInherit : EcsOverride);
        *out = component;
        return Status::ok;
    });
}

auto loum_ecs_component_sparse(loum_world handle, std::uint64_t sparse) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!is_ours(world, sparse) || !is_component_or_tag(world, sparse)) { return Status::unknown_component; }
        // A tag or a relationship: no data of its own to keep.
        if (ecs_get_type_info(&world, sparse) == nullptr) { return Status::bad_argument; }
        if (ecs_has_id(&world, sparse, EcsDontFragment)) { return Status::ok; }
        if (state.loops.any()) { return Status::iterating; }
        // Flecs' rule (flecs_assert_relation_unused): no table has ever held it, as itself or as
        // (it, *), a table emptied by a remove or a delete still counting, and no query matches it. Ours
        // adds (*, it): a tag's pair over it keeps the storage it was first given, which being sparse would belie.
        if (state.uses.is_used(sparse) || ecs_id_in_use(&world, sparse) ||
            ecs_id_in_use(&world, ecs_pair(sparse, EcsWildcard)) ||
            ecs_id_in_use(&world, ecs_pair(EcsWildcard, sparse))) {
            return Status::in_use;
        }
        state.targets.add_component(sparse);   // first: running out of memory leaves it as it was
        ecs_add_id(&world, sparse, EcsDontFragment);
        return Status::ok;
    });
}

auto loum_ecs_entity_new(loum_world handle, std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& /*state*/) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        *out = ecs_new(&world);
        return Status::ok;
    });
}

auto loum_ecs_entity_new_named(loum_world handle, const char* name, std::int32_t name_length, std::uint64_t* out)
    -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length) || name_length == 0) { return Status::bad_argument; }
        if (state.loops.any()) { return Status::iterating; }   // a name is looked up: none may wait in a loop
        ecs_entity_t entity = 0;
        if (const Status status = new_entity(world, to_path(name, name_length), entity); status != Status::ok) {
            return status;
        }
        *out = entity;
        return Status::ok;
    });
}

auto loum_ecs_entity_delete(loum_world handle, std::uint64_t entity) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (state.uses.is_used(entity)) { return Status::in_use; }   // a query would keep a dead id (B2)
        // A reflection type, or one of its flags (a child of it), lives as long as its world: the
        // structs using it keep pointers into it, and the Explorer reads them (decision 360).
        if (ecs_has(&world, entity, EcsType) || ecs_get_parent(&world, entity) != 0) { return Status::in_use; }
        if (is_query(world, state, entity)) {
            free_query(world, state, entity);
            return Status::ok;
        }
        if (state.loops.any()) {   // the delete waits for the last loop: until then, not a component id
            if (const Status status = state.deletes.add(entity); status != Status::ok) { return status; }
        }
        ecs_delete(&world, entity);
        return Status::ok;
    });
}

auto loum_ecs_is_alive(loum_world handle, std::uint64_t entity, bool* out) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& /*state*/) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        *out = is_ours(world, entity);
        return Status::ok;
    });
}

auto loum_ecs_is_gone(loum_world handle, std::uint64_t entity, bool* out) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& /*state*/) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        // Only an index and a generation: a bit past them, a flag's or one between, was never an entity's. ecs_exists:
        // Flecs issued its index once. An id it never issued was no entity, and is no dead one.
        *out = entity != 0 && (entity & ~(ECS_ENTITY_MASK | ECS_GENERATION_MASK)) == 0 && ecs_exists(&world, entity) &&
               !ecs_is_alive(&world, entity);
        return Status::ok;
    });
}

auto loum_ecs_relationship_new(loum_world handle, const char* name, std::int32_t name_length, std::int32_t flags,
                               std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length)) { return Status::bad_argument; }
        if ((flags & ~known_relationship_flags) != 0) { return Status::bad_argument; }   // a trait we don't know
        if (state.loops.any()) { return Status::iterating; }

        ecs_entity_t relationship = 0;
        if (const Status status = new_entity(world, to_path(name, name_length), relationship); status != Status::ok) {
            return status;
        }
        ecs_add_id(&world, relationship, EcsTraversable);
        // Its pairs hold no data, not even their target's (Flecs' rule for a pair whose first isn't a
        // component): set and spawn's column refuse them, so loum_ecs_add, checked, makes every link.
        ecs_add_id(&world, relationship, EcsPairIsTag);
        if ((flags & LOUM_RELATIONSHIP_EXCLUSIVE) != 0) {
            ecs_add_id(&world, relationship, EcsExclusive);   // decision 266: a new pair replaces the old
        }
        // Copied to each instance at spawn: Flecs' traversal reads only a pair the entity owns.
        ecs_add_pair(&world, relationship, EcsOnInstantiate, EcsOverride);
        *out = relationship;
        return Status::ok;
    });
}

auto loum_ecs_prefab_new(loum_world handle, const char* name, std::int32_t name_length, std::uint64_t base,
                         std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length)) { return Status::bad_argument; }
        if (base != 0 && !is_prefab(world, base)) { return Status::not_a_prefab; }
        if (base != 0 && !may_derive(world, base)) { return Status::bad_argument; }
        if (state.loops.any()) { return Status::iterating; }

        ecs_entity_t prefab = 0;   // always a new entity, so `base` can't make a loop
        if (const Status status = new_entity(world, to_path(name, name_length), prefab); status != Status::ok) {
            return status;
        }
        ecs_add_id(&world, prefab, EcsPrefab);
        if (base != 0) {
            ecs_add_pair(&world, prefab, EcsIsA, base);
            fix_chain(world, state, base);   // deriving caches its list as spawning does (decision 45)
        }
        *out = prefab;
        return Status::ok;
    });
}

auto loum_ecs_spawn(loum_world handle, std::uint64_t prefab, std::int32_t count, std::uint64_t* out,
                    std::int32_t out_length, std::uint64_t component, std::int32_t size, const void* values,
                    std::int32_t values_length) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (out == nullptr || count <= 0 || out_length < count) { return Status::bad_argument; }
        if (!is_prefab(world, prefab)) { return Status::not_a_prefab; }
        if (state.loops.any()) { return Status::iterating; }   // Flecs' bulk spawn can't be deferred
        if (const Status status = check_column(world, state, count, component, size, values, values_length);
            status != Status::ok) {
            return status;
        }
        if (component != 0) { note_sparse_target(world, state, component); }

        const std::span<std::uint64_t> ids{out, static_cast<std::size_t>(count)};
        // Flecs moves the values out (is_move): a memcpy that only reads them, since our components
        // have no move hook (none is ever set). Its descriptor just isn't const.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast)
        std::array<void*, 2> data{nullptr, const_cast<void*>(values)};
        ecs_bulk_desc_t desc{};
        desc.count = count;
        desc.ids[0] = ecs_pair(EcsIsA, prefab);
        if (component != 0) {
            desc.ids[1] = component;   // decision 140: each instance's own value, set as it's made
            desc.data = data.data();
        }
        const ecs_entity_t* created = ecs_bulk_init(&world, &desc);   // Flecs' storage: copied out at once
        if (created == nullptr) { return Status::failed; }
        std::copy_n(created, ids.size(), ids.begin());
        fix_chain(world, state, prefab);   // its per-unit component list is now fixed (decision 45)
        return Status::ok;
    });
}

auto loum_ecs_spawn_shaped(loum_world handle, std::uint64_t prefab, std::int32_t count, std::uint64_t* out,
                           std::int32_t out_length, std::uint64_t component, std::int32_t size, const void* values,
                           std::int32_t values_length, const std::uint64_t* removes, std::int32_t remove_count,
                           const std::uint64_t* adds, std::int32_t add_count) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (out == nullptr || count <= 0 || out_length < count || remove_count < 0 || add_count < 0 ||
            (remove_count > 0 && removes == nullptr) || (add_count > 0 && adds == nullptr)) {
            return Status::bad_argument;
        }
        if (const Status status = check_shaped_prefab(world, prefab); status != Status::ok) { return status; }
        if (state.loops.any()) { return Status::iterating; }   // Flecs' bulk spawn can't be deferred
        if (const Status status = check_column(world, state, count, component, size, values, values_length);
            status != Status::ok) {
            return status;
        }
        ecs_table_t* instance = instance_table(world, prefab, component);
        if (instance == nullptr) { return Status::failed; }
        const std::span<const std::uint64_t> removed{removes, static_cast<std::size_t>(remove_count)};
        const std::span<const std::uint64_t> added{adds, static_cast<std::size_t>(add_count)};
        if (const Status status = check_shape(world, state, *instance, component, removed, added);
            status != Status::ok) {
            return status;
        }
        if (component != 0) { note_sparse_target(world, state, component); }
        ecs_table_t* table = shaped_table(world, instance, removed, added);
        if (table == nullptr) { return Status::failed; }

        const std::span<std::uint64_t> ids{out, static_cast<std::size_t>(count)};
        // As loum_ecs_spawn's: Flecs only reads the values (a memcpy), its descriptor just isn't const.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast)
        std::array<void*, 1> data{const_cast<void*>(values)};
        ecs_bulk_desc_t desc{};
        desc.count = count;
        desc.table = table;   // every id of it added, the chain's per-unit columns copied, as a spawn from ids would
        if (component != 0) {
            desc.ids[0] = component;   // decision 140: each instance's own value, set as it's made
            desc.data = data.data();
        }
        const ecs_entity_t* created = ecs_bulk_init(&world, &desc);   // Flecs' storage: copied out at once
        if (created == nullptr) { return Status::failed; }
        std::copy_n(created, ids.size(), ids.begin());
        fix_chain(world, state, prefab);   // its per-unit component list is now fixed (decision 45)
        return zero_added(world, *table, ids, added);
    });
}

auto loum_ecs_pair(loum_world handle, std::uint64_t first, std::uint64_t second, std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        if (!is_ours(world, first) || !is_ours(world, second) || state.deletes.contains(first) ||
            state.deletes.contains(second)) {
            return Status::dead_entity;
        }
        if (!is_id_part(world, first) || !is_id_part(world, second)) { return Status::bad_argument; }   // a query
        *out = ecs_pair(first, second);
        return Status::ok;
    });
}

auto loum_ecs_set(loum_world handle, std::uint64_t entity, std::uint64_t component_id, std::int32_t size,
                  const void* value) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (value == nullptr) { return Status::bad_argument; }
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (!is_holder(world, entity)) { return Status::bad_argument; }   // a query's own entity
        if (const Status status = check_data(world, state, component_id, size); status != Status::ok) { return status; }
        // A sparse first holds data of its own, so it's no tag's pair over a sparse target: a stack pays one lookup.
        const bool sparse_pair = is_sparse_pair(world, state, component_id);
        if (!sparse_pair && is_sparse_by_target(world, state, component_id)) { return Status::bad_argument; }
        // A shared component lives on prefabs (decision 42): set on a unit, it would become the
        // unit's own copy, which stops following its prefab.
        if (is_inherited(world, component_id) && !is_prefab(world, entity)) { return Status::not_a_prefab; }

        // A value it already has changes; a new per-unit component on a spawned prefab doesn't.
        const bool owned = ecs_owns_id(&world, entity, component_id);
        if (!owned && !may_add_or_remove(world, state, entity, component_id)) { return Status::already_spawned; }

        // A pair it owns was noted when it got it, and a target's bit stays while the target lives.
        if (sparse_pair && !owned) { note_sparse_target(world, state, component_id); }
        ecs_set_id(&world, entity, component_id, static_cast<std::size_t>(size), value);
        return Status::ok;
    });
}

auto loum_ecs_get(loum_world handle, std::uint64_t entity, std::uint64_t component_id, std::int32_t size, void* out)
    -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (const Status status = check_data(world, state, component_id, size); status != Status::ok) { return status; }

        const void* value = ecs_get_id(&world, entity, component_id);   // owned, or inherited from the prefab
        if (value == nullptr) { return Status::not_found; }
        std::memcpy(out, value, static_cast<std::size_t>(size));   // the pointer never leaves this function
        return Status::ok;
    });
}

auto loum_ecs_has(loum_world handle, std::uint64_t entity, std::uint64_t component_id, bool* out) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
        *out = ecs_has_id(&world, entity, component_id);
        return Status::ok;
    });
}

auto loum_ecs_entity_type(loum_world handle, std::uint64_t entity, std::uint64_t* firsts, std::uint64_t* seconds,
                          std::int32_t* sizes, std::int32_t capacity, std::int32_t* count) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (count == nullptr || capacity < 0 ||
            (capacity > 0 && (firsts == nullptr || seconds == nullptr || sizes == nullptr))) {
            return Status::bad_argument;
        }
        if (state.loops.any()) { return Status::iterating; }   // what's queued wouldn't show
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        const auto room = static_cast<std::size_t>(capacity);
        const TypeRows rows{
            .firsts = std::span{firsts, room}, .seconds = std::span{seconds, room}, .sizes = std::span{sizes, room}};
        *count = write_type_rows(world, ecs_get_type(&world, entity), rows);
        return Status::ok;
    });
}

auto loum_ecs_sparse_holders(loum_world handle, std::uint64_t held, std::uint64_t* holders, void* values,
                             std::int64_t values_length, std::int32_t size, std::int32_t capacity, std::int32_t* count)
    -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (count == nullptr || capacity < 0 || size < 1 || values_length < 0 || (capacity > 0 && holders == nullptr) ||
            (values_length > 0 && values == nullptr) || std::int64_t{capacity} * size > values_length) {
            return Status::bad_argument;
        }
        if (state.loops.any()) { return Status::iterating; }
        // Status::dead_entity can't come of this: only a running loop leaves a delete pending.
        if (const Status status = check_data(world, state, held, size); status != Status::ok) { return status; }
        if (!ecs_has_id(&world, first_of(world, held), EcsDontFragment)) { return Status::bad_argument; }

        ecs_query_desc_t desc{};
        ecs_term_t& term = std::span{desc.terms}.front();
        term.id = held;
        term.inout = EcsIn;
        term.src.id = EcsThis | EcsSelf;                            // the holder itself, never what it inherits
        desc.flags = EcsQueryMatchPrefab | EcsQueryMatchDisabled;   // every holder there is
        const OwnedQuery query{ecs_query_init(&world, &desc)};
        // Unreachable, as far as Flecs goes: one data id, checked above, always makes a query. Kept, since
        // the next line would otherwise trust that.
        if (query == nullptr) { return Status::failed; }
        const auto room = static_cast<std::size_t>(capacity);
        const SparseRows rows{
            .holders = std::span{holders, room},
            .values = std::span{static_cast<unsigned char*>(values), static_cast<std::size_t>(values_length)},
            .width = static_cast<std::size_t>(size)};
        *count = write_sparse_rows(world, *query, rows);
        return Status::ok;
    });
}

auto loum_ecs_sparse_target_note(loum_world handle, std::uint64_t component, std::uint64_t target) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, WorldState& state) -> Status {
        if (!is_ours(world, component)) { return Status::unknown_component; }
        if (!state.targets.contains(component)) { return Status::bad_argument; }
        if (!is_id_part(world, target) || state.deletes.contains(target)) { return Status::dead_entity; }
        state.targets.note(component, target);
        return Status::ok;
    });
}

auto loum_ecs_sparse_targets(loum_world handle, std::uint64_t component, std::uint64_t* targets, std::int32_t capacity,
                             std::int32_t* count) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, WorldState& state) -> Status {
        if (count == nullptr || capacity < 0 || (capacity > 0 && targets == nullptr)) { return Status::bad_argument; }
        if (state.loops.any()) { return Status::iterating; }
        if (!is_ours(world, component)) { return Status::unknown_component; }
        return state.targets.with(component, [&](std::span<std::uint64_t> words) -> Status {
            const std::size_t found = write_sparse_targets(world, words, {targets, static_cast<std::size_t>(capacity)});
            if (std::cmp_greater(found, std::numeric_limits<std::int32_t>::max())) {
                return Status::out_of_memory;   // I2: more than C# can hold in one buffer
            }
            *count = static_cast<std::int32_t>(found);
            return Status::ok;
        });
    });
}

auto loum_ecs_remove(loum_world handle, std::uint64_t entity, std::uint64_t component_id) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (!is_holder(world, entity)) { return Status::bad_argument; }   // a query's own entity
        if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
        if (ecs_owns_id(&world, entity, component_id) && !may_add_or_remove(world, state, entity, component_id)) {
            return Status::already_spawned;   // removing what it lacks changes nothing
        }
        ecs_remove_id(&world, entity, component_id);
        return Status::ok;
    });
}

auto loum_ecs_add(loum_world handle, std::uint64_t entity, std::uint64_t component_id) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (!is_ours(world, entity)) { return Status::dead_entity; }
        if (!is_holder(world, entity)) { return Status::bad_argument; }   // a query's own entity
        if (const Status status = check_id(world, state, component_id); status != Status::ok) { return status; }
        if (!ecs_id_is_valid(&world, component_id)) { return Status::unknown_component; }
        if (ecs_get_type_info(&world, component_id) != nullptr) {
            return Status::bad_argument;   // it holds data: added without a value, it would be zeros
        }
        // A tag, or a pair whose first is one: not any entity that happens to hold no data.
        if (!is_component_or_tag(world, first_of(world, component_id))) { return Status::bad_argument; }
        if (!ecs_owns_id(&world, entity, component_id) && !may_add_or_remove(world, state, entity, component_id)) {
            return Status::already_spawned;   // re-adding what it has changes nothing
        }
        if (is_inherited(world, component_id) && !is_prefab(world, entity)) { return Status::not_a_prefab; }
        if (const Status status = check_link(world, state, entity, component_id); status != Status::ok) {
            return status;
        }
        ecs_add_id(&world, entity, component_id);
        return Status::ok;
    });
}

auto loum_ecs_query_new(loum_world handle, const loum_term* terms, std::int32_t count, std::uint64_t group_by,
                        std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (terms == nullptr || out == nullptr || !in_range(count, 1, LOUM_MAX_TERMS)) { return Status::bad_argument; }
        if (group_by != 0 && !is_relationship(world, group_by)) { return Status::bad_argument; }
        if (state.loops.any()) { return Status::iterating; }

        ecs_query_desc_t desc{};
        const std::span<const loum_term> input{terms, static_cast<std::size_t>(count)};
        // Flecs can't group the tables of a query with variables: its init would fail, unexplained.
        if (group_by != 0 &&
            std::ranges::any_of(input, [](const loum_term& term) -> bool { return term.second_var != LOUM_NO_VAR; })) {
            return Status::bad_argument;
        }
        if (const Status status = read_terms(world, input, desc); status != Status::ok) { return status; }
        // Systems run the same queries every tick; a grouped one always keeps its cache, which
        // holds its groups (Flecs fails to give a chunk's group otherwise).
        desc.cache_kind = group_by != 0 ? EcsQueryCacheAll : EcsQueryCacheAuto;
        desc.group_by = group_by;
        desc.entity = ecs_new(&world);

        // Its uses first, so no query ever exists uncounted; a bad_alloc there leaves no entity.
        try {
            state.uses.add(desc.entity, input, group_by);
        } catch (...) {
            ecs_delete(&world, desc.entity);
            throw;
        }
        if (ecs_query_init(&world, &desc) == nullptr) {   // a term Flecs can't evaluate
            state.uses.release(desc.entity);
            ecs_delete(&world, desc.entity);
            return Status::failed;
        }
        *out = desc.entity;
        return Status::ok;
    });
}

auto loum_ecs_query_new_transient(loum_world handle, const loum_term* terms, std::int32_t count, std::uint64_t* out)
    -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (terms == nullptr || out == nullptr || !in_range(count, 1, LOUM_MAX_TERMS)) { return Status::bad_argument; }
        if (state.loops.any()) { return Status::iterating; }

        ecs_query_desc_t desc{};
        const std::span<const loum_term> input{terms, static_cast<std::size_t>(count)};
        if (const Status status = read_terms(world, input, desc); status != Status::ok) { return status; }
        desc.cache_kind = EcsQueryCacheNone;   // and no entity: nothing for the world to keep up, no id taken
        OwnedQuery query{ecs_query_init(&world, &desc)};
        // Unreachable, as far as Flecs goes: read_terms checked each term, and with no cache there's none to make.
        if (query == nullptr) { return Status::failed; }

        const std::uint64_t made = state.transients.add(std::move(query));
        try {
            state.uses.add(made, input, 0);
        } catch (...) {
            (void)state.transients.remove(made);   // E3: it was just added, so it's found
            throw;
        }
        *out = made;
        return Status::ok;
    });
}

auto loum_ecs_query_free(loum_world handle, std::uint64_t query) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!is_query(world, state, query)) { return Status::not_a_query; }
        free_query(world, state, query);
        return Status::ok;
    });
}

auto loum_ecs_query_count(loum_world handle, std::uint64_t query, std::int32_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr) { return Status::bad_argument; }
        return with_query(world, state, query, [&](const ecs_query_t& found) -> Status {
            // A query reading up a relationship rematches its tables when a target gains or loses
            // the component; iter_begin does it first (ecs_query_iter), counting must too.
            ecs_run_aperiodic(&world, EcsAperiodicComponentMonitors);
            *out = ecs_query_count(&found).entities;
            return Status::ok;
        });
    });
}

auto loum_ecs_query_str(loum_world handle, std::uint64_t query, char* out, std::int32_t capacity, std::int32_t* length)
    -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (length == nullptr || capacity < 0 || (out == nullptr && capacity != 0)) { return Status::bad_argument; }
        return with_query(world, state, query, [&](const ecs_query_t& found) -> Status {
            const auto free_text = [](char* text) noexcept -> void {
                ecs_os_free(text);
            };
            const std::unique_ptr<char, decltype(free_text)> text{ecs_query_str(&found), free_text};
            if (text == nullptr) { return Status::failed; }
            const std::string_view view{text.get()};
            if (view.size() > static_cast<std::size_t>(std::numeric_limits<std::int32_t>::max())) {
                return Status::failed;   // I2: the length must fit its out-parameter
            }
            *length = static_cast<std::int32_t>(view.size());
            std::copy_n(view.begin(), std::min(view.size(), static_cast<std::size_t>(capacity)), out);
            return Status::ok;
        });
    });
}

auto loum_ecs_iter_begin(loum_world handle, std::uint64_t query) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        return with_query(world, state, query, [&](const ecs_query_t& found) -> Status {
            return state.loops.begin(world, query, found, state.uses.group_by(query) != 0, std::nullopt);
        });
    });
}

auto loum_ecs_iter_begin_group(loum_world handle, std::uint64_t query, std::uint64_t group) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        return with_query(world, state, query, [&](const ecs_query_t& found) -> Status {
            if (state.uses.group_by(query) == 0) { return Status::bad_argument; }   // made without group_by
            return state.loops.begin(world, query, found, true, group);
        });
    });
}

auto loum_ecs_iter_next(loum_world handle, std::uint64_t query, loum_chunk* out, bool* more) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, WorldState& state) -> Status {
        if (out == nullptr || more == nullptr) { return Status::bad_argument; }
        if (!is_query(world, state, query)) { return Status::not_a_query; }
        return state.loops.next(query, *out, *more);
    });
}

auto loum_ecs_iter_columns(loum_world handle, std::uint64_t query, const std::uint64_t* ids, std::int32_t count,
                           std::uint64_t relationship, const void** out, std::uint8_t* self) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& world, const WorldState& state) -> Status {
        if (!in_range(count, 0, LOUM_MAX_COLUMNS) ||
            (count > 0 && (ids == nullptr || out == nullptr || self == nullptr))) {
            return Status::bad_argument;
        }
        if (relationship != 0 && !is_relationship(world, relationship)) { return Status::bad_argument; }
        if (!is_query(world, state, query)) { return Status::not_a_query; }
        const auto size = static_cast<std::size_t>(count);
        for (const std::uint64_t component_id : std::span{ids, size}) {
            if (const Status status = check_column_id(world, state, component_id); status != Status::ok) {
                return status;
            }
        }
        return state.loops.columns(world, query, std::span{ids, size}, relationship, std::span{out, size},
                                   std::span{self, size});
    });
}

auto loum_ecs_iter_end(loum_world handle, std::uint64_t query) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!is_query(world, state, query)) { return Status::not_a_query; }
        return end_loop(world, state, query);
    });
}

auto loum_ecs_explorer_open(loum_world handle, std::int32_t frame_us) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 363
        if (!in_range(frame_us, 0, LOUM_EXPLORER_MAX_FRAME_US)) { return Status::bad_argument; }
        if (state.explorer) { return Status::already_exists; }
        if (state.loops.any()) { return Status::iterating; }   // Flecs writes its build info onto the world
        return loum::ecs::Explorer::open(world, frame_us, state.explorer);
    });
}

auto loum_ecs_explorer_request(loum_world handle, const char* request, std::int32_t request_length, std::int32_t* code,
                               std::int32_t* length) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& /*world*/, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 363
        if (code == nullptr || length == nullptr || !is_valid_name(request, request_length) ||
            !loum::ecs::Explorer::is_valid(
                {request == nullptr ? "" : request, static_cast<std::size_t>(request_length)})) {
            return Status::bad_argument;
        }
        if (!state.explorer) { return Status::not_found; }
        if (state.loops.any()) { return Status::iterating; }   // a reply reads the world
        std::size_t size = 0;
        state.explorer->request({request, static_cast<std::size_t>(request_length)}, *code, size);
        if (std::cmp_greater(size, std::numeric_limits<std::int32_t>::max())) {
            state.explorer->take({});   // more than C# can hold in one buffer: forgotten
            return Status::out_of_memory;
        }
        *length = static_cast<std::int32_t>(size);
        return Status::ok;
    });
}

auto loum_ecs_explorer_reply(loum_world handle, char* out, std::int32_t capacity) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& /*world*/, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 363
        if (capacity < 0 || (out == nullptr && capacity > 0)) { return Status::bad_argument; }
        if (!state.explorer || !state.explorer->waiting()) { return Status::not_found; }
        if (std::cmp_greater(*state.explorer->waiting(), capacity)) { return Status::bad_argument; }
        state.explorer->take({out, static_cast<std::size_t>(capacity)});
        return Status::ok;
    });
}

auto loum_ecs_explorer_frame_begin(loum_world handle) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 365
        if (!state.explorer) { return Status::not_found; }
        if (state.loops.any()) { return Status::iterating; }
        return state.explorer->begin_frame(world);
    });
}

auto loum_ecs_explorer_frame_end(loum_world handle) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 365
        if (!state.explorer) { return Status::not_found; }
        if (state.loops.any()) { return Status::iterating; }   // Flecs' systems read the world
        return state.explorer->end_frame(world);
    });
}

auto loum_ecs_explorer_close(loum_world handle) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, WorldState& state) -> Status {
        if (!loum::ecs::explorer_built) { return Status::unavailable; }   // decision 363
        if (!state.explorer) { return Status::not_found; }
        if (state.loops.any()) { return Status::iterating; }
        if (state.explorer->framing()) {
            if (const Status status = state.explorer->end_frame(world); status != Status::ok) { return status; }
        }
        state.explorer.reset();
        return Status::ok;
    });
}

auto loum_ecs_meta_primitive(loum_world handle, std::int32_t kind, std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](const ecs_world_t& /*world*/, const WorldState& /*state*/) -> Status {
        if (out == nullptr || primitive_of(kind) == 0) { return Status::bad_argument; }
        *out = primitive_of(kind);
        return Status::ok;
    });
}

auto loum_ecs_meta_bits(loum_world handle, const char* name, std::int32_t name_length, const char* names,
                        std::int32_t names_length, const std::int32_t* name_lengths, std::int32_t count,
                        std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length) || name_length == 0) { return Status::bad_argument; }
        std::vector<std::string> bits;
        if (const Status status = read_names(names, names_length, name_lengths, count, true, bits);
            status != Status::ok) {
            return status;
        }
        // Flecs makes no flags type of no flag: it would log, and delete the type.
        if (std::ranges::all_of(bits, [](const std::string& bit) -> bool { return bit.empty(); })) {
            return Status::bad_argument;
        }
        if (state.loops.any()) { return Status::iterating; }
        ecs_entity_t type = 0;
        if (const Status status = new_entity(world, to_path(name, name_length), type); status != Status::ok) {
            return status;
        }
        ecs_bitmask_desc_t desc{};
        desc.entity = type;
        const std::span constants{desc.constants};
        std::size_t named = 0;
        for (std::size_t bit = 0; bit < bits.size() && named < constants.size(); ++bit) {   // I1: both bounds
            if (bits[bit].empty()) { continue; }
            constants[named].name = bits[bit].c_str();
            constants[named].value = std::uint64_t{1} << bit;
            ++named;
        }
        if (ecs_bitmask_init(&world, &desc) != type) { return Status::failed; }   // Flecs deleted its entity
        *out = type;
        return Status::ok;
    });
}

auto loum_ecs_meta_struct(loum_world handle, std::uint64_t component, const char* name, std::int32_t name_length,
                          const char* names, std::int32_t names_length, const std::int32_t* name_lengths,
                          const std::uint64_t* types, const std::int32_t* counts, std::int32_t count,
                          std::uint64_t* out) -> loum_status {
    return with_world(handle, [&](ecs_world_t& world, const WorldState& state) -> Status {
        if (out == nullptr || !is_valid_name(name, name_length) || types == nullptr || counts == nullptr ||
            !in_range(count, 1, LOUM_META_MAX_MEMBERS)) {
            return Status::bad_argument;
        }
        std::vector<std::string> members;
        if (const Status status = read_names(names, names_length, name_lengths, count, false, members);
            status != Status::ok) {
            return status;
        }
        const std::span member_types{types, static_cast<std::size_t>(count)};
        const std::span member_counts{counts, static_cast<std::size_t>(count)};
        if (const Status status = check_members(world, component, member_types, member_counts); status != Status::ok) {
            return status;
        }
        if (state.loops.any()) { return Status::iterating; }
        const ecs_struct_desc_t desc = struct_desc(members, member_types, member_counts);
        if (component != 0) {
            if (const Status status = describe_component(world, component, desc); status != Status::ok) {
                return status;
            }
            *out = component;
            return Status::ok;
        }
        ecs_entity_t type = 0;
        if (const Status status = new_entity(world, to_path(name, name_length), type); status != Status::ok) {
            return status;
        }
        ecs_struct_desc_t named = desc;
        named.entity = type;
        if (ecs_struct_init(&world, &named) != type) { return Status::bad_argument; }   // Flecs deleted it
        *out = type;
        return Status::ok;
    });
}

}   // extern "C"
