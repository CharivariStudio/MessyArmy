using BenchmarkDotNet.Attributes;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>
/// A type's trait passing down (decisions 272 and 331 to 333): the faction holds <c>fear</c> or
/// not on alternate runs, as a <c>shared</c> <c>while</c>'s grant or an effect (e1-1) makes it (its
/// `while`, never holding here, makes <c>fear</c> one the faction can gain, its stat one the sums follow), so
/// each run its companion composes what passes down again, every chunk below is visited and
/// marked, and every unit's sums and the stat <c>fear</c> changes are computed again: one tick of
/// the whole sim. <see cref="Quiet"/> is the same tick with nothing passing down flipping. Must
/// report 0 bytes allocated. At 1 and 4 threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class SharedBenchmarks
{
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions: { types: { orc: { is: brute, traits: {}, shared: { average: [ calm.value ], while: [ { when: { has: raging }, grants: { include: [fear] } } ] } } } }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit ] } }
        traits:
          types:
            calm: { stats: { value: { start: 70, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 100 } } }
            fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
        """;

    private Sim _sim = null!; // set by [GlobalSetup] before any benchmark runs
    private Entity _orc;
    private ulong[] _live = [];
    private int _fear;

    [Params(1_000, 1_000_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var load = GameData.Load(
            [("data.yaml", Data)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), Count), Threads);
        _orc = _sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        _live = new ulong[_sim.Content.Companions.Live.Words];
        _fear = data.Find<TraitEntry>("fear").Index;
        _sim.Step(); // the spawned units' first tick: not the flip measured
        Flip(); // buffers grown once: the runs measured allocate nothing
        Flip();
    }

    [GlobalCleanup]
    public void Cleanup() => _sim.Dispose();

    /// <summary>The faction gains or loses <c>fear</c>, then a tick: every unit's grit computed again.</summary>
    [Benchmark]
    public void Flip()
    {
        _sim.World.GetWords(_orc, _sim.Content.Companions.Live, _live);
        _live[_fear >> 6] ^= 1UL << (_fear & 63);
        _sim.World.SetWords(_orc, _sim.Content.Companions.Live, _live);
        _sim.Step();
    }

    /// <summary>A tick where nothing passes down anew: what passes down composed, no chunk visited for it.</summary>
    [Benchmark]
    public void Quiet() => _sim.Step();
}
