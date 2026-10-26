// Flecs backend: stats are (StatV, stat) pairs on unit prefabs, copied into instances; modifiers
// are (Mod, stat) pairs shared through IsA; WorksAt is a relation cleaned up by Flecs.

#include <chrono>
#include <flecs.h>
#include <memory>

#include "check4.hpp"
#include "trial.hpp"

namespace trial {

struct WorksAt {};

namespace {

void reflect(flecs::world& w) {
    w.component<StatV>().member("raw", &StatV::raw).member("min", &StatV::min).member("max", &StatV::max).member("gauge", &StatV::gauge);
    w.component<Mod>().member("flat", &Mod::flat).member("percent", &Mod::percent);
    w.component<SimId>().member("value", &SimId::value);
    w.component<UnitRef>().member("index", &UnitRef::index);
    w.component<Pos>().member("x", &Pos::x).member("y", &Pos::y);
    w.component<Goal>().member("x", &Goal::x).member("y", &Goal::y);
    w.component<Food>().member("nutrition", &Food::nutrition);
    w.component<Building>();
    w.component<WorksAt>();
    w.component<Mod>().add(flecs::OnInstantiate, flecs::Inherit);
    w.component<WorksAt>().add(flecs::OnDeleteTarget, flecs::Remove);
}

std::string underscores(std::string s) {
    for (auto& c : s) if (c == '.') c = '_';
    return s;
}

void add_mod(flecs::entity host, flecs::entity stat, int64_t flat, int64_t percent) {
    if (host.owns<Mod>(stat)) {
        auto& m = host.get_mut<Mod>(stat);
        m.flat += flat;
        m.percent += percent;
    } else {
        host.set<Mod>(stat, Mod{flat, percent});
    }
}

} // namespace

class FlecsBackend {
public:
    using E = flecs::entity;

    explicit FlecsBackend(const Defs& d) : FlecsBackend(d, std::make_unique<flecs::world>(), false) {}

    FlecsBackend(const Defs& d, std::unique_ptr<flecs::world> world, bool attach) : d_(d), w_(std::move(world)) {
        auto& w = *w_;
        reflect(w);
        auto make = [&](const std::string& name, bool prefab) {
            if (attach) {
                auto e = w.lookup(name.c_str());
                if (!e) throw std::runtime_error("`" + name + "` not found in the loaded world");
                return e;
            }
            return prefab ? w.prefab(name.c_str()) : w.entity(name.c_str());
        };
        // No dots in names: the C++ API separates paths with ::, but JSON reads . as a separator.
        for (const auto& p : d.paths) stats.push_back(make("stat_" + underscores(p), false));
        camp = make("camp", true);
        for (const auto& f : d.families) families.push_back(host(make("family_" + f.key, true), camp, f.mods, attach));
        for (const auto& f : d.factions)
            factions.push_back(host(make("faction_" + f.key, true), families[static_cast<size_t>(f.parent)], f.mods, attach));
        for (size_t i = 0; i < d.units.size(); i++) {
            const auto& u = d.units[i];
            auto prefab = host(make("unit_" + u.key, true), factions[static_cast<size_t>(u.faction)], u.mods, attach);
            if (!attach) {
                for (const auto& t : u.stats)
                    prefab.set<StatV>(stats[static_cast<size_t>(t.stat)], StatV{t.raw, t.min, t.max, t.gauge ? uint8_t{1} : uint8_t{0}});
                prefab.set<UnitRef>({static_cast<uint16_t>(i)});
            }
            units.push_back(prefab);
        }
        units_q_ = w.query_builder<>().with<SimId>().with<UnitRef>().build();
        foods_q_ = w.query_builder<>().with<SimId>().with<Food>().build();
        buildings_q_ = w.query_builder<>().with<SimId>().with<Building>().build();
        walk_q_ = w.query<Pos, Goal>();
        for (int s = 0; s < d.stat_count; s++)
            if (d.is_need[static_cast<size_t>(s)])
                need_q_.push_back({s, w.query_builder<StatV>().term_at(0).second(stats[static_cast<size_t>(s)]).with<UnitRef>().build()});
    }

    static const char* native_name() { return "Flecs JSON"; }
    flecs::world& world() { return *w_; }

