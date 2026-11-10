// The chains Flecs walks, and the checks that keep them finite (decision 255). A chain is made of
// links, each from an entity to a target: a relationship's pairs (loum_ecs_relationship_new) and
// prefabs' bases (IsA), which Flecs follows along with every relationship. Flecs assumes no chain
// loops back and none is longer than FLECS_DAG_DEPTH_MAX: on a loop it recurses until the stack
// ends (release builds) or aborts (debug builds), and on too long a chain it aborts. So every link
// C# makes is checked here first; a spawn's links need none, since nothing is below a new
// instance yet.
//
// A chain here is one relationship's, with prefabs' bases: what Flecs walks to read a value up or
// forward an event. A chain alternating between relationships (A to B along one, B to C along
// another) is neither bounded nor refused when it loops: Flecs walks those only to mark caches
// stale, stopping where it has been, so only thousands of such links could exhaust its stack.

#ifndef LOUM_ECS_LINKS_HPP
#define LOUM_ECS_LINKS_HPP

#include <cstdint>

#include "flecs.h"

#include "loum_ecs.h"

namespace loum::ecs {

// A link C# adds keeps every chain through it within LOUM_MAX_CHAIN, prefabs' bases among its
// links; deriving prefabs adds at most LOUM_MAX_CHAIN links below (may_derive) and spawning one
// more, so no chain gets past what Flecs walks.
static_assert((2 * LOUM_MAX_CHAIN) + 1 < FLECS_DAG_DEPTH_MAX, "every chain must stay within Flecs' walks");

// Whether `entity` may gain the pair (relationship, target): it would close no loop, and no chain
// through it would be longer than LOUM_MAX_CHAIN. Walks the entities below `entity` too when it has
// any (linking a template its units already point to). Allocates, which loading can afford; a
// per-tick user gets an AllocationTests case first (A1). Throws std::bad_alloc: only called inside
// `boundary`.
[[nodiscard]] auto may_link(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t entity,
                            std::uint64_t target) -> bool;

// Whether an instance being spawned may hold the pair (relationship, target): no chain through it would be longer
// than LOUM_MAX_CHAIN. Nothing links to an instance not made yet, so it closes no loop and has nothing below it.
// Allocates, as may_link does. Throws std::bad_alloc: only called inside `boundary`.
[[nodiscard]] auto may_link_new(const ecs_world_t& world, std::uint64_t relationship, std::uint64_t target) -> bool;

// Whether a prefab may be derived from `base`: the new prefab's chain of bases stays within
// LOUM_MAX_CHAIN.
[[nodiscard]] auto may_derive(const ecs_world_t& world, std::uint64_t base) noexcept -> bool;

}   // namespace loum::ecs

#endif   // LOUM_ECS_LINKS_HPP
