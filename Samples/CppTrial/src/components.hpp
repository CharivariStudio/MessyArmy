// Components shared by both backends: plain data, trivially copyable.
#pragma once

#include <cstdint>

namespace trial {

/// A stat's current value, one per (entity, stat).
struct StatV {
    int64_t raw, min, max;
    uint8_t gauge;
};

/// Summed flat and percent modifiers a host puts on one stat.
struct Mod {
    int64_t flat, percent;
};

/// Our stable id: creation order, never reused. Library ids are recycled.
struct SimId {
    int32_t value;
};

struct UnitRef {
    uint16_t index;
};

struct Pos {
    int32_t x, y;
    bool operator==(const Pos&) const = default;
};

struct Goal {
    int32_t x, y;
};

struct Food {
    int32_t nutrition;
};

struct Building {};

enum class Kind { Unit, Food, Building };

} // namespace trial