    E spawn(uint16_t def) const { return w_->entity().is_a(units[def]); }

    E create_building(int id, Pos p) { return w_->entity().add<Building>().set<SimId>({id}).set<Pos>(p); }
    E create_unit(uint16_t def, int id, Pos p, Goal g) { return spawn(def).set<SimId>({id}).set<Pos>(p).set<Goal>(g); }
    E create_food(int id, Pos p, int n) { return w_->entity().set<SimId>({id}).set<Pos>(p).set<Food>({n}); }
    void destroy(E e) { e.destruct(); }

    std::vector<E> list(Kind k) const {
        std::vector<E> v;
        const auto& q = k == Kind::Unit ? units_q_ : k == Kind::Food ? foods_q_ : buildings_q_;
        q.each([&](flecs::entity e) { v.push_back(e); });
        return v;
    }

    int sim_id(E e) const { return e.get<SimId>().value; }
    uint16_t def(E e) const { return e.get<UnitRef>().index; }
    Pos pos(E e) const { return e.get<Pos>(); }
    Goal goal(E e) const { return e.get<Goal>(); }
    void set_goal(E e, Goal g) { e.set<Goal>(g); }
    int nutrition(E e) const { return e.get<Food>().nutrition; }
    int64_t* stat(E e, int s) const {
        StatV* v = e.try_get_mut<StatV>(stats[static_cast<size_t>(s)]);
        return v ? &v->raw : nullptr;
    }
    int work_id(E u) const {
        auto t = u.target<WorksAt>();
        return t ? t.get<SimId>().value : -1;
    }
    void assign(E u, E b) {
        u.remove<WorksAt>(flecs::Wildcard);
        u.add<WorksAt>(b);
    }

    void decay(int64_t tick) {
        for (auto& [s, q] : need_q_)
            q.each([&](flecs::entity e, StatV& v) {
                const Rate* r = d_.decay(e.get<UnitRef>().index, s);
                if (r && tick % r->every == 0) v.raw = std::clamp(v.raw - r->amount, v.min, v.max);
            });
    }
    void walk() {
        walk_q_.each([](Pos& p, Goal& g) {
            p.x += (g.x > p.x) - (g.x < p.x);
            p.y += (g.y > p.y) - (g.y < p.y);
        });
    }
    void defer_begin() { w_->defer_begin(); }
    void defer_end() { w_->defer_end(); }

    std::unique_ptr<FlecsBackend> native_roundtrip() const {
        auto ids = id_map();
        const flecs::string json = w_->to_json();
        json_size_ = json.size();
        auto world = std::make_unique<flecs::world>();
        reflect(*world);
        if (!world->from_json(json.c_str())) throw std::runtime_error("from_json failed");
        auto copy = std::make_unique<FlecsBackend>(d_, std::move(world), true);
        auto after = copy->id_map();
        copy->ids_kept_ = after == ids;
        copy->json_size_ = json_size_;
        return copy;
    }
    std::string native_notes() const {
        return std::to_string(json_size_) + " JSON chars; Flecs entity ids " + (ids_kept_ ? "kept" : "changed");
    }

    /// The IsA chain with the stacking rule, as SimEntity.Effective.
    int64_t effective(E e, int s) const {
        const auto stat = stats[static_cast<size_t>(s)];
        if (!e.has<StatV>(stat)) return 0;
        const StatV& v = e.get<StatV>(stat);
        int64_t flat = 0, percent = 0;
        for (auto h = e; h.id() != 0; h = h.target(flecs::IsA))
            if (h.owns<Mod>(stat)) {
                const Mod& m = h.get<Mod>(stat);
                flat += m.flat;
                percent += m.percent;
            }
        const int64_t r = stacking_apply(v.raw, flat, percent);
        return v.gauge ? std::clamp(r, v.min, v.max) : r;
    }

