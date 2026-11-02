using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>
/// Spawning every unit of a prefab in one call, into a fresh world each time. Spawning allocates
/// (Flecs grows its tables), unlike a tick: this measures how much and how fast.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, iterationCount: 10)]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class SpawnBenchmarks
{
    private Units _units = null!; // set by [IterationSetup] before each run
    private Entity[] _spawned = [];

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _units = new Units(0);
        _spawned = new Entity[Count];
    }

    [IterationCleanup]
    public void Cleanup() => _units.Dispose();

    [Benchmark]
    public void Spawn() => _units.World.Spawn(_units.Prefab, _spawned);
}
