#pragma once

#include <functional>
#include <string>
#include <vector>

#include "data.hpp"

namespace trial {

/// Checks 1-4 on one library; `checksum` is the check 4 reference run's.
struct BackendResult {
    std::string library;
    std::vector<Report> reports;
    uint64_t checksum = 0;
};

BackendResult run_flecs(const Defs& defs);
BackendResult run_entt(const Defs& defs);

/// Runs both, logs every report, compares checksums with C#; true if everything passed.
bool run_all(const Defs& defs, const std::function<void(const std::string&)>& log, uint64_t* flecs_sum, uint64_t* entt_sum);

std::string compiler();

} // namespace trial
