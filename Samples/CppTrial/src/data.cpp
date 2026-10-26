#include "data.hpp"

#include <cstdio>
#include <fstream>
#include <sstream>
#include <stdexcept>

namespace trial {

namespace {

std::vector<ModDef> read_mods(std::istream& in) {
    std::string word;
    size_t count = 0;
    in >> word >> count; // "mods N"
    std::vector<ModDef> mods(count);
    for (auto& m : mods) in >> m.path >> m.flat >> m.percent;
    return mods;
}

void expect_word(std::istream& in, const char* word) {
    std::string got;
    in >> got;
    if (got != word) throw std::runtime_error(std::string("expected `") + word + "`, got `" + got + "`");
}

} // namespace

int Defs::stat(const std::string& path) const {
    for (size_t i = 0; i < paths.size(); i++)
        if (paths[i] == path) return static_cast<int>(i);
    return -1;
}

const Rate* Defs::decay(int unit, int stat) const {
    for (const auto& r : units[static_cast<size_t>(unit)].decay)
        if (r.stat == stat) return &r;
    return nullptr;
}

Defs load_defs(const std::string& file) {
    std::ifstream in(file);
    if (!in) throw std::runtime_error("cannot open " + file);
    Defs d;
    size_t count = 0;

    expect_word(in, "stats");
    in >> count;
    for (size_t i = 0; i < count; i++) {
        std::string path;
        int need = 0;
        in >> path >> need;
        d.paths.push_back(path);
        d.is_need.push_back(need == 1);
    }
    d.stat_count = static_cast<int>(count);

    expect_word(in, "families");
    in >> count;
    d.families.resize(count);
    for (auto& f : d.families) {
        in >> f.key;
        f.mods = read_mods(in);
    }

    expect_word(in, "factions");
    in >> count;
    d.factions.resize(count);
    for (auto& f : d.factions) {
        in >> f.key >> f.parent;
        f.mods = read_mods(in);
    }

    expect_word(in, "units");
    in >> count;
    d.units.resize(count);
    for (auto& u : d.units) {
        in >> u.key >> u.faction;
        u.mods = read_mods(in);
        expect_word(in, "stats");
        size_t n = 0;
        in >> n;
        u.stats.resize(n);
        for (auto& s : u.stats) {
            int gauge = 0;
            in >> s.stat >> s.raw >> s.min >> s.max >> gauge;
            s.gauge = gauge == 1;
        }
        expect_word(in, "decay");
        in >> n;
        u.decay.resize(n);
        for (auto& r : u.decay) in >> r.stat >> r.amount >> r.every;
    }

    expect_word(in, "check2");
    in >> d.check2_faction >> d.check2_family >> d.check2_stat >> d.check2_other;

    expect_word(in, "oracle");
    in >> count;
    d.oracle.resize(count);
    for (auto& step : d.oracle) {
        size_t n = 0;
        in >> n;
        step.resize(n);
        for (auto& v : step) in >> v.instance >> v.path >> v.value;
    }

    expect_word(in, "checksum");
    std::string hexsum;
    in >> hexsum;
    d.csharp_checksum = std::stoull(hexsum, nullptr, 16);

    // Modifier-only paths (awareness...) get indexes after the instance stats.
    auto add = [&d](const std::vector<ModDef>& mods) {
        for (const auto& m : mods)
            if (d.stat(m.path) < 0) {
                d.paths.push_back(m.path);
                d.is_need.push_back(false);
            }
    };
    for (const auto& f : d.families) add(f.mods);
    for (const auto& f : d.factions) add(f.mods);
    for (const auto& u : d.units) add(u.mods);
    return d;
}

std::string hex(uint64_t value) {
    char buffer[17];
    std::snprintf(buffer, sizeof buffer, "%016llX", static_cast<unsigned long long>(value));
    return buffer;
}

} // namespace trial
