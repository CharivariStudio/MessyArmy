using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// Loum's zones pass on a tick with no change (decisions 159 and 174): every unit's zone in two
/// gauges, checked against its stat with the margin. Must report 0 bytes allocated. At 1 and 4
/// threads (decision 182), one gauge at a time (decision 186).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class ZonesBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private ZonesSystem _zones = null!;
    private Workers _workers = null!;

    [Params(1, 4)]
    public int Threads { get; set; }

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    /// <summary>With a value modifier on every unit: each value read with it (decision 152), no fast path.</summary>
    [Params(false, true)]
    public bool Modified { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var hunger = _world.CreateEntity();
        var sleep = _world.CreateEntity();
        var hungerGauge = _world.CreateEntity();
        var sleepGauge = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, hunger, 10_000, new Limits(0, 10_000, Rate.Never));
        StatColumns.Set(_world, goblin, sleep, 7_000, new Limits(0, 10_000, Rate.Never));
        _world.Set(goblin, hungerGauge, GaugeZone.None);
        _world.Set(goblin, sleepGauge, GaugeZone.None);
        if (Modified)
        {
            _world.Set(goblin, hunger, new StatFlat { Value = 100 });
            _world.Set(goblin, sleep, new StatFlat { Value = 100 });
        }
        _world.Spawn(goblin, new Entity[Count]);
        _workers = new Workers(Threads);
        var events = new SimEvents(_workers.Count);
        _zones = new ZonesSystem(
            _world,
            [
                new SimContent.GaugeInfo(
                    hungerGauge,
                    hunger,
                    [0, 2_000, 5_000],
                    200,
                    [
                        [],
                        [],
                        [],
                    ]
                ),
                new SimContent.GaugeInfo(
                    sleepGauge,
                    sleep,
                    [0, 2_000, 5_000],
                    200,
                    [
                        [],
                        [],
                        [],
                    ]
                ),
            ],
            events.Add<ZoneChanged>(),
            new StatMarks(),
            _workers
        );
        _zones.Run(default); // every unit placed: the ticks measured change nothing
        events.NextTick();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Both gauges of every unit checked: no zone changes.</summary>
    [Benchmark]
    public void Zones() => _zones.Run(default);
}
