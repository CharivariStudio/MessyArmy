using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Templates' averages (decisions 239, 243, 310 and 313 to 315): declared in a <c>shared</c> block
/// and given to every template below; each tick, on its companion, the average of its units'
/// values as read, or of the templates directly below it, its zone moved as a unit's with the
/// gauge's margin, to none with no unit, each change an <see cref="TemplateZoneChanged"/> event.
/// </summary>
public sealed class AveragesTests
{
    // orc averages calm counting every unit, read by its `while`; elf has no average. sage loses 5
    // hundredths a tick from START; rock and low don't move; boosted reads 10 over its 50.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc:
              is: brute
              traits: { while: [ { when: { has: serene, scope: faction }, grants: { include: [focus] } } ] }
              shared: { average: [ { stat: calm.value, by: units } ] }
            elf: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: START, decay: { amount: 1, every: 1s } } } } } }
            rock: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 70 } } } } }
            low: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 20 } } } } }
            boosted: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 50 } } }, modifiers: [ { stat: calm.value, flat: 10 } ] } }
            scout: { is: elf, traits: { include: [ calm ], calm: { stats: { value: { start: 70 } } } } }
        traits:
          types:
            focus: {}
            other: {}
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    raging: { from: 0 }
                    tense: { from: 40 }
                    serene: { from: 60 }
        """;

    private const int Raging = 0,
        Tense = 1,
        Serene = 2;

    private static readonly GameData Loaded = TestSims.Load(Text.Replace("START", "61", StringComparison.Ordinal));

    private static Sim New(params (string Unit, int Count)[] spawns) => New(1, 16_384, spawns);

    private static Sim New(int threads, int rowsPerWorker, params (string Unit, int Count)[] spawns)
    {
        var start = SimStart.Empty;
        foreach (var (unit, count) in spawns)
            start = start.Spawn(Loaded.Find<UnitEntry>(unit), count);
        return new Sim(1, Loaded, start, threads, rowsPerWorker);
    }

    private static Entity Gauge(Sim sim) => sim.Content.GaugeOf(Loaded.Stat(new StatKey("calm", "value")));

    private static Entity Orc(Sim sim) => sim.Content.CompanionOf(Loaded.Find<FactionEntry>("orc"));

    private static TemplateAverage Average(Sim sim) => sim.World.Get<TemplateAverage>(Orc(sim), Gauge(sim));

    // Decision 247: the average's zone is the template's own, never a trait in its live bits.
    private static void AssertNoLiveTrait(Sim sim)
    {
        var live = new ulong[sim.Content.Companions.Live.Words];
        sim.World.GetWords(Orc(sim), sim.Content.Companions.Live, live);
        Assert.All(live, static word => Assert.Equal(0UL, word));
    }

    private static TemplateZoneChanged Changed(Entity template, int gauge, int from, int to) =>
        new(template, new GaugeRef(gauge), new ZoneRef(from), new ZoneRef(to));

    // Each tick's average changes, read as a system does.
    private sealed class Changes(SystemSetup setup) : ISystem
    {
        private readonly EventReader<TemplateZoneChanged> _reader = setup.Events<TemplateZoneChanged>();

        public List<TemplateZoneChanged> Seen { get; } = [];

        public void Run(in Tick tick) => Seen.AddRange(_reader.Read());
    }

    // Each tick's units' zone changes, read as a system does.
    private sealed class UnitChanges(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _reader = setup.Events<ZoneChanged>();

        public List<ZoneChanged> Seen { get; } = [];

        public void Run(in Tick tick) => Seen.AddRange(_reader.Read());
    }

    [Fact]
    public void Units_change_zone_in_one_order_whether_an_average_is_taken_or_not()
    {
        // Every gauge pass is grouped by unit type either way (decision 258): what's averaged
        // never reorders the units' events, which effects consume in order.
        static List<(SimId Unit, int To)> Run(string shared)
        {
            var data = TestSims.Load(
                $$"""
                sim: { ticks_per_second: 20 }
                families:
                  types:
                    brute: { traits: {} }
                factions:
                  types:
                    orc: { is: brute, traits: { while: [ { when: { has: serene }, grants: { include: [focus] } } ] }{{shared}} }
                units:
                  types:
                    first: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } } } }
                    second: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } } } }
                traits:
                  types:
                    focus: {}
                    calm:
                      stats:
                        value:
                          start: 0
                          max: 100
                          margin: 2
                          zones:
                            raging: { from: 0 }
                            tense: { from: 40 }
                            serene: { from: 60 }
                """
            );
            var start = SimStart
                .Empty.Spawn(data.Find<UnitEntry>("first"), 2)
                .Spawn(data.Find<UnitEntry>("second"), 2)
                .Spawn(data.Find<UnitEntry>("first"), 1);
            using var sim = new Sim(1, data, start);
            UnitChanges? changes = null;
            sim.Add(setup => changes = new UnitChanges(setup));
            for (var tick = 0; tick < 100; tick++)
                sim.Step();
            return [.. changes!.Seen.AsValueEnumerable().Select(static c => (c.Unit, c.To.Index))]; // !: Add ran the factory
        }

        var plain = Run("");
        var averaged = Run(", shared: { average: [ calm.value ] }"); // orc's average, and its unit types'

        Assert.Equal(10, plain.Count); // five units placed in serene, then each leaving it in one tick
        Assert.Equal(plain, averaged);
    }

    // orc's own changes, its unit types' averages changing beside it (decision 314).
    private static TemplateZoneChanged[] OrcChanges(Sim sim, Changes changes) =>
        [.. changes.Seen.AsValueEnumerable().Where(c => c.Template == Orc(sim))];

    private static Changes Watch(Sim sim)
    {
        Changes? changes = null;
        sim.Add(setup => changes = new Changes(setup));
        return changes!; // !: Add ran the factory
    }

    [Fact]
    public void The_average_is_its_units_values_truncated_and_its_zone_follows()
    {
        using var sim = New(("rock", 2), ("low", 2));

        sim.Step();

        Assert.Equal((Tense, 4_500, 4), (Average(sim).Zone.Index, Average(sim).Value, Average(sim).Count)); // (70 + 70 + 20 + 20) / 4
        AssertNoLiveTrait(sim);
    }

    [Fact]
    public void An_average_counting_units_adds_up_the_unit_types_below_it()
    {
        // Decision 258: summed by unit type, each type added up into every template its chain
        // holds: brute's average holds orc's types and elf's, orc's its own only.
        var text = Text.Replace("START", "61", StringComparison.Ordinal)
            .Replace(
                "brute: { traits: {} }",
                "brute: { traits: {}, shared: { average: [ { stat: calm.value, by: units } ] } }",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        var start = SimStart
            .Empty.Spawn(data.Find<UnitEntry>("rock"), 1)
            .Spawn(data.Find<UnitEntry>("low"), 3)
            .Spawn(data.Find<UnitEntry>("scout"), 2);
        using var sim = new Sim(1, data, start);
        var gauge = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));
        TemplateAverage Of(Entity companion) => sim.World.Get<TemplateAverage>(companion, gauge);

        sim.Step();

        var orc = Of(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")));
        var brute = Of(sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")));
        Assert.Equal((3_250, 4), (orc.Value, orc.Count)); // (70 + 3 × 20) / 4
        Assert.Equal((4_500, 6), (brute.Value, brute.Count)); // (70 + 3 × 20 + 2 × 70) / 6
        Assert.Equal(Tense, brute.Zone.Index);
    }

    [Fact]
    public void A_companions_view_holds_its_template_and_zone_and_no_flip_once_its_units_read_it()
    {
        // Decision 268: written by the sim's thread, read up the units' relationships.
        using var sim = New(("rock", 2), ("low", 2));
        var companions = sim.Content.Companions;
        var words = companions.View.Words / 2;
        var expected = new ulong[words];
        sim.World.GetWords(sim.Content.PrefabOf(Loaded.Find<FactionEntry>("orc")), sim.Content.Bits.Template, expected);
        var zone = sim.Content.GaugeInfos[0].ZoneMasks[Tense];
        for (var w = 0; w < words && w < zone.Length; w++)
            expected[w] |= zone[w];
        var view = new ulong[companions.View.Words];

        sim.Step();
        sim.World.GetWords(Orc(sim), companions.View, view);

        Assert.Equal(Tense, Average(sim).Zone.Index);
        Assert.Equal(expected, view[..words]);
        Assert.All(view[words..], static word => Assert.Equal(0UL, word)); // settled: what its units were evaluated against
    }

    [Fact]
    public void The_average_takes_values_as_read_with_their_modifiers()
    {
        using var sim = New(("boosted", 1), ("low", 1));

        sim.Step();

        Assert.Equal(4_000, Average(sim).Value); // (50 + 10 + 20) / 2, not (50 + 20) / 2
        Assert.Equal(Tense, Average(sim).Zone.Index);
    }

    [Fact]
    public void A_template_keeps_its_zone_within_the_margin_then_leaves_it()
    {
        // sage alone: 61, then 5 hundredths less a tick; serene holds down to 58.
        using var sim = New(("sage", 1));
        var changes = Watch(sim);
        var left = false;

        for (var tick = 1; tick <= 120; tick++)
        {
            sim.Step();
            var average = Average(sim);
            left |= average.Value < 5_800;
            Assert.Equal(left ? Tense : Serene, average.Zone.Index);
        }

        Assert.True(left);
        Assert.Equal([Changed(Orc(sim), 0, -1, Serene), Changed(Orc(sim), 0, Serene, Tense)], OrcChanges(sim, changes));
    }

    [Fact]
    public void A_template_with_no_unit_has_no_zone_until_one_comes_and_after_the_last_goes()
    {
        using var sim = New(("scout", 2)); // elf's units only
        var changes = Watch(sim);

        sim.Step();
        Assert.Equal((-1, 0, 0), (Average(sim).Zone.Index, Average(sim).Value, Average(sim).Count)); // decision 239
        Assert.Empty(changes.Seen);

        var rock = sim.World.Spawn(sim.Content.PrefabOf(Loaded.Find<UnitEntry>("rock")));
        sim.Step();
        Assert.Equal(Serene, Average(sim).Zone.Index);
        AssertNoLiveTrait(sim);

        sim.World.Delete(rock);
        sim.Step();
        Assert.Equal((-1, 0, 0), (Average(sim).Zone.Index, Average(sim).Value, Average(sim).Count));
        sim.Step(); // a system reads a tick's events at the start of the next
        Assert.Equal([Changed(Orc(sim), 0, -1, Serene), Changed(Orc(sim), 0, Serene, -1)], OrcChanges(sim, changes));
    }

    [Fact]
    public void An_average_is_on_the_template_a_line_names_and_every_template_below_it()
    {
        // Decision 314: orc's line gives orc and its unit types theirs; elf, brute and scout none.
        using var sim = New(("scout", 1), ("rock", 1));

        Assert.Equal(
            "factions.orc, units.boosted, units.low, units.rock, units.sage",
            string.Join(
                ", ",
                sim.Content.Averages.AsValueEnumerable()
                    .Select(a => sim.Content.CompanionName(a.Companion))
                    .Order(StringComparer.Ordinal)
                    .ToArray()
            )
        );
    }

    [Fact]
    public void A_template_averages_each_stat_from_the_averages_of_that_stat_below_it()
    {
        // Two stats averaged on the same templates: brute's calm is orc's (45) and elf's (70), never
        // their grit; its grit is theirs, rock's and scout's 30.
        var data = TestSims.Load(
            Text.Replace("START", "61", StringComparison.Ordinal)
                .Replace(
                    "shared: { average: [ { stat: calm.value, by: units } ] }",
                    "shared: {}",
                    StringComparison.Ordinal
                )
                .Replace(
                    "brute: { traits: {} }",
                    "brute: { traits: {}, shared: { average: [ calm.value, grit.value ] } }",
                    StringComparison.Ordinal
                )
                .Replace(
                    "rock: { is: orc, traits: { include: [ calm ]",
                    "rock: { is: orc, traits: { include: [ calm, grit ]",
                    StringComparison.Ordinal
                )
                .Replace(
                    "scout: { is: elf, traits: { include: [ calm ]",
                    "scout: { is: elf, traits: { include: [ calm, grit ]",
                    StringComparison.Ordinal
                )
                + "\n    grit: { stats: { value: { start: 30, max: 100, zones: { weak: { from: 0 }, strong: { from: 50 } } } } }"
        );
        var start = SimStart
            .Empty.Spawn(data.Find<UnitEntry>("rock"), 1)
            .Spawn(data.Find<UnitEntry>("low"), 3)
            .Spawn(data.Find<UnitEntry>("scout"), 2);
        using var sim = new Sim(1, data, start);
        int Of(string stat) =>
            sim
                .World.Get<TemplateAverage>(
                    sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")),
                    sim.Content.GaugeOf(data.Stat(new StatKey(stat, "value")))
                )
                .Value;

        sim.Step();

        Assert.Equal((5_750, 3_000), (Of("calm"), Of("grit")));
    }

    [Theory]
    // Decision 313: each template directly below once, a unit type averaging its units: orc of
    // rock (70) and low (20) 45, elf of scout 70, brute of orc and elf 57.5; counting every unit
    // (70 + 3 × 20 + 2 × 70) / 6 = 45.
    [InlineData("calm.value", 5_750)]
    [InlineData("{ stat: calm.value, by: units }", 4_500)]
    public void A_family_averages_its_factions_once_each_or_every_unit(string line, int brute)
    {
        var data = TestSims.Load(
            Text.Replace("START", "61", StringComparison.Ordinal)
                .Replace(
                    "shared: { average: [ { stat: calm.value, by: units } ] }",
                    "shared: {}",
                    StringComparison.Ordinal
                )
                .Replace(
                    "brute: { traits: {} }",
                    $"brute: {{ traits: {{}}, shared: {{ average: [ {line} ] }} }}",
                    StringComparison.Ordinal
                )
        );
        var start = SimStart
            .Empty.Spawn(data.Find<UnitEntry>("rock"), 1)
            .Spawn(data.Find<UnitEntry>("low"), 3)
            .Spawn(data.Find<UnitEntry>("scout"), 2);
        using var sim = new Sim(1, data, start);
        var gauge = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));
        int Of<T>(Id<T> id)
            where T : struct, ISectionData<T> =>
            sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(id), gauge).Value;

        sim.Step();

        Assert.Equal(brute, Of(data.Find<FamilyEntry>("brute")));
        // The levels the line gives an average count templates (decision 315): orc of its unit types.
        Assert.Equal((4_500, 7_000), (Of(data.Find<FactionEntry>("orc")), Of(data.Find<FactionEntry>("elf"))));
        Assert.Equal(
            6,
            sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")), gauge).Count
        );
    }

    [Fact]
    public void A_level_writing_its_own_line_counts_its_way()
    {
        // The family counts templates; orc writes its own line counting units: (70 + 3 × 20) / 4 = 32.5.
        var data = TestSims.Load(
            Text.Replace("START", "61", StringComparison.Ordinal)
                .Replace(
                    "brute: { traits: {} }",
                    "brute: { traits: {}, shared: { average: [ calm.value ] } }",
                    StringComparison.Ordinal
                )
        );
        var start = SimStart.Empty.Spawn(data.Find<UnitEntry>("rock"), 1).Spawn(data.Find<UnitEntry>("low"), 3);
        using var sim = new Sim(1, data, start);
        var gauge = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));

        sim.Step();

        Assert.Equal(
            3_250,
            sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), gauge).Value
        );
        Assert.Equal(
            "factions.elf False, factions.orc True, families.brute False",
            string.Join(
                ", ",
                sim.Content.Averages.AsValueEnumerable()
                    .Where(static a => a.Section != typeof(UnitEntry))
                    .Select(a => $"{sim.Content.CompanionName(a.Companion)} {a.ByUnits}")
                    .ToArray()
            )
        ); // deepest first, then in the data's order
    }

    [Fact]
    public void A_template_with_no_living_unit_is_skipped_by_the_level_above()
    {
        // elf has no unit: brute, counting templates, is orc's alone.
        var data = TestSims.Load(
            Text.Replace("START", "61", StringComparison.Ordinal)
                .Replace(
                    "brute: { traits: {} }",
                    "brute: { traits: {}, shared: { average: [ calm.value ] } }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("rock"), 2));
        var gauge = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));

        sim.Step();

        var brute = sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")), gauge);
        Assert.Equal((7_000, 2), (brute.Value, brute.Count));
        Assert.Equal(
            -1,
            sim.World.Get<TemplateAverage>(sim.Content.CompanionOf(data.Find<FactionEntry>("elf")), gauge).Zone.Index
        );
    }

    [Fact]
    public void Before_its_first_tick_a_watched_average_has_no_zone()
    {
        using var sim = New(("rock", 1));

        Assert.Equal((-1, 0, 0), (Average(sim).Zone.Index, Average(sim).Value, Average(sim).Count));
    }

    [Theory]
    [InlineData(4, 1)] // every chunk split, its sums added over four workers
    [InlineData(4, 7)]
    public void A_split_sim_takes_the_same_averages_as_a_sequential_one(int threads, int rowsPerWorker)
    {
        (string, int)[] spawns = [("sage", 13), ("rock", 5), ("low", 9), ("boosted", 3), ("scout", 4)];
        using var sequential = New(1, 16_384, spawns);
        using var split = New(threads, rowsPerWorker, spawns);

        for (var tick = 0; tick < 300; tick++)
        {
            sequential.Step();
            split.Step();
            Assert.Equal(Average(sequential), Average(split));
        }
    }
}
