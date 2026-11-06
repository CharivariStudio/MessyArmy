using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// What a type holds through <c>shared</c> passes down (decisions 272, 287 and 331 to 333): its
/// blocks' includes and lines, and what its <c>while</c>s grant, held once by its companion, every
/// unit below pointing to it; the <c>while</c>s it holds run on the type, reading its own side; each
/// trait counts once; an average a type gains in play is taken while it's held.
/// </summary>
public sealed class SharedPassingTests
{
    // orc: the sage serene (70), the grunt raging (10), their faction tense on average (40). orc
    // holds `flag` from load, every orc's ease +5, and +2 from its own line; while tense, `riot`,
    // every orc's grit +10, and its grant's own +3. `riot`'s `while` reads serene on the faction,
    // never on the sage. The sage's own `while` reads `flag`, which it holds through its faction.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          shared: { average: [ calm.value ] }
          types:
            orc:
              is: brute
              traits: {}
              shared:
                include: [ flag ]
                modifiers: [ { stat: ease.value, flat: 2 } ]
                while:
                  - when: { has: tense }
                    grants: { include: [ riot ], modifiers: [ { stat: grit.value, flat: 3 } ] }
            elf: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit, ease SAGE ], calm: { stats: { value: { start: 70 DECAY } } }, while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } } ] } }
            grunt: { is: orc, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 10 } } } } }
            scout: { is: elf, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 70 } } } } }
        traits:
          types:
            flag: { modifiers: [ { stat: ease.value, flat: 5 } ] }
            riot:
              modifiers: [ { stat: grit.value, flat: 10 } ]
              while: [ { when: { has: serene }, grants: { include: [ looting ] } } ]
            looting: { modifiers: [ { stat: grit.value, flat: 20 } ] }
            calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 100, zones: { soft: { from: 0 }, hard: { from: 30 } } } } }
            ease: { stats: { value: { start: 80, max: 100 } } }
        """;

    // The sage starting at 80 and losing 2 a second: orc tense (45) until its average falls below 38, after 7 seconds.
    private const string Falling = ", decay: { amount: 2, every: 1s }";

    private static GameData Load(string sage = "", string decay = "", params (string Old, string New)[] changes)
    {
        var text = Text.Replace("SAGE", sage, StringComparison.Ordinal)
            .Replace(
                "start: 70 DECAY",
                decay.Length == 0 ? "start: 70" : $"start: 80{decay}",
                StringComparison.Ordinal
            );
        foreach (var (old, written) in changes)
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, written, StringComparison.Ordinal);
        }
        return TestSims.Load(text);
    }

    private static Sim New(GameData data, int threads = 1, params string[] units) => New(data, threads, 16_384, units);

    private static Sim New(GameData data, int threads, int rowsPerWorker, params string[] units)
    {
        var start = SimStart.Empty;
        foreach (var unit in units.Length == 0 ? ["sage", "grunt", "scout"] : units)
            start = start.Spawn(data.Find<UnitEntry>(unit), 1);
        return new Sim(1, data, start, threads, rowsPerWorker);
    }

    private static Entity First(Sim sim, GameData data, string unit)
    {
        using var units = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>(unit));
        foreach (var chunk in units)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                return chunk.Entities[0];
        }
        throw new InvalidOperationException($"No {unit}.");
    }

    // A stat's value as read, in sim units: 85 is 8_500.
    private static int Read(Sim sim, GameData data, string unit, string stat) =>
        sim.World.GetStat(First(sim, data, unit), sim.Content.KeyOf(data.Stat(new StatKey(stat, "value")))).Value;

    private static (int Ease, int Grit) Both(Sim sim, GameData data, string unit) =>
        (Read(sim, data, unit, "ease"), Read(sim, data, unit, "grit"));

    [Fact]
    public void What_a_type_holds_passes_down_to_every_unit_below_it_and_only_there()
    {
        var data = Load();
        using var sim = New(data);

        sim.Step();
        sim.Step();

        // ease: 80, flag +5 and the line +2 from the faction, the sage's own +1 reading flag (decision 272).
        // grit: 20, riot +10 and its grant's +3 while orc is tense; never looting, riot's own
        // `while` reading the faction, which isn't serene (decision 331).
        Assert.Equal((8_800, 3_300), Both(sim, data, "sage"));
        Assert.Equal((8_700, 3_300), Both(sim, data, "grunt"));
        Assert.Equal((8_000, 2_000), Both(sim, data, "scout")); // an elf: nothing of orc's
    }

    [Fact]
    public void A_shared_while_granting_only_lines_moves_every_unit_below_and_stops()
    {
        // Decision 332: only the sums change, no trait: every unit's stats computed again both ways.
        var data = Load(
            decay: Falling,
            changes: (
                "grants: { include: [ riot ], modifiers: [ { stat: grit.value, flat: 3 } ] }",
                "grants: { modifiers: [ { stat: grit.value, flat: 3 } ] }"
            )
        );
        using var sim = New(data);

        sim.Step();
        sim.Step();
        var tense = Read(sim, data, "grunt", "grit");
        for (var tick = 0; tick < 200; tick++)
            sim.Step();

        Assert.Equal((2_300, 2_000), (tense, Read(sim, data, "grunt", "grit")));
    }

    [Fact]
    public void A_units_while_reading_what_passes_down_follows_its_flips()
    {
        // The sage's `while` reads riot, which orc passes down while tense: +7 ease, then gone.
        var data = Load(
            decay: Falling,
            changes: (
                "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } } ]",
                "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } }, { when: { has: riot }, grants: { modifiers: [ { stat: ease.value, flat: 7 } ] } } ]"
            )
        );
        using var sim = New(data);

        sim.Step();
        sim.Step();
        var tense = Read(sim, data, "sage", "ease");
        for (var tick = 0; tick < 200; tick++)
            sim.Step();

        Assert.Equal((9_500, 8_800), (tense, Read(sim, data, "sage", "ease")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70)] // past one word of traits: the evaluation's other path
    public void A_unit_holding_a_trait_its_type_stops_passing_down_counts_its_own_again(int fillers)
    {
        // The sage gains riot itself while serene, and orc passes it down while tense: counted once
        // (decision 219); once orc's goes, the sage's own counts. riot's `while` runs on the sage
        // too, its own copy's: looting, +20.
        var data = Load(
            decay: Falling,
            changes:
            [
                (
                    "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } } ]",
                    "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } }, { when: { has: serene }, grants: { include: [ riot ] } } ]"
                ),
                (
                    "    ease: { stats: { value: { start: 80, max: 100 } } }",
                    "    ease: { stats: { value: { start: 80, max: 100 } } }"
                        + string.Concat(
                            ValueEnumerable.Range(0, fillers).Select(static i => $"\n    f{i}: {{}}").ToArray()
                        )
                ),
            ]
        );
        using var sim = New(data);
        Assert.Equal(fillers == 0 ? 1 : 2, sim.Content.Bits.Own.Words);

        sim.Step();
        sim.Step();
        var tense = Read(sim, data, "sage", "grit");
        for (var tick = 0; tick < 200; tick++)
            sim.Step();

        Assert.Equal((5_300, 5_000), (tense, Read(sim, data, "sage", "grit"))); // 20 + riot 10 (+3 while tense) + looting 20
    }

    [Fact]
    public void A_sections_shared_while_runs_on_each_type_of_the_section()
    {
        // Decision 285: the factions' own block is each faction's: orc tense, elf serene (its scout alone).
        var data = Load(
            changes: (
                "  shared: { average: [ calm.value ] }",
                "  shared: { average: [ calm.value ], while: [ { when: { has: tense }, grants: { modifiers: [ { stat: ease.value, flat: 4 } ] } } ] }"
            )
        );
        using var sim = New(data);

        sim.Step();
        sim.Step();

        Assert.Equal(
            (9_200, 9_100, 8_000),
            (Read(sim, data, "sage", "ease"), Read(sim, data, "grunt", "ease"), Read(sim, data, "scout", "ease"))
        );
    }

    [Fact]
    public void Once_its_units_read_what_passes_down_nothing_reads_as_flipped()
    {
        var data = Load();
        using var sim = New(data);
        var passed = new ulong[sim.Content.Companions.Passed.Words];
        var own = sim.Content.Companions.Live.Words;

        sim.Step();
        sim.Step();
        sim.World.GetWords(
            sim.Content.CompanionOf(data.Find<FactionEntry>("orc")),
            sim.Content.Companions.Passed,
            passed
        );

        Assert.True(TraitBits.Test(passed, data.Find<TraitEntry>("flag").Index)); // what passes down
        Assert.All(passed.AsSpan(own).ToArray(), static word => Assert.Equal(0UL, word)); // no flip, no sums' flag
    }

    [Fact]
    public void A_trait_a_unit_gains_itself_and_through_its_type_counts_once()
    {
        // The sage's own `while` grants `flag`, which orc passes down too: its +5 once (decision 219).
        var data = Load(
            changes: (
                "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } } ]",
                "while: [ { when: { has: flag }, grants: { modifiers: [ { stat: ease.value, flat: 1 } ] } }, { when: { has: serene }, grants: { include: [ flag ] } } ]"
            )
        );
        using var sim = New(data);

        sim.Step();
        sim.Step();

        Assert.Equal(8_800, Read(sim, data, "sage", "ease"));
    }

    [Fact]
    public void A_trait_held_both_as_its_own_and_through_its_type_counts_once()
    {
        var data = Load(sage: ", flag");
        using var sim = New(data);

        sim.Step();
        sim.Step();

        Assert.Equal(8_800, Read(sim, data, "sage", "ease")); // flag's +5 once (decision 219)
    }

    [Fact]
    public void A_shared_while_grants_while_it_holds_and_what_it_granted_goes_with_it()
    {
        var data = Load(decay: Falling);
        using var sim = New(data);

        sim.Step();
        sim.Step();
        var tense = Read(sim, data, "grunt", "grit");
        for (var tick = 0; tick < 200; tick++)
            sim.Step();

        Assert.Equal(3_300, tense);
        Assert.Equal(2_000, Read(sim, data, "grunt", "grit")); // riot and the grant's line gone
        Assert.Equal(8_700, Read(sim, data, "grunt", "ease")); // flag and the line from load stay
    }

    [Fact]
    public void A_trait_a_type_holds_runs_its_while_on_the_type()
    {
        // The faction serene on average: riot's `while` holds on it, looting reaching every orc.
        var data = Load(changes: ("- when: { has: tense }", "- when: { not: { has: raging } }"));
        using var sim = New(data, 1, "sage");

        sim.Step();
        sim.Step();

        Assert.Equal(5_300, Read(sim, data, "sage", "grit")); // 20 + riot 10 + its line 3 + looting 20
    }

    [Fact]
    public void A_type_with_no_unit_below_it_still_holds_its_traits_but_passes_nothing_down()
    {
        var data = Load();
        using var sim = New(data, 1, "scout");
        var live = new ulong[sim.Content.Companions.Live.Words];

        sim.Step();
        sim.World.GetWords(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), sim.Content.Companions.Live, live);

        Assert.True(TraitBits.Test(live, data.Find<TraitEntry>("flag").Index)); // its block's, held from the build (decision 333)
        Assert.Equal((8_000, 2_000), Both(sim, data, "scout")); // an elf: nothing of orc's
    }

    [Fact]
    public void A_type_never_gains_a_trait_declaring_stats_from_a_while_it_runs()
    {
        // Decision 288: riot's `while` grants `angry`, which declares a stat: on a type, its own,
        // from e1-0d: new at load, and never in orc's traits.
        var text = Text.Replace("SAGE", "", StringComparison.Ordinal)
            .Replace("start: 70 DECAY", "start: 70", StringComparison.Ordinal)
            .Replace(
                "while: [ { when: { has: serene }, grants: { include: [ looting ] } } ]",
                "while: [ { when: { has: tense }, grants: { include: [ angry ] } } ]",
                StringComparison.Ordinal
            )
            .Replace(
                "    looting:",
                "    angry: { stats: { value: { start: 1, max: 10 } } }\n    looting:",
                StringComparison.Ordinal
            );
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data!; // !: no error
        using var sim = New(data);
        var live = new ulong[sim.Content.Companions.Live.Words];

        sim.Step();
        sim.Step();
        sim.World.GetWords(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), sim.Content.Companions.Live, live);

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New
                && d.Subject == "a trait declaring stats granted on a type (a type's own stats, e1-0d, decision 288)"
        );
        Assert.True(TraitBits.Test(live, data.Find<TraitEntry>("riot").Index)); // granted while tense
        Assert.False(TraitBits.Test(live, data.Find<TraitEntry>("angry").Index));
    }

    [Fact]
    public void An_average_a_type_gains_in_play_is_taken_while_held()
    {
        // While tense, orc averages grit too: riot's +10 and the line's +3 on both its orcs.
        var data = Load(
            changes: (
                "grants: { include: [ riot ], modifiers: [ { stat: grit.value, flat: 3 } ] }",
                "grants: { include: [ riot ], average: [ grit.value ] }"
            )
        );
        using var tense = New(data);
        using var raging = New(data, 1, "grunt");
        var gauge = tense.Content.GaugeOf(data.Stat(new StatKey("grit", "value")));
        TemplateAverage Of(Sim sim) =>
            sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), gauge);

        for (var tick = 0; tick < 3; tick++)
        {
            tense.Step();
            raging.Step();
        }

        Assert.Equal((3_000, 2), (Of(tense).Value, Of(tense).Count));
        Assert.Equal(TemplateAverage.Empty, Of(raging)); // not tense: not held, no zone (decision 317)
    }

    [Theory]
    // A type-run `while` granting a trait declaring stats; a trait a type holds reading a threshold:
    // each new and kept, said by the loader, nothing the bake's builder refuses.
    [InlineData("grants: { include: [ angry ] }")]
    [InlineData("when: { stat: calm.value, at_least: 50 }")]
    public void What_a_type_cant_run_yet_and_keeps_still_bakes(string written)
    {
        var text = Text.Replace("SAGE", "", StringComparison.Ordinal)
            .Replace("start: 70 DECAY", "start: 70", StringComparison.Ordinal)
            .Replace(
                written.StartsWith("grants", StringComparison.Ordinal)
                    ? "grants: { include: [ looting ] }"
                    : "when: { has: serene }, grants: { include: [ looting ] }",
                written.StartsWith("grants", StringComparison.Ordinal)
                    ? written
                    : written + ", grants: { include: [ looting ] }",
                StringComparison.Ordinal
            )
            .Replace(
                "    looting:",
                "    angry: { stats: { value: { start: 1, max: 10 } } }\n    looting:",
                StringComparison.Ordinal
            );
        var loaded = GameData
            .Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"))
            .Data!; // !: no error

        Assert.Equal(loaded.Dump(), BakeTests.Baked(loaded).Dump());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void What_passes_down_is_the_same_on_any_number_of_threads(int threads)
    {
        // One row a worker: every pass split, each chunk part read up its type on its own worker.
        var data = Load(decay: Falling);
        using var sim = New(data, threads, 1);
        var rows = new List<(int, int, int)>();

        for (var tick = 0; tick < 150; tick++)
        {
            sim.Step();
            rows.Add(
                (Read(sim, data, "sage", "grit"), Read(sim, data, "grunt", "grit"), Read(sim, data, "sage", "ease"))
            );
        }

        using var single = New(data, 1);
        for (var tick = 0; tick < 150; tick++)
        {
            single.Step();
            Assert.Equal(
                (
                    Read(single, data, "sage", "grit"),
                    Read(single, data, "grunt", "grit"),
                    Read(single, data, "sage", "ease")
                ),
                rows[tick]
            );
        }
        Assert.True(threads == 1 || sim.Workers.SplitPasses > 0); // the passes did split
    }
}
