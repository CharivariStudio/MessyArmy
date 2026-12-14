using BenchmarkDotNet.Attributes;
using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.TestGame;

namespace Loum.Benchmarks;

/// <summary>
/// What the snapshot costs the sim's thread a tick (decision 517 as amended, #401, its B1-2): a tick alone, a tick then
/// mode A's build, its channels copied into their writers' columns, and a tick then mode B's publish, the same copy then
/// every column copied whole into a buffer and handed over, with the presenter's take beside it. The publish's own cost
/// is its row less the tick's. Loum's test game's diggers, each with its template, its job on two layers, its id and its
/// traits: about 70 bytes a unit across the previous and current columns, near Messy's.
/// </summary>
[MemoryDiagnoser]
public class PublishBenchmarks
{
    private Sim _ticked = null!; // set by [GlobalSetup]
    private SimSession _built = null!;
    private SimSession _published = null!;

    [Params(100_000, 1_000_000)]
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
                    beasts: { types: { digger: { is: moles, traits: { include: [ strong ] } } } }
                    traits: { types: { strong: {} } }
                    jobs: { layers: [ urge, task ], types: { dig: { layer: task, requires: [ strong ] }, haul: { layer: task }, rest: { layer: urge } } }
                    """
                ),
            ],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _ticked = Sim(data);
        _built = Session(data);
        _published = Session(data);
        _published.Snapshot.StartBuffers();
        for (var i = 0; i < 3; i++)
        {
            TickAndPublish(); // every buffer grown
            _published.Snapshot.Take();
        }
    }

    private Sim Sim(GameData data)
    {
        var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<BeastEntry>("digger"), Count), threads: 1);
        sim.Add(static setup => new Digging(setup));
        return sim;
    }

    private SimSession Session(GameData data)
    {
        var session = new SimSession(Sim(data));
        session.Snapshot.Component<SimId>();
        _ = session.Snapshot.Traits;
        session.Step(1);
        return session;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _ticked.Dispose();
        _built.Dispose();
        _published.Dispose();
    }

    /// <summary>A tick with no snapshot: what the rows below take on top of it is the snapshot's.</summary>
    [Benchmark(Baseline = true)]
    public void Tick() => _ticked.Step();

    /// <summary>Mode A: a tick, then every channel copied into its writer's columns, the frame reading them as they are.</summary>
    [Benchmark]
    public void TickAndBuild() => _built.Step(1);

    /// <summary>Mode B: a tick, then the same copy, every column copied whole into the back buffer and handed over.</summary>
    [Benchmark]
    public void TickAndPublish() => _published.PublishTick(0);

    /// <summary>Mode B, both sides: a tick and its publish, then the presenter taking the buffer.</summary>
    [Benchmark]
    public void TickPublishAndTake()
    {
        _published.PublishTick(0);
        _published.Snapshot.Take();
    }
}