    std::vector<flecs::entity> stats, families, factions, units;
    flecs::entity camp;

private:
    flecs::entity host(flecs::entity prefab, flecs::entity parent, const std::vector<ModDef>& mods, bool attach) {
        if (attach) return prefab;
        prefab.is_a(parent);
        for (const auto& m : mods) add_mod(prefab, stats[static_cast<size_t>(d_.stat(m.path))], m.flat, m.percent);
        return prefab;
    }
    std::vector<std::pair<int, uint64_t>> id_map() const {
        std::vector<std::pair<int, uint64_t>> v;
        units_q_.each([&](flecs::entity e) { v.emplace_back(e.get<SimId>().value, e.id()); });
        std::sort(v.begin(), v.end());
        return v;
    }

    const Defs& d_;
    std::unique_ptr<flecs::world> w_;
    flecs::query<> units_q_, foods_q_, buildings_q_;
    flecs::query<Pos, Goal> walk_q_;
    std::vector<std::pair<int, flecs::query<StatV>>> need_q_;
    mutable size_t json_size_ = 0;
    bool ids_kept_ = false;
};

namespace {

using Clock = std::chrono::steady_clock;

double micros(Clock::time_point start, int ticks) {
    return std::chrono::duration<double, std::micro>(Clock::now() - start).count() / ticks;
}

Report check1(const Defs& d) {
    Report report{"1. Runtime-defined stats"};
    FlecsBackend b(d);
    report.note(std::to_string(b.stats.size()) + " stat entities from data");

    std::vector<std::pair<flecs::entity, size_t>> instances;
    for (size_t u = 0; u < d.units.size(); u++)
        for (int i = 0; i < 5; i++) instances.emplace_back(b.spawn(static_cast<uint16_t>(u)), u);

    for (auto& [e, u] : instances)
        for (const auto& t : d.units[u].stats) {
            const auto stat = b.stats[static_cast<size_t>(t.stat)];
            report.expect(e.owns<StatV>(stat), d.units[u].key + " instance owns " + d.paths[static_cast<size_t>(t.stat)]);
            report.expect(e.get<StatV>(stat).raw == t.raw, "copied start value");
            report.expect(!e.owns<Mod>(stat), "modifiers are shared, not copied");
        }

    const int hunger = d.stat("needs.hunger");
    std::vector<flecs::entity> hungry;
    for (auto& [e, u] : instances) if (b.stat(e, hunger)) hungry.push_back(e);
    if (hungry.size() >= 2) {
        *b.stat(hungry[0], hunger) -= 1234;
        report.expect(*b.stat(hungry[1], hunger) != *b.stat(hungry[0], hunger), "per-instance state is independent");
        const auto def = hungry[0].get<UnitRef>().index;
        report.expect(b.units[def].get<StatV>(b.stats[static_cast<size_t>(hunger)]).raw != *b.stat(hungry[0], hunger),
                      "the prefab keeps its own value");
        *b.stat(hungry[0], hunger) += 1234;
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

    // Speed: every need stat decremented once per tick, 10,000 units.
    constexpr int count = 10'000, bench_ticks = 200;
    FlecsBackend big(d);
    for (int i = 0; i < count; i++) big.spawn(static_cast<uint16_t>(i % static_cast<int>(d.units.size())));
    std::vector<flecs::query<StatV>> qs;
    for (int s = 0; s < d.stat_count; s++)
        if (d.is_need[static_cast<size_t>(s)])
            qs.push_back(big.world().query_builder<StatV>().term_at(0).second(big.stats[static_cast<size_t>(s)]).with<UnitRef>().build());
    auto start = Clock::now();
    for (int t = 0; t < bench_ticks; t++)
        for (auto& q : qs) q.each([](StatV& v) { v.raw = std::clamp(v.raw - 1, v.min, v.max); });
    const double each = micros(start, bench_ticks);
    start = Clock::now();
    for (int t = 0; t < bench_ticks; t++)
        for (auto& q : qs)
            q.run([](flecs::iter& it) {
                while (it.next()) {
                    auto v = it.field<StatV>(0);
                    for (auto i : it) v[i].raw = std::clamp(v[i].raw - 1, v[i].min, v[i].max);
                }
            });
    const double spans = micros(start, bench_ticks);
    report.note("speed, 10000 units, every need once per tick: each " + std::to_string(static_cast<int>(each)) +
                " us/tick, iter " + std::to_string(static_cast<int>(spans)) + " us/tick");
    return report;
}

Report check2(const Defs& d) {
    Report report{"2. IsA chain + stacking"};
    FlecsBackend b(d);
    std::vector<flecs::entity> instances;
    for (size_t u = 0; u < d.units.size(); u++)
        for (int i = 0; i < 3; i++) instances.push_back(b.spawn(static_cast<uint16_t>(u)));

    int compared = 0;
    auto compare = [&](size_t step) {
        for (const auto& v : d.oracle[step]) {
            const int64_t got = b.effective(instances[static_cast<size_t>(v.instance)], d.stat(v.path));
            report.expect(got == v.value, "step " + std::to_string(step) + ": instance " + std::to_string(v.instance) + " " +
                                              v.path + " Flecs " + std::to_string(got) + " vs SimWorld " + std::to_string(v.value));
            compared++;
        }
    };
    const auto stat = b.stats[static_cast<size_t>(d.stat(d.check2_stat))];
    const auto other = b.stats[static_cast<size_t>(d.stat(d.check2_other))];
    compare(0);
    add_mod(b.factions[static_cast<size_t>(d.check2_faction)], stat, 3, 20);
    compare(1);
    add_mod(b.families[static_cast<size_t>(d.check2_family)], other, -1, -150);
    add_mod(instances[0], stat, 7, 0);
    compare(2);
    instances.push_back(b.spawn(0));
    compare(3);
    report.note(std::to_string(compared) + " effective values compared with SimWorld");
    return report;
}

Report check3(const Defs& d) {
    Report report{"3. Relations and cleanup"};
    FlecsBackend b(d);
    auto& w = b.world();
    std::vector<int> removed;
    auto observer = w.observer().with<WorksAt>(flecs::Wildcard).event(flecs::OnRemove)
                        .each([&](flecs::entity e) { removed.push_back(e.get<SimId>().value); });

    auto forge = w.entity("forge").add<Building>();
    auto mine = w.entity("mine").add<Building>();
    auto aura = w.entity().child_of(mine);
    std::vector<flecs::entity> workers;
    for (int i = 0; i < 6; i++) {
        auto e = b.spawn(static_cast<uint16_t>(i % static_cast<int>(d.units.size()))).set<SimId>({i + 1});
        e.add<WorksAt>(i < 3 ? forge : mine);
        workers.push_back(e);
    }
    auto at_forge = w.query_builder<>().with<WorksAt>(forge).build();
    auto at_mine = w.query_builder<>().with<WorksAt>(mine).build();
    report.expect(at_forge.count() == 3 && at_mine.count() == 3, "3 workers at each building");

    forge.destruct();
    bool idle = true;
    for (int i = 0; i < 3; i++) idle &= workers[static_cast<size_t>(i)].is_alive() && !workers[static_cast<size_t>(i)].has<WorksAt>(flecs::Wildcard);
    report.expect(idle, "forge deleted: its workers are alive and no longer work anywhere");
    auto seen = removed;
    std::sort(seen.begin(), seen.end());
    report.expect(seen == std::vector<int>{1, 2, 3}, "observer saw workers 1,2,3 leave");

    workers[3].destruct();
    report.expect(at_mine.count() == 2, "a dead worker no longer counts at the mine");
    report.expect(std::find(removed.begin(), removed.end(), 4) != removed.end(), "observer saw the dead worker's relation go");

    mine.destruct();
    report.expect(!aura.is_alive(), "ChildOf: the mine's aura child is deleted with it");

    auto all = w.query_builder<>().with<SimId>().build();
    w.defer_begin();
    all.each([](flecs::entity e) { if (e.get<SimId>().value % 2 == 0) e.destruct(); });
    w.defer_end();
    report.expect(all.count() == 3, "deferred deletes during a query applied after it");
    observer.destruct();
    report.note("relation cleanup, observer and ChildOf are built in");
    return report;
}

} // namespace

BackendResult run_flecs(const Defs& defs) {
    BackendResult result{"Flecs v4.1.6", {}, 0};
    result.reports.push_back(check1(defs));
    result.reports.push_back(check2(defs));
    result.reports.push_back(check3(defs));
    result.reports.push_back(check4<FlecsBackend>(defs, result.checksum));
    return result;
}

} // namespace trial
