using System.Runtime.CompilerServices;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.Values;

namespace Loum.Tests.Core;

// A game's view of stats (decision 150): one term, nine columns underneath.
[Write<Bounded>("$vital")]
public readonly partial struct VitalsQuery;

[Read<Bounded>("$vital"), Read<SimId>]
public readonly partial struct ReadVitalsQuery;

// An optional term after a stat: its native index is past the stat's five.
[Read<Bounded>("$vital"), Read<SimId>(Optional = true)]
public readonly partial struct MaybeNumberedQuery;

// A stat with a fixed target, given to Build.
[Read<Bounded>("stamina")]
public readonly partial struct StaminaQuery;

/// <summary>
/// Stats (decisions 142 to 150): baked with SetStat, computed by the stats system at the first tick
/// after a spawn, decayed every tick by their rate spread over its period, always within their
/// limits; and the game's one-term view of them.
/// </summary>
public sealed class StatsTests
{
    // 20 ticks a second: stamina loses 3 every 20 ticks, calm never moves, grit stops at its floor.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            walker:
              is: orc
              traits:
                vitals:
                  stamina: { start: 1000, max: 1000, decay: { amount: 6, every: 2s } }
                  calm: { start: 50, max: 100 }
                  grit: { start: 12, max: 100, floor: 10, decay: { amount: 20, every: 1s } }
            giant: { is: orc, traits: { vitals: { stamina: { start: 5000, max: 1000 } } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Data);

    private static TraitKey<VitalData> Vital(string key)
    {
        foreach (var unit in Loaded.Entries<UnitEntry>())
        {
            foreach (var (vital, _) in unit.Traits.Keyed<VitalData>())
            {
                if (Loaded.Key(vital) == key)
                    return vital;
            }
        }

        throw new InvalidOperationException($"No unit has the vital {key}.");
    }

    private static Sim Walkers(int count) =>
        new(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("walker"), count));

    // Every unit with the stat, with its SimId, in SimId order.
    private static (long Id, Bounded Stat)[] Stats(Sim sim, string vital)
    {
        var key = sim.Content.KeyOf(Vital(vital));
        var found = new List<(long, Bounded)>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<StatValue>(key, Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
                found.Add((sim.World.Get<SimId>(unit).Value, sim.World.GetStat(unit, key)));
        }
        return found.AsValueEnumerable().OrderBy(static pair => pair.Item1).ToArray();
    }

    [Fact]
    public void A_stat_loses_its_rate_spread_over_its_period_exactly()
    {
        using var sim = Walkers(40);

        for (var tick = 1; tick <= 60; tick++)
        {
            sim.Step();
            foreach (var (id, stat) in Stats(sim, "stamina"))
            {
                // 3 every 20 ticks; the unit's phase is 3 × (SimId mod 20) mod 20, its first remainder.
                var phase = 3 * (id % 20) % 20;
                Assert.Equal(1000 - ((phase + (3 * tick)) / 20), stat.Value);
            }
        }
        Assert.All(Stats(sim, "stamina"), unit => Assert.Equal(1000 - 9, unit.Stat.Value)); // 3 per 20 ticks, for each
    }

    [Fact]
    public void Units_with_the_same_rate_lose_their_points_on_different_ticks()
    {
        using var sim = Walkers(40);

        sim.Step();

        var lost = Stats(sim, "stamina").AsValueEnumerable().Count(static unit => unit.Stat.Value < 1000);
        Assert.Equal(6, lost); // phases 17, 18 and 19 of every 20 units pass the period on the first tick
    }

    [Fact]
    public void A_stat_stays_within_its_limits_and_one_without_a_rate_stays_still()
    {
        using var sim = Walkers(3);

        for (var tick = 0; tick < 10; tick++)
            sim.Step();

        Assert.All(Stats(sim, "grit"), unit => Assert.Equal(new Bounded(10, 10, 100, 10), unit.Stat)); // 1 a tick, down to 10
        Assert.All(Stats(sim, "calm"), unit => Assert.Equal(new Bounded(50, 0, 100, 50), unit.Stat));
    }

