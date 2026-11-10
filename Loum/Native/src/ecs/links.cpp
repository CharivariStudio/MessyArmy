// links.hpp: walking a relationship's chains up and down, a level at a time, never further than a
// chain may reach.

#include "links.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <set>
#include <span>
#include <utility>

#include "flecs.h"

#include "loum_ecs.h"

namespace loum::ecs {
namespace {

// The entities a walk reaches in as many links: ordered, so a walk visits them in one order every
// run (D2), and each once a level however many paths reach it, so shared parts of chains aren't
// walked again and again.
using Level = std::set<std::uint64_t>;

// The two kinds of link a chain of `relationship` is made of: its own pairs, and prefabs' bases.
[[nodiscard]] auto kinds(std::uint64_t relationship) noexcept -> std::array<std::uint64_t, 2> {
    return {relationship, EcsIsA};
}

// Adds the entities one link above `entity` to `out`: the targets of its own pairs of either kind.
// Read from its table, not with ecs_get_target, which goes on into the entity's bases' pairs.
void add_above(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t entity, Level& out) {
    const ecs_table_t* table = ecs_get_table(&world, entity);
    if (table == nullptr) { return; }
    for (const std::uint64_t kind : kinds(relationship)) {
        const ecs_id_t pairs = ecs_pair(kind, EcsWildcard);
        ecs_id_t found = 0;
        for (std::int32_t column = ecs_search(&world, table, pairs, &found); column != -1;
             column = ecs_search_offset(&world, table, column + 1, pairs, &found)) {
            out.insert(ecs_pair_second(&world, found));
        }
    }
}

// Whether something links to `entity`: Flecs marks every target of a relationship, IsA's among them,
// so an entity without the mark has nothing below it, whatever links to its neighbours.
[[nodiscard]] auto is_target(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    const ecs_record_t* record = ecs_record_find(&world, entity);
    return record != nullptr && (record->row & EcsEntityIsTraversable) != 0;
}

// Adds the entities one link below `entity` that have something below them in turn to `out`, and
// returns whether any entity is one link below it. The others need no walk of their own, so the
// thousands of units under one template are never held.
[[nodiscard]] auto add_below(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t entity, Level& out)
    -> bool {
    bool any = false;
    for (const std::uint64_t kind : kinds(relationship)) {
        ecs_iter_t tables = ecs_each_pair(&world, kind, entity);
        while (ecs_each_next(&tables)) {   // run to the end, which finishes it (O5)
            const std::span<const std::uint64_t> rows{tables.entities, static_cast<std::size_t>(tables.count)};
            for (const std::uint64_t row : rows) {
                any = true;
                if (is_target(world, row)) { out.insert(row); }
            }
        }
    }
    return any;
}

// How many links the longest chain above `from` holds, or -1 if it reaches `stop` (the link being
// checked would close a loop) or holds more than `most`.
[[nodiscard]] auto height(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t from, std::uint64_t stop,
                          std::int32_t most) -> std::int32_t {
    Level level{from};
    for (std::int32_t links = 0;; ++links) {
        if (level.contains(stop)) { return -1; }
        Level above;
        for (const std::uint64_t entity : level) { add_above(world, relationship, entity, above); }
        if (above.empty()) { return links; }
        if (links == most) { return -1; }
        level = std::move(above);
    }
}

// How many links the longest chain below `from` holds, or -1 if more than `most`. The chains are
// finite: every link was checked when it was made.
[[nodiscard]] auto depth(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t from, std::int32_t most)
    -> std::int32_t {
    Level level{from};
    for (std::int32_t links = 0;; ++links) {
        Level below;
        bool any = false;
        for (const std::uint64_t entity : level) { any = add_below(world, relationship, entity, below) || any; }
        if (!any) { return links; }
        if (links == most) { return -1; }
        level = std::move(below);
    }
}

}   // namespace

auto may_link(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t entity, std::uint64_t target)
    -> bool {
    // above + the new link + below <= LOUM_MAX_CHAIN
    const std::int32_t above = height(world, relationship, target, entity, LOUM_MAX_CHAIN - 1);
    return above >= 0 && depth(world, relationship, entity, LOUM_MAX_CHAIN - 1 - above) >= 0;
}

auto may_link_new(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t target) -> bool {
    // above + the new link <= LOUM_MAX_CHAIN; 0 is no entity, so the walk up meets no loop to stop at
    return height(world, relationship, target, 0, LOUM_MAX_CHAIN - 1) >= 0;
}

auto may_derive(const ecs_world_t& world, std::uint64_t base) noexcept -> bool {
    std::int32_t links = 1;   // the new prefab's own, to `base`; a prefab has one base at most
    for (std::uint64_t above = ecs_get_target(&world, base, EcsIsA, 0); above != 0;
         above = ecs_get_target(&world, above, EcsIsA, 0)) {
        if (++links > LOUM_MAX_CHAIN) { return false; }
    }
    return true;
}

}   // namespace loum::ecs
