// A table of at most `capacity` entries by key, reserved once: nothing allocates after it's made
// (the vector is sized by the constructor and never grows), and an entry never moves while it's in
// the table (Flecs may point into a running iterator).
//
// An entry is only ever reached through a callable that gets it as a reference for the length of
// the call: no pointer or reference to an entry is returned, so none can outlive it. Scans go in
// slot order, never through a hash, so walking the table is deterministic.

#ifndef LOUM_ECS_FIXED_TABLE_HPP
#define LOUM_ECS_FIXED_TABLE_HPP

#include <algorithm>
#include <cstdint>
#include <utility>
#include <vector>

#include "status.hpp"

namespace loum::ecs {

template <class Key, class T>
class FixedTable {
public:
    // An empty table with room for `capacity` entries (at least 1, checked by the caller). Throws
    // std::bad_alloc when the memory can't be reserved: only made inside `boundary`.
    explicit FixedTable(std::int32_t capacity) : slots_(static_cast<std::size_t>(capacity)) {}

    [[nodiscard]] auto contains(Key key) const noexcept -> bool {
        return std::ranges::any_of(slots_, [key](const Slot& slot) -> bool { return slot.used && slot.key == key; });
    }

    [[nodiscard]] auto any() const noexcept -> bool {
        return std::ranges::any_of(slots_, [](const Slot& slot) -> bool { return slot.used; });
    }

    // Adds `key` with a fresh T and returns `init(T&)`; `full` when every slot is in use. The
    // caller checks `contains` first: a key is in the table at most once.
    template <class Init>
    [[nodiscard]] auto add(Key key, Status full, Init&& init) noexcept -> Status {
        for (Slot& slot : slots_) {
            if (slot.used) { continue; }
            slot.value = T{};
            const Status status = std::forward<Init>(init)(slot.value);
            if (status == Status::ok) {
                slot.key = key;
                slot.used = true;
            }
            return status;
        }
        return full;
    }

    // Returns `visit(T&)` for `key`'s entry, or `missing`.
    template <class Fn>
    [[nodiscard]] auto with(Key key, Status missing, Fn&& visit) noexcept -> Status {
        for (Slot& slot : slots_) {
            if (slot.used && slot.key == key) { return std::forward<Fn>(visit)(slot.value); }
        }
        return missing;
    }

    // Returns `visit(const T&)` for `key`'s entry, or `missing`: a read of it.
    template <class Fn>
    [[nodiscard]] auto with(Key key, Status missing, Fn&& visit) const noexcept -> Status {
        for (const Slot& slot : slots_) {
            if (slot.used && slot.key == key) { return std::forward<Fn>(visit)(slot.value); }
        }
        return missing;
    }

    // Calls `last(T&)` on `key`'s entry, then removes it; `missing` if there's none.
    template <class Fn>
    [[nodiscard]] auto remove(Key key, Status missing, Fn&& last) noexcept -> Status {
        for (Slot& slot : slots_) {
            if (!slot.used || slot.key != key) { continue; }
            std::forward<Fn>(last)(slot.value);
            slot.used = false;
            return Status::ok;
        }
        return missing;
    }

    // Calls `last(T&)` on every entry, in slot order, and empties the table. `last` is taken by
    // value: it's called once per entry, so it can't be forwarded.
    template <class Fn>
    void clear(Fn last) noexcept {
        for (Slot& slot : slots_) {
            if (!slot.used) { continue; }
            last(slot.value);
            slot.used = false;
        }
    }

private:
    struct Slot {
        Key key{};
        bool used = false;
        T value{};
    };

    std::vector<Slot> slots_;   // sized by the constructor, never grown: entries never move
};

}   // namespace loum::ecs

#endif   // LOUM_ECS_FIXED_TABLE_HPP
