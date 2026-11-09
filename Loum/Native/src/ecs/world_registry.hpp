// The worlds C# holds, as checked handles: a handle is a slot and a generation, and freeing a world
// bumps its slot's generation, so an old handle never matches again. A stale, freed or made-up
// handle is reported (Status::bad_world) instead of touching freed memory. A world is only ever
// reached through `with`, which lends it and its WorldState for the length of a call (decision 36).

#ifndef LOUM_ECS_WORLD_REGISTRY_HPP
#define LOUM_ECS_WORLD_REGISTRY_HPP

#include <array>
#include <atomic>
#include <memory>
#include <mutex>
#include <utility>

#include "flecs.h"

#include "explorer.hpp"
#include "loum_ecs.h"
#include "status.hpp"
#include "world_state.hpp"

namespace loum::ecs {

class WorldRegistry {
public:
    static constexpr std::size_t capacity = 1024;

    // Creates a world with room for `max_loops` running query loops and `max_pending_deletes`
    // deletes while they run, and hands out its handle; Status::too_many_worlds when every slot is
    // in use. Throws std::bad_alloc: only called inside `boundary`.
    [[nodiscard]] auto create(std::int32_t max_loops, std::int32_t max_pending_deletes, loum_world& out) -> Status;

    // Frees the world. Its handle, and every copy of it, stops matching. Not noexcept: taking the
    // lock may throw std::system_error, so it's only called inside `boundary` (E2).
    [[nodiscard]] auto destroy(loum_world handle) -> Status;

    // Returns `use(ecs_world_t&, WorldState&)` for the world behind `handle`, or Status::bad_world
    // if the handle isn't a live world. Both are lent for the call only (O2, O3). A world is used
    // from one thread at a time ("Clock and threads" in Docs/Architecture.md): the atomics make a
    // stale handle detectable, they don't make a destroy on another thread safe.
    template <class Fn>
    [[nodiscard]] auto with(loum_world handle, Fn&& use) -> Status {
        // NOLINTNEXTLINE(misc-const-correctness): lent mutable to `use`, which tidy can't see through
        ecs_world_t* world = find(handle);
        if (world == nullptr) { return Status::bad_world; }
        return std::forward<Fn>(use)(*world, state_of(*world));
    }

private:
    // The world behind a handle, or nullptr if the handle isn't a live world.
    [[nodiscard]] auto find(loum_world handle) const noexcept -> ecs_world_t*;

    struct Slot {
        std::atomic<std::uint32_t> generation{1};   // starts at 1, so no handle is ever 0
        std::atomic<ecs_world_t*> world{nullptr};   // owned: freed by destroy()
    };

    struct Fini {
        void operator()(ecs_world_t* world) const noexcept {
            if (has_state(*world)) {
                WorldState& state = state_of(*world);
                const bool framing = state.explorer && state.explorer->framing();
                state.explorer.reset();                             // its server reads the world: it stops first
                state.loops.end_all(*world);                        // loops end before their world
                state.transients.clear();                           // and what they ran, which no entity frees
                if (framing) { Explorer::abandon_frame(*world); }   // O5: a failed tick's frame ends too
            }
            ecs_fini(world);
        }
    };
    using OwnedWorld = std::unique_ptr<ecs_world_t, Fini>;

    // A handle: the generation in the high 32 bits, the slot in the low ones.
    static constexpr uint32_t generation_shift = 32;
    static constexpr std::uint64_t slot_mask = 0xFFFF'FFFFU;

    [[nodiscard]] static constexpr auto encode(std::size_t slot, std::uint32_t generation) noexcept -> loum_world {
        return (static_cast<std::uint64_t>(generation) << generation_shift) | static_cast<std::uint64_t>(slot);
    }

    [[nodiscard]] static constexpr auto slot_of(loum_world handle) noexcept -> std::size_t {
        return static_cast<std::size_t>(handle & slot_mask);
    }

    std::array<Slot, capacity> slots_{};
    std::mutex mutex_;   // guards create and destroy, Flecs' ecs_init and ecs_fini with them; find only reads atomics
};

// The one registry of the library.
[[nodiscard]] auto registry() noexcept -> WorldRegistry&;

}   // namespace loum::ecs

#endif   // LOUM_ECS_WORLD_REGISTRY_HPP
