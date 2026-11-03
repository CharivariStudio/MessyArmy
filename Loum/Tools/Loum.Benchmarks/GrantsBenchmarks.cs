using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// A famine's tick after its zones pass (decisions 173, 175 and 181): every unit marked, its own
/// sums set from its zone's grants by the grants service, then the stat they grant computed again
/// by the stats system's second pass. Every unit starving: the same sums, so one computation a
/// chunk. Must report 0 bytes allocated. At 1 and 4 threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class GrantsBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private Query _marked = null!;
    private StatMarks _marks = null!;
    private GrantsSystem _grants = null!;
    private StatsSystem _stats = null!;
    private Workers _workers = null!;

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var hunger = _world.CreateEntity();
        var happiness = _world.CreateEntity();
        var hungerGauge = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, hunger, 1_000, new Limits(0, 10_000, new Rate(1, 40)));
        StatColumns.Set(_world, goblin, happiness, 5_000, new Limits(0, 10_000, new Rate(1, 200)));
        _world.Set(goblin, hungerGauge, new GaugeZone(0)); // every unit starving
        _world.Spawn(goblin, new Entity[Count]);
        _marks = new StatMarks();
        _workers = new Workers(Threads);
        var starving = new StatMods(-2_000, 0, 0, 0, 0, 0, 0, 0);
        _grants = new GrantsSystem(
            _world,
            [
                new SimContent.GaugeInfo(
                    hungerGauge,
                    hunger,
                    [0, 2_000, 5_000],
                    200,
                    [
                        [(happiness, starving)],
                        [],
                        [],
                    ]
                ),
            ],
            _marks,
            _workers
        );
        _stats = new StatsSystem(_world, _grants.Stats, _marks, _workers, marksOnly: true); // happiness: what the grants change
        _marked = _world.Query().With<StatsDirty>(Access.ReadWrite).Build();
        Famine(); // buffers grown once: the runs measured allocate nothing
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _marked.Dispose();
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Every unit marked as the zones pass marks it, its grants set, its stats computed.</summary>
    [Benchmark]
    public void Famine()
    {
        foreach (var chunk in _marked)
            chunk.Field<StatsDirty>(0).Fill(new StatsDirty { Value = true });
        _marks.Count = Count;
        _grants.Run(default);
        _stats.Run(default);
    }

    /// <summary>A quiet tick: nothing marked, both return at once.</summary>
    [Benchmark]
    public void Quiet()
    {
        _grants.Run(default);
        _stats.Run(default);
    }
}
