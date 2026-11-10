using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Two states alike have one future, however they were reached (decision 402): rows drift from
/// <see cref="SimId"/> order and a load puts them back, so whatever can depend on the order of a
/// pass's events gets them by <see cref="SimId"/>, and nothing else sorts (decision 405); a
/// template's events keep the order set at build, and a declared event its game's for a reader of
/// it, its hooks by its subject's <see cref="SimId"/>. The continuation test across a real load is s4's.
/// </summary>
public sealed class EventOrderTests
{
    private const int FutureTicks = 400;

    private static readonly GameData BeastsData = GameData
        .Load(
            [("beasts.yaml", Beasts.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets") // never written
        )
        .Data!; // !: the game's data has no error

    // ---------- helpers

    private static void Steps(Sim sim, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
    }

    // Each row's SimId, table by table, in the order a pass over rows visits them.
    private static long[] Rows(Sim sim)
    {
        var rows = new List<long>();
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var id in chunk.Field<SimId>(0))
                rows.Add(id.Value);
        }
        return [.. rows];
    }

    private static Entity Unit(Sim sim, long id)
    {
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            var ids = chunk.Field<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        throw new InvalidOperationException($"No unit {id}.");
    }

    private static void SetStat(Sim sim, GameData data, long unit, string trait, int value) =>
        sim.World.Set(
            Unit(sim, unit),
            sim.Content.KeyOf(data.Stat(new StatKey(trait, "value"))),
            new StatValue { Value = value }
        );

    private static Sim NewBeasts(bool game, int threads, int cubs = 8)
    {
        var sim = new Sim(1, BeastsData, Beasts.Start(BeastsData, cubs), threads, rowsPerWorker: 1);
        if (game)
            Beasts.AddSystems(sim, BeastsData);
        return sim;
    }

    // The same checksum now, and after every tick to come.
    private static void OneFuture(Sim first, Sim second)
    {
        Assert.Equal(first.Checksum(), second.Checksum());
        for (var tick = 1; tick <= FutureTicks; tick++)
        {
            first.Step();
            second.Step();
            Assert.True(first.Checksum() == second.Checksum(), $"The two differ {tick} tick(s) on.");
        }
    }

