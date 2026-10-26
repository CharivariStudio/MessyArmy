// C++ kernels: pure functions over arrays handed in by the C# sim. No state, no callbacks.
#include "messy_ecs.h"

namespace {
constexpr int sign(int v) { return (v > 0) - (v < 0); }
}

extern "C" MESSY_API void messy_kernel_walk(int32_t count, int32_t* pos, const int32_t* goal) {
    for (int32_t i = 0; i < count; i++) {
        pos[2 * i] += sign(goal[2 * i] - pos[2 * i]);
        pos[2 * i + 1] += sign(goal[2 * i + 1] - pos[2 * i + 1]);
    }
}

namespace {
struct StatV {   // same layout as the C# struct: 3 x int64, 1 byte, padded to 32
    int64_t raw, min, max;
    uint8_t gauge;
};
static_assert(sizeof(StatV) == 32);
}

extern "C" MESSY_API void messy_kernel_decay(int32_t count, void* stats) {
    auto* v = static_cast<StatV*>(stats);
    for (int32_t i = 0; i < count; i++) {
        const int64_t next = v[i].raw - 1;
        v[i].raw = next < v[i].min ? v[i].min : next > v[i].max ? v[i].max : next;
    }
}

extern "C" MESSY_API void messy_kernel_decay_lean(int32_t count, int64_t* raw, int64_t min, int64_t max) {
    for (int32_t i = 0; i < count; i++) {
        const int64_t next = raw[i] - 1;
        raw[i] = next < min ? min : next > max ? max : next;
    }
}
