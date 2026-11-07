// world_registry.hpp: making, finding and freeing the checked world handles.

#include "world_registry.hpp"

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <mutex>

#include "allocations.hpp"
#include "explorer.hpp"
#include "loum_ecs.h"
#include "status.hpp"
#include "world_state.hpp"

namespace loum::ecs {

auto WorldRegistry::create(std::int32_t max_loops, std::int32_t max_pending_deletes, loum_world& out) -> Status {
    std::scoped_lock const lock{mutex_};
    for (std::size_t slot = 0; slot < capacity; ++slot) {
        Slot& entry = slots_[slot];
        if (entry.world.load(std::memory_order_relaxed) != nullptr) { continue; }

        count_flecs_allocations();   // before Flecs starts: it takes its allocator then
        OwnedWorld world{ecs_init()};
        if (!world) { return Status::out_of_memory; }
        Explorer::prepare(*world);                              // before any entity of ours (decision 367)
        attach_state(*world, max_loops, max_pending_deletes);   // on bad_alloc, `world` is freed on the way out
        entry.world.store(world.release(), std::memory_order_release);
        out = encode(slot, entry.generation.load(std::memory_order_relaxed));
        return Status::ok;
    }
    return Status::too_many_worlds;
}

auto WorldRegistry::destroy(loum_world handle) -> Status {
    std::scoped_lock const lock{mutex_};
    if (find(handle) == nullptr) { return Status::bad_world; }
    Slot& entry = slots_[slot_of(handle)];
    entry.generation.fetch_add(1, std::memory_order_release);   // every copy of the handle is now stale
    // Freed under the lock, like ecs_init in create: Flecs' start and end share unsynchronised
    // process-wide state (ecs_os_init and ecs_os_fini count the live worlds with a plain int).
    const OwnedWorld world{entry.world.exchange(nullptr, std::memory_order_acq_rel)};
    return Status::ok;
}

auto WorldRegistry::find(loum_world handle) const noexcept -> ecs_world_t* {
    const std::size_t slot = slot_of(handle);
    const auto generation = static_cast<std::uint32_t>(handle >> generation_shift);
    if (slot >= capacity) { return nullptr; }

    const Slot& entry = slots_[slot];
    if (entry.generation.load(std::memory_order_acquire) != generation) { return nullptr; }
    return entry.world.load(std::memory_order_acquire);
}

auto registry() noexcept -> WorldRegistry& {
    static WorldRegistry instance;
    return instance;
}

}   // namespace loum::ecs
