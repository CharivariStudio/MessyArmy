using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// A zone's grants (decisions 172, 173, 175 and 181): a unit in a zone has its trait's modifiers,
/// summed into its own sums by the while service the tick it enters, and loses them exactly when
/// it leaves; a zone a grant leads to follows on the next tick.
/// </summary>
public sealed class GrantsTests
{
    // calm starts at 70 and loses exactly 5 hundredths a tick: serene until tick 241 (below 60
    // minus the 2 margin), tense after. grit and ease don't move.
    private const string Units = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } }, ease: { stats: { value: { start: 80 } } } } }
            rock: { is: orc, traits: {} }
            stone: { is: orc, traits: { include: [ grit ], grit: { stats: { value: { start: 20 } } } } }
        """;

    // calm's zones; ease's and grit's, none unless a test gives them (`, zones: {...}`).
    private const string Gauges = """

        traits:
          types:
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    raging: { from: 0 }
                    tense: { from: 40 }
                    serene: { from: 60, modifiers: [ { stat: grit.value, flat: 5 } ] }
            ease: { stats: { value: { start: 0, max: 100EASE } } }
            grit: { stats: { value: { start: 0, max: 100GRIT } } }
        """;

    private static string Traits(string ease = "", string grit = "") =>
        Gauges.Replace("EASE", ease, StringComparison.Ordinal).Replace("GRIT", grit, StringComparison.Ordinal);

    private static GameData Load(string ease = "", string grit = "") => TestSims.Load(Units + Traits(ease, grit));

    private static Sim Sages(GameData data, int count) =>
        new(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), count));

    private static int Read(Sim sim, GameData data, Entity unit, string mood) =>
        sim.World.GetStat(unit, sim.Content.KeyOf(Mood(data, mood))).Value;

    private static TraitKey<StatData> Mood(GameData data, string key)
    {
        foreach (var (stat, _) in data.Entry(data.Find<UnitEntry>("sage")).Traits.Keyed<StatData>())
        {
            if (data.Key(stat) == $"{key}.value")
                return stat;
        }

        throw new InvalidOperationException($"The sage has no stat {key}.");
    }

    private static Entity First(Sim sim, GameData data)
    {
        using var units = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        var sage = sim.Content.PrefabOf(data.Find<UnitEntry>("sage"));
        foreach (var chunk in units)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == sage)
                return chunk.Entities[0];
        }

        throw new InvalidOperationException("No sage.");
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    [Fact]
    public void Each_zone_is_lowered_into_a_numbered_while_holding_its_grants()
    {
        // Decision 198: a gauge's zones become the `while`s holding their traits, numbered in the
        // gauges' order, the traits' (decision 199), each gauge pointing at its zones' numbers.
        var data = Load(ease: ", zones: { low: { from: 0 } }");
        using var sim = Sages(data, 1);
        var whiles = sim.Content.Whiles.All;
        var grit = sim.Content.KeyOf(Mood(data, "grit"));

        Assert.Equal(
            [(0, 0, 0), (1, 0, 1), (2, 0, 2), (3, 1, 0)],
            whiles.AsValueEnumerable().Select(static w => (w.Number, w.Gauge, w.Zone)).ToArray()
        );
        Assert.Equal([0, 1, 2], sim.Content.GaugeInfos[0].Whiles);
        Assert.Equal([3], sim.Content.GaugeInfos[1].Whiles);
        // A zone's modifiers are its trait's, read from its bit (decision 219).
        var traits = sim.Content.TraitGrants;
        Assert.Empty(traits[data.Find<TraitEntry>("raging").Index]);
        Assert.Empty(traits[data.Find<TraitEntry>("tense").Index]);
        Assert.Equal([(grit, new StatMods(500, 0, 0, 0, 0, 0, 0, 0))], traits[data.Find<TraitEntry>("serene").Index]); // grit +5

        var sage = First(sim, data);
        sim.Step(); // placed serene: its grant, and its line

        Assert.Equal(2_500, Read(sim, data, sage, "grit"));
        var line = Assert.Single(sim.TraitsOf(sage), static l => l.Source == "zone of calm.value");
        Assert.Equal("serene", line.Text);
    }

    [Fact]
    public void A_zones_grant_shows_by_the_end_of_the_tick_its_zone_is_entered()
    {
        var data = Load();
        using var sim = Sages(data, 1);
        var sage = First(sim, data);

        sim.Step(); // placed serene, its grant set, the stats computed again

        Assert.Equal(2_500, Read(sim, data, sage, "grit")); // 20 + 5
    }

    [Fact]
    public void Leaving_the_zone_takes_its_grant_away_exactly()
    {
        var data = Load();
        using var sim = Sages(data, 1);
        var sage = First(sim, data);

        Steps(sim, 240);
        Assert.Equal(2_500, Read(sim, data, sage, "grit")); // still serene: 5_800 at tick 240
        sim.Step(); // tick 241: tense

        Assert.Equal(2_000, Read(sim, data, sage, "grit"));
    }

    [Fact]
    public void A_zone_a_grant_leads_to_follows_on_the_next_tick()
    {
        // grit's own zones: up past 24 only with serene's 5.
        var data = Load(grit: ", zones: { soft: { from: 0 }, hard: { from: 24 } }");
        using var sim = Sages(data, 1);
        var sage = First(sim, data);
        var grit = sim.Content.GaugeOf(data.Stat(new StatKey("grit", "value")));

        sim.Step(); // grit placed at 20 (soft), then serene's grant: 25
        Assert.Equal(0, sim.World.Get<GaugeZone>(sage, grit).Index);
        sim.Step(); // the threshold pass reads 25

        Assert.Equal(1, sim.World.Get<GaugeZone>(sage, grit).Index);
    }

    [Fact]
    public void Two_gauges_grants_on_one_stat_add_up()
    {
        var data = Load(
            ease: ", zones: { low: { from: 0 }, high: { from: 50, modifiers: [ { stat: grit.value, flat: 3 } ] } }"
        );
        using var sim = Sages(data, 1);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(2_800, Read(sim, data, sage, "grit")); // 20 + 5 + 3
    }

    [Fact]
    public void A_grant_on_a_decay_changes_how_fast_the_stat_moves()
    {
        var data = TestSims.Load(
            Units
                + Traits()
                    .Replace(
                        "modifiers: [ { stat: grit.value, flat: 5 } ]",
                        "modifiers: [ { stat: calm.value.decay, percent: 100 } ]",
                        StringComparison.Ordinal
                    )
        );
        using var sim = Sages(data, 1);
        var sage = First(sim, data);

        Steps(sim, 11); // tick 1 at 5 a tick, then serene's doubled decay from tick 2: 10 a tick

        Assert.Equal(7_000 - 5 - (10 * 10), Read(sim, data, sage, "calm"));
    }

    [Fact]
    public void A_whole_rate_made_fractional_by_a_grant_still_spreads_identical_units()
    {
        // ease loses exactly 1 basis point a tick (a whole rate, no place in a cycle); serene, where
        // the sages start, makes it a quarter point a tick. Decision 143's phase spreads identical
        // units over those four ticks: they don't all lose their point on the same one.
        var written = Units.Replace(
            "ease: { stats: { value: { start: 80 } } }",
            "ease: { stats: { value: { start: 80, decay: { amount: 0.01, every: 50ms } } } }",
            StringComparison.Ordinal
        );
        var traits = Traits()
            .Replace(
                "modifiers: [ { stat: grit.value, flat: 5 } ]",
                "modifiers: [ { stat: ease.value.decay, percent: -75 } ]",
                StringComparison.Ordinal
            );
        Assert.NotEqual(Units, written); // the replacements found their text
        Assert.NotEqual(Traits(), traits);
        var data = TestSims.Load(written + traits);
        using var sim = Sages(data, 8);
        var ease = sim.Content.KeyOf(Mood(data, "ease"));
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var spread = false;

        for (var tick = 0; tick < 12; tick++)
        {
            sim.Step();
            var values = new SortedSet<int>();
            foreach (var chunk in units)
            {
                foreach (var unit in chunk.Entities)
                    values.Add(sim.World.GetStat(unit, ease).Value);
            }
            spread |= values.Count > 1;
        }

        Assert.True(spread); // some tick had sages a point apart
    }

    [Fact]
    public void A_unit_with_the_granted_stat_but_not_the_gauges_has_no_grant()
    {
        var data = Load();
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 2).Spawn(data.Find<UnitEntry>("stone"), 2)
        );

        Steps(sim, 3); // a stone has grit but no calm: in no zone of calm's gauge

        var stone = sim.Content.PrefabOf(data.Find<UnitEntry>("stone"));
        using var units = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        var stones = 0;
        foreach (var chunk in units)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab != stone)
                continue;
            foreach (var unit in chunk.Entities)
            {
                Assert.Equal(2_000, Read(sim, data, unit, "grit"));
                stones++;
            }
        }
        Assert.Equal(2, stones);
        Assert.Equal(2_500, Read(sim, data, First(sim, data), "grit")); // the sages have it
    }

    [Fact]
    public void A_gauges_first_zone_grants_too()
    {
        var data = TestSims.Load(
            Units.Replace(
                "calm: { stats: { value: { start: 70,",
                "calm: { stats: { value: { start: 10,",
                StringComparison.Ordinal
            )
                + Traits()
                    .Replace(
                        "raging: { from: 0 }",
                        "raging: { from: 0, modifiers: [ { stat: grit.value, flat: 2 } ] }",
                        StringComparison.Ordinal
                    )
        );
        using var sim = Sages(data, 1);
        sim.Step(); // placed raging, the first zone

        Assert.Equal(2_200, Read(sim, data, First(sim, data), "grit"));
    }

    [Fact]
    public void A_zones_modifiers_on_one_stat_add_up_by_the_rule()
    {
        var data = TestSims.Load(
            Units
                + Traits()
                    .Replace(
                        "modifiers: [ { stat: grit.value, flat: 5 } ]",
                        "modifiers: [ { stat: grit.value, flat: 5 }, { stat: grit.value, percent: 10 } ]",
                        StringComparison.Ordinal
                    )
        );
        using var sim = Sages(data, 1);
        sim.Step();

        Assert.Equal(2_750, Read(sim, data, First(sim, data), "grit")); // (20 + 5) × 110 / 100
    }

    [Fact]
    public void A_zones_trait_grants_what_it_includes()
    {
        var data = TestSims.Load(
            Units
                + Traits()
                    .Replace(
                        "modifiers: [ { stat: grit.value, flat: 5 } ]",
                        "include: [ steeled ]",
                        StringComparison.Ordinal
                    )
                + "\n    steeled: { modifiers: [ { stat: grit.value, flat: 7 } ] }\n"
        );
        using var sim = Sages(data, 1);
        sim.Step();

        Assert.Equal(2_700, Read(sim, data, First(sim, data), "grit"));
    }

    [Fact]
    public void A_grant_on_a_limit_moves_the_value_which_stays_when_the_zone_is_left()
    {
        // A minimum raised to 30 brings grit up to it; leaving serene lowers the minimum, not the value.
        var data = TestSims.Load(
            Units
                + Traits()
                    .Replace(
                        "modifiers: [ { stat: grit.value, flat: 5 } ]",
                        "modifiers: [ { stat: grit.value.min, flat: 30 } ]",
                        StringComparison.Ordinal
                    )
        );
        using var sim = Sages(data, 1);
        var sage = First(sim, data);
        var grit = sim.Content.KeyOf(Mood(data, "grit"));

        sim.Step();
        Assert.Equal((3_000, 3_000), (Read(sim, data, sage, "grit"), sim.World.Get<StatMin>(sage, grit).Value));
        Steps(sim, 240); // tick 241: tense

        Assert.Equal((3_000, 0), (Read(sim, data, sage, "grit"), sim.World.Get<StatMin>(sage, grit).Value));
    }

    [Fact]
    public void Units_crossing_on_different_ticks_each_have_their_own_zones_grant()
    {
        // calm loses 5 hundredths every 7 ticks: by phase, the sages leave serene over several
        // ticks, so a chunk holds marked and unmarked units. Each sage's grit follows its own zone.
        var data = TestSims.Load(Units.Replace("every: 1s", "every: 7s", StringComparison.Ordinal) + Traits());
        using var sim = Sages(data, 20);
        var calm = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));
        var grit = sim.Content.KeyOf(Mood(data, "grit"));
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var mixed = false;

        for (var tick = 0; tick < 1_720; tick++)
        {
            sim.Step();
            if (tick < 1_660)
                continue; // the crossings come around tick 1 680
            var serene = 0;
            foreach (var chunk in units)
            {
                foreach (var unit in chunk.Entities)
                {
                    var zone = sim.World.Get<GaugeZone>(unit, calm).Index;
                    serene += zone == 2 ? 1 : 0;
                    Assert.Equal(zone == 2 ? 2_500 : 2_000, sim.World.GetStat(unit, grit).Value);
                }
            }
            mixed |= serene is > 0 and < 20;
        }

        Assert.True(mixed); // some tick had sages on both sides
    }

    [Fact]
    public void The_stats_system_computes_units_with_and_without_own_sums_in_one_chunk()
    {
        using var world = new World();
        Loum.LoumComponents.Register(world);
        world.SealComponents();
        var stat = world.CreateEntity();
        var prefab = world.CreatePrefab("units::sage");
        StatColumns.Set(world, prefab, stat, 5_000, new Limits(0, 10_000, Loum.Values.Rate.Never));
        var units = new Entity[4];
        world.Spawn(prefab, units);
        world.Set(units[0], stat, new OwnMods { ValueFlat = 500 });
        world.Set(units[2], stat, new OwnMods { ValueFlat = 500 });

        using var workers = new Workers(1);
        new StatsSystem(world, [stat], new StatMarks(), workers).Run(default);

        Assert.Equal(
            [500, 0, 500, 0], // the second and fourth after a unit with sums: the chain's alone
            units.AsValueEnumerable().Select(u => world.Get<StatFlat>(u, stat).Value).ToArray()
        );
    }

    [Fact]
    public void Many_gauges_granting_nothing_still_make_a_sim()
    {
        var names = ValueEnumerable.Range(0, 15).Select(static i => $"m{i}").JoinToString(", ");
        var gauges = ValueEnumerable
            .Range(0, 15)
            .Select(static i =>
                $"    m{i}: {{ stats: {{ value: {{ start: 50, zones: {{ z{i}: {{ from: 0 }} }} }} }} }}\n"
            )
            .JoinToString("");
        var data = TestSims.Load(
            "sim: { ticks_per_second: 20 }\nfamilies: { types: { brute: { traits: {} } } }\nfactions: { types: { orc: { is: brute, traits: {} } } }\n"
                + $"units:\n  types:\n    sage: {{ is: orc, traits: {{ include: [ {names} ] }} }}\ntraits:\n  types:\n{gauges}"
        );

        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        sim.Step();
    }

    [Fact]
    public void Every_unit_entering_a_zone_on_one_tick_gets_its_grant()
    {
        var data = Load();
        using var sim = Sages(data, 1_000);
        Steps(sim, 241); // every sage leaves serene on tick 241

        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var grit = sim.Content.KeyOf(Mood(data, "grit"));
        var values = new List<int>();
        foreach (var chunk in units)
        {
            foreach (var unit in chunk.Entities)
                values.Add(sim.World.GetStat(unit, grit).Value);
        }

        Assert.Equal(1_000, values.Count);
        Assert.All(values, static v => Assert.Equal(2_000, v));
    }
}
