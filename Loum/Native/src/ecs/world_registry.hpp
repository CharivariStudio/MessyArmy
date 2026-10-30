// The worlds C# holds, as checked handles: a handle is a slot and a generation, and freeing a world
// bumps its slot's generation, so an old handle never matches again. A stale, freed or made-up
// handle is reported (Status::bad_world) instead of touching freed memory.

#pragma once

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
    // Status::too_many_worlds when every slot is in use.
    [[nodiscard]] Status create(std::int32_t max_loops, loum_world& out) noexcept;

    // Frees the world. Its handle, and every copy of it, stops matching.
    [[nodiscard]] Status destroy(loum_world handle) noexcept;

    // The world behind a handle, or nullptr if the handle isn't a live world.
    [[nodiscard]] ecs_world_t* find(loum_world handle) const noexcept;

private:
    struct Slot {
        std::atomic<std::uint32_t> generation{1};   // starts at 1, so no handle is ever 0
        std::atomic<ecs_world_t*> world{nullptr};   // owned: freed by destroy()
    };

    struct Fini {
        void operator()(ecs_world_t* world) const noexcept {
            iterations(*world).end_all(*world);   // loops left running end before their world
            ecs_fini(world);
        }
    };
    using OwnedWorld = std::unique_ptr<ecs_world_t, Fini>;

    [[nodiscard]] static constexpr loum_world encode(std::size_t slot, std::uint32_t generation) noexcept {
        return (static_cast<std::uint64_t>(generation) << 32) | static_cast<std::uint64_t>(slot);
    }

    std::array<Slot, capacity> slots_{};
    std::mutex mutex_;   // guards create and destroy; find only reads atomics
};

// The one registry of the library.
[[nodiscard]] WorldRegistry& registry() noexcept;

}  // namespace loum::ecs
