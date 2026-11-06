using BenchmarkDotNet.Attributes;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// Decision 305's measure: one stat's decay over 1M units as today (<c>Decay</c>), against a
/// linked stat's, masked by each unit's trait bit (<c>DecayHeld</c>), the bits on for every unit,
/// one unit in two, the first half or none. The loops alone, on one chunk's columns: a linked
/// stat's query walks its tables as any other's (one chunk each).
/// </summary>
[MemoryDiagnoser]
public class MaskedDecayBenchmarks
{
    /// <summary>Which units hold the stat.</summary>
    public enum Held
    {
        All,
        Alternating,
        FirstHalf,
        None,
    }

    private int[] _value = [];
    private int[] _acc = [];
    private int[] _q = [];
    private int[] _r = [];
    private int[] _every = [];
    private int[] _min = [];
    private int[] _max = [];
    private ulong[] _traits = [];

    [Params(1_000_000)]
    public int Count { get; set; }

    [Params(Held.All, Held.Alternating, Held.FirstHalf, Held.None)]
    public Held Pattern { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _value = new int[Count];
        _acc = new int[Count];
        _q = new int[Count];
        _r = new int[Count];
        _every = new int[Count];
        _min = new int[Count];
        _max = new int[Count];
        _traits = new ulong[Count]; // one trait word a unit, as Messy's data has
        for (var i = 0; i < Count; i++)
        {
            _value[i] = 10_000;
            _r[i] = 1;
            _every[i] = 40;
            _max[i] = 10_000;
            var on = Pattern switch
            {
                Held.All => true,
                Held.Alternating => i % 2 == 0,
                Held.FirstHalf => i < Count / 2,
                _ => false,
            };
            _traits[i] = on ? 1UL << 12 : 0;
        }
    }

    /// <summary>Today's loop: every unit holds the stat.</summary>
    [Benchmark(Baseline = true)]
    public void Decay() => DecaySystem.Decay(_value, _acc, _q, _r, _every, _min, _max);

    /// <summary>The linked stat's loop, masked by bit 12 of each unit's trait word.</summary>
    [Benchmark]
    public void DecayHeld() =>
        DecaySystem.DecayHeld(_value, _acc, _q, _r, _every, _min, _max, _traits, stride: 1, word: 0, bit: 12);
}
