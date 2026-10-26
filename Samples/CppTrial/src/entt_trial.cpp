// EnTT backend: stats are named storages (one StatV pool per stat id), unit templates are copied on
// spawn (no prefabs in EnTT), the family/faction chain is a host table outside the registry, and
// WorksAt is a component cleaned up by on_destroy signals (no relations in EnTT).

#include <chrono>
#include <cstring>
#include <entt/entt.hpp>
#include <memory>

#include "check4.hpp"
#include "trial.hpp"

namespace trial {

struct WorksAtE {
    entt::entity target;
};

struct ParentE {
    entt::entity parent;
};

/// Index into the host table: camp, families, factions, unit defs.
struct HostRef {
    int32_t index;
};

namespace {

constexpr entt::id_type stat_pool(int s) { return 0x53540000u + static_cast<entt::id_type>(s); }
constexpr entt::id_type mod_pool(int s) { return 0x4D4F0000u + static_cast<entt::id_type>(s); }

struct Host {
    int parent;
    std::vector<Mod> mods; // by stat index
};

struct OutArchive {
    std::vector<uint8_t> bytes;
    template <class T> void operator()(const T& v) {
        const auto* p = reinterpret_cast<const uint8_t*>(&v);
        bytes.insert(bytes.end(), p, p + sizeof(T));
    }
};

struct InArchive {
    const std::vector<uint8_t>& bytes;
    size_t at = 0;
    template <class T> void operator()(T& v) {
        std::memcpy(&v, bytes.data() + at, sizeof(T));
        at += sizeof(T);
    }
};

} // namespace

class EnttBackend {
public:
    using E = entt::entity;

    explicit EnttBackend(const Defs& d) : d_(d) {
        const size_t n = d.paths.size();
        hosts_.push_back({-1, std::vector<Mod>(n)}); // camp
        auto add_host = [&](int parent, const std::vector<ModDef>& mods) {
            Host h{parent, std::vector<Mod>(n)};
            for (const auto& m : mods) {
                auto& slot = h.mods[static_cast<size_t>(d.stat(m.path))];
                slot.flat += m.flat;
                slot.percent += m.percent;
            }
            hosts_.push_back(std::move(h));
            return static_cast<int>(hosts_.size() - 1);
        };
        for (const auto& f : d.families) family_host.push_back(add_host(0, f.mods));
        for (const auto& f : d.factions) faction_host.push_back(add_host(family_host[static_cast<size_t>(f.parent)], f.mods));
        for (const auto& u : d.units) unit_host.push_back(add_host(faction_host[static_cast<size_t>(u.faction)], u.mods));
        connect();
    }

    static const char* native_name() { return "EnTT snapshot"; }
    entt::registry& registry() { return r_; }

    /// The prefab substitute: create and copy the unit def's template.
    E spawn(uint16_t def) {
        const E e = r_.create();
        r_.emplace<UnitRef>(e, def);
        r_.emplace<HostRef>(e, unit_host[def]);
        for (const auto& t : d_.units[def].stats)
            r_.storage<StatV>(stat_pool(t.stat)).emplace(e, StatV{t.raw, t.min, t.max, t.gauge ? uint8_t{1} : uint8_t{0}});
        return e;
    }

    E create_building(int id, Pos p) {
        const E e = r_.create();
        r_.emplace<Building>(e);
        r_.emplace<SimId>(e, id);
        r_.emplace<Pos>(e, p);
        return e;
    }
    E create_unit(uint16_t def, int id, Pos p, Goal g) {
        const E e = spawn(def);
        r_.emplace<SimId>(e, id);
        r_.emplace<Pos>(e, p);
        r_.emplace<Goal>(e, g);
        return e;
    }
    E create_food(int id, Pos p, int n) {
        const E e = r_.create();
        r_.emplace<SimId>(e, id);
        r_.emplace<Pos>(e, p);
        r_.emplace<Food>(e, n);
        return e;
    }
    /// Relations go first, while the entity is still whole: during registry.destroy, pools are
    /// emptied in creation order, so a WorksAt listener would no longer see the SimId.
    void destroy(E e) {
        r_.remove<WorksAtE>(e);
        r_.destroy(e);
    }

    std::vector<E> list(Kind k) const {
        std::vector<E> v;
        if (k == Kind::Unit) for (auto e : r_.view<SimId, UnitRef>()) v.push_back(e);
        if (k == Kind::Food) for (auto e : r_.view<SimId, Food>()) v.push_back(e);
        if (k == Kind::Building) for (auto e : r_.view<SimId, Building>()) v.push_back(e);
        return v;
    }

