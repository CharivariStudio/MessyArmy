#include "world_registry.hpp"

namespace loum::ecs {

loum_status WorldRegistry::create(loum_world& out) noexcept {
    std::scoped_lock lock{mutex_};
    for (std::size_t slot = 0; slot < capacity; ++slot) {
        Slot& s = slots_[slot];
        if (s.world.load(std::memory_order_relaxed) != nullptr) continue;

        OwnedWorld world{ecs_init()};
        if (!world) return LOUM_OUT_OF_MEMORY;
        if (!attach_iterations(*world)) {
            ecs_fini(world.release());   // no Iterations yet: the deleter would look for them
            return LOUM_OUT_OF_MEMORY;
        }
        s.world.store(world.release(), std::memory_order_release);
        out = encode(slot, s.generation.load(std::memory_order_relaxed));
        return LOUM_OK;
    }
    return LOUM_TOO_MANY_WORLDS;
}

loum_status WorldRegistry::destroy(loum_world handle) noexcept {
    OwnedWorld world;
    {
        std::scoped_lock lock{mutex_};
        if (find(handle) == nullptr) return LOUM_BAD_WORLD;
        Slot& s = slots_[static_cast<std::size_t>(handle & 0xFFFF'FFFFu)];
        s.generation.fetch_add(1, std::memory_order_release);   // every copy of the handle is now stale
        world.reset(s.world.exchange(nullptr, std::memory_order_acq_rel));
    }
    return LOUM_OK;   // the world is freed here, outside the lock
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
