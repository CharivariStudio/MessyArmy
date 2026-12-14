using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// The SpawnSystem's second slot (decision 512): a tick whose system asks 10,000 adds of a [State], each to a unit
/// of its own spread across the population, from its pass, applied after the game's systems, against the same asked by
/// one command's handler, applied at the first slot, and a tick asking nothing. Each unit has a stat decaying, so the
/// tick has Loum's passes to run. A new sim each iteration, two ticks in, the third measured.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 1, iterationCount: 10)]
[InvocationCount(1, 1)]
public class SecondSlotBenchmarks
{
    private const int Adds = 10_000;

    private Sim _sim = null!; // set by [IterationSetup] before each iteration
    private Asking _asking = null!; // the same

    [Params(100_000, 1_000_000)]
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
                    units: { types: { grunt: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 80, decay: { amount: 1, every: 1s } } } } } } } }
                    traits:
                      types:
                        calm: { stats: { value: { start: 0, max: 100 } } }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), Count), threads: 1);
        Asking? made = null;
        _sim.Add(setup => made = new Asking(setup, Count / Adds));
        _asking = made!; // !: Add ran the factory
        _sim.Step();
        _sim.Step();
    }

    [IterationCleanup]
    public void Cleanup() => _sim.Dispose();

    /// <summary>A tick asking nothing.</summary>
    [Benchmark(Baseline = true)]
    public void Quiet() => _sim.Step();

    /// <summary>A tick whose command's handler asks the adds: the first slot.</summary>
    [Benchmark]
    public void FromAHandler()
    {
        _sim.Send(0, new AskAdds());
        _sim.Step();
    }

    /// <summary>A tick whose system's pass asks the adds: the second slot.</summary>
    [Benchmark]
    public void FromAPass()
    {
        _asking.InPass = true;
        _sim.Step();
    }

    // The command asking the adds.
    [ConsoleHidden]
    internal readonly record struct AskAdds;

    // Asks a Position for every `stride`th unit, `Adds` of them, in its handler or, once told, in its pass.
    private sealed class Asking : ISystem, ICommandHandler<AskAdds>
    {
        private readonly SpawnSystem _spawning;
        private readonly int _stride;

        public Asking(SystemSetup setup, int stride)
        {
            _spawning = setup.SpawnSystem();
            _stride = stride;
            setup.Handle(this);
        }

        public bool InPass { get; set; }

        public void Handle(in Tick tick, in Command<AskAdds> command) => Ask();

        public void Run(in Tick tick)
        {
            if (InPass)
                Ask();
            InPass = false;
        }

        private void Ask()
        {
            for (var i = 0; i < Adds; i++)
                _spawning.Add(new SimId(1 + ((long)i * _stride)), new Position { X = i, Y = -i });
        }
    }
}