    int sim_id(E e) const { return r_.get<SimId>(e).value; }
    uint16_t def(E e) const { return r_.get<UnitRef>(e).index; }
    Pos pos(E e) const { return r_.get<Pos>(e); }
    Goal goal(E e) const { return r_.get<Goal>(e); }
    void set_goal(E e, Goal g) { r_.replace<Goal>(e, g); }
    int nutrition(E e) const { return r_.get<Food>(e).nutrition; }
    int64_t* stat(E e, int s) const {
        auto& pool = r_.storage<StatV>(stat_pool(s));
        return pool.contains(e) ? &pool.get(e).raw : nullptr;
    }
    int work_id(E u) const {
        const auto* w = r_.try_get<WorksAtE>(u);
        return w ? r_.get<SimId>(w->target).value : -1;
    }
    void assign(E u, E b) { r_.emplace_or_replace<WorksAtE>(u, b); }

    void decay(int64_t tick) {
        for (int s = 0; s < d_.stat_count; s++) {
            if (!d_.is_need[static_cast<size_t>(s)]) continue;
            for (auto [e, v] : r_.storage<StatV>(stat_pool(s)).each()) {
                const Rate* rate = d_.decay(r_.get<UnitRef>(e).index, s);
                if (rate && tick % rate->every == 0) v.raw = std::clamp(v.raw - rate->amount, v.min, v.max);
            }
        }
    }
    void walk() {
        r_.view<Pos, Goal>().each([](Pos& p, Goal& g) {
            p.x += (g.x > p.x) - (g.x < p.x);
            p.y += (g.y > p.y) - (g.y < p.y);
        });
    }
    void defer_begin() {}
    void defer_end() {}

    std::unique_ptr<EnttBackend> native_roundtrip() const {
        OutArchive out;
        entt::snapshot snap{r_};
        snap.get<entt::entity>(out).get<SimId>(out).get<UnitRef>(out).get<HostRef>(out).get<Pos>(out)
            .get<Goal>(out).get<Food>(out).get<Building>(out).get<WorksAtE>(out);
        for (int s = 0; s < static_cast<int>(d_.paths.size()); s++) snap.get<StatV>(out, stat_pool(s)).get<Mod>(out, mod_pool(s));

        auto copy = std::make_unique<EnttBackend>(d_);
        InArchive in{out.bytes};
        entt::snapshot_loader loader{copy->r_};
        loader.get<entt::entity>(in).get<SimId>(in).get<UnitRef>(in).get<HostRef>(in).get<Pos>(in)
            .get<Goal>(in).get<Food>(in).get<Building>(in).get<WorksAtE>(in);
        for (int s = 0; s < static_cast<int>(d_.paths.size()); s++) loader.get<StatV>(in, stat_pool(s)).get<Mod>(in, mod_pool(s));
        loader.orphans();
        copy->snapshot_size_ = out.bytes.size();
        copy->ids_kept_ = copy->id_map() == id_map();
        return copy;
    }
    std::string native_notes() const {
        return std::to_string(snapshot_size_) + " snapshot bytes; EnTT entity ids " + (ids_kept_ ? "kept" : "changed");
    }

    /// The chain with the stacking rule: the entity's own modifiers, then its host and up.
    int64_t effective(E e, int s) const {
        const auto& pool = r_.storage<StatV>(stat_pool(s));
        if (!pool.contains(e)) return 0;
        const StatV& v = pool.get(e);
        int64_t flat = 0, percent = 0;
        if (const auto& own = r_.storage<Mod>(mod_pool(s)); own.contains(e)) {
            flat += own.get(e).flat;
            percent += own.get(e).percent;
        }
        for (int h = r_.get<HostRef>(e).index; h >= 0; h = hosts_[static_cast<size_t>(h)].parent) {
            flat += hosts_[static_cast<size_t>(h)].mods[static_cast<size_t>(s)].flat;
            percent += hosts_[static_cast<size_t>(h)].mods[static_cast<size_t>(s)].percent;
        }
        const int64_t r = stacking_apply(v.raw, flat, percent);
        return v.gauge ? std::clamp(r, v.min, v.max) : r;
    }
    void add_host_mod(int host, int s, int64_t flat, int64_t percent) {
        hosts_[static_cast<size_t>(host)].mods[static_cast<size_t>(s)].flat += flat;
        hosts_[static_cast<size_t>(host)].mods[static_cast<size_t>(s)].percent += percent;
    }
    void add_own_mod(E e, int s, int64_t flat, int64_t percent) {
        auto& pool = r_.storage<Mod>(mod_pool(s));
        if (!pool.contains(e)) pool.emplace(e, Mod{0, 0});
        pool.get(e).flat += flat;
        pool.get(e).percent += percent;
    }

