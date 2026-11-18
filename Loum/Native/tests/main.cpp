// loum_native_tests: what C# can't reach, tested in C++ (CppRules T3, decision 128). Every preset
// builds it from the library's own compiled sources; Loum.Tests runs it beside the library under
// test, so each build CI tests (Release, debug, sanitized, coverage) runs these too. With no
// argument it runs them all but those needing a process of their own, each named by an argument.

#include <cstddef>
#include <exception>
#include <span>
#include <string_view>

#include "check.hpp"

auto main(int argc, char** argv) -> int {
    const std::span arguments{argv, static_cast<std::size_t>(argc)};
    const std::string_view scenario = arguments.size() > 1 ? arguments[1] : "";
    try {
        if (scenario.empty()) {
            loum::tests::allocations_tests();
            loum::tests::save_tests();
            loum::tests::ecs_tests();
            loum::tests::path_tests();
            loum::tests::mosaic_tests();
            loum::tests::mosaic_leaves_tests();
            loum::tests::profile_tests();   // last: in the Profile build it starts and stops Tracy
        } else if (scenario == "mosaic-routes") {
            loum::tests::mosaic_routes_tests();
        } else if (scenario == "short-routes-labs") {
            loum::tests::short_routes_labs_tests();
        } else if (scenario == "short-routes-tile-by-tile") {
            loum::tests::short_routes_tile_by_tile_tests();
        } else if (scenario == "mosaic-woods") {
            loum::tests::mosaic_woods_tests();
        } else if (scenario == "stop-first") {
            loum::tests::profile_stop_first_tests();
        } else if (scenario == "stop-while-starting") {
            loum::tests::profile_stop_while_starting_tests();
        } else {
            loum::tests::say("No such run.\n");
            return 1;
        }
    } catch (const std::exception& error) {   // a form that throws by surprise: reported, not a bare abort
        loum::tests::say("An exception escaped the tests: ");
        loum::tests::say(error.what());
        loum::tests::say("\n");
        return 1;
    }
    if (loum::tests::failures() == 0) {
        loum::tests::say("All native tests passed.\n");
        return 0;
    }
    loum::tests::say("Some native checks failed (above).\n");
    return 1;
}
