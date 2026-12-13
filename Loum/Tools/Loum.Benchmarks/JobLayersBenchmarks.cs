using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;

namespace Loum.Benchmarks;

/// <summary>
/// Decision 513's job layers at scale: a tick of 1M units each holding a job on one layer, a dig, its system running
/// every one; against the same units each holding a rest above it on a second layer, the rest's system running every
/// one and the dig's finding none to run, its query walking the paused rows' bits. Loum's test game's <c>dig</c> and
/// <c>rest</c>; every digger strong and holding grit, so the stats pass reads every unit. Each iteration's jobs given
/// again in a tick not measured, so each measured tick is a job's second.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 2, iterationCount: 15)]
[InvocationCount(1, 1)]
public class JobLayersBenchmarks
{
    private const int Sites = 100;

    private Sim _sim = null!; // set by [GlobalSetup]

    [Params(1_000_000)]
    public int Count { get; set; }

    /// <summary>How many layers each unit holds a job on: a dig alone, or a rest above it.</summary>
    [Params(1, 2)]
    public int Layers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    """
                    sim: { ticks_per_second: 20 }
                    clans: { types: { moles: { traits: {} } } }
                    beasts: { types: { digger: { is: moles, traits: { include: [ strong, grit ], grit: { stats: { value: { start: 20 } } } } } } }
                    traits:
                      types:
                        strong: {}
                        digging: { modifiers: [ { stat: grit.value, flat: 5 } ] }
                        grit: { stats: { value: { start: 0, max: 100 } } }
                    jobs: { layers: [ urge, task ], types: { dig: { layer: task, requires: [ strong ], grants: digging }, haul: { layer: task }, rest: { layer: urge } } }
                    """
                ),
            ],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<BeastEntry>("digger"), Count), threads: 1);
        _sim.Add(static setup => new Digging(setup));
        _sim.Add(static setup => new Resting(setup));
        _sim.Step();
    }

    [GlobalCleanup]
    public void Cleanup() => _sim.Dispose();

    // Each iteration's jobs given again, each unit's dig and, on two layers, its rest above it, in a tick not measured:
    // a dig never reaches Digging.Deepest, a rest never Resting.Restful.
    [IterationSetup]
    public void Give()
    {
        for (var unit = 1; unit <= Count; unit++)
        {
            _sim.Send(0, new AssignDigger(Id(unit), Id(Count + 1 + (unit % Sites))));
            if (Layers == 2)
                _sim.Send(0, new GoRest(Id(unit), Id(Count + 1), 0));
        }
        _sim.Step();
    }

    /// <summary>A tick of every unit's jobs: on one layer, every dig run; on two, every rest run, every dig paused.</summary>
    [Benchmark]
    public void Tick() => _sim.Step();

    private static SimId Id(long value) => new(value);
}
