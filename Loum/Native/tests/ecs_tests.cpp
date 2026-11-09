// What C# can't see of the ecs calls: a query with no entity left unfreed when its world goes, under AddressSanitizer
// and UBSan with Loum/Tools/Sanitize. Its memory is Flecs' block allocators', which go with the world either way, so
// those two prove no crash, no assert and no use after free. That it's freed first, a query's context says: it's
// freed with the query, and asks whether the world is going yet.

#include <array>
#include <cstdint>
#include <span>

#include "flecs.h"

#include "check.hpp"
#include "ecs/world_registry.hpp"
#include "ecs/world_state.hpp"
#include "loum_ecs.h"
#include "loum_native.h"
#include "status.hpp"

namespace {

using loum::tests::check;

constexpr std::int32_t value_size = 4;

auto new_world_and_term(loum_world& world, loum_term& term) -> void {
    check(loum_ecs_world_new(0, 0, &world) == LOUM_OK, "A world is made.");
    constexpr std::array name{'V', 'a', 'l', 'u', 'e'};
    std::uint64_t component = 0;
    check(loum_ecs_component_new(world, name.data(), static_cast<std::int32_t>(name.size()), value_size, value_size,
                                 LOUM_INSTANTIATE_OVERRIDE, &component) == LOUM_OK,
          "A component is made.");
    term.first = component;
    term.second_var = LOUM_NO_VAR;
}

auto a_transient_query_left_unfreed_goes_with_its_world() -> void {
    loum_world world = 0;
    loum_term term{};
    new_world_and_term(world, term);
    std::uint64_t query = 0;
    check(loum_ecs_query_new_transient(world, &term, 1, &query) == LOUM_OK, "A query with no entity is made.");
    check(loum_ecs_world_free(world) == LOUM_OK, "Its world goes, and it with it.");
}

auto a_transient_query_in_a_loop_goes_with_its_world() -> void {
    loum_world world = 0;
    loum_term term{};
    new_world_and_term(world, term);
    std::uint64_t query = 0;
    check(loum_ecs_query_new_transient(world, &term, 1, &query) == LOUM_OK, "A query with no entity is made.");
    check(loum_ecs_iter_begin(world, query) == LOUM_OK, "Its loop starts.");
    check(loum_ecs_world_free(world) == LOUM_OK, "Its world goes, ending its loop first.");
}

// What the query below says when it's freed, set by its context's callback, which takes no capture.
struct FreedQuery {
    bool freed = false;
    bool world_going = false;
    const ecs_world_t* world = nullptr;
};

auto a_transient_query_is_freed_before_its_world_starts_to_go() -> void {
    loum_world world = 0;
    loum_term term{};
    new_world_and_term(world, term);
    FreedQuery seen;
    const loum_status made = loum::boundary([&]() -> loum::Status {
        return loum::ecs::registry().with(world, [&](ecs_world_t& flecs, loum::ecs::WorldState& state) -> loum::Status {
            seen.world = &flecs;   // O3: read only by ctx_free, during this world's free, which this function waits for
            ecs_query_desc_t desc{};
            std::span{desc.terms}.front().id = term.first;
            desc.ctx = &seen;
            desc.ctx_free = [](void* context) -> void {
                auto& freed = *static_cast<FreedQuery*>(context);
                freed.freed = true;
                freed.world_going = ecs_is_fini(freed.world);
            };
            (void)state.transients.add(
                loum::ecs::OwnedQuery{ecs_query_init(&flecs, &desc)});   // E3: its handle isn't asked
            return loum::Status::ok;
        });
    });
    check(made == LOUM_OK, "A query with no entity and a context is made.");
    check(loum_ecs_world_free(world) == LOUM_OK, "Its world goes.");
    check(seen.freed, "The query went with it.");
    check(!seen.world_going, "It went before the world started to: nothing it uses was gone yet.");
}

}   // namespace

auto loum::tests::ecs_tests() -> void {
    a_transient_query_left_unfreed_goes_with_its_world();
    a_transient_query_in_a_loop_goes_with_its_world();
    a_transient_query_is_freed_before_its_world_starts_to_go();
}
