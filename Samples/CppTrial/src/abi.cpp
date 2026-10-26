// Check 5: the trial behind a C ABI, as the engine will be. Plain C types only.
#include <cstdint>
#include <cstring>
#include <exception>
#include <string>

#include "trial.hpp"

#if defined(_WIN32)
#define TRIAL_API extern "C" __declspec(dllexport)
#else
#define TRIAL_API extern "C" __attribute__((visibility("default")))
#endif

/// Runs every check on both libraries. Writes the log (truncated to `capacity`) and both checksums.
/// Returns 1 if everything passed, 0 if a check failed, -1 on error (the message is in `log`).
TRIAL_API int32_t trial_run(const char* defs_path, char* log, int32_t capacity, uint64_t* flecs_sum, uint64_t* entt_sum) {
    std::string out;
    int32_t result = -1;
    try {
        const auto defs = trial::load_defs(defs_path);
        result = trial::run_all(defs, [&](const std::string& line) { out += line + "\n"; }, flecs_sum, entt_sum) ? 1 : 0;
    } catch (const std::exception& e) {
        out = std::string("error: ") + e.what();
    }
    if (capacity > 0) {
        const auto n = std::min(out.size(), static_cast<size_t>(capacity - 1));
        std::memcpy(log, out.data(), n);
        log[n] = '\0';
    }
    return result;
}

TRIAL_API const char* trial_compiler() {
    static const std::string name = trial::compiler();
    return name.c_str();
}
