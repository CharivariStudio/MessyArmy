using BenchmarkDotNet.Attributes;
using Loum.Authoring;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// Units holding a trait effects stacked (decisions 351 and 353), all changing zone on the same
/// tick, one tick in 40: every one marked has its stat's sums counted whole on the sim's thread, so
/// an iteration is 5 such ticks among 195 quiet ones, and its mean hides that spike. <see cref="Stacks"/> is how many each has: past the first, its sums are written again
/// too. Must report 0 bytes allocated. At 1 and 4 threads (decision 182). A new sim for each
/// iteration of 200 ticks: its stat crosses all its zones in about 360, and past them nothing turns
/// over, so a run left going would time ticks with none of this work.
/// </summary>
[MemoryDiagnoser]
[InvocationCount(200, 1)]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class StacksBenchmarks
{
    private Sim _sim = null!; // set by [IterationSetup] before each iteration

    [Params(100_000, 400_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int Threads { get; set; }

    [Params(1, 3)]
    public int Stacks { get; set; }

    [IterationSetup]
    public void Setup()
    {
        var zones = ValueEnumerable
            .Range(1, 9)
            .Select(static i => $"z{i}: {{ from: {90 + i}, modifiers: [ {{ stat: grit.value, flat: {i} }} ] }}")
            .JoinToString(", ");
        var hooks = ValueEnumerable
            .Range(0, Stacks)
            .Select(static i => $"on_enter_z{9 - i}: [ add: {{ traits: [ scarred ] }} ]")
            .JoinToString(", ");
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    $$"""
                    sim: { ticks_per_second: 20 }
                    families: { types: { brute: { traits: {} } } }
                    factions: { types: { orc: { is: brute, traits: {} } } }
                    units: { types: { grunt: { is: orc, traits: { include: [ calm, grit ], {{hooks}} } } } }
                    traits:
                      types:
                        calm: { stats: { value: { start: 100, max: 100, decay: { amount: 0.5, every: 1s }, zones: { z0: { from: 0 }, {{zones}} } } } }
                        grit: { stats: { value: { start: 20, max: 100 } } }
                        scarred: { stacks: 5, modifiers: [ { stat: grit.value, flat: 1 } ] }
                    """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        _sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), Count), Threads);
        for (var i = 0; i < 20 + (40 * Stacks); i++)
            _sim.Step(); // past the stacks' adding, its buffers grown
    }

    [IterationCleanup]
    public void Cleanup() => _sim.Dispose();

    /// <summary>A tick of the units' zones turning over.</summary>
    [Benchmark]
    public void Tick() => _sim.Step();
}
