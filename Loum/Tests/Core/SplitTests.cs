using System.Numerics;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// A sim split over workers ends every tick as the same sim on one thread does (decisions 182,
/// 183 and 185): every unit's stats, own sums, zones, trait bits and <c>while</c>s holding
/// (decision 216), and every zone change in its order. A small M splits a small world, so each
/// pass is cut across tables and chunks.
/// </summary>
public sealed class SplitTests
{
    // Two gauges granting each other, three kinds of unit with different starts and rates: zone
    // changes spread over the ticks, chains of grants, units of three tables in each pass; and
    // `while`s on both gauges' zones, one reading another's grant, flipping as the zones do. The
    // trait they grant declares two linked stats, one with zones (decision 305), started and put to
    // sleep as it comes and goes: a unit's Started words written by both in one tick.
    private static readonly GameData Data = TestSims.Load(
        """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute:
              traits:
                while:
                  - { when: { any: [ { has: serene }, { has: weak } ] }, grants: { include: [restless] } }
                  - { when: [ { has: restless }, { not: { has: strong } } ], grants: { include: [steady] } }
                  - { when: [ { stat: calm.value, below: 55, margin: 3 }, { not: { has: strong } } ], grants: { include: [restless] } }
                  - { when: { stat: grit.value, at_least: 40, margin: 1 }, grants: { include: [steady] } }
        traits:
          types:
            restless:
              modifiers: [ { stat: grit.value, flat: -4 } ]
              stats:
                value:
                  start: 90
                  max: 100
                  decay: { amount: 9, every: 2s }
                  zones:
                    quiet: { from: 0 }
                    wild: { from: 50, modifiers: [ { stat: grit.value, flat: 3 } ] }
                unease: { start: 30, max: 100, decay: { amount: 3, every: 2s } }
            steady: { modifiers: [ { stat: calm.value, percent: 5 } ] }
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    raging: { from: 0 }
                    tense: { from: 40, modifiers: [ { stat: grit.value, flat: -5 } ] }
                    serene: { from: 60, modifiers: [ { stat: grit.value, flat: 5 }, { stat: grit.value, percent: 10 } ] }
            grit:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 1
                  zones:
                    weak: { from: 0, modifiers: [ { stat: calm.value, flat: -3 } ] }
                    firm: { from: 25 }
                    strong: { from: 50, modifiers: [ { stat: calm.value, percent: -10 } ] }
        factions: { types: { orc: { is: brute, traits: {} } } }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70, decay: { amount: 7, every: 3s } } } }, grit: { stats: { value: { start: 30, decay: { amount: 1, every: 2s } } } } } }
            hermit: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 62, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 80, decay: { amount: 3, every: 1s } } } } } }
            pup: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 45 } } } } }
        """
    );

