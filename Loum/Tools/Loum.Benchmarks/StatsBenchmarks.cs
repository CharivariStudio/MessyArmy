using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// Loum's stat systems on a tick with nothing to recompute (decisions 145, 146 and 150): every
/// unit's two stats decaying, each by its own rate, over split columns with SIMD; and the stats
/// system's check that nothing was spawned. Each must report 0 bytes allocated. At 1 and 4 threads
/// (decision 182), both stats in one dispatch (decision 189).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class StatsBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private StatsSystem _stats = null!;
    private DecaySystem _decay = null!;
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
        var sleep = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        // 1 point every 2 seconds and 3 every 10 at 20 ticks a second: the remainder path, every tick.
        StatColumns.Set(_world, goblin, hunger, 10_000, new Limits(0, 10_000, new Rate(1, 40)));
        StatColumns.Set(_world, goblin, sleep, 10_000, new Limits(0, 10_000, new Rate(3, 200)));
        _world.Spawn(goblin, new Entity[Count]);
        _workers = new Workers(Threads);
        _stats = new StatsSystem(_world, [hunger, sleep], new StatMarks(), _workers);
        _decay = new DecaySystem(_world, [hunger, sleep], _workers);
        _stats.Run(default); // the spawn's pass: every unit computed once
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Both stats of every unit lose one tick of their rate, within their limits.</summary>
    [Benchmark(Baseline = true)]
    public void Decay() => _decay.Run(default);

    /// <summary>The stats system on a tick with no spawn: one comparison.</summary>
    [Benchmark]
    public void StatsQuiet() => _stats.Run(default);
}
