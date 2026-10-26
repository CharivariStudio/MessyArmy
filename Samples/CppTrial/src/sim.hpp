// The check 4 sim, written once over a storage backend. Same algorithm as the C# TrialSim, step
// for step, so every implementation must reach the same checksum.
//
// A backend provides: create_building/unit/food, destroy, list(kind) in its native order,
// sim_id, def, pos, goal, set_goal, stat (nullptr if not owned), nutrition, work_id (-1 if none),
// assign(unit, building), decay(tick), walk(), defer_begin/end.
#pragma once

#include <cstring>
#include <memory>
#include <string>
#include <vector>

#include "components.hpp"
#include "data.hpp"

namespace trial {

constexpr int map_size = 64;
constexpr int64_t hungry_below = 9'900;
constexpr int nutrition = 3'000;

template <class B>
class Sim {
public:
    using E = typename B::E;

    Sim(const Defs& defs, std::unique_ptr<B> backend, bool order_sensitive)
        : d_(defs), b_(std::move(backend)), order_sensitive_(order_sensitive), hunger_(defs.stat("needs.hunger")) {}

    static Sim create(const Defs& defs, uint64_t seed, bool order_sensitive = false) {
        Sim sim(defs, std::make_unique<B>(defs), order_sensitive);
        sim.rng = Rng(seed);
        for (int i = 0; i < 3; i++) {
            const int id = sim.next_id++;
            sim.b_->create_building(id, sim.random_pos());
        }
        for (int i = 0; i < 40; i++) sim.spawn_unit();
        for (int i = 0; i < 10; i++) sim.spawn_food(sim.random_pos());
        return sim;
    }

    void step() {
        tick++;
        b_->decay(tick);
        if (tick % 2 == 0) b_->walk();

        // Eat: on a food tile and hungry; per food, the lowest SimId wins.
        auto foods = sorted(Kind::Food);
        auto units = sorted(Kind::Unit);
        b_->defer_begin();
        for (auto food : foods) {
            const Pos pos = b_->pos(food);
            for (auto u : units) {
                if (!hungry(u) || !(b_->pos(u) == pos)) continue;
                int64_t* h = b_->stat(u, hunger_);
                const auto& t = template_of(u);
                *h = std::min(t.max, *h + b_->nutrition(food));
                b_->destroy(food);
                break;
            }
        }
        b_->defer_end();

        // New goals for units that arrived: the nearest food if hungry, else a random tile.
        foods = sorted(Kind::Food);
        for (auto u : ordered(Kind::Unit)) {
            const Pos pos = b_->pos(u);
            const Goal g = b_->goal(u);
            if (pos.x != g.x || pos.y != g.y) continue;
            Pos goal;
            if (hungry(u) && !foods.empty()) {
                auto best = foods.front();
                for (auto f : foods)
                    if (distance(b_->pos(f), pos) < distance(b_->pos(best), pos)) best = f;
                goal = b_->pos(best);
            } else {
                goal = random_pos();
            }
            b_->set_goal(u, Goal{goal.x, goal.y});
        }

        if (tick % 10 == 0) spawn_food(random_pos());

        if (tick % 25 == 0) {
            auto list = ordered(Kind::Unit);
            b_->destroy(list[static_cast<size_t>(rng.next(static_cast<int>(list.size())))]);
            spawn_unit();
        }

        if (tick % 15 == 0) {
            auto list = ordered(Kind::Unit);
            auto worker = list[static_cast<size_t>(rng.next(static_cast<int>(list.size())))];
            auto buildings = sorted(Kind::Building);
            b_->assign(worker, buildings[static_cast<size_t>(rng.next(static_cast<int>(buildings.size())))]);
        }
    }

