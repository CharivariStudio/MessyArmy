using Messy.Core.Defs;

namespace Messy.FlecsTrial;

/// <summary>
/// 4. Save, load, identical checksum. Reference: 1000 ticks without interruption. Then: save at
/// tick 500 with our own format and load (same order, then reversed), and with Flecs' own JSON.
/// Last, the trap: random draws in Flecs' iteration order instead of SimId order.
/// </summary>
public static class Check4SaveLoad
{
    private const ulong Seed = 20261026;
    private const int Half = 500, Full = 1000;

    public static Report Run(GameDefs defs)
    {
        var report = new Report("4. Save / load / checksum");

        var reference = Straight(defs, orderSensitive: false);
        var again = Straight(defs, orderSensitive: false);
        report.Expect(reference == again, "two uninterrupted runs give the same checksum");
        report.Note($"reference checksum after {Full} ticks: {reference:X16}");
        Checksum = reference;

        foreach (var reverse in new[] { false, true })
        {
            using var first = TrialSim.New(defs, Seed);
            for (var i = 0; i < Half; i++) first.Step();
            var before = first.Checksum();
            var orderBefore = first.IterationOrder(8);
            var data = first.Save();

            using var loaded = TrialSim.Load(defs, data, reverse);
            report.Expect(loaded.Checksum() == before, $"own save{(reverse ? ", reversed" : "")}: same checksum right after load");
            var orderAfter = loaded.IterationOrder(8);
            for (var i = Half; i < Full; i++) loaded.Step();
            var end = loaded.Checksum();
            report.Expect(end == reference, $"own save{(reverse ? ", reversed" : "")}: tick {Full} matches the reference ({end:X16})");
            report.Note($"own save{(reverse ? ", entities created in reverse" : "")}: {data.Length} bytes; " +
                        $"Flecs iteration order before {orderBefore} / after load {orderAfter}");
        }

        FlecsJson(defs, report, reference);

        // The trap: the same sim, but random draws follow Flecs' iteration order.
        var sensitive = Straight(defs, orderSensitive: true);
        using (var first = TrialSim.New(defs, Seed, orderSensitive: true))
        {
            for (var i = 0; i < Half; i++) first.Step();
            using var loaded = TrialSim.Load(defs, first.Save(), reverse: true, orderSensitive: true);
            for (var i = Half; i < Full; i++) loaded.Step();
            var end = loaded.Checksum();
            report.Note(end == sensitive
                ? "trap: draws in Flecs order still matched after a reversed load (layout happened to agree)"
                : "trap confirmed: with draws in Flecs order, a reversed load diverges from the uninterrupted run");
        }
        return report;
    }

    /// <summary>The reference checksum of the last run, to compare between the CLI and Godot.</summary>
    public static ulong Checksum { get; private set; }

    private static ulong Straight(GameDefs defs, bool orderSensitive)
    {
        using var sim = TrialSim.New(defs, Seed, orderSensitive);
        for (var i = 0; i < Full; i++) sim.Step();
        return sim.Checksum();
    }

    private static void FlecsJson(GameDefs defs, Report report, ulong reference)
    {
        try
        {
            using var first = TrialSim.New(defs, Seed);
            for (var i = 0; i < Half; i++) first.Step();
            var before = first.Checksum();
            var ids = first.FlecsIds();
            var json = first.ToFlecsJson();

            using var loaded = TrialSim.FromFlecsJson(defs, json, first);
            var after = loaded.Checksum();
            var sameIds = loaded.FlecsIds().All(kv => ids.TryGetValue(kv.Key, out var id) && id == kv.Value);
            for (var i = Half; i < Full; i++) loaded.Step();
            var end = loaded.Checksum();
            report.Note($"Flecs JSON: {json.Length} chars; checksum right after load {(after == before ? "same" : "DIFFERENT")}; " +
                        $"Flecs entity ids {(sameIds ? "kept" : "changed")}; tick {Full} " +
                        $"{(end == reference ? "matches" : "DIFFERS from")} the reference");
            report.Expect(end == reference, "Flecs JSON round trip continues identically");
        }
        catch (Exception e)
        {
            report.Fail("Flecs JSON round trip", e);
        }
    }
}