    // Reads every zone change, the tick it was published and the unit by its SimId (D6: never a Flecs id).
    private sealed class ZoneLog(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<(long Tick, long Unit, int Gauge, int From, int To)> Seen { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _changes.Read())
                Seen.Add((tick.Number, change.Unit.Value, change.Gauge.Index, change.From.Index, change.To.Index));
        }
    }

    private static Sim New(int threads, int rowsPerWorker, out Func<ZoneLog> log)
    {
        var start = SimStart
            .Empty.Spawn(Data.Find<UnitEntry>("sage"), 301)
            .Spawn(Data.Find<UnitEntry>("hermit"), 203)
            .Spawn(Data.Find<UnitEntry>("pup"), 57);
        var sim = new Sim(5, Data, start, threads, rowsPerWorker);
        ZoneLog? added = null;
        sim.Add(setup => added = new ZoneLog(setup));
        log = () => added!; // !: Add ran the factory
        return sim;
    }

    // Every unit's stat columns, own sums, zones and bits, by SimId, folded into one number; and how
    // many `while`s hold on them, so the test sees them flip.
    private static (ulong Hash, int Holding) State(Sim sim)
    {
        var rows = new SortedDictionary<long, ulong>();
        void Fold(long id, long value)
        {
            rows.TryGetValue(id, out var hash);
            rows[id] = (hash ^ (ulong)value) * 1_099_511_628_211UL;
        }

        foreach (var stat in sim.Content.StatKeys)
        {
            using var query = sim
                .World.Query()
                .With<SimId>(Access.Read) // 0
                .With<StatValue>(stat, Access.Read) // 1
                .With<StatAcc>(stat, Access.Read) // 2
                .With<StatQ>(stat, Access.Read) // 3
                .With<StatR>(stat, Access.Read) // 4
                .With<StatEvery>(stat, Access.Read) // 5
                .With<StatMin>(stat, Access.Read) // 6
                .With<StatMax>(stat, Access.Read) // 7
                .With<StatFlat>(stat, Access.Read) // 8
                .With<StatPercent>(stat, Access.Read) // 9
                .With<OwnMods>(stat, Access.Read) // 10
                .Build();
            foreach (var chunk in query)
            {
                var ids = chunk.Field<SimId>(0);
                for (var i = 0; i < ids.Length; i++)
                {
                    var id = ids[i].Value;
                    for (var term = 1; term <= 9; term++)
                        Fold(id, Column(chunk, term)[i]);
                    var own = chunk.Field<OwnMods>(10)[i];
                    Fold(id, own.ValueFlat);
                    Fold(id, own.ValuePercent);
                    Fold(id, own.DecayFlat);
                    Fold(id, own.DecayPercent);
                    Fold(id, own.MinFlat);
                    Fold(id, own.MaxFlat);
                }
            }
        }

        foreach (var gauge in sim.Content.GaugeInfos)
        {
            using var query = sim
                .World.Query()
                .With<SimId>(Access.Read)
                .With<GaugeZone>(gauge.Gauge, Access.Read)
                .Build();
            foreach (var chunk in query)
            {
                var ids = chunk.Field<SimId>(0);
                var zones = chunk.Field<GaugeZone>(1);
                for (var i = 0; i < ids.Length; i++)
                    Fold(ids[i].Value, zones[i].Index);
            }
        }

        var bits = sim.Content.Bits;
        var holding = 0;
        var started = bits.Started ?? throw new InvalidOperationException("restless declares a linked stat.");
        using (
            var words = sim.World.Query().With<SimId>(Access.Read).With(bits.Own).With(bits.Holds).With(started).Build()
        )
        {
            foreach (var chunk in words)
            {
                var ids = chunk.Field<SimId>(0);
                var own = chunk.Words(1, bits.Own);
                var holds = chunk.Words(2, bits.Holds);
                var starts = chunk.Words(3, started);
                for (var i = 0; i < ids.Length; i++)
                {
                    Fold(ids[i].Value, (long)own[i * bits.Own.Words]);
                    Fold(ids[i].Value, (long)holds[i * bits.Holds.Words]);
                    Fold(ids[i].Value, (long)starts[i * started.Words]);
                    holding += BitOperations.PopCount(holds[i * bits.Holds.Words]);
                }
            }
        }

        var all = 14_695_981_039_346_656_037UL;
        foreach (var (id, hash) in rows)
            all = (all ^ (ulong)id ^ hash) * 1_099_511_628_211UL;
        return (all, holding);
    }

    // Term `term` (1 to 9) of State's query, as ints.
    private static ReadOnlySpan<int> Column(Query.Chunk chunk, int term) =>
        term switch
        {
            1 => chunk.Ints<StatValue>(1),
            2 => chunk.Ints<StatAcc>(2),
            3 => chunk.Ints<StatQ>(3),
            4 => chunk.Ints<StatR>(4),
            5 => chunk.Ints<StatEvery>(5),
            6 => chunk.Ints<StatMin>(6),
            7 => chunk.Ints<StatMax>(7),
            8 => chunk.Ints<StatFlat>(8),
            _ => chunk.Ints<StatPercent>(9),
        };

    [Theory]
    [InlineData(4, 7)] // every pass over 4 threads, cut into small ranges
    [InlineData(3, 100)] // fewer, larger ranges: a different cut
    public void A_split_sim_ends_every_tick_as_the_sequential_one(int threads, int rowsPerWorker)
    {
        using var one = New(1, 1, out var oneLog);
        using var split = New(threads, rowsPerWorker, out var splitLog);

        var held = new HashSet<int>();
        for (var tick = 1; tick <= 400; tick++)
        {
            one.Step();
            split.Step();
            var state = State(one);
            Assert.True(state.Hash == State(split).Hash, $"The split sim differs after tick {tick}.");
            held.Add(state.Holding);
        }

        Assert.True(oneLog().Seen.Count > 1_500, $"Only {oneLog().Seen.Count} zone changes: the test should see many.");
        Assert.Equal(0, one.Workers.SplitPasses);
        Assert.True(split.Workers.SplitPasses > 400, $"Only {split.Workers.SplitPasses} passes split."); // more than one a tick
        Assert.Equal(oneLog().Seen, splitLog().Seen);
        Assert.True(
            held.Count > 2,
            $"The `while`s held on {held.Count} different counts of units: the test should see them flip."
        );
        Assert.True(one.Content.Bits.WhileCount == 4 && one.Content.Bits.Own.Words == 1); // what State folds: every bit
        // Decision 305: restless's stat comes with it and goes with it, its zone left and placed again.
        var restless = Data.GaugeOf(Data.Stat(new StatKey("restless", "value")));
        Assert.Contains(oneLog().Seen, s => s.Gauge == restless && s.To < 0);
        Assert.Contains(oneLog().Seen, s => s.Gauge == restless && s.From < 0 && s.Tick > 5);
    }
}