    std::vector<int> family_host, faction_host, unit_host;
    std::vector<int> removed; // SimIds whose WorksAt went away, in order

private:
    void connect() {
        r_.on_destroy<Building>().connect<&EnttBackend::on_building_destroyed>(*this);
        r_.on_destroy<WorksAtE>().connect<&EnttBackend::on_works_at_removed>(*this);
    }
    // The cleanup Flecs does by itself: drop relations to the building, delete its children.
    void on_building_destroyed(entt::registry& r, entt::entity building) {
        std::vector<entt::entity> workers, children;
        for (auto [e, w] : r.view<WorksAtE>().each()) if (w.target == building) workers.push_back(e);
        for (auto [e, p] : r.view<ParentE>().each()) if (p.parent == building) children.push_back(e);
        for (auto e : workers) r.remove<WorksAtE>(e);
        for (auto e : children) r.destroy(e);
    }
    void on_works_at_removed(entt::registry& r, entt::entity e) {
        const auto* id = r.try_get<SimId>(e);
        removed.push_back(id ? id->value : -1);
    }
    std::vector<std::pair<int, uint32_t>> id_map() const {
        std::vector<std::pair<int, uint32_t>> v;
        for (auto [e, id] : r_.view<SimId>().each()) v.emplace_back(id.value, static_cast<uint32_t>(e));
        std::sort(v.begin(), v.end());
        return v;
    }