    uint64_t checksum() const {
        Fnv f;
        f.mix(tick);
        f.mix(next_id);
        f.mix(rng.s0); f.mix(rng.s1); f.mix(rng.s2); f.mix(rng.s3);
        for (auto e : sorted(Kind::Building)) { f.mix(b_->sim_id(e)); f.mix(b_->pos(e).x); f.mix(b_->pos(e).y); }
        for (auto u : sorted(Kind::Unit)) {
            f.mix(b_->sim_id(u));
            f.mix(b_->def(u));
            f.mix(b_->pos(u).x); f.mix(b_->pos(u).y);
            f.mix(b_->goal(u).x); f.mix(b_->goal(u).y);
            for (int s = 0; s < d_.stat_count; s++) {
                const int64_t* v = b_->stat(u, s);
                f.mix(v ? *v : INT64_MIN);
            }
            f.mix(b_->work_id(u));
        }
        for (auto e : sorted(Kind::Food)) { f.mix(b_->sim_id(e)); f.mix(b_->pos(e).x); f.mix(b_->pos(e).y); }
        return f.h;
    }

    /// SimIds of the first units in the backend's own iteration order.
    std::string iteration_order(size_t count) const {
        std::string s;
        auto list = b_->list(Kind::Unit);
        for (size_t i = 0; i < list.size() && i < count; i++) s += (i ? "," : "") + std::to_string(b_->sim_id(list[i]));
        return s;
    }

    // ------------------------------------------------------------------ own save format

    std::vector<uint8_t> save() const {
        Writer w;
        w.put(tick); w.put(next_id);
        w.put(rng.s0); w.put(rng.s1); w.put(rng.s2); w.put(rng.s3);
        auto buildings = sorted(Kind::Building);
        w.put(static_cast<int32_t>(buildings.size()));
        for (auto e : buildings) { w.put(b_->sim_id(e)); w.put(b_->pos(e)); }
        auto units = sorted(Kind::Unit);
        w.put(static_cast<int32_t>(units.size()));
        for (auto u : units) {
            w.put(b_->sim_id(u));
            w.str(d_.units[b_->def(u)].key);
            w.put(b_->pos(u)); w.put(b_->goal(u));
            int32_t owned = 0;
            for (int s = 0; s < d_.stat_count; s++) owned += b_->stat(u, s) ? 1 : 0;
            w.put(owned);
            for (int s = 0; s < d_.stat_count; s++)
                if (const int64_t* v = b_->stat(u, s)) { w.str(d_.paths[static_cast<size_t>(s)]); w.put(*v); }
            w.put(b_->work_id(u));
        }
        auto foods = sorted(Kind::Food);
        w.put(static_cast<int32_t>(foods.size()));
        for (auto e : foods) { w.put(b_->sim_id(e)); w.put(b_->pos(e)); w.put(b_->nutrition(e)); }
        return w.bytes;
    }

    static Sim load(const Defs& defs, const std::vector<uint8_t>& data, bool reverse, bool order_sensitive = false) {
        Sim sim(defs, std::make_unique<B>(defs), order_sensitive);
        Reader r{data};
        r.get(sim.tick); r.get(sim.next_id);
        r.get(sim.rng.s0); r.get(sim.rng.s1); r.get(sim.rng.s2); r.get(sim.rng.s3);

        struct B0 { int32_t id; Pos pos; };
        std::vector<B0> buildings(static_cast<size_t>(r.count()));
        for (auto& b : buildings) { r.get(b.id); r.get(b.pos); }
        struct U0 { int32_t id; uint16_t def; Pos pos; Goal goal; std::vector<std::pair<int, int64_t>> stats; int32_t work; };
        std::vector<U0> units(static_cast<size_t>(r.count()));
        for (auto& u : units) {
            r.get(u.id);
            const std::string key = r.str();
            for (size_t i = 0; i < defs.units.size(); i++) if (defs.units[i].key == key) u.def = static_cast<uint16_t>(i);
            r.get(u.pos); r.get(u.goal);
            u.stats.resize(static_cast<size_t>(r.count()));
            for (auto& [s, v] : u.stats) { s = defs.stat(r.str()); r.get(v); }
            r.get(u.work);
        }
        struct F0 { int32_t id; Pos pos; int32_t n; };
        std::vector<F0> foods(static_cast<size_t>(r.count()));
        for (auto& f : foods) { r.get(f.id); r.get(f.pos); r.get(f.n); }

        if (reverse) { std::reverse(buildings.begin(), buildings.end()); std::reverse(units.begin(), units.end()); std::reverse(foods.begin(), foods.end()); }
        std::vector<std::pair<int32_t, E>> by_id;
        for (auto& b : buildings) by_id.emplace_back(b.id, sim.b_->create_building(b.id, b.pos));
        for (auto& u : units) {
            E e = sim.b_->create_unit(u.def, u.id, u.pos, u.goal);
            for (auto& [s, v] : u.stats) *sim.b_->stat(e, s) = v;
            if (u.work >= 0)
                for (auto& [id, b] : by_id) if (id == u.work) sim.b_->assign(e, b);
        }
        for (auto& f : foods) sim.b_->create_food(f.id, f.pos, f.n);
        return sim;
    }

