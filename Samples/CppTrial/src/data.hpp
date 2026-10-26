// Shared by both backends: the exported data, the report, and the rules that must match the C# sim
// bit for bit (stacking, RNG, checksum).
#pragma once

#include <algorithm>
#include <cstdint>
#include <string>
#include <vector>

namespace trial {

struct StatTemplate {
    int stat;
    int64_t raw, min, max;
    bool gauge;
};

struct ModDef {
    std::string path;
    int64_t flat, percent;
};

struct Rate {
    int stat;
    int64_t amount;
    int every;
};

struct HostDef {
    std::string key;
    int parent = -1; // family index for a faction
    std::vector<ModDef> mods;
};

struct UnitDef {
    std::string key;
    int faction;
    std::vector<ModDef> mods;
    std::vector<StatTemplate> stats;
    std::vector<Rate> decay;
};

struct OracleValue {
    int instance;
    std::string path;
    int64_t value;
};

/// Everything Export/Program.cs writes. Stat indexes 0..stat_count-1 are the instance stats,
/// sorted by path as in the C# trial; modifier-only paths get indexes after them.
struct Defs {
    std::vector<std::string> paths;
    std::vector<bool> is_need;
    int stat_count = 0;
    std::vector<HostDef> families, factions;
    std::vector<UnitDef> units;
    int check2_faction = 0, check2_family = 0;
    std::string check2_stat, check2_other;
    std::vector<std::vector<OracleValue>> oracle;
    uint64_t csharp_checksum = 0;

    /// The index of a path; modifier-only paths are appended on load.
    int stat(const std::string& path) const;
    const Rate* decay(int unit, int stat) const;
};

Defs load_defs(const std::string& file);

struct Report {
    std::string name;
    bool passed = true;
    std::vector<std::string> notes;

    void note(std::string text) { notes.push_back(std::move(text)); }
    void expect(bool ok, const std::string& what) {
        if (ok) return;
        passed = false;
        notes.push_back("FAILED: " + what);
    }
};

/// The GD.yaml header's rule, as Stacking.Apply in C#: truncating division, percent >= -100.
inline int64_t stacking_apply(int64_t value, int64_t flat, int64_t percent) {
    if (percent < -100) percent = -100;
    return (value + flat) * (100 + percent) / 100;
}

/// xoshiro128**, identical to the C# trial's Rng (and SimRandom), state visible for saves.
struct Rng {
    uint32_t s0 = 0, s1 = 0, s2 = 0, s3 = 0;

    explicit Rng(uint64_t seed = 0) {
        uint64_t x = seed;
        s0 = static_cast<uint32_t>(next64(x));
        s1 = static_cast<uint32_t>(next64(x));
        s2 = static_cast<uint32_t>(next64(x));
        s3 = static_cast<uint32_t>(next64(x));
        if ((s0 | s1 | s2 | s3) == 0) s0 = 1;
    }

    int next(int max_exclusive) {
        const uint32_t result = rotl(s1 * 5u, 7) * 9u;
        const uint32_t t = s1 << 9;
        s2 ^= s0;
        s3 ^= s1;
        s1 ^= s2;
        s0 ^= s3;
        s2 ^= t;
        s3 = rotl(s3, 11);
        return static_cast<int>(result % static_cast<uint32_t>(max_exclusive));
    }

private:
    static uint32_t rotl(uint32_t x, int k) { return (x << k) | (x >> (32 - k)); }
    static uint64_t next64(uint64_t& x) {
        uint64_t z = x += 0x9E3779B97F4A7C15ull;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ull;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBull;
        return z ^ (z >> 31);
    }
};

/// FNV-1a over 8 little-endian bytes per value, as the C# trial's Checksum().
struct Fnv {
    uint64_t h = 14695981039346656037ull;
    void mix(int64_t value) {
        const auto v = static_cast<uint64_t>(value);
        for (int i = 0; i < 8; i++) {
            h ^= static_cast<uint8_t>(v >> (i * 8));
            h *= 1099511628211ull;
        }
    }
};

std::string hex(uint64_t value);

} // namespace trial
