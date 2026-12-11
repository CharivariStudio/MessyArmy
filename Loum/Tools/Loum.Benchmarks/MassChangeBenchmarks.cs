using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>
/// Decision 305's mass change, beside decision 511: the tick every unit's calm leaves `high` for `low` at once, each
/// zone a named trait with its component, stored as bits since its zone changes it, so the change flips bits and moves
/// no table, as before trait components; calm, its template's, stored as a table, its tag on every unit. A new sim each
/// iteration, two ticks in, the third measured.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 1, iterationCount: 10)]
[InvocationCount(1, 1)]
public class MassChangeBenchmarks
{
    private Sim _sim = null!; // set by [IterationSetup] before each iteration

    [Params(100_000, 1_000_000)]
    public int Count { get; set; }

    [IterationSetup]
    public void Setup()
    {
        // 50.10, 5 hundredths a tick down: 50.05, 50.00 (high still), then 49.95 on the third tick, every unit at once.
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    """
                    sim: { ticks_per_second: 20 }
                    families: { types: { brute: { traits: {} } } }
                    factions: { types: { orc: { is: brute, traits: {} } } }
                    units: { types: { grunt: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 50.1, decay: { amount: 1, every: 1s } } } } } } } }
                    traits:
                      types:
                        calm: { stats: { value: { start: 0, max: 100, margin: 0, zones: { low: { from: 0 }, high: { from: 50 } } } } }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), Count), threads: 1);
        _sim.Step();
        _sim.Step();
    }

    [IterationCleanup]
    public void Cleanup() => _sim.Dispose();

    /// <summary>The tick every unit changes zone.</summary>
    [Benchmark]
    public void MassChange() => _sim.Step();
}

/// <summary>`calm`'s component, the template's: stored as a table, its tag on every unit.</summary>
[TraitComponent("calm", "value")]
public readonly partial struct Calm;

/// <summary>`low`, a zone of calm: stored as bits.</summary>
[TraitComponent("low")]
public readonly partial struct Low;

/// <summary>`high`, the other: bits too.</summary>
[TraitComponent("high")]
public readonly partial struct High;