    // What a game's system reads of each stream Loum publishes, each thing as a save would name it.
    private sealed class Log(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _units = setup.Events<ZoneChanged>();
        private readonly EventReader<TemplateZoneChanged> _types = setup.Events<TemplateZoneChanged>();
        private readonly EventReader<EffectApplied> _effects = setup.Events<EffectApplied>();

        public List<(long Tick, long Unit, int Gauge, int From, int To)> Units { get; } = [];

        public List<(long Tick, string? Template, int Gauge, int From, int To)> Types { get; } = [];

        public List<(long Tick, long Unit, string? Template, int Effect, long Amount)> Effects { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _units.Read())
                Units.Add((tick.Number, change.Unit.Value, change.Gauge.Index, change.From.Index, change.To.Index));
            foreach (var change in _types.Read())
            {
                Types.Add(
                    (
                        tick.Number,
                        setup.CompanionName(change.Template),
                        change.Gauge.Index,
                        change.From.Index,
                        change.To.Index
                    )
                );
            }
            foreach (var applied in _effects.Read())
            {
                Effects.Add(
                    (
                        tick.Number,
                        applied.Unit.Value,
                        setup.CompanionName(applied.Subject),
                        applied.Effect.Index,
                        applied.Amount
                    )
                );
            }
        }
    }

    // A reader after the first, which finds the stream sorted already.
    private sealed class SecondReader(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _units = setup.Events<ZoneChanged>();

        public List<long> Units { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _units.Read())
                Units.Add(change.Unit.Value);
        }
    }

    private static Log Logging(Sim sim)
    {
        Log? log = null;
        sim.Add(setup => log = new Log(setup));
        return log!; // !: Add ran the factory
    }

    // ---------- decision 402's riot

    // Each unit's temper puts it in a zone whose hook answers `starving` by what it does to its
    // faction's `riot`: `hot` adds it, `meek` removes it.
    private const string Riot = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions: { types: { orc: { is: brute, traits: {} } } }
        units: { types: { grunt: { is: orc, traits: { include: [ hunger, temper ] } } } }
        traits:
          types:
            riot: {}
            hunger: { stats: { value: { start: 100, max: 100, zones: { starving: { from: 0 }, fed: { from: 50 } } } } }
            temper:
              stats:
                value:
                  start: 0
                  max: 100
                  zones:
                    meek: { from: 0, on_enter_starving: [ remove: { traits: [ riot ], scope: faction } ] }
                    hot: { from: 50, on_enter_starving: [ add: { traits: [ riot ], scope: faction } ] }
        """;

    private static bool Rioting(Sim sim, GameData data)
    {
        var live = new ulong[sim.Content.Companions.Live.Words];
        sim.World.GetWords(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), sim.Content.Companions.Live, live);
        return TraitBits.Test(live, data.Find<TraitEntry>("riot").Index);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(1, false)]
    [InlineData(4, false)]
    public void The_later_SimIds_hook_wins_at_one_level_whatever_the_rows(int threads, bool laterAdds)
    {
        // Units 1 to 5, delete 2: rows [1, 5, 3, 4], a load's [1, 3, 4, 5]. Units 3 and 5 enter
        // `starving` on one tick; 5's hook runs last, in both, the later one winning (decision 347).
        var data = TestSims.Load(Riot);
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 5),
            threads,
            rowsPerWorker: 1
        );
        SetStat(sim, data, 3, "temper", laterAdds ? 0 : 10_000);
        SetStat(sim, data, 5, "temper", laterAdds ? 10_000 : 0);
        Steps(sim, 2);
        sim.World.Delete(Unit(sim, 2));
        Assert.Equal([1L, 5, 3, 4], Rows(sim));

        SetStat(sim, data, 3, "hunger", 0);
        SetStat(sim, data, 5, "hunger", 0);
        sim.Step();

        Assert.Equal(laterAdds, Rioting(sim, data));
    }

    // ---------- the future, however rows got where they are

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 4)]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    public void How_rows_got_out_of_order_changes_no_checksum_for_the_ticks_to_come(bool game, int threads)
    {
        using var first = NewBeasts(game, threads);
        using var second = NewBeasts(game, threads);
        Steps(first, 2);
        Steps(second, 2);

        first.World.Delete(Unit(first, 2));
        first.World.Delete(Unit(first, 5));
        second.World.Delete(Unit(second, 5));
        second.World.Delete(Unit(second, 2));
        Assert.NotEqual(Rows(first), Rows(second));

        OneFuture(first, second);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 4)]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    public void Many_units_gone_in_either_order_change_no_checksum_for_the_ticks_to_come(bool game, int threads)
    {
        using var first = NewBeasts(game, threads, cubs: 64);
        using var second = NewBeasts(game, threads, cubs: 64);
        Steps(first, 2);
        Steps(second, 2);

        for (var id = 2L; id <= 64; id += 3)
            first.World.Delete(Unit(first, id));
        for (var id = 62L; id >= 2; id -= 3)
            second.World.Delete(Unit(second, id));
        Assert.NotEqual(Rows(first), Rows(second));

        OneFuture(first, second);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 4)]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    public void The_order_tables_came_to_be_changes_no_checksum_for_the_ticks_to_come(bool game, int threads)
    {
        using var first = NewBeasts(game, threads);
        using var second = NewBeasts(game, threads);

        first.World.Set(Unit(first, 1), new Pace());
        first.World.Set(Unit(first, 2), new Odds());
        second.World.Set(Unit(second, 2), new Odds());
        second.World.Set(Unit(second, 1), new Pace());
        Assert.NotEqual(Rows(first), Rows(second));

        OneFuture(first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_split_pass_gives_the_sequential_ones_future_with_rows_out_of_order(bool game)
    {
        using var one = NewBeasts(game, threads: 1, cubs: 16);
        using var split = NewBeasts(game, threads: 4, cubs: 16);
        Steps(one, 2);
        Steps(split, 2);
        foreach (var sim in (Sim[])[one, split])
        {
            sim.World.Delete(Unit(sim, 2));
            sim.World.Delete(Unit(sim, 5));
        }

        OneFuture(one, split);
    }

    // ---------- every publisher

    // Two gauges; orc holds `morale` itself, a companion holding a gauge's columns (decision 334);
    // grunts and scouts mixed, so a type's units are never one run of SimIds.
    private const string Mixed = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions:
          types:
            orc:
              is: brute
              traits: {}
              shared:
                include: [ morale ]
                morale: { stats: { value: { start: 100, decay: { amount: 20, every: 1s } } } }
            elf: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ morale, calm ] } }
            scout: { is: elf, traits: { include: [ morale, calm ] } }
        traits:
          types:
            calm: { stats: { value: { start: 100, max: 100, decay: { amount: 30, every: 1s }, zones: { low: { from: 0 }, high: { from: 50 } } } } }
            morale: { stats: { value: { start: 100, max: 100, decay: { amount: 20, every: 1s }, zones: { down: { from: 0 }, up: { from: 50 } } } } }
        """;

    private static Sim NewMixed(GameData data, int threads) =>
        new(
            1,
            data,
            SimStart
                .Empty.Spawn(data.Find<UnitEntry>("grunt"), 4)
                .Spawn(data.Find<UnitEntry>("scout"), 4)
                .Spawn(data.Find<UnitEntry>("grunt"), 4),
            threads,
            rowsPerWorker: 1
        );

    // A run of Mixed with rows out of order, read as a game's system does.
    private static Log MixedRun(int threads)
    {
        var data = TestSims.Load(Mixed);
        using var sim = NewMixed(data, threads);
        var log = Logging(sim);
        Steps(sim, 2);
        sim.World.Delete(Unit(sim, 2));
        sim.World.Delete(Unit(sim, 7));
        var rows = Rows(sim);
        Assert.NotEqual(rows.AsValueEnumerable().Order().ToArray(), rows);
        log.Units.Clear(); // the start's placing, with rows still in order
        Steps(sim, 200);
        Assert.Equal(20, log.Units.Count); // the ten left, each down through two gauges
        return log;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_pass_publishes_each_holder_once_by_SimId(int threads)
    {
        // Decision 402's D5: no two events of a pass tie, so nothing is left to the sort's choice.
        var log = MixedRun(threads);

        foreach (var pass in log.Units.AsValueEnumerable().GroupBy(static u => (u.Tick, u.Gauge)).ToArray())
        {
            var units = pass.AsValueEnumerable().Select(static u => u.Unit).ToArray();
            Assert.Equal(units.AsValueEnumerable().Order().Distinct().ToArray(), units);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_companion_holding_a_gauges_stat_never_reaches_a_pass_over_rows(int threads)
    {
        // Orc's own stat changes zone through the type-stats pass: every holder a pass sees has a SimId.
        var log = MixedRun(threads);

        Assert.Contains(log.Types, static t => t.Template == "factions.orc" && t.From >= 0); // moved, not just placed
        Assert.All(log.Units, static u => Assert.True(u.Unit > 0, "A gauge's holder has no SimId."));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Every_stream_reads_alike_however_rows_got_out_of_order(int threads)
    {
        using var first = NewBeasts(game: true, threads, cubs: 32);
        using var second = NewBeasts(game: true, threads, cubs: 32);
        var firstLog = Logging(first);
        var secondLog = Logging(second);
        Steps(first, 2);
        Steps(second, 2);
        foreach (var id in (long[])[2, 5, 11, 12, 20])
            first.World.Delete(Unit(first, id));
        foreach (var id in (long[])[20, 12, 11, 5, 2])
            second.World.Delete(Unit(second, id));
        Assert.NotEqual(Rows(first), Rows(second));

        Steps(first, FutureTicks);
        Steps(second, FutureTicks);

        Assert.NotEmpty(firstLog.Units);
        Assert.NotEmpty(firstLog.Types);
        Assert.NotEmpty(firstLog.Effects);
        Assert.Equal(firstLog.Units, secondLog.Units);
        Assert.Equal(firstLog.Types, secondLog.Types);
        Assert.Equal(firstLog.Effects, secondLog.Effects);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_templates_events_keep_the_order_set_at_build_whatever_the_rows(int threads)
    {
        // Every level's average drops out of `high` on one tick, and each faction's own stat with
        // it: the types' own stats first, then the gauge's averages, deepest first.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { shared: { average: [ calm.value ] }, types: { brute: { traits: {} } } }
            factions:
              shared: { average: [ calm.value ] }
              types:
                orc: { is: brute, traits: {}, shared: { include: [ morale ] } }
                elf: { is: brute, traits: {}, shared: { include: [ morale ] } }
            units:
              types:
                grunt: { is: orc, traits: { include: [ calm ] } }
                scout: { is: elf, traits: { include: [ calm ] } }
            traits:
              types:
                calm: { stats: { value: { start: 100, max: 100, zones: { low: { from: 0 }, high: { from: 50 } } } } }
                morale: { stats: { value: { start: 100, max: 100, zones: { down: { from: 0 }, up: { from: 50 } } } } }
            """
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 4).Spawn(data.Find<UnitEntry>("scout"), 4),
            threads,
            rowsPerWorker: 1
        );
        var log = Logging(sim);
        Steps(sim, 2);
        sim.World.Delete(Unit(sim, 1));
        sim.World.Delete(Unit(sim, 6));
        log.Types.Clear();
        var calm = sim.Content.KeyOf(data.Stat(new StatKey("calm", "value")));
        var morale = sim.Content.KeyOf(data.Stat(new StatKey("morale", "value")));
        foreach (var id in (long[])[2, 3, 4, 5, 7, 8])
            sim.World.Set(Unit(sim, id), calm, new StatValue());
        sim.World.Set(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), morale, new StatValue());
        sim.World.Set(sim.Content.CompanionOf(data.Find<FactionEntry>("elf")), morale, new StatValue());

        Steps(sim, 2); // published on the first, read on the second

        Assert.Equal(
            [
                "factions.elf",
                "factions.orc",
                "units.grunt",
                "units.scout",
                "factions.elf",
                "factions.orc",
                "families.brute",
            ],
            log.Types.AsValueEnumerable().Select(static t => t.Template ?? "").ToArray()
        );
    }

    // Pokes its targets on one tick, in the order given: a game's system with its own rule for it.
    private sealed class Poker(SystemSetup setup) : ISystem
    {
        private readonly EventPublisher<Poked> _publisher = setup.Publisher<Poked>();

        public Entity[] Targets { get; set; } = [];

        public void Run(in Tick tick)
        {
            foreach (var target in Targets)
                _publisher.Publish(new Poked(target));
            Targets = [];
        }
    }

    [Fact]
    public void What_a_declared_events_hooks_applied_reads_by_SimId_whatever_order_its_game_published_it()
    {
        // Decision 405: a hook on the unit itself fires as published, nothing else being able to tell,
        // and what it published is sorted for whoever reads it.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units: { types: { grunt: { is: orc, traits: { include: [ calm ], on_poke: [ add: { stat: calm.value, amount: 1 } ] } } } }
            traits:
              types:
                calm: { stats: { value: { start: 50, max: 100 } } }
            """
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 5));
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        var log = Logging(sim);
        sim.Step();

        poker!.Targets = [Unit(sim, 5), Unit(sim, 3), Unit(sim, 4)]; // !: Add ran the factory
        Steps(sim, 2); // published on the first, read on the second

        Assert.Equal([3L, 4, 5], log.Effects.AsValueEnumerable().Select(static e => e.Unit).ToArray());
    }

    // ---------- decision 405: when the sort runs

    // Each unit's temper puts it in a zone: on `starving`, or on a poke, `hot` adds 10 to what it aims
    // at and `meek` takes 10. What `effectEnd` names: its faction's own stat, or the unit's own.
    private static string Aiming(string effectEnd) =>
        $$"""
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ] } } } }
            units: { types: { grunt: { is: orc, traits: { include: [ hunger, temper, pride ] } } } }
            traits:
              types:
                morale: { stats: { value: { start: 95, max: 100 } } }
                pride: { stats: { value: { start: 95, max: 100 } } }
                hunger: { stats: { value: { start: 100, max: 100, zones: { starving: { from: 0 }, fed: { from: 50 } } } } }
                temper:
                  stats:
                    value:
                      start: 0
                      max: 100
                      zones:
                        meek:
                          from: 0
                          on_enter_starving: [ add: { {{effectEnd}}, amount: -10 } ]
                          on_poke: [ add: { {{effectEnd}}, amount: -10 } ]
                        hot:
                          from: 50
                          on_enter_starving: [ add: { {{effectEnd}}, amount: 10 } ]
                          on_poke: [ add: { {{effectEnd}}, amount: 10 } ]
            """;

    private const string AtTheFaction = "stat: morale.value, scope: faction";

    private const string OnItself = "stat: pride.value";

    // Six units with 2 and 4 deleted, in one order or the other: rows [1, 6, 3, 5] or [1, 5, 3, 6], 3
    // and 5 hot and meek, so 3 comes first in one history and last in the other.
    private static Sim Aimed(GameData data, bool deleteTwoFirst, int threads = 1, Action<Sim>? systems = null)
    {
        var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 6), threads, rowsPerWorker: 1);
        systems?.Invoke(sim);
        SetStat(sim, data, 3, "temper", 10_000);
        Steps(sim, 2);
        var (first, second) = deleteTwoFirst ? (2L, 4L) : (4L, 2L);
        sim.World.Delete(Unit(sim, first));
        sim.World.Delete(Unit(sim, second));
        Assert.Equal(deleteTwoFirst ? [1L, 6, 3, 5] : [1L, 5, 3, 6], Rows(sim));
        return sim;
    }

    private static void Starve(Sim sim, GameData data)
    {
        SetStat(sim, data, 3, "hunger", 0);
        SetStat(sim, data, 5, "hunger", 0);
    }

    private static int Morale(Sim sim, GameData data) =>
        sim
            .World.Get<StatValue>(
                sim.Content.CompanionOf(data.Find<FactionEntry>("orc")),
                sim.Content.KeyOf(data.Stat(new StatKey("morale", "value")))
            )
            .Value;

    private static int Own(Sim sim, GameData data, long unit, string trait) =>
        sim.World.Get<StatValue>(Unit(sim, unit), sim.Content.KeyOf(data.Stat(new StatKey(trait, "value")))).Value;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_hook_on_the_unit_itself_sorts_nothing_with_rows_out_of_order(bool deleteTwoFirst)
    {
        var data = TestSims.Load(Aiming(OnItself));
        using var sim = Aimed(data, deleteTwoFirst);
        var scans = sim.EventSorts.Scans;
        Starve(sim, data);

        sim.Step();
        sim.Step();

        Assert.Equal(scans, sim.EventSorts.Scans);
        Assert.Equal(10_000, Own(sim, data, 3, "pride")); // 95 + 10, capped
        Assert.Equal(8_500, Own(sim, data, 5, "pride")); // it fired, on each
    }

    [Fact]
    public void Hooks_on_the_units_themselves_in_either_order_give_one_future_with_nothing_sorted()
    {
        var data = TestSims.Load(Aiming(OnItself));
        using var first = Aimed(data, deleteTwoFirst: true);
        using var second = Aimed(data, deleteTwoFirst: false);
        Starve(first, data);
        Starve(second, data);

        OneFuture(first, second);

        Assert.Equal(0, first.EventSorts.Sorts);
        Assert.Equal(0, second.EventSorts.Sorts);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    public void A_hook_aiming_at_something_shared_sorts_and_gives_one_result_in_any_order_of_rows(
        int threads,
        bool deleteTwoFirst
    )
    {
        // Decision 405's picture: 3 then 5, 95 up to the cap and 10 down, 90; the other way, 95.
        var data = TestSims.Load(Aiming(AtTheFaction));
        using var sim = Aimed(data, deleteTwoFirst, threads);
        var scans = sim.EventSorts.Scans;
        Starve(sim, data);

        sim.Step();

        Assert.Equal(9_000, Morale(sim, data));
        Assert.True(sim.EventSorts.Scans > scans, "Nothing looked at the order.");
    }

    [Fact]
    public void A_hook_aiming_at_something_shared_sorts_only_rows_out_of_order()
    {
        // Rows [1, 6, 3, 5]: 3 before 5, in order, so a scan and no sort; rows [1, 5, 3, 6], a sort.
        var data = TestSims.Load(Aiming(AtTheFaction));
        using var inOrder = Aimed(data, deleteTwoFirst: true);
        using var outOfOrder = Aimed(data, deleteTwoFirst: false);
        var scans = inOrder.EventSorts.Scans;
        var sorts = outOfOrder.EventSorts.Sorts;
        Starve(inOrder, data);
        Starve(outOfOrder, data);

        inOrder.Step();
        outOfOrder.Step();

        Assert.Equal(scans + 1, inOrder.EventSorts.Scans);
        Assert.Equal(sorts + 1, outOfOrder.EventSorts.Sorts);
    }

    [Fact]
    public void Hooks_aiming_at_something_shared_in_either_order_give_one_future()
    {
        var data = TestSims.Load(Aiming(AtTheFaction));
        using var first = Aimed(data, deleteTwoFirst: true);
        using var second = Aimed(data, deleteTwoFirst: false);
        Starve(first, data);
        Starve(second, data);

        OneFuture(first, second);
    }

    [Fact]
    public void One_pass_fires_before_the_next_whatever_their_SimIds()
    {
        // What #79 gave: pass by pass, not all of the tick's by SimId. Unit 5 changes zone in the first
        // gauge and unit 3 in the second, so 5's hook runs first though 3 is the smaller: 95 down to 85,
        // and up to the cap, where 3 then 5 would give 100 then 90.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ] } } } }
            units:
              types:
                grunt:
                  is: orc
                  traits:
                    include: [ alpha, beta ]
                    on_enter_alpha_low: [ add: { stat: morale.value, amount: -10, scope: faction } ]
                    on_enter_beta_low: [ add: { stat: morale.value, amount: 20, scope: faction } ]
            traits:
              types:
                morale: { stats: { value: { start: 95, max: 100 } } }
                alpha: { stats: { value: { start: 100, max: 100, zones: { alpha_low: { from: 0 }, alpha_high: { from: 50 } } } } }
                beta: { stats: { value: { start: 100, max: 100, zones: { beta_low: { from: 0 }, beta_high: { from: 50 } } } } }
            """
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 5));
        Steps(sim, 2);
        SetStat(sim, data, 5, "alpha", 0);
        SetStat(sim, data, 3, "beta", 0);

        sim.Step();

        Assert.Equal(10_000, Morale(sim, data));
    }

    [Theory]
    [InlineData(3L, 5L)]
    [InlineData(5L, 3L)]
    public void Two_declared_events_on_a_shared_hook_published_in_either_order_give_one_result(long first, long second)
    {
        var data = TestSims.Load(Aiming(AtTheFaction));
        Poker? poker = null;
        using var sim = Aimed(data, deleteTwoFirst: true, systems: s => s.Add(setup => poker = new Poker(setup)));

        poker!.Targets = [Unit(sim, first), Unit(sim, second)]; // !: Add ran the factory
        sim.Step();

        Assert.Equal(9_000, Morale(sim, data));
    }

    [Fact]
    public void Declared_events_on_a_hook_on_the_unit_itself_sort_nothing()
    {
        var data = TestSims.Load(Aiming(OnItself));
        Poker? poker = null;
        using var sim = Aimed(data, deleteTwoFirst: true, systems: s => s.Add(setup => poker = new Poker(setup)));

        poker!.Targets = [Unit(sim, 5), Unit(sim, 3)]; // !: Add ran the factory
        sim.Step();

        Assert.Equal(0, sim.EventSorts.Scans);
        Assert.Equal(10_000, Own(sim, data, 3, "pride"));
        Assert.Equal(8_500, Own(sim, data, 5, "pride"));
    }

    [Fact]
    public void A_declared_event_on_a_gone_subject_or_one_holding_no_traits_is_kept_by_no_list()
    {
        var data = TestSims.Load(Aiming(AtTheFaction));
        Poker? poker = null;
        using var sim = Aimed(data, deleteTwoFirst: true, systems: s => s.Add(setup => poker = new Poker(setup)));
        var scans = sim.EventSorts.Scans;
        var gone = sim.World.CreateEntity();
        sim.World.Delete(gone);

        poker!.Targets = [gone, sim.World.CreateEntity(), Unit(sim, 3)]; // !: Add ran the factory
        sim.Step();

        Assert.Equal(scans, sim.EventSorts.Scans); // one kept: nothing to order
        Assert.Equal(10_000, Morale(sim, data));
    }

    [Fact]
    public void A_declared_event_on_a_type_is_kept_before_the_units_it_is_published_with()
    {
        // A type aims at something shared by what it is, so a unit's hook on the unit itself sorts too.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {}, shared: { on_poke: [ add: { stat: calm.value, amount: -60, scope: self } ] } }
            units: { types: { grunt: { is: orc, traits: { include: [ calm ], on_poke: [ add: { stat: calm.value, amount: 30 } ] } } } }
            traits:
              types:
                calm: { stats: { value: { start: 50, max: 100 } } }
            """
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 3));
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        sim.Step();

        // Published unit first: at 50 + 30 - 60 it would be 20; the type's first, 50 - 50 (at 0) + 30.
        poker!.Targets = [Unit(sim, 1), sim.Content.CompanionOf(data.Find<FactionEntry>("orc"))]; // !: Add ran the factory
        sim.Step();

        Assert.Equal(3_000, Own(sim, data, 1, "calm"));
    }

    [Fact]
    public void A_stream_nobody_reads_sorts_nothing_with_rows_out_of_order()
    {
        using var sim = NewBeasts(game: false, threads: 1, cubs: 32);
        Steps(sim, 2);
        sim.World.Delete(Unit(sim, 2));
        sim.World.Delete(Unit(sim, 5));
        ZoneCount? published = null;
        sim.Watch(setup => published = new ZoneCount(setup)); // a watcher reads as published: no sort

        Steps(sim, FutureTicks);

        // !: Watch ran the factory
        Assert.True(published!.Changes > 0, "No zone event was published: nothing could have been sorted.");
        Assert.Equal(0, sim.EventSorts.Scans);
    }

    // How many zone changes were published since it was added (#88).
    private sealed class ZoneCount(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public long Changes { get; private set; }

        public void Watch(in Tick tick) => Changes += _changes.Read().Length;
    }

    [Fact]
    public void A_checksum_sorts_no_stream_and_ignores_the_order_of_rows()
    {
        // Published on this tick, read by nobody: the two streams differ, and what's hashed doesn't.
        var data = TestSims.Load(Aiming(OnItself));
        using var first = Aimed(data, deleteTwoFirst: true);
        using var second = Aimed(data, deleteTwoFirst: false);
        Starve(first, data);
        Starve(second, data);
        first.Step();
        second.Step();

        Assert.Equal(first.Checksum(), second.Checksum());
        Assert.Equal(first.Checksum(), first.Checksum());
        Assert.Equal(0, first.EventSorts.Scans);
    }

    [Fact]
    public void A_game_reading_sorts_each_pass_once_and_a_second_reader_reads_the_same()
    {
        var data = TestSims.Load(Aiming(OnItself));
        Log? log = null;
        SecondReader? other = null;
        using var sim = Aimed(
            data,
            deleteTwoFirst: false,
            systems: s =>
            {
                log = Logging(s);
                s.Add(setup => other = new SecondReader(setup));
            }
        );
        Starve(sim, data);
        sim.Step();
        log!.Units.Clear(); // !: Aimed ran it
        other!.Units.Clear(); // !: likewise
        var sorts = sim.EventSorts.Sorts;

        sim.Step();

        Assert.Equal([3L, 5], log.Units.AsValueEnumerable().Select(static u => u.Unit).ToArray());
        Assert.Equal([3L, 5], other.Units);
        Assert.Equal(sorts + 2, sim.EventSorts.Sorts); // the zones' pass and the effects', each once for all
    }
}