    [Fact]
    public void A_start_above_the_limits_is_brought_within_them_at_bake()
    {
        using var sim = new Sim(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("giant"), 1));

        Assert.Equal(1000, Stats(sim, "stamina")[0].Stat.Value);
    }

    [Fact]
    public void The_first_tick_computes_each_unit_and_clears_its_mark()
    {
        using var sim = Walkers(4);
        var key = sim.Content.KeyOf(Vital("stamina"));
        var unit = FirstUnit(sim);
        Assert.True(sim.World.Get<StatsDirty>(unit).Value); // copied from the prefab: marked at spawn
        Assert.Equal(0, sim.World.Get<StatEvery>(unit, key).Value); // not computed yet

        sim.Step();

        Assert.False(sim.World.Get<StatsDirty>(unit).Value);
        Assert.Equal(20, sim.World.Get<StatEvery>(unit, key).Value); // 6 every 40 ticks, reduced to 3 every 20
        Assert.Equal(3, sim.World.Get<StatR>(unit, key).Value);
        Assert.Equal(0, sim.World.Get<StatQ>(unit, key).Value);
    }

    [Fact]
    public void A_unit_spawned_later_is_computed_before_its_first_decay()
    {
        using var sim = Walkers(2);
        sim.Step();
        var walker = sim.Content.PrefabOf(Loaded.Find<UnitEntry>("walker"));
        var late = new Entity[3];
        sim.World.Spawn(walker, late); // through no start and no SimId: any spawn is seen (decision 146)

        sim.Step();

        var key = sim.Content.KeyOf(Vital("grit"));
        Assert.All(late, unit => Assert.Equal(1, sim.World.Get<StatEvery>(unit, key).Value)); // 20 every 20 ticks: 1 a tick
        Assert.All(late, unit => Assert.Equal(11, sim.World.GetStat(unit, key).Value)); // decayed once, rightly
        Assert.All(late, unit => Assert.False(sim.World.Get<StatsDirty>(unit).Value));
    }

    private static Entity FirstUnit(Sim sim)
    {
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
            return chunk.Entities[0];
        throw new InvalidOperationException("No unit.");
    }

    [Fact]
    public void A_game_changes_a_stat_through_its_view_within_the_units_limits()
    {
        using var sim = Walkers(3);
        sim.Step();
        var query = VitalsQuery.Build(sim.World);

        foreach (var chunk in query.Chunks)
        {
            foreach (var stat in chunk.Bounded)
                stat.Change(+1_000_000); // far past Max
        }

        var read = ReadVitalsQuery.Build(sim.World);
        var seen = 0;
        foreach (var chunk in read.Chunks)
        {
            for (var i = 0; i < chunk.Bounded.Length; i++)
            {
                Assert.Equal(chunk.Bounded[i].Max, chunk.Bounded[i].Value);
                seen++;
            }
            foreach (var stat in chunk.Bounded)
                Assert.Equal(stat.Max, stat.Value);
        }
        Assert.Equal(9, seen); // 3 units, 3 stats each
    }

    [Fact]
    public void A_stat_row_by_row_is_its_chunks_on_every_row_read_and_changed_in_place()
    {
        // Decision 510: each of the stat's five columns stepped a row at a time, across every row of every chunk.
        using var sim = Walkers(5);
        sim.Step();
        var expected = new List<(int Value, int Min, int Max, int Base)>();
        foreach (var chunk in ReadVitalsQuery.Build(sim.World).Chunks)
        {
            for (var i = 0; i < chunk.Bounded.Length; i++)
            {
                var stat = chunk.Bounded[i];
                expected.Add((stat.Value, stat.Min, stat.Max, stat.Base));
            }
        }

        var seen = new List<(int Value, int Min, int Max, int Base)>();
        foreach (var row in ReadVitalsQuery.Build(sim.World))
            seen.Add((row.Bounded.Value, row.Bounded.Min, row.Bounded.Max, row.Bounded.Base));
        foreach (var row in VitalsQuery.Build(sim.World))
            row.Bounded.Change(-1_000_000); // far below Min: each row's own floor
        var floors = new List<bool>();
        foreach (var row in ReadVitalsQuery.Build(sim.World))
            floors.Add(row.Bounded.Value == row.Bounded.Min);

        Assert.Equal(15, seen.Count); // 5 units, 3 stats each
        Assert.Equal(expected, seen);
        Assert.Equal(15, floors.Count);
        Assert.All(floors, Assert.True);
    }

    [Fact]
    public void A_stat_view_reads_and_changes_by_index_too()
    {
        using var sim = Walkers(1);
        sim.Step();
        var query = VitalsQuery.Build(sim.World);

        foreach (var chunk in query.Chunks)
        {
            var stat = chunk.Bounded[0];
            stat.Change(long.MinValue); // saturates, then the floor
            Assert.Equal(stat.Min, chunk.Bounded[0].Value);
            Assert.Equal(1, chunk.Bounded.Length);
        }
    }

    [Fact]
    public void An_optional_term_after_a_stat_reads_its_own_match()
    {
        using var sim = Walkers(2);
        var walker = sim.Content.PrefabOf(Loaded.Find<UnitEntry>("walker"));
        sim.World.Spawn(walker, new Entity[3]); // no SimId
        var query = MaybeNumberedQuery.Build(sim.World);

        var (numbered, unnumbered) = (0, 0);
        foreach (var chunk in query.Chunks)
        {
            if (chunk.HasSimId)
                numbered += chunk.Count;
            else
                unnumbered += chunk.Count;
        }

        Assert.Equal((2 * 3, 3 * 3), (numbered, unnumbered)); // per stat: 3 vitals each
    }

    [Theory]
    [InlineData(5, 3, 0, 10, 8)]
    [InlineData(5, -9, 0, 10, 0)]
    [InlineData(5, 9, 0, 10, 10)]
    [InlineData(long.MaxValue - 1, 5, 0, long.MaxValue, long.MaxValue)] // no wrap upwards
    [InlineData(long.MinValue + 1, -5, long.MinValue, 0, long.MinValue)] // nor downwards
    [InlineData(5, 0, 8, 4, 8)] // crossed limits: Min wins, never a throw
    public void A_change_saturates_then_stays_within_the_limits(
        long value,
        long delta,
        long min,
        long max,
        long expected
    ) => Assert.Equal(expected, Bounded.Changed(value, delta, min, max));

    [Theory]
    [InlineData(6, 40, 0, 3, 20)] // reduced
    [InlineData(45, 20, 2, 1, 4)] // whole points and a remainder
    [InlineData(-1, 4, -1, 3, 4)] // a stat that grows: rounded down, remainder positive
    [InlineData(0, 1, 0, 0, 1)] // Rate.Never
    [InlineData(0, 7, 0, 0, 1)]
    public void A_rate_splits_into_whole_points_and_a_reduced_remainder(
        long amount,
        long every,
        long q,
        long r,
        long e
    ) => Assert.Equal(new StatsSystem.EffectiveRate(q, r, e), StatsSystem.Effective(new Rate(amount, every)));

    [Fact]
    public void The_phase_comes_from_the_SimId_and_a_rescale_keeps_the_place_in_the_cycle()
    {
        Assert.Equal(1, StatsSystem.Phase(new StatsSystem.EffectiveRate(0, 3, 4), new SimId(3))); // 3 × 3 mod 4
        Assert.Equal(0, StatsSystem.Phase(new StatsSystem.EffectiveRate(0, 0, 1), new SimId(99)));
        Assert.Equal(
            (long)(((Int128)long.MaxValue - 1) * (12345 % (long.MaxValue / 2)) % (long.MaxValue / 2)),
            StatsSystem.Phase(new StatsSystem.EffectiveRate(0, long.MaxValue - 1, long.MaxValue / 2), new SimId(12345))
        ); // no overflow on large periods
        Assert.Equal(50, StatsSystem.Rescaled(1, 2, 100)); // half way stays half way
        Assert.Equal(7, StatsSystem.Rescaled(7, 9, 9));
    }

    [Fact]
    public void A_remainder_is_the_phase_the_first_time_and_after_a_whole_rate_else_rescaled()
    {
        var quarter = StatsSystem.Effective(new Rate(1, 4)); // (0, 1, 4)

        Assert.Equal(3, StatsSystem.Remainder(0, 0, quarter, new SimId(3))); // first time: the phase
        Assert.Equal(3, StatsSystem.Remainder(0, 1, quarter, new SimId(3))); // from a whole rate: the phase again
        Assert.Equal(2, StatsSystem.Remainder(1, 2, quarter, new SimId(3))); // half way stays half way
        Assert.Equal(0, StatsSystem.Remainder(3, 4, StatsSystem.Effective(Rate.Never), new SimId(3))); // to a whole rate: 0
    }

    // The plain math the decay is checked against: one unit, one tick, in longs, no tricks.
    private static void Oracle(ref long value, ref long acc, long q, long r, long every, long min, long max)
    {
        var lost = q;
        acc += r;
        if (acc >= every)
        {
            acc -= every;
            lost++;
        }
        value = Math.Clamp(value - lost, min, max);
    }

    // A number within the bound SetStat allows (decision 151): at times the bound itself.
    private static int Within(Random random, long low, long high) =>
        (int)(random.Next(8) == 0 ? (random.Next(2) == 0 ? low : high) : random.NextInt64(low, high + 1));

    [Fact]
    public void The_decay_matches_the_plain_math_on_every_length_and_rates_up_to_the_bound()
    {
        var random = new Random(7);
        var bound = Limits.Bound;
        for (var length = 0; length <= 2 * System.Numerics.Vector<int>.Count + 1; length++)
        {
            for (var round = 0; round < 50; round++)
            {
                var columns = new int[7][];
                for (var c = 0; c < 7; c++)
                    columns[c] = new int[length];
                for (var i = 0; i < length; i++)
                {
                    var every = Within(random, 1, bound);
                    var min = Within(random, -bound, bound);
                    columns[0][i] = Within(random, -bound, bound); // value, at times out of range
                    columns[1][i] = Within(random, 0, every - 1); // acc
                    columns[2][i] = Within(random, -bound, bound); // q
                    columns[3][i] = Within(random, 0, every - 1); // r
                    columns[4][i] = every;
                    columns[5][i] = min;
                    columns[6][i] = Within(random, min, bound);
                }
                var value = columns[0].AsValueEnumerable().Select(static v => (long)v).ToArray();
                var acc = columns[1].AsValueEnumerable().Select(static a => (long)a).ToArray();

                for (var tick = 0; tick < 30; tick++)
                {
                    DecaySystem.Decay(
                        columns[0],
                        columns[1],
                        columns[2],
                        columns[3],
                        columns[4],
                        columns[5],
                        columns[6]
                    );
                    for (var i = 0; i < length; i++)
                    {
                        var (q, r, every, min, max) = (
                            columns[2][i],
                            columns[3][i],
                            columns[4][i],
                            columns[5][i],
                            columns[6][i]
                        );
                        Oracle(ref value[i], ref acc[i], q, r, every, min, max);
                    }
                    Assert.Equal(value, columns[0].AsValueEnumerable().Select(static v => (long)v).ToArray());
                    Assert.Equal(acc, columns[1].AsValueEnumerable().Select(static a => (long)a).ToArray());
                }
            }
        }
    }

    [Theory]
    [InlineData(1, 0, 0)] // one trait word: the packed path, 8 units' bits from two vectors
    [InlineData(1, 0, 63)]
    [InlineData(2, 1, 5)] // two words: lane by lane, the trait in the second
    [InlineData(3, 0, 40)]
    public void The_masked_decay_decays_the_holders_as_the_decay_does_and_keeps_the_others(
        int stride,
        int word,
        int bit
    )
    {
        // Decision 305: a linked stat decays only where its trait's bit is on, the others' value
        // and remainder kept; held units in every pattern, a run of 8 with none among them.
        var random = new Random(11);
        var bound = Limits.Bound;
        for (var length = 0; length <= (3 * System.Numerics.Vector<int>.Count) + 1; length++)
        {
            for (var round = 0; round < 30; round++)
            {
                var columns = new int[7][];
                for (var c = 0; c < 7; c++)
                    columns[c] = new int[length];
                var traits = new ulong[length * stride];
                var pattern = round % 4; // all, none, one in two, random
                for (var i = 0; i < length; i++)
                {
                    var every = Within(random, 1, bound);
                    var min = Within(random, -bound, bound);
                    columns[0][i] = Within(random, -bound, bound);
                    columns[1][i] = Within(random, 0, every - 1);
                    columns[2][i] = Within(random, -bound, bound);
                    columns[3][i] = Within(random, 0, every - 1);
                    columns[4][i] = every;
                    columns[5][i] = min;
                    columns[6][i] = Within(random, min, bound);
                    for (var w = 0; w < stride; w++)
                        traits[(i * stride) + w] = (ulong)random.NextInt64() & ~(1UL << bit); // other bits on, never this one by chance
                    var held = pattern switch
                    {
                        0 => true,
                        1 => false,
                        2 => i % 2 == 0,
                        _ => random.Next(2) == 0,
                    };
                    if (held)
                        traits[(i * stride) + word] |= 1UL << bit;
                }
                var before = columns.AsValueEnumerable().Select(static c => c.AsSpan().ToArray()).ToArray();
                var plain = columns.AsValueEnumerable().Select(static c => c.AsSpan().ToArray()).ToArray();

                DecaySystem.DecayHeld(
                    columns[0],
                    columns[1],
                    columns[2],
                    columns[3],
                    columns[4],
                    columns[5],
                    columns[6],
                    traits,
                    stride,
                    word,
                    bit
                );
                DecaySystem.Decay(plain[0], plain[1], plain[2], plain[3], plain[4], plain[5], plain[6]);

                for (var i = 0; i < length; i++)
                {
                    var held = (traits[(i * stride) + word] & (1UL << bit)) != 0;
                    var expected = held ? (plain[0][i], plain[1][i]) : (before[0][i], before[1][i]);
                    Assert.Equal(expected, (columns[0][i], columns[1][i]));
                }
            }
        }
    }

    [Fact]
    public void The_decay_refuses_columns_of_different_lengths()
    {
        var four = new int[4];
        var three = new int[3];
        Assert.Throws<ArgumentOutOfRangeException>(() => DecaySystem.Decay(four, four, four, four, three, four, four));
    }

    [Theory]
    [InlineData(0, 1_073_741_823, 1, 1, null)] // the bound itself
    [InlineData(0, 10, 1_073_741_823, 1, null)]
    [InlineData(-1_073_741_823, 0, -1_073_741_823, 1_073_741_823, null)]
    [InlineData(0, 1_073_741_824, 1, 1, "A stat's limits, decay amount and period stay within")]
    [InlineData(-1_073_741_824, 0, 1, 1, "A stat's limits, decay amount and period stay within")]
    [InlineData(0, 10, -1_073_741_824, 1, "A stat's limits, decay amount and period stay within")]
    [InlineData(0, 10, 1, 1_073_741_824, "A stat's limits, decay amount and period stay within")]
    [InlineData(0, 10, 1, 0, "A stat's decay has a period of 0 ticks: at least 1.")]
    [InlineData(5, 4, 1, 1, "A stat's limits cross: Min 5 is above Max 4.")]
    [InlineData(long.MinValue, 0, 1, 1, "A stat's limits, decay amount and period stay within")] // no Math.Abs overflow
    public void A_stat_past_what_its_columns_hold_is_refused(long min, long max, long amount, long every, string? error)
    {
        var limits = new Limits(min, max, new Rate(amount, every));
        if (error is null)
            StatColumns.Check(limits);
        else
            Assert.StartsWith(error, Assert.Throws<InvalidOperationException>(() => StatColumns.Check(limits)).Message);
    }

    [Fact]
    public void Each_stat_column_is_one_int()
    {
        var columns = typeof(StatValue)
            .Assembly.GetTypes()
            .AsValueEnumerable()
            .Where(static type => type.IsValueType && typeof(IStatColumn).IsAssignableFrom(type))
            .ToArray();
        var sizeOf = typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!;

        Assert.Equal(9, columns.Length);
        Assert.All(columns, column => Assert.Equal(sizeof(int), sizeOf.MakeGenericMethod(column).Invoke(null, null)));
    }

    [Theory]
    [InlineData(2, "A stat is set by a keyed trait")]
    [InlineData(3, "Limits are a stat's base: set the stat with SetStat")]
    public void A_Bake_sets_a_stat_only_whole_and_only_on_a_keyed_trait(long code, string message)
    {
        var data = TestSims.Load(Data + $"\n    odd: {{ is: orc, traits: {{ faults: {{ code: {code} }} }} }}\n");

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.StartsWith(message, error.Message);
    }

    [Theory]
    [InlineData(
        "{ amount: 1, every: 999999999s }",
        "`every` is at most 53687091.15 s (decision 151): this one is 999999999 s."
    )]
    [InlineData(
        "{ amount: 1073741824, every: 1s }",
        "`amount` is at most 1073741823, either way (decision 151): this one is 1073741824."
    )]
    [InlineData(
        "{ amount: -9223372036854775808, every: 1s }",
        "`amount` is at most 1073741823, either way (decision 151)"
    )]
    public void A_rate_past_what_a_stat_holds_is_an_error_at_its_line(string rate, string error)
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Data
                        + $"\n    odd: {{ is: orc, traits: {{ vitals: {{ calm: {{ start: 1, max: 9, decay: {rate} }} }} }} }}\n"
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Contains(
            load.Diagnostics,
            d => d.Message.StartsWith(error, StringComparison.Ordinal) && d.Range.Line > 0
        );
    }

    [Fact]
    public void A_Bake_refuses_limits_that_cross()
    {
        var data = TestSims.Load(
            Data + "\n    odd: { is: orc, traits: { vitals: { calm: { start: 5, max: 3, floor: 4 } } } }\n"
        );

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Equal("A stat's limits cross: Min 4 is above Max 3.", error.Message);
    }

    // A system that builds a fixed-target query from a data key, as a game's would.
    private sealed class Stamina : ISystem
    {
        private readonly StaminaQuery _query;

        public Stamina(SystemSetup setup, TraitKey<VitalData> stamina) =>
            _query = StaminaQuery.Build(setup.World, stamina: setup.KeyOf(stamina));

        public long Total { get; private set; }

        public void Run(in Tick tick)
        {
            Total = 0;
            foreach (var chunk in _query.Chunks)
            {
                foreach (var stat in chunk.Bounded)
                    Total += stat.Value;
            }
        }
    }

    [Fact]
    public void A_system_finds_a_keys_entity_to_build_its_query_with()
    {
        using var sim = Walkers(3);
        Stamina? system = null;
        sim.Add(setup => system = new Stamina(setup, Vital("stamina")));

        sim.Step();

        Assert.Equal(3_000, system!.Total); // !: Add ran the factory
    }

    [Fact]
    public void A_key_from_another_load_is_refused()
    {
        var other = TestSims.Load(Data);
        TraitKey<VitalData>? foreign = null;
        foreach (var unit in other.Entries<UnitEntry>())
        {
            foreach (var (vital, _) in unit.Traits.Keyed<VitalData>())
                foreign ??= vital;
        }
        using var sim = Walkers(1);

        Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Stamina(setup, foreign!)));
    }

    [Fact]
    public void No_key_is_refused()
    {
        using var sim = Walkers(1);

        Assert.Throws<ArgumentNullException>(() => sim.Add(setup => new Stamina(setup, null!)));
    }

    [Fact]
    public void A_sim_with_no_stat_runs_its_stat_systems_on_nothing()
    {
        using var sim = TestSims.New();

        sim.Step();

        Assert.Empty(sim.Content.StatKeys);
    }
}
