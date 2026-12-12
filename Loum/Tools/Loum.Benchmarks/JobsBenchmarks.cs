using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;

namespace Loum.Benchmarks;

/// <summary>
/// Decision 512's jobs at scale: the tick 10,000 units are each given a job by a command, among 1M, through Spawning's
/// slot with the index and the events, beside the same tick with no command. Loum's test game's <c>dig</c>, each job on
/// one of 100 sites; every digger strong and holding grit, so the stats pass reads every unit. One sim, its jobs taken
/// off again before each iteration, so each measures 10,000 new jobs.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 2, iterationCount: 15)]
[InvocationCount(1, 1)]
public class JobsBenchmarks
{
    private const int Assigned = 10_000;
    private const int Sites = 100;

    private Sim _sim = null!; // set by [GlobalSetup]

    [Params(1_000_000)]
    public int Count { get; set; }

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
        _sim.Step();
    }

    [GlobalCleanup]
    public void Cleanup() => _sim.Dispose();

    // Each iteration's 10,000 commands, the jobs the iteration before gave taken off first, in a tick not measured.
    [IterationSetup(Target = nameof(Assign))]
    public void Queue()
    {
        for (var unit = 1; unit <= Assigned; unit++)
            _sim.Send(0, new Unassign(Id(unit)));
        _sim.Step();
        for (var unit = 1; unit <= Assigned; unit++)
            _sim.Send(0, new AssignDigger(Id(unit), Id(Count + 1 + (unit % Sites))));
    }

    /// <summary>A tick with no command: what the tick costs at this size alone.</summary>
    [Benchmark(Baseline = true)]
    public void Tick() => _sim.Step();

    /// <summary>The tick applying 10,000 assignments: their checks, the slot's adds and grants, the index and the events.</summary>
    [Benchmark]
    public void Assign() => _sim.Step();

    private static SimId Id(long value) => new(value);
}
