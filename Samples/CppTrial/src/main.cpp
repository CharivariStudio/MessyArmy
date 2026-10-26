#include <cstdio>
#include <exception>

#include "trial.hpp"

int main(int argc, char** argv) {
    if (argc != 2) {
        std::fprintf(stderr, "usage: cpptrial <trial_defs.txt from CppTrial.Export>\n");
        return 2;
    }
    try {
        const auto defs = trial::load_defs(argv[1]);
        uint64_t flecs_sum = 0, entt_sum = 0;
        const bool ok = trial::run_all(defs, [](const std::string& line) { std::puts(line.c_str()); }, &flecs_sum, &entt_sum);
        std::printf("checksums: Flecs %s, EnTT %s, C# %s\n", trial::hex(flecs_sum).c_str(), trial::hex(entt_sum).c_str(),
                    trial::hex(defs.csharp_checksum).c_str());
        return ok ? 0 : 1;
    } catch (const std::exception& e) {
        std::fprintf(stderr, "error: %s\n", e.what());
        return 1;
    }
}
