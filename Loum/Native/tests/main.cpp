// loum_native_tests: what C# can't reach, tested in C++ (CppRules T3, decision 128). Every preset
// builds it from the library's own compiled sources; Loum.Tests runs it beside the library under
// test, so each build CI tests (Release, debug, sanitized, coverage) runs these too.

#include <exception>

#include "check.hpp"

auto main() -> int {
    try {
        loum::tests::allocations_tests();
        loum::tests::save_tests();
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
