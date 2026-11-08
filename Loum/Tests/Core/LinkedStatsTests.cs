using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Linked stats in play (decisions 279, 282, 299 and 305): a stat a trait gained in play declares
/// has its columns on every unit that can gain the trait, asleep; it starts from its start when the
/// trait comes, decays and places its zones only while the unit holds the trait, and leaves its
/// zone, with that zone's grants, when the trait goes.
/// </summary>
public sealed class LinkedStatsTests
{
    // calm starts at 70 and loses 5 hundredths a tick: serene until tick 241 (below 60 minus the 2
    // margin), then tense, where brutes gain berserk. berserk's rage starts at 100 and loses 1 a
    // tick: in frenzy, grit +5, until it's below 50. `rager` holds berserk from its data; `rock` can
    // gain it, holding no calm to ever be tense; `scout`, an elf, can't.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute:
              traits:
                while:
                  - { when: { has: tense }, grants: { include: [ berserk ] } }
            elf: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
            wood: { is: elf, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } } } }
            rager: { is: orc, traits: { include: [ grit, berserk ], grit: { stats: { value: { start: 20 } } } } }
            rock: { is: orc, traits: {} }
            scout: { is: wood, traits: { include: [ grit ] } }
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
                    serene: { from: 60 }
            grit: { stats: { value: { start: 0, max: 100 } } }
            berserk:
              stats:
                rage:
                  start: 100
                  max: 100
                  decay: { amount: 20, every: 1s }
                  zones:
                    spent: { from: 0 }
                    frenzy: { from: 50, modifiers: [ { stat: grit.value, flat: 5 } ] }
        """;

    private static readonly GameData Data = TestSims.Load(Text);

    private static readonly StatKey Rage = new("berserk", "rage");

    // A system reading every zone change of the rage, as a presenter would: the tick before's, so a
    // change published at tick N is seen at N + 1.
    private sealed class Watcher(SystemSetup setup, int gauge) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<(long Tick, int From, int To)> Seen { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _changes.Read())
            {
                if (change.Gauge.Index == gauge)
                    Seen.Add((tick.Number, change.From.Index, change.To.Index));
            }
        }
    }

    private static (Sim Sim, Watcher Watcher) Spawned(string unit, int count = 1)
    {
        var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>(unit), count));
        Watcher? watcher = null;
        var gauge = Data.GaugeOf(Data.Stat(Rage));
        sim.Add(setup => watcher = new Watcher(setup, gauge));
        return (sim, watcher!); // !: Add ran the factory
    }

    private static Entity Only(Sim sim)
    {
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in units)
            return chunk.Entities[0];
        throw new InvalidOperationException("No unit.");
    }

    // A stat's key entity by its trait: berserk's rage, another trait's value; in `data`, Data unless given.
    private static Entity Key(Sim sim, string trait, GameData? data = null) =>
        sim.Content.KeyOf((data ?? Data).Stat(new StatKey(trait, trait == "berserk" ? "rage" : "value")));

    private static int Value(Sim sim, Entity unit, string trait) =>
        sim.World.Get<StatValue>(unit, Key(sim, trait)).Value;

    private static int Read(Sim sim, Entity unit, string trait) => sim.World.GetStat(unit, Key(sim, trait)).Value;

    private static int Zone(Sim sim, Entity unit) =>
        sim.World.Get<GaugeZone>(unit, sim.Content.GaugeOf(Data.Stat(Rage))).Index;

    private static bool Holds(Sim sim, Entity unit)
    {
        var own = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(unit, sim.Content.Bits.Own, own);
        return TraitBits.Test(own, Data.Find<TraitEntry>("berserk").Index);
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    private static void Nudge(Sim sim, Entity unit, string trait, int to, GameData? data = null) =>
        sim.World.Set(unit, Key(sim, trait, data), new StatValue { Value = to });

    [Fact]
    public void A_linked_stat_is_on_every_unit_that_can_gain_its_trait_and_no_other()
    {
        var rage = Data.Stat(Rage);
        using var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("scout"), 1));
        var key = sim.Content.KeyOf(rage);

        Assert.True(sim.World.Has<StatValue>(sim.Content.PrefabOf(Data.Find<FamilyEntry>("brute")), key)); // where the `while` is written
        Assert.True(sim.World.Has<StatValue>(sim.Content.PrefabOf(Data.Find<UnitEntry>("rock")), key));
        Assert.False(sim.World.Has<StatValue>(sim.Content.PrefabOf(Data.Find<UnitEntry>("scout")), key));
        var linked = Assert.Single(sim.Content.Linked); // calm and grit are never gained in play
        Assert.Equal((key, Data.Find<TraitEntry>("berserk").Index, 0), (linked.Stat, linked.Trait, linked.Slot));
    }

    [Fact]
    public void A_linked_stat_sleeps_on_a_unit_without_its_trait()
    {
        var (sim, watcher) = Spawned("sage");
        using var _ = sim;
        Steps(sim, 200); // serene: no berserk
        var sage = Only(sim);

        Assert.False(Holds(sim, sage));
        Assert.Equal(10_000, Value(sim, sage, "berserk")); // its start, never decayed
        Assert.Equal(-1, Zone(sim, sage)); // in no zone
        Assert.Empty(watcher.Seen);
        Assert.Equal(2_000, Read(sim, sage, "grit"));
    }

    [Fact]
    public void Gaining_the_trait_starts_its_stat_and_places_its_zone_with_its_grants()
    {
        var (sim, watcher) = Spawned("sage");
        using var _ = sim;
        var sage = Only(sim);
        Nudge(sim, sage, "berserk", 3_000); // what an asleep stat holds is never read

        Steps(sim, 241); // tick 241: tense, berserk gained
        Assert.True(Holds(sim, sage));
        Assert.Equal(10_000, Value(sim, sage, "berserk")); // its start, not what it held (decision 279)
        Assert.Equal(-1, Zone(sim, sage)); // placed by the next threshold pass
        Steps(sim, 1);

        Assert.Equal(9_900, Value(sim, sage, "berserk")); // a tick's decay
        Assert.Equal(1, Zone(sim, sage)); // frenzy
        Assert.Equal(2_500, Read(sim, sage, "grit")); // frenzy's grant
        Steps(sim, 1);
        Assert.Equal([(243L, -1, 1)], watcher.Seen); // published at 242
    }

    [Fact]
    public void A_linked_stat_leaves_a_zone_by_its_value_while_its_trait_holds()
    {
        var (sim, watcher) = Spawned("sage");
        using var _ = sim;
        var sage = Only(sim);

        Steps(sim, 292); // 100 at 241, 100 lost a tick: 49 at 292

        Assert.True(Holds(sim, sage));
        Assert.Equal(4_900, Value(sim, sage, "berserk"));
        Assert.Equal(0, Zone(sim, sage)); // spent
        Assert.Equal(2_000, Read(sim, sage, "grit"));
        Steps(sim, 1);
        Assert.Equal([(243L, -1, 1), (293L, 1, 0)], watcher.Seen);
    }

    [Fact]
    public void Losing_the_trait_leaves_its_zone_and_its_grants_and_the_stat_sleeps()
    {
        var (sim, watcher) = Spawned("sage");
        using var _ = sim;
        var sage = Only(sim);
        Steps(sim, 245); // in frenzy
        var asleep = Value(sim, sage, "berserk");

        Nudge(sim, sage, "calm", 7_000); // serene again
        Steps(sim, 1); // 246: berserk lost, after the decay
        Assert.False(Holds(sim, sage));
        Steps(sim, 1); // 247: its zone left (decision 282)

        Assert.Equal(-1, Zone(sim, sage));
        Assert.Equal(2_000, Read(sim, sage, "grit"));
        Steps(sim, 1);
        Assert.Equal((248L, 1, -1), watcher.Seen[^1]); // published at 247
        Steps(sim, 20);
        Assert.Equal(asleep - 100, Value(sim, sage, "berserk")); // the tick it was lost decayed it once, then never
    }

    [Fact]
    public void The_trait_coming_back_starts_its_stat_over()
    {
        var (sim, _) = Spawned("sage");
        using var __ = sim;
        var sage = Only(sim);
        Steps(sim, 260);
        Nudge(sim, sage, "calm", 7_000);
        Steps(sim, 5); // lost, its zone left

        Nudge(sim, sage, "calm", 4_500); // tense again
        Steps(sim, 1);

        Assert.True(Holds(sim, sage));
        Assert.Equal(10_000, Value(sim, sage, "berserk")); // from its start, not where it was
        Steps(sim, 1);
        Assert.Equal(1, Zone(sim, sage));
    }

    [Fact]
    public void A_unit_holding_the_trait_from_its_data_holds_its_stat_as_any_other()
    {
        var (sim, watcher) = Spawned("rager");
        using var _ = sim;
        var rager = Only(sim);

        Steps(sim, 1);

        Assert.False(Holds(sim, rager)); // no bit: its template holds it
        Assert.Equal(9_900, Value(sim, rager, "berserk"));
        Assert.Equal(1, Zone(sim, rager)); // placed at spawn, before the decay
        Assert.Equal(2_500, Read(sim, rager, "grit"));
        Steps(sim, 1);
        Assert.Equal([(2L, -1, 1)], watcher.Seen);
    }

    [Fact]
    public void A_unit_that_can_gain_the_trait_but_never_does_keeps_it_asleep()
    {
        var (sim, watcher) = Spawned("rock", 3);
        using var _ = sim;

        Steps(sim, 300);

        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var visited = 0;
        foreach (var chunk in units)
        {
            foreach (var rock in chunk.Entities)
            {
                Assert.Equal(10_000, Value(sim, rock, "berserk"));
                Assert.Equal(-1, Zone(sim, rock));
                visited++;
            }
        }
        Assert.Equal(3, visited);
        Assert.Empty(watcher.Seen);
    }

    // The text with `old` replaced, which it holds once: a test's own data is never quietly the base's.
    private static string Replaced(string text, string old, string with)
    {
        Assert.Equal(1, text.Split(old).Length - 1);
        return text.Replace(old, with, StringComparison.Ordinal);
    }

    // orc averages its units' rage (decision 310), read at the faction by brute's `while`;
    // berserk's own `while` grants weary below 60 of rage, a threshold on its own stat.
    private static readonly GameData Watched = TestSims.Load(
        Replaced(
            Replaced(
                Replaced(
                    Text,
                    "    orc: { is: brute, traits: {} }",
                    "    orc: { is: brute, traits: {}, shared: { average: [ { stat: berserk.rage, by: units } ] } }"
                ),
                "          - { when: { has: tense }, grants: { include: [ berserk ] } }",
                "          - { when: { has: tense }, grants: { include: [ berserk ] } }\n"
                    + "          - { when: { has: frenzy, scope: faction }, grants: { include: [ calmed ] } }"
            ),
            "    berserk:\n      stats:",
            "    calmed: {}\n"
                + "    weary: { modifiers: [ { stat: grit.value, flat: -3 } ] }\n"
                + "    berserk:\n"
                + "      while: [ { when: { stat: berserk.rage, below: 60 }, grants: { include: [ weary ] } } ]\n"
                + "      stats:"
        )
    );

    [Fact]
    public void A_watched_average_of_a_linked_stat_counts_only_the_units_holding_it()
    {
        using var sim = new Sim(
            1,
            Watched,
            SimStart.Empty.Spawn(Watched.Find<UnitEntry>("sage"), 1).Spawn(Watched.Find<UnitEntry>("rock"), 2)
        );
        var orc = sim.Content.CompanionOf(Watched.Find<FactionEntry>("orc"));
        var gauge = sim.Content.GaugeOf(Watched.Stat(Rage));

        Steps(sim, 200);
        Assert.Equal(
            (-1, 0),
            (sim.World.Get<TemplateAverage>(orc, gauge).Zone.Index, sim.World.Get<TemplateAverage>(orc, gauge).Count)
        ); // no holder: no units (decision 239)
        Steps(sim, 50); // the sage gained berserk at 241, 100 of rage then 100 lost a tick

        var average = sim.World.Get<TemplateAverage>(orc, gauge);
        Assert.Equal((1, 1, 9_100), (average.Zone.Index, average.Count, average.Value)); // the sage's alone, the rocks' asleep 100s not counted
    }

    [Fact]
    public void A_threshold_on_a_linked_stat_is_off_on_a_unit_not_holding_it()
    {
        using var sim = new Sim(1, Watched, SimStart.Empty.Spawn(Watched.Find<UnitEntry>("sage"), 1));
        var sage = Only(sim);
        var grit = sim.Content.KeyOf(Watched.Stat(new StatKey("grit", "value")));
        var threshold = Assert.Single(sim.Content.Thresholds);
        bool On()
        {
            var own = new ulong[sim.Content.Bits.Own.Words];
            sim.World.GetWords(sage, sim.Content.Bits.Own, own);
            return TraitBits.Test(own, threshold.Bit);
        }

        Steps(sim, 282); // gained at 241: 59 of rage at 282, below 60
        Assert.True(On());
        Steps(sim, 1);
        Assert.Equal(2_000 + 500 - 300, sim.World.GetStat(sage, grit).Value); // frenzy's +5 (until 49 of rage) and weary's -3
        Nudge(sim, sage, "calm", 7_000, Watched); // berserk lost: its stat asleep at 58
        Steps(sim, 2);

        Assert.False(On()); // its threshold off though its asleep value is below 60 (decision 280)
        Assert.Equal(2_000, sim.World.GetStat(sage, grit).Value);
    }

    [Fact]
    public void A_trait_granted_through_a_granted_traits_while_brings_its_stat()
    {
        // brute grants frenzied while tense, and frenzied's own `while` grants berserk: a `while` a
        // trait that can be granted carries may hold on any unit (decision 220's holders), so
        // every unit can gain berserk, and the chain settles in the tick (decision 223).
        var data = TestSims.Load(
            Replaced(
                Replaced(
                    Text,
                    "          - { when: { has: tense }, grants: { include: [ berserk ] } }",
                    "          - { when: { has: tense }, grants: { include: [ frenzied ] } }"
                ),
                "    berserk:\n      stats:",
                "    frenzied: { while: [ { when: { has: tense }, grants: { include: [ berserk ] } } ] }\n"
                    + "    berserk:\n      stats:"
            )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        var sage = Only(sim);
        var rage = sim.Content.KeyOf(data.Stat(Rage));

        Steps(sim, 242);

        Assert.True(sim.World.Has<StatValue>(sim.Content.PrefabOf(data.Find<UnitEntry>("scout")), rage));
        Assert.Equal(9_900, sim.World.Get<StatValue>(sage, rage).Value); // started at 241
    }

    [Fact]
    public void A_stat_started_in_play_takes_its_phase_as_a_spawned_units_does()
    {
        // Decision 143's phase: rage losing 1 every 3 s, units gaining berserk together lose their
        // extra point on different ticks, by SimId, as a new unit's stats do (decision 279).
        var data = TestSims.Load(Replaced(Text, "decay: { amount: 20, every: 1s }", "decay: { amount: 1, every: 3s }"));
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 3));
        var rage = sim.Content.KeyOf(data.Stat(Rage));
        var rate = StatsSystem.Effective(new Loum.Values.Rate(100, 60)); // 1 every 3 s, in hundredths and ticks

        Steps(sim, 241); // all three gained berserk, started and computed whole

        using var units = sim.World.Query().With<SimId>(Access.Read).With<StatAcc>(rage, Access.Read).Build();
        var phases = new List<(long Id, int Acc)>();
        foreach (var chunk in units)
        {
            var ids = chunk.Field<SimId>(0);
            var accs = chunk.Ints<StatAcc>(1);
            for (var i = 0; i < ids.Length; i++)
                phases.Add((ids[i].Value, accs[i]));
        }
        Assert.Equal(3, phases.Count);
        (long, int)[] expected =
        [
            .. phases.AsValueEnumerable().Select(p => (p.Id, (int)StatsSystem.Phase(rate, new SimId(p.Id)))),
        ];
        Assert.Equal(expected, phases.ToArray());
        Assert.True(phases.AsValueEnumerable().Select(static p => p.Acc).Distinct().Count() > 1, "The phases differ.");
    }
}
