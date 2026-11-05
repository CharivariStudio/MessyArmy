using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// A faction's flip reaching its units (decisions 238, 246 and 247): every unit's <c>while</c>
/// reads <c>{ has: starving, scope: faction }</c>, its faction's average zone; the zone goes on and
/// off on alternate runs, so each run the views are refreshed on the sim's thread, every chunk
/// reaching the faction up its type is visited for that <c>while</c>, every unit's grant and sums change and the
/// stat they grant is computed again: <see cref="WhileBenchmarks"/>'s famine, from the template.
/// <see cref="Quiet"/> is a tick where nothing flips: the views' refresh alone. Must report 0 bytes
/// allocated. At 1 and 4 threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class ScopedWhileBenchmarks
{
    private const int Starving = 0; // trait bits: the gauge's three zones', then the grant's
    private const int Weak = 3;

    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private WhileService _whiles = null!;
    private StatsSystem _stats = null!;
    private Workers _workers = null!;
    private Entity _faction;
    private Entity _gauge;
    private bool _on;

    [Params(1_000_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var bits = new TraitBits(_world, traits: 4, entries: 1, whiles: 1);
        var companions = new Companions(_world, bits.TraitCount, bits.Template.Words, scopes: []);
        var happiness = _world.CreateEntity();
        _gauge = _world.CreateEntity();
        _faction = _world.CreateEntity(); // the units' template's companion
        _world.SetWords(_faction, companions.Live, new ulong[companions.Live.Words]);
        _world.SetWords(_faction, companions.View, new ulong[companions.View.Words]);
        _world.Set(_faction, _gauge, TemplateAverage.Empty);
        var goblin = _world.CreatePrefab("units::goblin");
        _world.Set(goblin, new OwnPrefab(goblin));
        _world.Add(goblin, companions.Type, _faction); // its type: the companion `type` reads up (decision 255)
        StatColumns.Set(_world, goblin, happiness, 5_000, new Limits(0, 10_000, new Rate(1, 200)));
        var template = new ulong[bits.Template.Words];
        TraitBits.Set(template, bits.EntryBit(0));
        _world.SetWords(goblin, bits.Template, template);
        _world.SetWords(goblin, bits.Own, new ulong[bits.Own.Words]);
        _world.SetWords(goblin, bits.Seen, new ulong[bits.Seen.Words]);
        _world.SetWords(goblin, bits.Holds, new ulong[bits.Holds.Words]);
        _world.Spawn(goblin, new Entity[Count]);
        var marks = new StatMarks();
        _workers = new Workers(Threads);
        var whiles = new WhileRegistry();
        int[] zones = [whiles.AddZone(0, 0), whiles.AddZone(0, 1), whiles.AddZone(0, 2)];
        var entry = bits.EntryBit(0);
        whiles.AddWritten(
            new WhileRegistry.WhileInfo(-1, -1, -1, [(happiness, new StatMods(-2_000, 0, 0, 0, 0, 0, 0, 0))])
            {
                Steps =
                [
                    new(StepCode.Bit, entry), // its carrier: written on the goblin
                    new(StepCode.ScopeBit, Starving, 0), // has: starving, scope: faction
                    new(StepCode.All, 2),
                ],
                Granted = [1UL << Weak],
            }
        );
        ulong[][] masks =
        [
            [1UL << Starving],
            [1UL << 1],
            [1UL << 2],
        ];
        var views = new TemplateViews(
            new TemplateViews.Data(
                1,
                bits.Template.Words,
                [_faction],
                new ulong[bits.Template.Words],
                [
                    [0],
                ],
                [
                    [(_gauge, masks)],
                ],
                [
                    [1UL],
                    [2UL],
                    [4UL],
                    [8UL],
                ],
                [new TemplateViews.Source(companions.Type, -1)], // the view's companion: up the units' type
                companions.View,
                companions.Live
            )
        );
        _whiles = new WhileService(
            _world,
            [
                new SimContent.GaugeInfo(_gauge, happiness, [0, 2_000, 5_000], 200, zones)
                {
                    ZoneTraits = [Starving, 1, 2],
                    ZoneMasks = masks,
                },
            ],
            whiles,
            [
                [],
                [],
                [],
                [],
            ], // no trait gives modifiers: the `while`'s grant block does
            marks,
            _workers,
            bits,
            views
        );
        _stats = new StatsSystem(_world, _whiles.Stats, marks, _workers, marksOnly: true);
        _whiles.Run(default); // the spawned units' first evaluation: not the flip measured
        _stats.Run(default);
        Flip(); // buffers grown once: the runs measured allocate nothing
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>The faction's zone flipped, then the service and the stats: every unit's grant changes.</summary>
    [Benchmark]
    public void Flip()
    {
        _on = !_on;
        _world.Set(_faction, _gauge, new TemplateAverage(_on ? Starving : 2, 1_000, Count));
        _whiles.Run(default);
        _stats.Run(default);
    }

    /// <summary>Nothing flips: the views refreshed, no chunk visited.</summary>
    [Benchmark]
    public void Quiet()
    {
        _whiles.Run(default);
        _stats.Run(default);
    }
}