    const Defs& d_;
    mutable entt::registry r_;
    std::vector<Host> hosts_;
    size_t snapshot_size_ = 0;
    bool ids_kept_ = false;
};

namespace {

using Clock = std::chrono::steady_clock;

double micros(Clock::time_point start, int ticks) {
    return std::chrono::duration<double, std::micro>(Clock::now() - start).count() / ticks;
}

Report check1(const Defs& d) {
    Report report{"1. Runtime-defined stats"};
    EnttBackend b(d);
    report.note(std::to_string(d.paths.size()) + " named StatV pools, one per stat id from data");

    std::vector<std::pair<entt::entity, size_t>> instances;
    for (size_t u = 0; u < d.units.size(); u++)
        for (int i = 0; i < 5; i++) instances.emplace_back(b.spawn(static_cast<uint16_t>(u)), u);
    for (auto& [e, u] : instances)
        for (const auto& t : d.units[u].stats) {
            const int64_t* v = b.stat(e, t.stat);
            report.expect(v != nullptr, d.units[u].key + " instance owns " + d.paths[static_cast<size_t>(t.stat)]);
            report.expect(v && *v == t.raw, "copied start value");
        }

    const int hunger = d.stat("needs.hunger");
    std::vector<entt::entity> hungry;
    for (auto& [e, u] : instances) if (b.stat(e, hunger)) hungry.push_back(e);
    if (hungry.size() >= 2) {
        *b.stat(hungry[0], hunger) -= 1234;
        report.expect(*b.stat(hungry[1], hunger) != *b.stat(hungry[0], hunger), "per-instance state is independent");
        *b.stat(hungry[0], hunger) += 1234;
    }
    for (int s = 0; s < d.stat_count; s++) {
        size_t expected = 0;
        for (auto& [e, u] : instances)
            for (const auto& t : d.units[u].stats) expected += t.stat == s ? 1u : 0u;
        report.expect(b.registry().storage<StatV>(stat_pool(s)).size() == expected,
                      "pool " + d.paths[static_cast<size_t>(s)] + " holds every instance with that stat");
    }

    constexpr int ticks = 1000;
    for (int t = 1; t <= ticks; t++) b.decay(t);
    for (auto& [e, u] : instances)
        for (const auto& st : d.units[u].stats) {
            if (!d.is_need[static_cast<size_t>(st.stat)]) continue;
            const Rate* r = d.decay(static_cast<int>(u), st.stat);
            const int64_t want = r ? std::clamp(st.raw - r->amount * (ticks / r->every), st.min, st.max) : st.raw;
            report.expect(*b.stat(e, st.stat) == want, d.units[u].key + " " + d.paths[static_cast<size_t>(st.stat)] + " after decay");
        }
    report.note("needs decay over 1000 ticks matches the arithmetic");

    constexpr int count = 10'000, bench_ticks = 200;
    EnttBackend big(d);
    for (int i = 0; i < count; i++) big.spawn(static_cast<uint16_t>(i % static_cast<int>(d.units.size())));
    std::vector<entt::storage_for_t<StatV>*> pools;
    for (int s = 0; s < d.stat_count; s++)
        if (d.is_need[static_cast<size_t>(s)]) pools.push_back(&big.registry().storage<StatV>(stat_pool(s)));
    auto start = Clock::now();
    for (int t = 0; t < bench_ticks; t++)
        for (auto* pool : pools)
            for (auto& v : *pool) v.raw = std::clamp(v.raw - 1, v.min, v.max);
    const double dense = micros(start, bench_ticks);
    report.note("speed, 10000 units, every need once per tick: dense pool loop " + std::to_string(static_cast<int>(dense)) + " us/tick");
    return report;
}

Report check2(const Defs& d) {
    Report report{"2. Chain + stacking (host table outside the registry)"};
    EnttBackend b(d);
    std::vector<entt::entity> instances;
    for (size_t u = 0; u < d.units.size(); u++)
        for (int i = 0; i < 3; i++) instances.push_back(b.spawn(static_cast<uint16_t>(u)));
    int compared = 0;
    auto compare = [&](size_t step) {
        for (const auto& v : d.oracle[step]) {
            const int64_t got = b.effective(instances[static_cast<size_t>(v.instance)], d.stat(v.path));
            report.expect(got == v.value, "step " + std::to_string(step) + ": instance " + std::to_string(v.instance) + " " +
                                              v.path + " EnTT " + std::to_string(got) + " vs SimWorld " + std::to_string(v.value));
            compared++;
        }
    };
    const int stat = d.stat(d.check2_stat), other = d.stat(d.check2_other);
    compare(0);
    b.add_host_mod(b.faction_host[static_cast<size_t>(d.check2_faction)], stat, 3, 20);
    compare(1);
    b.add_host_mod(b.family_host[static_cast<size_t>(d.check2_family)], other, -1, -150);
    b.add_own_mod(instances[0], stat, 7, 0);
    compare(2);
    instances.push_back(b.spawn(0));
    compare(3);
    report.note(std::to_string(compared) + " effective values compared with SimWorld");
    return report;
}

Report check3(const Defs& d) {
    Report report{"3. Relations and cleanup (hand-written with signals)"};
    EnttBackend b(d);
    auto& r = b.registry();
    const auto forge = r.create();
    r.emplace<Building>(forge);
    const auto mine = r.create();
    r.emplace<Building>(mine);
    const auto aura = r.create();
    r.emplace<ParentE>(aura, mine);
    std::vector<entt::entity> workers;
    for (int i = 0; i < 6; i++) {
        const auto e = b.spawn(static_cast<uint16_t>(i % static_cast<int>(d.units.size())));
        r.emplace<SimId>(e, i + 1);
        r.emplace<WorksAtE>(e, i < 3 ? forge : mine);
        workers.push_back(e);
    }
    auto at = [&](entt::entity building) {
        int n = 0;
        for (auto [e, w] : r.view<WorksAtE>().each()) n += w.target == building ? 1 : 0;
        return n;
    };
    report.expect(at(forge) == 3 && at(mine) == 3, "3 workers at each building");

    r.destroy(forge);
    bool idle = true;
    for (int i = 0; i < 3; i++) idle &= r.valid(workers[static_cast<size_t>(i)]) && !r.all_of<WorksAtE>(workers[static_cast<size_t>(i)]);
    report.expect(idle, "forge deleted: its workers are alive and no longer work anywhere");
    auto seen = b.removed;
    std::sort(seen.begin(), seen.end());
    report.expect(seen == std::vector<int>{1, 2, 3}, "signal saw workers 1,2,3 leave");

    b.destroy(workers[3]);
    report.expect(at(mine) == 2, "a dead worker no longer counts at the mine");
    report.expect(std::find(b.removed.begin(), b.removed.end(), 4) != b.removed.end(), "signal saw the dead worker's relation go");

    r.destroy(mine);
    report.expect(!r.valid(aura), "parent link: the mine's aura child is deleted with it");

    for (auto e : r.view<SimId>())
        if (r.get<SimId>(e).value % 2 == 0) r.destroy(e);
    report.expect(r.view<SimId>().size() == 3, "destroying the current entity during a view loop is allowed");
    report.note("cleanup, observer and parent links written by hand: ~25 lines of signal code");
    return report;
}

} // namespace

BackendResult run_entt(const Defs& defs) {
    BackendResult result{"EnTT v4.0.0", {}, 0};
    result.reports.push_back(check1(defs));
    result.reports.push_back(check2(defs));
    result.reports.push_back(check3(defs));
    result.reports.push_back(check4<EnttBackend>(defs, result.checksum));
    return result;
}

} // namespace trial
