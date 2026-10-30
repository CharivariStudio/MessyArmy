// The worlds C# holds, as checked handles: a handle is a slot and a generation, and freeing a world
// bumps its slot's generation, so an old handle never matches again. A stale, freed or made-up
// handle is reported (Status::bad_world) instead of touching freed memory.

#ifndef LOUM_ECS_WORLD_REGISTRY_HPP
#define LOUM_ECS_WORLD_REGISTRY_HPP

#include <array>
#include <atomic>
#include <cstdint>
#include <memory>
#include <mutex>

#include "flecs.h"

#include "iterations.hpp"
#include "loum_ecs.h"

namespace loum::ecs {

class WorldRegistry {
public:
    static constexpr std::size_t capacity = 1024;

    // Creates a world with room for `max_loops` running query loops and hands out its handle;
    // Status::too_many_worlds when every slot is in use. Throws std::bad_alloc: only called inside
    // `boundary`.
    [[nodiscard]] auto create(std::int32_t max_loops, loum_world& out) -> Status;

    // Frees the world. Its handle, and every copy of it, stops matching.
    [[nodiscard]] auto destroy(loum_world handle) noexcept -> Status;

    // The world behind a handle, or nullptr if the handle isn't a live world.
    [[nodiscard]] auto find(loum_world handle) const noexcept -> ecs_world_t*;

private:
    struct Slot {
        std::atomic<std::uint32_t> generation{1};   // starts at 1, so no handle is ever 0
        std::atomic<ecs_world_t*> world{nullptr};   // owned: freed by destroy()
    };

    struct Fini {
        void operator()(ecs_world_t* world) const noexcept {
            if (has_iterations(*world)) { iterations(*world).end_all(*world); }   // loops end before their world
            ecs_fini(world);
        }
    };
    using OwnedWorld = std::unique_ptr<ecs_world_t, Fini>;

    // A handle: the generation in the high 32 bits, the slot in the low ones.
    static constexpr int generation_shift = 32;
    static constexpr std::uint64_t slot_mask = 0xFFFF'FFFFU;

    [[nodiscard]] static constexpr auto encode(std::size_t slot, std::uint32_t generation) noexcept -> loum_world {
        return (static_cast<std::uint64_t>(generation) << generation_shift) | static_cast<std::uint64_t>(slot);
    }

    [[nodiscard]] static constexpr auto slot_of(loum_world handle) noexcept -> std::size_t {
        return static_cast<std::size_t>(handle & slot_mask);
    }

    std::array<Slot, capacity> slots_{};
    std::mutex mutex_;   // guards create and destroy; find only reads atomics
};

// The one registry of the library.
[[nodiscard]] auto registry() noexcept -> WorldRegistry&;

}   // namespace loum::ecs

#endif   // LOUM_ECS_WORLD_REGISTRY_HPP
