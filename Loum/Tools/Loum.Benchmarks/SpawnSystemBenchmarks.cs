using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// A removal by <see cref="SimId"/> through the SpawnSystem (decisions 141 and 507): finding the unit, then deleting
/// it, each invocation the next unit up from the middle of the ids, so its row is found halfway through the tables,
/// where a pass over every unit would meet it. A new sim for each iteration, so every one removes from the same world.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 2, iterationCount: 10)]
[InvocationCount(500, 1)]
public class SpawnSystemBenchmarks
{
    private Sim _sim = null!; // set by [IterationSetup] before each iteration
    private long _next;

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    [IterationSetup]
    public void Setup()
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    """
                    sim: { ticks_per_second: 20 }
                    families: { types: { brute: { traits: {} } } }
                    factions: { types: { orc: { is: brute, traits: {} } } }
                    units: { types: { grunt: { is: orc, traits: {} } } }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), Count), threads: 1);
        _sim.Step();
        _next = (Count / 2) + 1;
    }

    [IterationCleanup]
    public void Cleanup() => _sim.Dispose();

    /// <summary>One unit removed, between two ticks, as the tests' door removes one.</summary>
    [Benchmark]
    public void Despawn() => _sim.SpawnSystem.DespawnNow(new SimId(_next++));
}
