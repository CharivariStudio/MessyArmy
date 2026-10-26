// Check 4, the same for both backends: save/load/checksum on the shared sim.
#pragma once

#include <exception>

#include "sim.hpp"

namespace trial {

template <class B>
Report check4(const Defs& defs, uint64_t& reference_out) {
    Report report{"4. Save / load / checksum"};
    constexpr uint64_t seed = 20261026;
    constexpr int half = 500, full = 1000;

    auto straight = [&](bool order_sensitive) {
        auto sim = Sim<B>::create(defs, seed, order_sensitive);
        for (int i = 0; i < full; i++) sim.step();
        return sim.checksum();
    };

    const uint64_t reference = straight(false);
    reference_out = reference;
    report.expect(reference == straight(false), "two uninterrupted runs give the same checksum");
    report.expect(reference == defs.csharp_checksum,
        "same checksum as the C# trial (" + hex(reference) + " vs C# " + hex(defs.csharp_checksum) + ")");
    report.note("reference checksum after 1000 ticks: " + hex(reference));

    for (bool reverse : {false, true}) {
        auto first = Sim<B>::create(defs, seed);
        for (int i = 0; i < half; i++) first.step();
        const uint64_t before = first.checksum();
        const std::string order_before = first.iteration_order(8);
        const auto data = first.save();
        auto loaded = Sim<B>::load(defs, data, reverse);
        const std::string label = reverse ? "own save, reversed" : "own save";
        report.expect(loaded.checksum() == before, label + ": same checksum right after load");
        const std::string order_after = loaded.iteration_order(8);
        for (int i = half; i < full; i++) loaded.step();
        report.expect(loaded.checksum() == reference, label + ": tick 1000 matches the reference");
        report.note(label + ": " + std::to_string(data.size()) + " bytes; iteration order before " + order_before +
                    " / after load " + order_after);
    }

    try {
        auto first = Sim<B>::create(defs, seed);
        for (int i = 0; i < half; i++) first.step();
        const uint64_t before = first.checksum();
        auto loaded = first.native_roundtrip();
        const uint64_t after = loaded.checksum();
        for (int i = half; i < full; i++) loaded.step();
        const uint64_t end = loaded.checksum();
        report.note(std::string("native serialization (") + B::native_name() + "): checksum right after load " +
                    (after == before ? "same" : "DIFFERENT") + "; tick 1000 " +
                    (end == reference ? "matches" : "DIFFERS from") + " the reference; " +
                    loaded.backend().native_notes());
        report.expect(end == reference, std::string(B::native_name()) + " round trip continues identically");
    } catch (const std::exception& e) {
        report.expect(false, std::string(B::native_name()) + " round trip: " + e.what());
    }

    const uint64_t sensitive = straight(true);
    auto first = Sim<B>::create(defs, seed, true);
    for (int i = 0; i < half; i++) first.step();
    auto loaded = Sim<B>::load(defs, first.save(), true, true);
    for (int i = half; i < full; i++) loaded.step();
    report.note(loaded.checksum() == sensitive
        ? "trap: draws in library order still matched after a reversed load (layout happened to agree)"
        : "trap confirmed: with draws in library order, a reversed load diverges from the uninterrupted run");
    return report;
}

} // namespace trial
