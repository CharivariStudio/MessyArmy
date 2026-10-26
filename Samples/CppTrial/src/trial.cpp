#include "trial.hpp"

#include <exception>

namespace trial {

std::string compiler() {
#if defined(__clang__)
    return "Clang " + std::to_string(__clang_major__) + "." + std::to_string(__clang_minor__) + "." + std::to_string(__clang_patchlevel__);
#elif defined(__GNUC__)
    return "GCC " + std::to_string(__GNUC__) + "." + std::to_string(__GNUC_MINOR__) + "." + std::to_string(__GNUC_PATCHLEVEL__);
#elif defined(_MSC_VER)
    return "MSVC " + std::to_string(_MSC_FULL_VER);
#else
    return "unknown compiler";
#endif
}

bool run_all(const Defs& defs, const std::function<void(const std::string&)>& log, uint64_t* flecs_sum, uint64_t* entt_sum) {
    bool all = true;
    for (auto run : {run_flecs, run_entt}) {
        BackendResult result;
        try {
            result = run(defs);
        } catch (const std::exception& e) {
            result.reports.push_back(Report{"crashed", false, {e.what()}});
        }
        log("== " + result.library);
        for (const auto& r : result.reports) {
            all &= r.passed;
            log(std::string(r.passed ? "PASS  " : "FAIL  ") + r.name);
            for (const auto& n : r.notes) log("      " + n);
        }
        if (run == run_flecs && flecs_sum) *flecs_sum = result.checksum;
        if (run == run_entt && entt_sum) *entt_sum = result.checksum;
    }
    log("compiler " + compiler());
    return all;
}

} // namespace trial
