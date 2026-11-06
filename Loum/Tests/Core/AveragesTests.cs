using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Templates' watched averages (decisions 197, 239 and 243): watched where a <c>while</c> reads a
/// zone's trait at a template's scope; each tick the average of its units' values as read, on its
/// companion, its zone moved as a unit's with the gauge's margin, to none with no unit, its zone's
/// trait in the companion's bits, each change an <see cref="AverageZoneChanged"/> event.
/// </summary>
public sealed class AveragesTests
{
    // orc's units feed its average of calm, read by its `while`; elf's isn't watched. sage loses 5
    // hundredths a tick from START; rock and low don't move; boosted reads 10 over its 50.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: { while: [ { when: { has: serene, scope: faction }, grants: { include: [focus] } } ] } }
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

    // Each tick's average changes, read as a system does.
    private sealed class Changes(SystemSetup setup) : ISystem
    {
        private readonly EventReader<AverageZoneChanged> _reader = setup.Events<AverageZoneChanged>();

        public List<AverageZoneChanged> Seen { get; } = [];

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
    public void Units_change_zone_in_one_order_whether_an_average_is_watched_or_not()
    {
        // Every gauge pass is grouped by unit type either way (decision 258): what a far-away
        // `while` reads never reorders the units' events, which effects consume in order.
        static List<(SimId Unit, int To)> Run(string when)
        {
            var data = TestSims.Load(
                $$"""
                sim: { ticks_per_second: 20 }
                families:
                  types:
                    brute: { traits: {} }
                factions:
                  types:
                    orc: { is: brute, traits: { while: [ { when: {{when}}, grants: { include: [focus] } } ] } }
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
            return [.. changes!.Seen.AsValueEnumerable().Select(static c => (c.Unit, c.To))]; // !: Add ran the factory
        }

        var unwatched = Run("{ has: serene }"); // the unit's own zone
        var watched = Run("{ has: serene, scope: faction }"); // orc's average

        Assert.Equal(10, unwatched.Count); // five units placed in serene, then each leaving it in one tick
        Assert.Equal(unwatched, watched);
    }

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

        Assert.Equal((Tense, 4_500, 4), (Average(sim).Zone, Average(sim).Value, Average(sim).Count)); // (70 + 70 + 20 + 20) / 4
        AssertNoLiveTrait(sim);
    }

    [Fact]
    public void Each_watched_template_adds_up_the_unit_types_below_it()
    {
        // Decision 258: summed by unit type, each type added up into every watched template its
        // chain holds: brute's average holds orc's types and elf's, orc's its own only.
        var text = Text.Replace("START", "61", StringComparison.Ordinal)
            .Replace(
                "brute: { traits: {} }",
                "brute: { traits: { while: [ { when: { has: serene, scope: family }, grants: { include: [other] } } ] } }",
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
        Assert.Equal(Tense, brute.Zone);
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

        Assert.Equal(Tense, Average(sim).Zone);
        Assert.Equal(expected, view[..words]);
        Assert.All(view[words..], static word => Assert.Equal(0UL, word)); // settled: what its units were evaluated against
    }

    [Fact]
    public void The_average_takes_values_as_read_with_their_modifiers()
    {
        using var sim = New(("boosted", 1), ("low", 1));

        sim.Step();

        Assert.Equal(4_000, Average(sim).Value); // (50 + 10 + 20) / 2, not (50 + 20) / 2
        Assert.Equal(Tense, Average(sim).Zone);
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
            Assert.Equal(left ? Tense : Serene, average.Zone);
        }

        Assert.True(left);
        Assert.Equal(
            [new AverageZoneChanged(Orc(sim), 0, -1, Serene), new AverageZoneChanged(Orc(sim), 0, Serene, Tense)],
            changes.Seen
        );
    }

    [Fact]
    public void A_template_with_no_unit_has_no_zone_until_one_comes_and_after_the_last_goes()
    {
        using var sim = New(("scout", 2)); // elf's units only
        var changes = Watch(sim);

        sim.Step();
        Assert.Equal((-1, 0, 0), (Average(sim).Zone, Average(sim).Value, Average(sim).Count)); // decision 239
        Assert.Empty(changes.Seen);

        var rock = sim.World.Spawn(sim.Content.PrefabOf(Loaded.Find<UnitEntry>("rock")));
        sim.Step();
        Assert.Equal(Serene, Average(sim).Zone);
        AssertNoLiveTrait(sim);

        sim.World.Delete(rock);
        sim.Step();
        Assert.Equal((-1, 0, 0), (Average(sim).Zone, Average(sim).Value, Average(sim).Count));
        sim.Step(); // a system reads a tick's events at the start of the next
        Assert.Equal(
            [new AverageZoneChanged(Orc(sim), 0, -1, Serene), new AverageZoneChanged(Orc(sim), 0, Serene, -1)],
            changes.Seen
        );
    }

    [Fact]
    public void Only_a_template_a_while_reads_at_its_scope_is_watched()
    {
        using var sim = New(("scout", 1), ("rock", 1));

        Assert.True(sim.World.Has<TemplateAverage>(Orc(sim), Gauge(sim)));
        Assert.False(
            sim.World.Has<TemplateAverage>(sim.Content.CompanionOf(Loaded.Find<FactionEntry>("elf")), Gauge(sim))
        );
        Assert.False(
            sim.World.Has<TemplateAverage>(sim.Content.CompanionOf(Loaded.Find<FamilyEntry>("brute")), Gauge(sim))
        );
        Assert.Equal(0, Assert.Single(sim.Content.Averages).Gauge);
    }

    [Theory]
    [InlineData("{ min: tense, scope: faction }", true)] // a range of zones read at the template
    [InlineData("{ has: serene, scope: faction }", true)]
    [InlineData("{ has: serene }", false)] // the unit's own zone: no average
    [InlineData("{ is: factions.elf, scope: faction }", false)] // the template, not its zones
    [InlineData("{ has: other, scope: faction }", false)] // a trait that isn't a zone's
    public void An_average_is_watched_where_a_while_reads_its_zones_at_a_templates_scope(string when, bool watched)
    {
        var data = TestSims.Load(
            Text.Replace("START", "61", StringComparison.Ordinal)
                .Replace(
                    "elf: { is: brute, traits: {} }",
                    $"elf: {{ is: brute, traits: {{ while: [ {{ when: {when}, grants: {{ include: [focus] }} }} ] }} }}",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty);

        Assert.Equal(
            watched,
            sim.World.Has<TemplateAverage>(
                sim.Content.CompanionOf(data.Find<FactionEntry>("elf")),
                sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")))
            )
        );
    }

    [Theory]
    // A family's `while` read at `faction`: each faction below it, not the family (decision 241).
    [InlineData("brute", "{ has: serene, scope: faction }", "factions.elf, factions.orc")]
    // A named scope: that entry alone, wherever it's written.
    [InlineData("elf", "{ has: serene, scope: factions.orc }", "factions.orc")]
    // `type`: each holder's own entry, the family's and factions' companions among them.
    [InlineData(
        "brute",
        "{ has: serene, scope: type }",
        "factions.elf, factions.orc, families.brute, units.boosted, units.low, units.rock, units.sage, units.scout"
    )]
    // A trait a zone includes is held in that zone: reading it reads the zone.
    [InlineData("elf", "{ has: calmness, scope: faction }", "factions.elf")]
    // Carried by a trait granted in play (a zone's include): any prefab can hold it, every faction is reached.
    [InlineData("watcher", "{ has: serene, scope: faction }", "factions.elf, factions.orc")]
    public void A_scope_watches_the_templates_its_holders_reach(string writer, string when, string watched)
    {
        var rule = $"while: [ {{ when: {when}, grants: {{ include: [focus] }} }} ]";
        var text = Text.Replace("START", "61", StringComparison.Ordinal)
            .Replace(
                "orc: { is: brute, traits: { while: [ { when: { has: serene, scope: faction }, grants: { include: [focus] } } ] } }",
                "orc: { is: brute, traits: {} }",
                StringComparison.Ordinal
            )
            .Replace(
                "serene: { from: 60 }",
                "serene: { from: 60, include: [calmness, watcher] }",
                StringComparison.Ordinal
            )
            .Replace("other: {}", "other: {}\n    calmness: {}\n    watcher: {}", StringComparison.Ordinal);
        text = writer switch
        {
            "brute" => text.Replace(
                "brute: { traits: {} }",
                $"brute: {{ traits: {{ {rule} }} }}",
                StringComparison.Ordinal
            ),
            "elf" => text.Replace(
                "elf: { is: brute, traits: {} }",
                $"elf: {{ is: brute, traits: {{ {rule} }} }}",
                StringComparison.Ordinal
            ),
            _ => text.Replace("watcher: {}", $"watcher: {{ {rule} }}", StringComparison.Ordinal),
        };
        var data = TestSims.Load(text);
        using var sim = new Sim(1, data, SimStart.Empty);

        Assert.Equal(
            watched,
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
    public void Before_its_first_tick_a_watched_average_has_no_zone()
    {
        using var sim = New(("rock", 1));

        Assert.Equal((-1, 0, 0), (Average(sim).Zone, Average(sim).Value, Average(sim).Count));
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
