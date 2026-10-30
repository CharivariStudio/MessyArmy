// A table of at most `capacity` entries by key, reserved once: nothing allocates after it's made,
// and an entry never moves while it's in the table (Flecs may point into a running iterator).
//
// An entry is only ever reached through a callable that gets it as a reference for the length of
// the call: no pointer or reference to an entry is returned, so none can outlive it. Scans go in
// slot order, never through a hash, so walking the table is deterministic.

#pragma once

#include <cstdint>
#include <memory>
#include <new>
#include <span>
#include <utility>

#include "status.hpp"

namespace loum::ecs {

template <class Key, class T>
class FixedTable {
public:
    // An empty table; `reserved()` is false when the memory couldn't be reserved.
    explicit FixedTable(std::int32_t capacity) noexcept
        : slots_{new (std::nothrow) Slot[static_cast<std::size_t>(capacity)]},
          capacity_{slots_ == nullptr ? 0 : static_cast<std::size_t>(capacity)} {}

    [[nodiscard]] bool reserved() const noexcept { return slots_ != nullptr; }

    [[nodiscard]] bool contains(Key key) const noexcept {
        for (const Slot& slot : slots()) if (slot.used && slot.key == key) return true;
        return false;
    }

    [[nodiscard]] bool any() const noexcept {
        for (const Slot& slot : slots()) if (slot.used) return true;
        return false;
    }

    // Adds `key` with a fresh T and returns `init(T&)`; `full` when every slot is in use. The
    // caller checks `contains` first: a key is in the table at most once.
    template <class Init>
    [[nodiscard]] Status add(Key key, Status full, Init&& init) noexcept {
        for (Slot& slot : slots()) {
            if (slot.used) continue;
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

    // Returns `fn(T&)` for `key`'s entry, or `missing`.
    template <class Fn>
    [[nodiscard]] Status with(Key key, Status missing, Fn&& fn) noexcept {
        for (Slot& slot : slots())
            if (slot.used && slot.key == key) return std::forward<Fn>(fn)(slot.value);
        return missing;
    }

    // Calls `last(T&)` on `key`'s entry, then removes it; `missing` if there's none.
    template <class Fn>
    [[nodiscard]] Status remove(Key key, Status missing, Fn&& last) noexcept {
        for (Slot& slot : slots()) {
            if (!slot.used || slot.key != key) continue;
            std::forward<Fn>(last)(slot.value);
            slot.used = false;
            return Status::ok;
        }
        return missing;
    }

    // Calls `last(T&)` on every entry, in slot order, and empties the table.
    template <class Fn>
    void clear(Fn&& last) noexcept {
        for (Slot& slot : slots()) {
            if (!slot.used) continue;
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

    [[nodiscard]] std::span<Slot> slots() noexcept { return {slots_.get(), capacity_}; }
    [[nodiscard]] std::span<const Slot> slots() const noexcept { return {slots_.get(), capacity_}; }

    std::unique_ptr<Slot[]> slots_;   // reserved by the constructor, never grown
    std::size_t capacity_;
};

}  // namespace loum::ecs
