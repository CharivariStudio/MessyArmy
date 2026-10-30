#include "world_registry.hpp"

namespace loum::ecs {

Status WorldRegistry::create(std::int32_t max_loops, loum_world& out) noexcept {
    std::scoped_lock lock{mutex_};
    for (std::size_t slot = 0; slot < capacity; ++slot) {
        Slot& s = slots_[slot];
        if (s.world.load(std::memory_order_relaxed) != nullptr) continue;

        OwnedWorld world{ecs_init()};
        if (!world) return Status::out_of_memory;
        if (!attach_iterations(*world, max_loops)) {
            ecs_fini(world.release());   // no Iterations yet: the deleter would look for them
            return Status::out_of_memory;
        }
        s.world.store(world.release(), std::memory_order_release);
        out = encode(slot, s.generation.load(std::memory_order_relaxed));
        return Status::ok;
    }
    return Status::too_many_worlds;
}

Status WorldRegistry::destroy(loum_world handle) noexcept {
    OwnedWorld world;
    {
        std::scoped_lock lock{mutex_};
        if (find(handle) == nullptr) return Status::bad_world;
        Slot& s = slots_[static_cast<std::size_t>(handle & 0xFFFF'FFFFu)];
        s.generation.fetch_add(1, std::memory_order_release);   // every copy of the handle is now stale
        world.reset(s.world.exchange(nullptr, std::memory_order_acq_rel));
    }
    return Status::ok;   // the world is freed here, outside the lock
}

ecs_world_t* WorldRegistry::find(loum_world handle) const noexcept {
    const auto slot = static_cast<std::size_t>(handle & 0xFFFF'FFFFu);
    const auto generation = static_cast<std::uint32_t>(handle >> 32);
    if (slot >= capacity) return nullptr;

    const Slot& s = slots_[slot];
    if (s.generation.load(std::memory_order_acquire) != generation) return nullptr;
    return s.world.load(std::memory_order_acquire);
}

WorldRegistry& registry() noexcept {
    static WorldRegistry instance;
    return instance;
}

}  // namespace loum::ecs
