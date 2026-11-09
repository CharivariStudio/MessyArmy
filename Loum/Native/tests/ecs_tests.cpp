// What C# can't see of the ecs calls: a query with no entity left unfreed when its world goes, under AddressSanitizer
// and UBSan with Loum/Tools/Sanitize. Its memory is Flecs' block allocators', which go with the world either way, so
// what this proves is no crash, no assert and no use after free, not that the query was freed first.

#include <array>
#include <cstdint>

#include "check.hpp"
#include "loum_ecs.h"
#include "loum_native.h"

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

}   // namespace

auto loum::tests::ecs_tests() -> void {
    a_transient_query_left_unfreed_goes_with_its_world();
    a_transient_query_in_a_loop_goes_with_its_world();
}
