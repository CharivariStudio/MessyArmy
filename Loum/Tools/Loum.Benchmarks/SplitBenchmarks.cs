using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// Where splitting starts to pay (decision 187's M): the decay, Loum's cheapest pass a row, on 4
/// threads, from a few thousand units, for several M; an M larger than every count runs on one
/// thread, the baseline. Must report 0 bytes allocated.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class SplitBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private DecaySystem _decay = null!;
    private Workers _workers = null!;

    [Params(4_000, 8_000, 16_000, 32_000, 64_000)]
    public int Count { get; set; }

    [Params(1_000_000_000, 1_024, 2_048, 4_096, 8_192, 16_384)]
    public int RowsPerWorker { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var hunger = _world.CreateEntity();
        var sleep = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, hunger, 10_000, new Limits(0, 10_000, new Rate(1, 40)));
        StatColumns.Set(_world, goblin, sleep, 10_000, new Limits(0, 10_000, new Rate(3, 200)));
        _world.Spawn(goblin, new Entity[Count]);
        _workers = new Workers(4, RowsPerWorker);
        new StatsSystem(_world, [hunger, sleep], new StatMarks(), _workers).Run(default); // every unit computed once
        _decay = new DecaySystem(_world, [hunger, sleep], _workers);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Both stats of every unit lose one tick of their rate, both in one dispatch.</summary>
    [Benchmark]
    public void Decay() => _decay.Run(default);
}
