using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// A type's own stats (decisions 288 and 334 to 336): a stat a type holds through <c>shared</c> is
/// the columns a unit's is, on its companion, computed by the type-stats pass: its start, decay and
/// limits, its chain's lines up to the next level owning it, the units below never getting them
/// (332), its zone and that zone's traits, read by the <c>while</c>s on the type and at a template's
/// scope (336); it replaces its average, the level above counting it (335); gained and lost in
/// play; a game's trait a type holds as one baked there (289).
/// </summary>
public sealed class TypeStatsTests
{
    // orc owns morale from its `shared` include, started at 60, +5 from its own line and +1 from
    // brute's: 66, high. Its grunts hold their own (30, low: +3 from the zone, 33), which neither
    // line reaches; elf owns none, so brute's +1 reaches its scouts (71). Every family averages
    // morale by templates: brute's parts are orc's own value and elf's average.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          shared: { average: [ morale.value ] }
          types:
            brute: { traits: { BRUTE }, shared: { modifiers: [ { stat: morale.value, flat: 1 } ] } }
        factions:
          types:
            orc:
              is: brute
              traits: {}
              shared:
                include: [ morale ]
                morale: { stats: { value: { start: 60 DECAY } } }
                modifiers: [ { stat: morale.value, flat: 5 } ]
                ORC
            elf: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ morale ], morale: { stats: { value: { start: 30 } } } GRUNT } }
            scout: { is: elf, traits: { include: [ morale ], morale: { stats: { value: { start: 70 } } } } }
        traits:
          types:
            morale:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    low: { from: 0, modifiers: [ { stat: morale.value, flat: 3 } ] }
                    high: { from: 50 }
            rally: { modifiers: [ { stat: morale.value, flat: 20 } ] }
            cheer: {}
            PRIDE
        """;

    private const int Low = 0;
    private const int High = 1;

    // Text with each token replaced as given, the rest written as nothing; each change's old text once.
    private static GameData Load(params (string Old, string New)[] changes)
    {
        var text = Text;
        foreach (var (old, written) in changes)
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, written, StringComparison.Ordinal);
        }
        foreach (var token in new[] { " BRUTE ", " DECAY", "GRUNT ", "PRIDE" })
        {
            var blank = token.StartsWith(' ') && token.EndsWith(' ') ? " " : "";
            text = text.Replace(token, blank, StringComparison.Ordinal);
        }
        text = text.Replace("        ORC\n", "", StringComparison.Ordinal);
        return TestSims.Load(text);
    }

    private static Sim New(GameData data, int grunts = 2, int scouts = 2, int threads = 1, int rowsPerWorker = 16_384)
    {
        var start = SimStart.Empty;
        if (grunts > 0)
            start = start.Spawn(data.Find<UnitEntry>("grunt"), grunts);
        if (scouts > 0)
            start = start.Spawn(data.Find<UnitEntry>("scout"), scouts);
        return new Sim(1, data, start, threads, rowsPerWorker);
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    private static Entity Stat(Sim sim, GameData data, string trait) =>
        sim.Content.KeyOf(data.Stat(new StatKey(trait, "value")));

    private static Entity Orc(Sim sim, GameData data) => sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

    // orc's own stat as read, in sim units: 66 is 6_600.
    private static int Own(Sim sim, GameData data, string trait = "morale") =>
        sim.World.GetStat(Orc(sim, data), Stat(sim, data, trait)).Value;

    private static int Zone(Sim sim, GameData data, Entity companion, string trait = "morale") =>
        sim.World.Get<GaugeZone>(companion, sim.Content.GaugeOf(data.Stat(new StatKey(trait, "value")))).Index;

    // Every unit of a unit type, in its chunk's order.
    private static List<Entity> Units(Sim sim, GameData data, string unit)
    {
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>(unit));
        var units = new List<Entity>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        foreach (var chunk in query)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                units.AddRange(chunk.Entities.ToArray());
        }
        return units;
    }

    private static int Read(Sim sim, GameData data, string unit, string trait = "morale") =>
        sim.World.GetStat(Units(sim, data, unit)[0], Stat(sim, data, trait)).Value;

    private static bool Has(Sim sim, GameData data, string unit, string trait)
    {
        var own = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(Units(sim, data, unit)[0], sim.Content.Bits.Own, own);
        return TraitBits.Test(own, data.Find<TraitEntry>(trait).Index);
    }

    private static TemplateZoneChanged Changed(Entity template, int gauge, int from, int to) =>
        new(template, new GaugeRef(gauge), new ZoneRef(from), new ZoneRef(to));

    // Each tick's templates' zone changes, read as a system does.
    private sealed class Changes(SystemSetup setup) : ISystem
    {
        private readonly EventReader<TemplateZoneChanged> _reader = setup.Events<TemplateZoneChanged>();

        public List<TemplateZoneChanged> Seen { get; } = [];

        public void Run(in Tick tick) => Seen.AddRange(_reader.Read());
    }

    [Fact]
    public void A_types_own_stat_is_on_its_companion_with_its_chains_lines_the_units_below_never_getting_them()
    {
        var data = Load();
        using var sim = New(data);

        sim.Step();

        Assert.Equal(6_600, Own(sim, data)); // 60, its own +5 and brute's +1 (decision 332)
        Assert.Equal(3_300, Read(sim, data, "grunt")); // its own 30, +3 from its zone: none of orc's or brute's lines
        Assert.Equal(7_100, Read(sim, data, "scout")); // elf owns none: brute's +1 reaches it
        Assert.False(
            sim.World.Has<StatValue>(sim.Content.CompanionOf(data.Find<FactionEntry>("elf")), Stat(sim, data, "morale"))
        );
        Assert.True(sim.World.Has<TypeOwnStats>(Orc(sim, data)));
    }

    [Fact]
    public void A_types_own_stat_tuned_in_its_shared_block_bakes_to_the_same_data()
    {
        // Decisions 288 and 334: orc's `shared` tunes `morale`, which the builder takes as the load does.
        var loaded = Load();
        var baked = BakeTests.Baked(loaded);

        Assert.Equal(loaded.Dump(), baked.Dump());
        using var sim = New(baked);
        sim.Step();
        Assert.Equal(6_600, Own(sim, baked));
    }

    [Fact]
    public void A_types_own_stat_decays_within_its_limits()
    {
        var data = Load((" DECAY", ", decay: { amount: 10, every: 1s }"));
        using var sim = New(data);
        var morale = Stat(sim, data, "morale");

        Steps(sim, 20);
        var second = (
            sim.World.Get<StatValue>(Orc(sim, data), morale).Value,
            Own(sim, data),
            Zone(sim, data, Orc(sim, data))
        );
        Steps(sim, 120);

        Assert.Equal((5_000, 5_600, High), second); // 10 a second, from 60
        Assert.Equal(0, sim.World.Get<StatValue>(Orc(sim, data), morale).Value); // never below its min
        Assert.Equal(900, Own(sim, data)); // 0, +6 from the lines, +3 from its own zone, low
        Assert.Equal(Low, Zone(sim, data, Orc(sim, data)));

        var capped = Load(("flat: 5 }", "flat: 50 }"));
        using var high = New(capped);
        high.Step();
        Assert.Equal(10_000, Own(high, capped)); // 60 + 51, within its max
    }

    [Fact]
    public void A_types_own_zone_is_placed_published_and_read_at_its_scope_never_flowing_down()
    {
        // Decision 247's rule: a grunt's unscoped `has: high` reads its own zone (low).
        var data = Load(
            (
                "GRUNT ",
                ", while: [ { when: { has: high, scope: faction }, grants: { include: [ cheer ] } }, { when: { has: high }, grants: { include: [ rally ] } } ] "
            )
        );
        using var sim = New(data);
        Changes? changes = null;
        sim.Add(setup => changes = new Changes(setup));

        sim.Step();
        sim.Step();

        Assert.Equal(High, Zone(sim, data, Orc(sim, data)));
        Assert.Equal(
            [Changed(Orc(sim, data), 0, -1, High)],
            changes!.Seen.AsValueEnumerable().Where(c => c.Template == Orc(sim, data)).ToArray()
        ); // !: Add ran the factory
        Assert.True(Has(sim, data, "grunt", "cheer"));
        Assert.False(Has(sim, data, "grunt", "rally"));
    }

    [Fact]
    public void A_types_own_zones_traits_act_on_the_type()
    {
        var data = Load(("start: 60 DECAY", "start: 30"));
        using var sim = New(data);

        sim.Step();

        Assert.Equal(Low, Zone(sim, data, Orc(sim, data)));
        Assert.Equal(3_900, Own(sim, data)); // 30, +6 from the lines, +3 from low
        Assert.Equal(3_300, Read(sim, data, "grunt")); // its own zone's +3 only, never orc's
    }

    [Fact]
    public void A_shared_while_reads_the_types_own_zone_its_grant_acting_on_the_type()
    {
        // orc low: `rally` on orc, +20 on its own morale; passed down (a grunt's `has: rally`), its
        // modifier never reaching the grunts, whose morale orc's owning stops (decision 332).
        var data = Load(
            ("start: 60 DECAY", "start: 20"),
            ("        ORC\n", "        while: [ { when: { has: low }, grants: { include: [ rally ] } } ]\n"),
            ("GRUNT ", ", while: [ { when: { has: rally }, grants: { include: [ cheer ] } } ] ")
        );
        using var sim = New(data);

        Steps(sim, 3);

        Assert.Equal(4_900, Own(sim, data)); // 20, +6 from the lines, +3 from low, +20 from rally
        Assert.Equal(Low, Zone(sim, data, Orc(sim, data)));
        Assert.True(Has(sim, data, "grunt", "cheer"));
        Assert.Equal(3_300, Read(sim, data, "grunt"));
    }

    [Theory]
    // Decision 336: orc's own 66; elf's average of its scouts, 71.
    [InlineData("{ stat: morale.value, at_least: 68, scope: faction }", false, true)]
    [InlineData("{ stat: morale.value, below: 68, scope: faction }", true, false)]
    [InlineData("{ stat: morale.value, at_least: 60, scope: faction }", true, true)]
    public void A_threshold_at_a_templates_scope_reads_its_own_stat_or_its_average(string when, bool grunt, bool scout)
    {
        var data = Load((" BRUTE ", $" while: [ {{ when: {when}, grants: {{ include: [ cheer ] }} }} ] "));
        using var sim = New(data);

        Steps(sim, 2);

        Assert.Equal(grunt, Has(sim, data, "grunt", "cheer"));
        Assert.Equal(scout, Has(sim, data, "scout", "cheer"));
        // A threshold read only at a template's scope is the type-stats pass's: never a unit's own bit.
        var threshold = Assert.Single(sim.Content.Thresholds);
        Assert.False(threshold.Units);
        var own = new ulong[sim.Content.Bits.Own.Words];
        foreach (var unit in Units(sim, data, "grunt").AsValueEnumerable().Concat(Units(sim, data, "scout")))
        {
            sim.World.GetWords(unit, sim.Content.Bits.Own, own);
            Assert.False(TraitBits.Test(own, threshold.Bit));
        }
    }

    [Fact]
    public void A_types_own_stat_replaces_its_average_the_level_above_counting_its_value()
    {
        var data = Load();
        using var sim = New(data);
        var gauge = sim.Content.GaugeOf(data.Stat(new StatKey("morale", "value")));

        Steps(sim, 2); // the scouts' +1 from brute in the averages from the second tick (decision 332)

        var brute = sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")), gauge);
        Assert.Equal((6_850, High), (brute.Value, brute.Zone.Index)); // (66 + 71) / 2: orc's own value, elf's average (decision 335)
        Assert.False(sim.World.Has<TemplateAverage>(Orc(sim, data), gauge));
        Assert.DoesNotContain(sim.Content.Averages, a => a.Companion == Orc(sim, data));
    }

    [Fact]
    public void A_types_own_stat_gained_in_play_starts_when_gained_and_leaves_its_zone_when_lost()
    {
        // While orc is high it holds `pride`, its own stat from 40, losing 10 a second.
        var data = Load(
            ("        ORC\n", "        while: [ { when: { has: high }, grants: { include: [ pride ] } } ]\n"),
            (
                "PRIDE",
                "pride: { stats: { value: { start: 40, max: 100, decay: { amount: 10, every: 1s }, zones: { meek: { from: 0 }, proud: { from: 20 } } } } }"
            )
        );
        using var sim = New(data);
        Changes? changes = null;
        sim.Add(setup => changes = new Changes(setup));
        var orc = Orc(sim, data);
        var morale = Stat(sim, data, "morale");
        var pride = Stat(sim, data, "pride");
        var proud = sim.Content.GaugeOf(data.Stat(new StatKey("pride", "value")));
        var gauge = Array.IndexOf([.. sim.Content.GaugeInfos.AsValueEnumerable().Select(static g => g.Gauge)], proud);

        Steps(sim, 21); // gained on the first tick, held from the second: 20 ticks of decay
        var held = (Own(sim, data, "pride"), Zone(sim, data, orc, "pride"));
        sim.World.Set(orc, morale, new StatValue { Value = 1_000 }); // low: `pride` lost
        Steps(sim, 3);
        var lost = Zone(sim, data, orc, "pride");
        sim.World.Set(orc, morale, new StatValue { Value = 6_000 }); // high again
        Steps(sim, 3);

        Assert.Equal((3_000, 1), held);
        Assert.Equal(-1, lost);
        Assert.Equal(
            [Changed(orc, gauge, -1, 1), Changed(orc, gauge, 1, -1), Changed(orc, gauge, -1, 1)],
            changes!.Seen.AsValueEnumerable().Where(c => c.Template == orc && c.Gauge.Index == gauge).ToArray() // !: Add ran the factory
        );
        Assert.Equal(3_900, sim.World.Get<StatValue>(orc, pride).Value); // from its start again the tick it's granted, then two ticks of decay
        Assert.False(sim.World.Has<StatValue>(Units(sim, data, "grunt")[0], pride));
    }

    [Fact]
    public void A_game_trait_a_type_holds_as_one_is_baked_on_its_companion_its_stats_the_types_own()
    {
        // Decision 289: `moods` (the test game's) in orc's `shared`; a scout holds its own joy.
        var data = Load(
            ("        ORC\n", "        moods: { joy: { start: 40, decay: { amount: 10, every: 1s } } }\n"),
            (
                "scout: { is: elf, traits: { include: [ morale ],",
                "scout: { is: elf, traits: { moods: { joy: { start: 10 } }, include: [ morale ],"
            )
        );
        var (joy, _) = Assert.Single(data.Entry(data.Find<UnitEntry>("scout")).Traits.Keyed<MoodData>().ToArray());
        using var sim = New(data);
        var key = sim.Content.KeyOf(joy);

        Steps(sim, 20);

        Assert.Equal(3_000, sim.World.Get<StatValue>(Orc(sim, data), key).Value); // 40, a second of decay
        Assert.Equal(1_000, sim.World.Get<StatValue>(Units(sim, data, "scout")[0], key).Value); // its own
        Assert.False(sim.World.Has<StatValue>(Units(sim, data, "grunt")[0], key));
    }

    [Fact]
    public void A_game_traits_key_a_type_holds_twice_is_its_nearest_blocks()
    {
        // Every faction's `shared` writes joy at 10, orc's own at 40: orc's wins; elf has the section's.
        var data = Load(
            ("        ORC\n", "        moods: { joy: { start: 40 } }\n"),
            ("factions:\n  types:", "factions:\n  shared: { moods: { joy: { start: 10 } } }\n  types:"),
            (
                "scout: { is: elf, traits: { include: [ morale ],",
                "scout: { is: elf, traits: { moods: { joy: { start: 10 } }, include: [ morale ],"
            )
        );
        var (joy, _) = Assert.Single(data.Entry(data.Find<UnitEntry>("scout")).Traits.Keyed<MoodData>().ToArray());
        using var sim = New(data);
        var key = sim.Content.KeyOf(joy);
        var elf = sim.Content.CompanionOf(data.Find<FactionEntry>("elf"));

        Assert.Equal(
            (4_000, 1_000),
            (sim.World.Get<StatValue>(Orc(sim, data), key).Value, sim.World.Get<StatValue>(elf, key).Value)
        );
    }

    [Theory]
    // orc owns morale while its calm average is serene, until tick 61, or from then, while tense.
    [InlineData("serene", true)]
    [InlineData("tense", false)]
    public void A_trait_held_both_ways_counts_where_its_stat_lives_as_the_types_owning_changes(
        string zone,
        bool ownedFirst
    )
    {
        // `rally`, which orc holds through `shared` and every grunt gains itself: while orc owns
        // morale, on orc's own and on each grunt's own once each; while it doesn't, orc's +5 and
        // `rally` pass down, `rally` counting once on a grunt.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc:
                  is: brute
                  traits: {}
                  shared:
                    average: [ { stat: calm.value, by: units } ]
                    include: [ rally ]
                    modifiers: [ { stat: morale.value, flat: 5 } ]
                    while: [ { when: { has: ZONE }, grants: { include: [ morale ] } } ]
            units:
              types:
                grunt: { is: orc, traits: { include: [ calm, morale ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } }, morale: { stats: { value: { start: 30 } } }, while: [ { when: { min: raging }, grants: { include: [ rally ] } } ] } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                morale: { stats: { value: { start: 50, max: 100 } } }
                rally: { modifiers: [ { stat: morale.value, flat: 20 } ] }
            """.Replace("ZONE", zone, StringComparison.Ordinal)
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 3));
        string Grunts() =>
            string.Join(
                ' ',
                Units(sim, data, "grunt")
                    .AsValueEnumerable()
                    .Select(u => sim.World.GetStat(u, Stat(sim, data, "morale")).Value)
                    .ToArray()
            );

        Steps(sim, 50);
        var first = (sim.World.Get<StatEvery>(Orc(sim, data), Stat(sim, data, "morale")).Value != 0, Grunts());
        Steps(sim, 20);
        var then = (sim.World.Get<StatEvery>(Orc(sim, data), Stat(sim, data, "morale")).Value != 0, Grunts());

        // Owned: orc 50, +5, +20; a grunt 30, its own rally's +20. Not: a grunt 30, orc's +5 and rally's +20.
        var owning = (true, "5000 5000 5000");
        var passing = (false, "5500 5500 5500");
        Assert.Equal(ownedFirst ? owning : passing, first);
        Assert.Equal(ownedFirst ? passing : owning, then);
        if (!ownedFirst)
            Assert.Equal(7_500, Own(sim, data));
    }

    [Theory]
    // Decision 335: counting templates, brute's part is orc's own value, though no unit holds
    // morale; counting units, it has nothing to average (decision 310).
    [InlineData("morale.value", false)]
    [InlineData("{ stat: morale.value, by: units }", true)]
    public void An_average_over_a_types_own_stat_counts_it_by_templates_only(string line, bool warned)
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    $$"""
                    sim: { ticks_per_second: 20 }
                    families: { shared: { average: [ {{line}} ] }, types: { brute: { traits: {} } } }
                    factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ] } } } }
                    units: { types: { grunt: { is: orc, traits: {} } } }
                    traits: { types: { morale: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0 }, high: { from: 50 } } } } } } }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Equal(
            warned,
            load.Diagnostics.AsValueEnumerable()
                .Any(static d =>
                    d.Severity == Severity.Warning
                    && d.Message.Contains("there's nothing to average (decision 310)", StringComparison.Ordinal)
                )
        );
    }

    [Theory]
    // Decision 331's carrier, as a type's own block (decision 335): by templates a type below owning
    // the stat is a part; by units, none is there.
    [InlineData("morale.value", false)]
    [InlineData("{ stat: morale.value, by: units }", true)]
    public void An_average_a_trait_a_type_holds_writes_counts_a_types_own_stat_by_templates_only(
        string line,
        bool warned
    )
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    $$"""
                    sim: { ticks_per_second: 20 }
                    families: { types: { brute: { traits: {}, shared: { include: [ rally ] } } } }
                    factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ] } } } }
                    units: { types: { grunt: { is: orc, traits: {} } } }
                    traits: { types: { rally: { average: [ {{line}} ] }, morale: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0 }, high: { from: 50 } } } } } } }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Equal(
            warned,
            load.Diagnostics.AsValueEnumerable()
                .Any(static d =>
                    d.Severity == Severity.Warning
                    && d.Message.Contains("there's nothing to average (decision 310)", StringComparison.Ordinal)
                )
        );
        if (warned)
            return;
        var data = load.Data!; // !: no error
        Assert.Contains(
            data.AveragesOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index),
            a => a.Stat == data.Stat(new StatKey("morale", "value")).Index
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1));
        sim.Step();
        sim.Step();
        Assert.Equal(
            5_000,
            sim.World.Get<TemplateAverage>(
                sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")),
                sim.Content.GaugeOf(data.Stat(new StatKey("morale", "value")))
            ).Value
        );
    }

    [Fact]
    public void A_type_ceasing_to_own_a_stat_marks_the_units_whose_own_trait_now_passes_down()
    {
        // orc owns morale while its calm average (by units) is serene: the grunts stay at 70, the
        // sages fall from 52, below 58 on average on tick 121, no unit changing zone then. A grunt's
        // own `rally` counts on it while orc owns morale; after, orc's passes down, its own skipped:
        // only the flip of what reaches the units says so, the units' rows marked by it.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc:
                  is: brute
                  traits: {}
                  shared:
                    average: [ { stat: calm.value, by: units } ]
                    include: [ rally ]
                    modifiers: [ { stat: morale.value, flat: 5 } ]
                    while: [ { when: { has: serene }, grants: { include: [ morale ] } } ]
            units:
              types:
                grunt: { is: orc, traits: { include: [ calm, morale ], calm: { stats: { value: { start: 70 } } }, morale: { stats: { value: { start: 30 } } }, while: [ { when: { min: raging }, grants: { include: [ rally ] } } ] } }
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 52, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                morale: { stats: { value: { start: 50, max: 100 } } }
                rally: { modifiers: [ { stat: morale.value, flat: 20 } ] }
            """
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 3).Spawn(data.Find<UnitEntry>("sage"), 3)
        );

        Steps(sim, 110);
        var owned = Read(sim, data, "grunt");
        Steps(sim, 20);

        Assert.Equal(5_000, owned); // 30, its own rally's +20
        Assert.Equal(5_500, Read(sim, data, "grunt")); // 30, +5 and rally's +20 from orc, its own not again
    }

    [Fact]
    public void A_types_own_stats_are_the_same_on_one_thread_and_four()
    {
        var data = Load(
            (" DECAY", ", decay: { amount: 10, every: 1s }"),
            ("        ORC\n", "        while: [ { when: { has: low }, grants: { include: [ rally ] } } ]\n"),
            (
                " BRUTE ",
                " while: [ { when: { stat: morale.value, below: 40, scope: faction }, grants: { include: [ cheer ] } } ] "
            )
        );
        (int, int, int, bool, int) Run(int threads)
        {
            using var sim = New(data, grunts: 40, scouts: 40, threads, rowsPerWorker: 1);
            Steps(sim, 120);
            var brute = sim.World.Get<TemplateAverage>(
                sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")),
                sim.Content.GaugeOf(data.Stat(new StatKey("morale", "value")))
            );
            return (
                Own(sim, data),
                Zone(sim, data, Orc(sim, data)),
                Read(sim, data, "grunt"),
                Has(sim, data, "grunt", "cheer"),
                brute.Value
            );
        }

        var one = Run(1);

        // Decayed to 0: low, +6 from the lines, +3 from low, +20 from rally; brute: (29 + 71) / 2.
        Assert.Equal((2_900, Low, 3_300, true, 5_000), one);
        Assert.Equal(one, Run(4));
    }

    [Fact]
    public void A_line_acts_on_the_nearest_level_owning_its_stat()
    {
        // brute owns morale too, from 40: its +1 acts on its own, never on orc's below it nor on the
        // scouts; its average of morale replaced by its own (decision 335).
        var data = Load(
            (
                "shared: { modifiers: [ { stat: morale.value, flat: 1 } ] }",
                "shared: { include: [ morale ], morale: { stats: { value: { start: 40 } } }, modifiers: [ { stat: morale.value, flat: 1 } ] }"
            )
        );
        using var sim = New(data);
        var brute = sim.Content.CompanionOf(data.Find<FamilyEntry>("brute"));
        var morale = Stat(sim, data, "morale");

        Steps(sim, 2);

        Assert.Equal((4_400, 6_500), (sim.World.GetStat(brute, morale).Value, Own(sim, data))); // brute: 40, +1, +3 from low
        Assert.Equal((3_300, 7_000), (Read(sim, data, "grunt"), Read(sim, data, "scout")));
        Assert.False(
            sim.World.Has<TemplateAverage>(brute, sim.Content.GaugeOf(data.Stat(new StatKey("morale", "value"))))
        );
    }

    [Fact]
    public void A_sections_shared_line_acts_on_each_type_owning_its_stat_once()
    {
        // Every faction's `shared` +2: on orc's own morale, never its grunts'; to elf's scouts.
        var data = Load(
            ("factions:\n  types:", "factions:\n  shared: { modifiers: [ { stat: morale.value, flat: 2 } ] }\n  types:")
        );
        using var sim = New(data);

        Steps(sim, 2);

        Assert.Equal((6_800, 3_300, 7_300), (Own(sim, data), Read(sim, data, "grunt"), Read(sim, data, "scout")));
    }

    [Fact]
    public void A_threshold_on_a_templates_value_keeps_its_margin()
    {
        // orc's own from 66, losing 1 a second: at least 65 holds until below 62 (decision 217's margin).
        var data = Load(
            (" DECAY", ", decay: { amount: 1, every: 1s }"),
            (
                "GRUNT ",
                ", while: [ { when: { stat: morale.value, at_least: 65, margin: 3, scope: faction }, grants: { include: [ cheer ] } } ] "
            )
        );
        using var sim = New(data);

        Steps(sim, 40); // 64
        var past = Has(sim, data, "grunt", "cheer");
        Steps(sim, 50); // 61.5

        Assert.True(past);
        Assert.False(Has(sim, data, "grunt", "cheer"));
    }

    [Fact]
    public void A_holding_whiles_grant_line_acts_on_the_types_own_stat()
    {
        var data = Load(
            (
                "        ORC\n",
                "        while: [ { when: { has: high }, grants: { modifiers: [ { stat: morale.value, flat: 7 } ] } } ]\n"
            )
        );
        using var sim = New(data);

        Steps(sim, 2);

        Assert.Equal(7_300, Own(sim, data)); // 66, +7 while high
        Assert.Equal(3_300, Read(sim, data, "grunt")); // never the grunts'
    }

    [Fact]
    public void A_threshold_on_a_types_own_stat_it_doesnt_hold_now_is_false()
    {
        // Decision 336: pride gained while orc is high; a grunt reads it at its faction's scope.
        var data = Load(
            ("        ORC\n", "        while: [ { when: { has: high }, grants: { include: [ pride ] } } ]\n"),
            ("PRIDE", "pride: { stats: { value: { start: 40, max: 100 } } }"),
            (
                "GRUNT ",
                ", while: [ { when: { stat: pride.value, at_least: 30, scope: faction }, grants: { include: [ cheer ] } } ] "
            )
        );
        using var sim = New(data);
        var orc = Orc(sim, data);

        Steps(sim, 3);
        var held = Has(sim, data, "grunt", "cheer");
        sim.World.Set(orc, Stat(sim, data, "morale"), new StatValue { Value = 1_000 }); // low: pride lost
        Steps(sim, 3);

        Assert.True(held);
        Assert.False(Has(sim, data, "grunt", "cheer"));
        Assert.Equal(0, sim.World.Get<StatEvery>(orc, Stat(sim, data, "pride")).Value); // not computed: it starts again when gained
    }

    [Fact]
    public void A_stat_a_type_holds_from_load_and_may_gain_is_held_from_load()
    {
        // morale from orc's `include`, and from its `while` while low: held either way, high or low.
        var data = Load(
            ("        ORC\n", "        while: [ { when: { has: low }, grants: { include: [ morale ] } } ]\n")
        );
        using var sim = New(data);

        Steps(sim, 2);

        Assert.Equal((6_600, High), (Own(sim, data), Zone(sim, data, Orc(sim, data))));
    }

    [Fact]
    public void A_types_tree_shows_its_own_stat_and_marks_what_doesnt_act_where_its_shown()
    {
        var data = Load();
        var orc = data.TraitTree("factions", "orc")!; // !: orc is there
        var grunt = data.TraitTree("units", "grunt")!;
        var scout = data.TraitTree("units", "scout")!;

        // At orc: its own morale, brute's average of it not taken (decision 335), brute's +1 on it.
        Assert.Contains(orc, static l => l is { Text: "own stat: morale.value", Source: "morale", Replaced: false });
        Assert.Contains(orc, static l => l is { Text: "average: morale.value", Replaced: true });
        Assert.Contains(orc, static l => l is { Text: "modifiers: { stat: morale.value, flat: 1 }", Replaced: false });
        // At a grunt: orc's tune and both lines act on orc's own (decisions 332 and 334); its average its own.
        Assert.Contains(grunt, static l => l is { Text: "morale.stats.value.start: 60", Replaced: true });
        Assert.Contains(grunt, static l => l is { Text: "modifiers: { stat: morale.value, flat: 5 }", Replaced: true });
        Assert.Contains(grunt, static l => l is { Text: "modifiers: { stat: morale.value, flat: 1 }", Replaced: true });
        Assert.Contains(grunt, static l => l is { Text: "average: morale.value", Replaced: false });
        Assert.DoesNotContain(grunt, static l => l.Text.StartsWith("own stat", StringComparison.Ordinal));
        // At a scout: no level of its chain owns morale, brute's +1 reaches it.
        Assert.Contains(
            scout,
            static l => l is { Text: "modifiers: { stat: morale.value, flat: 1 }", Replaced: false }
        );
    }

    [Fact]
    public void A_templates_traits_in_play_show_each_own_stat_as_read_with_its_zone()
    {
        var data = Load(
            ("        ORC\n", "        while: [ { when: { has: high }, grants: { include: [ pride ] } } ]\n"),
            ("PRIDE", "pride: { stats: { value: { start: 40, max: 100 } } }")
        );
        using var sim = New(data);
        (string, string)[] Own() =>
            [
                .. sim.TemplateTraitsOf("factions", "orc")!
                    .AsValueEnumerable()
                    .Where(static l => l.Source.StartsWith("own ", StringComparison.Ordinal))
                    .Select(static l => (l.Text, l.Source)),
            ];

        var before = Own();
        sim.Step();

        Assert.Equal([("morale.value: 60", "own morale.value"), ("pride.value: not held", "own pride.value")], before);
        Assert.Equal([("high", "own morale.value, 66"), ("pride.value: 40", "own pride.value")], Own());
    }

    [Fact]
    public void A_shared_tune_of_a_trait_its_block_doesnt_include_is_left_out_with_a_warning()
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("include: [ morale ]\n", "include: []\n", StringComparison.Ordinal)
                        .Replace(" BRUTE ", " ", StringComparison.Ordinal)
                        .Replace(" DECAY", "", StringComparison.Ordinal)
                        .Replace("GRUNT ", "", StringComparison.Ordinal)
                        .Replace("PRIDE", "", StringComparison.Ordinal)
                        .Replace("        ORC\n", "", StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.Warning
                && d.Message.StartsWith(
                    "`morale` isn't included in this `shared` block: this tune of `morale.value` doesn't bind",
                    StringComparison.Ordinal
                )
        );
        Assert.Empty(load.Data!.OwnStatsOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)); // !: no error
    }

    // Orc's `shared` includes `shared` as written, its own tune of morale gone; `PRIDE` the traits they name.
    private static (string Old, string New)[] Holding(string shared, string traits) =>
        [
            ("include: [ morale ]\n        morale: { stats: { value: { start: 60 DECAY } } }\n", $"{shared}\n"),
            ("PRIDE", traits),
        ];

    [Theory]
    // Decision 283: a bundle's tune, as a unit's include's does.
    [InlineData("include: [ rousing ]", 40)]
    // Decision 298: of two values, the one from a trait reaching the other's wins, written in either order.
    [InlineData("include: [ deep ]", 30)]
    [InlineData("include: [ rousing, deep ]", 30)]
    [InlineData("include: [ deep, rousing ]", 30)]
    // Its `shared` block wins over its includes.
    [InlineData("include: [ deep ]\n        morale: { stats: { value: { start: 20 } } }", 20)]
    // Decision 292: a trait including two that disagree settles it, writing the field itself.
    [InlineData("include: [ settling ]", 10)]
    public void A_tune_a_trait_a_type_holds_carries_starts_its_own_stat(string shared, int start)
    {
        var data = Load(
            Holding(
                shared,
                "rousing: { include: [ morale ], morale: { stats: { value: { start: 40 } } } }\n    deep: { include: [ rousing ], morale: { stats: { value: { start: 30 } } } }\n    soothing: { include: [ morale ], morale: { stats: { value: { start: 50 } } } }\n    settling: { include: [ rousing, soothing ], morale: { stats: { value: { start: 10 } } } }"
            )
        );
        using var sim = New(data);

        sim.Step();

        Assert.Equal(start * 100, sim.World.Get<StatValue>(Orc(sim, data), Stat(sim, data, "morale")).Value);
    }

    [Fact]
    public void A_stat_with_no_start_of_its_own_takes_it_from_a_tune_a_type_holds()
    {
        var data = Load([
            .. Holding(
                "include: [ rousing ]",
                "rousing: { include: [ morale ], morale: { stats: { value: { start: 40 } } } }"
            ),
            ("          start: 0\n", ""),
        ]);

        var orc = data.Find<FactionEntry>("orc").Index;
        var (stat, trait, _) = Assert.Single(data.OwnStatsOf(typeof(FactionEntry), orc));
        Assert.Equal(4_000, data.OwnStat(typeof(FactionEntry), orc, stat, trait).Start);
    }

    [Theory]
    // Decision 298: neither reaches the other's, the type's own stat can't choose.
    [InlineData(
        "include: [ rousing, soothing ]",
        "`rousing` and `soothing` both write `morale.value`'s `start`: write it in the `shared` block itself, which wins over its includes (decision 298)."
    )]
    // Decision 284: said at the tune, a trait's as a block's.
    [InlineData("include: [ fierce ]", "`morale.value` starts at 150, outside its bounds, 0 to 100.")]
    public void A_tune_a_trait_a_type_holds_carries_is_checked_as_a_blocks_is(string shared, string message)
    {
        var text = Text;
        foreach (
            var (old, written) in Holding(
                shared,
                "rousing: { include: [ morale ], morale: { stats: { value: { start: 40 } } } }\n    soothing: { include: [ morale ], morale: { stats: { value: { start: 50 } } } }\n    fierce: { include: [ morale ], morale: { stats: { value: { start: 150 } } } }"
            )
        )
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, written, StringComparison.Ordinal);
        }
        text = text.Replace(" BRUTE ", " ", StringComparison.Ordinal)
            .Replace(" DECAY", "", StringComparison.Ordinal)
            .Replace("GRUNT ", "", StringComparison.Ordinal)
            .Replace("        ORC\n", "", StringComparison.Ordinal);
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Contains(load.Diagnostics, d => d.Severity == Severity.Error && d.Message == message);
    }

    [Theory]
    // Decision 284 on a type's own stat as its `shared` tunes leave it: said at the tune.
    [InlineData(
        "morale: { stats: { value: { start: 150 } } }",
        "`morale.value` starts at 150, outside its bounds, 0 to 100."
    )]
    [InlineData(
        "include: [ morale, pride ]\n        pride: { stats: { value: { min: 150 } } }",
        "`pride.value` runs from 150 to 100: its `min` is above its `max`."
    )]
    public void A_types_own_stat_its_tunes_leave_out_of_bounds_is_an_error(string tune, string message)
    {
        var text = Text.Replace(" BRUTE ", " ", StringComparison.Ordinal)
            .Replace(" DECAY", "", StringComparison.Ordinal)
            .Replace("GRUNT ", "", StringComparison.Ordinal)
            .Replace("PRIDE", "pride: { stats: { value: { start: 40, max: 100 } } }", StringComparison.Ordinal)
            .Replace("        ORC\n", "", StringComparison.Ordinal);
        text = tune.StartsWith("include", StringComparison.Ordinal)
            ? text.Replace("include: [ morale ]\n", $"{tune}\n", StringComparison.Ordinal)
            : text.Replace("morale: { stats: { value: { start: 60 } } }", tune, StringComparison.Ordinal);
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Equal(message, error.Message);
        Assert.Contains(
            tune.StartsWith("include", StringComparison.Ordinal) ? "pride: {" : "morale: {",
            text.Split('\n')[error.Range.Line - 1],
            StringComparison.Ordinal
        );
    }

    [Theory]
    // Decision 292 through another trait's include: said at orc's `include: [ joyful ]`.
    [InlineData(
        "include: [ morale ]\n",
        "include: [ morale, joyful ]\n",
        "`factions.orc`'s own `pride.value` needs `start`: neither its `shared` blocks nor `traits.pride` write it (decisions 292 and 334).",
        "include: [ morale, joyful ]"
    )]
    // Decision 292: no level writes pride's start, said at orc's include.
    [InlineData(
        "include: [ morale ]\n",
        "include: [ morale, pride ]\n",
        "`factions.orc`'s own `pride.value` needs `start`: neither its `shared` blocks nor `traits.pride` write it (decisions 292 and 334).",
        "include: [ morale, pride ]"
    )]
    // Decision 284 at the nearest block writing the field at fault: every faction's start (orc's and
    // elf's, said once), not orc's decay.
    [InlineData(
        "morale: { stats: { value: { start: 60 } } }",
        "morale: { stats: { value: { decay: { amount: 1, every: 1s } } } }",
        "`morale.value` starts at 150, outside its bounds, 0 to 100.",
        "shared: { include: [ morale ], morale:"
    )]
    public void A_types_own_stat_is_checked_at_the_block_at_fault(
        string old,
        string written,
        string message,
        string line
    )
    {
        var text = Text.Replace(" BRUTE ", " ", StringComparison.Ordinal)
            .Replace(" DECAY", "", StringComparison.Ordinal)
            .Replace("GRUNT ", "", StringComparison.Ordinal)
            .Replace(
                "PRIDE",
                "pride: { stats: { value: { min: 10, max: 100 } } }\n    joyful: { include: [ pride ] }",
                StringComparison.Ordinal
            )
            .Replace("        ORC\n", "", StringComparison.Ordinal)
            .Replace(
                "factions:\n  types:",
                "factions:\n  shared: { include: [ morale ], morale: { stats: { value: { start: 150 } } } }\n  types:",
                StringComparison.Ordinal
            );
        if (!line.StartsWith("shared", StringComparison.Ordinal))
        {
            text = text.Replace(
                "  shared: { include: [ morale ], morale: { stats: { value: { start: 150 } } } }\n",
                "",
                StringComparison.Ordinal
            );
        }
        Assert.Contains(old, text, StringComparison.Ordinal);
        text = text.Replace(old, written, StringComparison.Ordinal);
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Equal(message, error.Message);
        Assert.Contains(line, text.Split('\n')[error.Range.Line - 1], StringComparison.Ordinal);
    }
}