    /// A copy made through the backend's own serialization (Flecs JSON, EnTT snapshot).
    Sim native_roundtrip() const {
        Sim sim(d_, b_->native_roundtrip(), order_sensitive_);
        sim.tick = tick;
        sim.next_id = next_id;
        sim.rng = rng;
        return sim;
    }

    B& backend() { return *b_; }

    Rng rng;
    int64_t tick = 0;
    int32_t next_id = 1;

private:
    struct Writer {
        std::vector<uint8_t> bytes;
        template <class T> void put(const T& v) { const auto* p = reinterpret_cast<const uint8_t*>(&v); bytes.insert(bytes.end(), p, p + sizeof(T)); }
        void str(const std::string& s) { put(static_cast<int32_t>(s.size())); bytes.insert(bytes.end(), s.begin(), s.end()); }
    };
    struct Reader {
        const std::vector<uint8_t>& bytes;
        size_t at = 0;
        template <class T> void get(T& v) { std::memcpy(&v, bytes.data() + at, sizeof(T)); at += sizeof(T); }
        int32_t count() { int32_t n; get(n); return n; }
        std::string str() { const auto n = static_cast<size_t>(count()); std::string s(reinterpret_cast<const char*>(bytes.data() + at), n); at += n; return s; }
    };

    std::vector<E> sorted(Kind kind) const {
        auto list = b_->list(kind);
        std::sort(list.begin(), list.end(), [this](E a, E b) { return b_->sim_id(a) < b_->sim_id(b); });
        return list;
    }
    std::vector<E> ordered(Kind kind) const { return order_sensitive_ ? b_->list(kind) : sorted(kind); }

    void spawn_unit() {
        const auto def = static_cast<uint16_t>(rng.next(static_cast<int>(d_.units.size())));
        const Pos pos = random_pos();
        b_->create_unit(def, next_id++, pos, Goal{pos.x, pos.y});
    }
    void spawn_food(Pos pos) { b_->create_food(next_id++, pos, nutrition); }
    Pos random_pos() { const int x = rng.next(map_size); const int y = rng.next(map_size); return Pos{x, y}; }
    bool hungry(E u) const { const int64_t* h = hunger_ >= 0 ? b_->stat(u, hunger_) : nullptr; return h && *h < hungry_below; }
    const StatTemplate& template_of(E u) const {
        for (const auto& t : d_.units[b_->def(u)].stats) if (t.stat == hunger_) return t;
        return d_.units[b_->def(u)].stats.front();
    }
    static int distance(Pos a, Pos b) { return std::abs(a.x - b.x) + std::abs(a.y - b.y); }

    const Defs& d_;
    std::unique_ptr<B> b_;
    bool order_sensitive_;
    int hunger_;
};

} // namespace trial
