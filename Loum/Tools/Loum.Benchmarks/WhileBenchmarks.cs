using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// A famine's spike in the <c>while</c> service (decisions 200, 204 and 216): every unit's zone
/// trait flipped as the threshold pass flips it, every unit marked, so every unit's bits compared,
/// its <c>while</c> (<c>[ { is: units.goblin }, { has: starving } ]</c>, behind its carrier)
/// evaluated by the interpreter, its holds bit and its grant's trait written, its sums set and the
/// stat they grant computed again. The trait goes on and off on alternate runs, so every run
/// flips. Must report 0 bytes allocated. At 1 and 4 threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class WhileBenchmarks
{
    private const int Starving = 0; // trait bits: the gauge's three zones', then the grant's
    private const int Weak = 3;

    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private Query _units = null!;
    private StatMarks _marks = null!;
    private TraitBits _bits = null!;
    private WhileService _whiles = null!;
    private StatsSystem _stats = null!;
    private Workers _workers = null!;
    private bool _on;

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        _bits = new TraitBits(_world, traits: 4, entries: 1, whiles: 1);
        var happiness = _world.CreateEntity();
        var hungerGauge = _world.CreateEntity(); // its zones' traits are the threshold pass's bits: the grants keep them
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, happiness, 5_000, new Limits(0, 10_000, new Rate(1, 200)));
        var template = new ulong[_bits.Template.Words];
        TraitBits.Set(template, _bits.EntryBit(0));
        _world.SetWords(goblin, _bits.Template, template);
        _world.SetWords(goblin, _bits.Own, new ulong[_bits.Own.Words]);
        _world.SetWords(goblin, _bits.Seen, new ulong[_bits.Seen.Words]);
        _world.SetWords(goblin, _bits.Holds, new ulong[_bits.Holds.Words]);
        _world.Spawn(goblin, new Entity[Count]);
        _marks = new StatMarks();
        _workers = new Workers(Threads);
        var whiles = new WhileRegistry();
        int[] zones = [whiles.AddZone(0, 0), whiles.AddZone(0, 1), whiles.AddZone(0, 2)];
        var entry = _bits.EntryBit(0);
        whiles.AddWritten(
            new WhileRegistry.WhileInfo(-1, -1, -1, [(happiness, new StatMods(-2_000, 0, 0, 0, 0, 0, 0, 0))])
            {
                Steps =
                [
                    new(StepCode.Bit, entry), // its carrier: written on the goblin
                    new(StepCode.Bit, entry), // is: units.goblin
                    new(StepCode.Bit, Starving),
                    new(StepCode.All, 2),
                    new(StepCode.All, 2),
                ],
                Granted = [1UL << Weak],
            }
        );
        _whiles = new WhileService(
            _world,
            [
                new SimContent.GaugeInfo(hungerGauge, happiness, [0, 2_000, 5_000], 200, zones)
                {
                    ZoneTraits = [Starving, 1, 2],
                },
            ],
            whiles,
            [
                [],
                [],
                [],
                [],
            ], // no trait gives modifiers: the `while`'s grant block does
            _marks,
            _workers,
            _bits
        );
        _stats = new StatsSystem(_world, _whiles.Stats, _marks, _workers, marksOnly: true);
        _units = _world.Query().With(_bits.Own, Access.ReadWrite).With<StatsDirty>(Access.ReadWrite).Build();
        Quiet(); // the spawned units' first evaluation: not the spike measured
        Famine(); // buffers grown once: the runs measured allocate nothing
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _units.Dispose();
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Every unit's zone trait flipped and marked as the threshold pass does, then the service and the stats.</summary>
    [Benchmark]
    public void Famine()
    {
        Flip();
        _whiles.Run(default);
        _stats.Run(default);
    }

    /// <summary>
    /// The flip alone, as <see cref="Famine"/> does it before the service: the threshold pass's
    /// work, not the service's, done here on the sim's thread. Subtract it from <see cref="Famine"/>.
    /// </summary>
    [Benchmark]
    public void Flip()
    {
        _on = !_on;
        var words = _bits.Own.Words;
        foreach (var chunk in _units)
        {
            var own = chunk.Words(0, _bits.Own);
            for (var i = 0; i < own.Length; i += words)
            {
                if (_on)
                    TraitBits.Set(own.Slice(i, words), Starving);
                else
                    TraitBits.Clear(own.Slice(i, words), Starving);
            }
            chunk.Field<StatsDirty>(1).Fill(new StatsDirty { Value = true });
        }
        _marks.Count = Count;
    }

    /// <summary>A quiet tick: nothing marked, nothing spawned; the service returns at once.</summary>
    [Benchmark]
    public void Quiet()
    {
        _whiles.Run(default);
        _stats.Run(default);
    }
}

/// <summary>
/// The interpreter alone (decision 204): a condition of a typical size,
/// <c>[ { is: units.goblin }, { any: [ { has: furious }, { has: starving } ] } ]</c> behind its
/// carrier, evaluated a million times on varied bits. Reported per evaluation. Decides whether
/// the baked fast path is needed: about 5 ns a condition baked, against this.
/// </summary>
public class ConditionBenchmarks
{
    private const int Evaluations = 1_000_000;

    private static readonly ConditionStep[] Steps =
    [
        new(StepCode.Bit, 64), // carrier: the template's
        new(StepCode.Bit, 64), // is: units.goblin
        new(StepCode.Bit, 3), // has: furious
        new(StepCode.Bit, 5), // has: starving
        new(StepCode.Any, 2),
        new(StepCode.All, 2),
        new(StepCode.All, 2),
    ];

    private readonly ulong[] _own = new ulong[1024]; // a unit's bits each, varied
    private readonly ulong[] _template = [0, 1];

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(1);
        for (var i = 0; i < _own.Length; i++)
            _own[i] = (ulong)random.NextInt64() & 0b101000;
    }

    [Benchmark(OperationsPerInvoke = Evaluations)]
    public int Evaluate()
    {
        var holding = 0;
        for (var i = 0; i < Evaluations; i++)
        {
            if (Conditions.Evaluate(Steps, _own.AsSpan(i & 1023, 1), _template))
                holding++;
        }

        return holding;
    }
}
