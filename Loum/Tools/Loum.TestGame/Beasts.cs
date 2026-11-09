using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestGame;

// A small game of its own, its data and code named nothing like Messy's (decision 394): clans of beasts
// nesting in places. Each kind of thing a save has to describe is here once.

/// <summary>A clan: the top of a beast's chain.</summary>
[SectionData("clans", Scope = "clan")]
public partial struct ClanEntry
{
    /// <summary>What every beast of the clan holds.</summary>
    public TraitBlock Traits;

    /// <summary>The clan's own side.</summary>
    public TraitBlock? Shared;
}

/// <summary>A beast: what's spawned, one of a clan.</summary>
[SectionData("beasts", Spawns = true)]
public partial struct BeastEntry
{
    /// <summary>Its clan.</summary>
    public Id<ClanEntry> Is;

    /// <summary>What every beast of the kind holds.</summary>
    public TraitBlock Traits;
}

/// <summary>A place a nest can be: data a value points at.</summary>
[SectionData("places")]
public partial struct PlaceEntry
{
    /// <summary>How big it is.</summary>
    [Count(Min = 0)]
    public long Size;
}

/// <summary>A beast's nest, as the data writes it.</summary>
[TraitData("nest", On = [typeof(BeastEntry)])]
public partial struct NestData
{
    /// <summary>The place it's in.</summary>
    public Id<PlaceEntry> Home;

    /// <summary>The eggs a beast starts with.</summary>
    [Count(Min = 0)]
    public long Eggs;

    private static void Bake(in NestData nest, TraitBake bake) =>
        bake.Set(new Nest { Home = nest.Home.AsRef, Eggs = (int)nest.Eggs });
}

/// <summary>A clan's banner, as the data writes it: one value for every beast below.</summary>
[TraitData("banner", On = [typeof(ClanEntry)])]
public partial struct BannerData
{
    /// <summary>Its colour.</summary>
    [Count(Min = 0)]
    public long Color;

    private static void Bake(in BannerData banner, TraitBake bake) => bake.Set(new Banner { Color = banner.Color });
}

/// <summary>A beast's gait.</summary>
public enum Gait : byte
{
    /// <summary>At a walk.</summary>
    Walk,

    /// <summary>At a run.</summary>
    Run,
}

/// <summary>What a beast's stride has done: a struct inside a component, its fields saved flat.</summary>
public struct Stride
{
    /// <summary>Its length: padding after it.</summary>
    public short Length;

    /// <summary>How worn it is.</summary>
    public long Worn;
}

/// <summary>A value pointing at the data, at a unit, and padding after a bool.</summary>
[State]
public struct Nest
{
    /// <summary>The place it's in.</summary>
    public Ref<PlaceEntry> Home;

    /// <summary>The beast it's shared with, if any.</summary>
    public Entity Mate;

    /// <summary>How many eggs are in it.</summary>
    public int Eggs;

    /// <summary>Whether it's warm.</summary>
    public bool Warm;
}

/// <summary>A struct inside a component, an enum, and a version past the first (decision 376).</summary>
[State(Version = 3)]
public struct Pace
{
    /// <summary>How it moves.</summary>
    public Gait Gait;

    /// <summary>What its stride has done.</summary>
    public Stride Stride;

    /// <summary>A field named in the game's language, saved like any other (decision 387).</summary>
    public int Santé;
}

/// <summary>A struct of no field: it takes a byte.</summary>
public struct Hollow;

/// <summary>A struct aligned to less than a word.</summary>
public struct Small
{
    /// <summary>A byte, padding after it.</summary>
    public byte A;

    /// <summary>Two bytes.</summary>
    public short B;
}

/// <summary>A generic struct: its fields' widths come from its arguments.</summary>
/// <typeparam name="TFirst">What comes first.</typeparam>
/// <typeparam name="TSecond">What comes second.</typeparam>
public struct Couple<TFirst, TSecond>
    where TFirst : unmanaged
    where TSecond : unmanaged
{
    /// <summary>The first.</summary>
    public TFirst First;

    /// <summary>The second, after whatever padding the two need.</summary>
    public TSecond Second;
}

/// <summary>A generic struct nested at mixed widths: what a list works out and only the runtime can prove.</summary>
[State]
public struct Couples
{
    /// <summary>A byte, padding after it.</summary>
    public byte Head;

    /// <summary>A byte, padding, then a long.</summary>
    public Couple<byte, long> Wide;

    /// <summary>A short, then a byte.</summary>
    public Couple<short, byte> Narrow;

    /// <summary>A byte, in the second's padding or not.</summary>
    public byte Last;
}

/// <summary>What's left of how a struct lays out: a char, an empty struct, a small alignment, tail padding.</summary>
[State]
public struct Odds
{
    /// <summary>A char: two bytes.</summary>
    public char Letter;

    /// <summary>An empty struct, a byte of nothing.</summary>
    public Hollow Empty;

    /// <summary>Aligned to two.</summary>
    public Small Small;

    /// <summary>Aligned to four, past a byte.</summary>
    public int Count;

    /// <summary>A unit's own stable id, Loum's struct inside a game's: by its property's name.</summary>
    public SimId Owner;

    /// <summary>A byte, padding after it.</summary>
    public byte Last;
}

/// <summary>One value per clan that play may change.</summary>
[SharedState]
public struct Banner
{
    /// <summary>Its colour.</summary>
    public long Color;
}

/// <summary>Held by few, kept apart from the tables.</summary>
[Sparse(Version = 2)]
public struct Scent
{
    /// <summary>How strong it is.</summary>
    public int Strength;
}

/// <summary>A sparse value naming a unit, which can outlive it.</summary>
[Sparse]
public struct Grudge
{
    /// <summary>Who it's held against.</summary>
    public Entity Against;
}

/// <summary>From the data, never changed: a save doesn't hold it.</summary>
[Fixed]
public struct Reach
{
    /// <summary>How far.</summary>
    public int Tiles;
}

/// <summary>Presence only: a save's group says it (decision 392), with no column.</summary>
[Tag]
public struct Asleep;

/// <summary>A game's own event, its positions typed (decision 398), raised when a beast's zone changes.</summary>
/// <param name="Subject">The beast.</param>
/// <param name="Gauge">The gauge it changed zone in.</param>
/// <param name="Zone">The zone it entered.</param>
/// <param name="Where">The place it happened.</param>
[HookEvent("hatch", Version = 2)]
public readonly record struct Hatched(Entity Subject, GaugeRef Gauge, ZoneRef Zone, Ref<PlaceEntry> Where) : IHookEvent;

/// <summary>Every nest, and whose it is.</summary>
[Write<Nest>, Read<SimId>]
internal readonly partial struct NestQuery;

/// <summary>Raises <see cref="Hatched"/> on some zone changes and lays an egg in some nests: a stream, a reader, a publisher.</summary>
public sealed class Nesting : ISystem
{
    private readonly SimRandom _random;
    private readonly EventReader<ZoneChanged> _changes;
    private readonly EventPublisher<Hatched> _hatches;
    private readonly NestQuery _nests;
    private readonly Ref<PlaceEntry> _place;

    // S1: this tick's nests by SimId and what each one drew: meaningless between ticks, grown once.
    [NotSimState("scratch")]
    private SimId[] _ids = new SimId[64];

    [NotSimState("scratch")]
    private bool[] _lays = new bool[64];

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Nesting(SystemSetup setup, Ref<PlaceEntry> place)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _random = setup.Random;
        _changes = setup.Events<ZoneChanged>();
        _hatches = setup.Publisher<Hatched>();
        _nests = NestQuery.Build(setup.World);
        _place = place;
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        // Sorted by SimId within a pass (decision 402): a draw per event is the same in every history.
        foreach (var change in _changes.Read())
        {
            if (_random.Chance(50))
                _hatches.Publish(new Hatched(change.Entity, change.Gauge, change.To, _place));
        }
        LayEggs();
    }

    // Decision 402: rows drift from SimId order and a load puts them back, so a draw per row would
    // give each nest another number. Each nest draws in SimId order, then its row reads what it drew.
    private void LayEggs()
    {
        var count = 0;
        foreach (var chunk in _nests)
        {
            var ids = chunk.SimId;
            if (count + ids.Length > _ids.Length)
            {
                Array.Resize(ref _ids, Math.Max(_ids.Length * 2, count + ids.Length));
                Array.Resize(ref _lays, _ids.Length);
            }
            ids.CopyTo(_ids.AsSpan(count));
            count += ids.Length;
        }
        var sorted = _ids.AsSpan(0, count);
        sorted.Sort(); // D5: a SimId is one unit's
        for (var i = 0; i < count; i++)
            _lays[i] = _random.Chance(10);
        foreach (var chunk in _nests)
        {
            var ids = chunk.SimId;
            var nests = chunk.Nest;
            for (var row = 0; row < nests.Length; row++)
            {
                if (_lays[sorted.BinarySearch<SimId, SimId>(ids[row])])
                    nests[row].Eggs++;
            }
        }
    }
}

/// <summary>Reads what <see cref="Nesting"/> raises, with two readers, as nothing stops a system having.</summary>
public sealed class Hatchery : ISystem
{
    private readonly EventReader<Hatched> _first;
    private readonly EventReader<Hatched> _second;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Hatchery(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _first = setup.Events<Hatched>();
        _second = setup.Events<Hatched>();
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        _ = _first.Read();
        _ = _second.Read();
    }
}

/// <summary>The game's data and how a sim of it is made, for Loum's save tests.</summary>
public static class Beasts
{
    /// <summary>
    /// Data reaching every kind of name a save holds: a named trait; an entry's block, its <c>shared</c>
    /// one, a section's own and its <c>shared</c> one, each with a <c>while</c> and a hook; a hook on a
    /// named trait; a zone entered and a zone left; a threshold, a <c>while</c> on it and a twin of that; a
    /// condition of each form, a <c>has</c>, an <c>is</c>, a <c>not</c>, an <c>any</c>, a list, a zone range
    /// and a <c>scope</c> by name and by word; a linked stat, a stat a type owns; a permanent line, two
    /// alike; and a one-shot and a traits' effect.
    /// </summary>
    public const string Text = """
        sim: { ticks_per_second: 20 }
        places: { types: { den: { size: 3 }, cave: { size: 9 } } }
        clans:
          shared:
            average: [ calm.value ]
            while: [ { when: { has: uneasy }, grants: { include: [ fearful ] } } ]
            on_enter_uneasy: [ add: { traits: [ alarmed ] } ]
          traits:
            include: [ shaggy ]
            while: [ { when: { is: clans.wolves }, grants: { include: [ fed ] } } ]
            on_enter_serene: [ add: { stat: grit.value, flat: 3 } ]
          types:
            wolves:
              traits: { banner: { color: 7 } }
              shared:
                include: [ pride ]
                while: [ { when: { has: uneasy }, grants: { include: [ howling ] } } ]
                on_enter_uneasy: [ add: { traits: [ alarmed ] } ]
            bears:
              traits: { banner: { color: 3 } }
        beasts:
          types:
            cub:
              is: wolves
              traits:
                include: [ calm, grit ]
                nest: { home: den, eggs: 1 }
                while:
                  - { when: { stat: calm.value, at_least: 50 }, grants: { include: [ brave ] } }
                  - { when: { stat: calm.value, at_least: 50 }, grants: { include: [ steady ] } }
                  - { when: { stat: calm.value, at_least: 50, margin: 5 }, grants: { include: [ steady ] } }
                  - { when: { stat: calm.value, below: 50 }, grants: { include: [ wary ] } }
                  - { when: { not: { has: scarred } }, grants: { include: [ quiet ] } }
                  - { when: { any: [ { has: uneasy }, { is: clans.bears } ] }, grants: { include: [ edgy ] } }
                  - { when: { has: uneasy, scope: clans.wolves }, grants: { include: [ edgy ] } }
                  - { when: { min: uneasy, max: serene }, grants: { include: [ edgy ] } }
                  - { when: [ { has: uneasy }, { has: howling, scope: clan } ], grants: { include: [ edgy ] } }
                on_enter_uneasy:
                  - add: { stat: grit.value, flat: 1 }
                  - add: { stat: grit.value, flat: 2 }
                  - add: { stat: grit.value, percent: 5 }
                  - add: { stat: grit.value, amount: -1 }
                  - add: { traits: [ scarred ] }
                on_enter_serene: [ remove: { traits: [ scarred ] } ]
                on_exit_serene: [ add: { stat: grit.value, amount: 1 } ]
                on_hatch: [ add: { stat: grit.value, amount: 1 } ]
            pup:
              is: bears
              traits: { include: [ calm, grit ] }
        traits:
          types:
            shaggy: {}
            brave: {}
            steady: {}
            wary:
              stats: { value: { start: 10, max: 100 } }
            howling: {}
            alarmed: {}
            fearful: {}
            fed: {}
            quiet: {}
            edgy: {}
            pride: { stats: { value: { start: 5, max: 9 } } }
            scarred:
              modifiers: [ { stat: grit.value, flat: -1 } ]
              on_enter_serene: [ add: { stat: grit.value, amount: 2 } ]
            grit: { stats: { value: { start: 20, max: 100 } } }
            calm:
              stats:
                value:
                  start: 80
                  max: 100
                  margin: 2
                  decay: { amount: 7, every: 1s }
                  zones: { uneasy: { from: 0 }, serene: { from: 60 } }
        """;

    /// <summary>A sim of <paramref name="data"/>, a few cubs spawned and the game's systems added.</summary>
    public static Sim New(GameData data, int cubs = 8)
    {
        ArgumentNullException.ThrowIfNull(data);
        var sim = new Sim(1, data, Start(data, cubs), threads: 1);
        AddSystems(sim, data);
        return sim;
    }

    /// <summary>What a sim of <paramref name="data"/> starts with: <paramref name="cubs"/> cubs.</summary>
    public static SimStart Start(GameData data, int cubs = 8)
    {
        ArgumentNullException.ThrowIfNull(data);
        return SimStart.Empty.Spawn(data.Find<BeastEntry>("cub"), cubs);
    }

    /// <summary>Adds the game's systems to <paramref name="sim"/>.</summary>
    public static void AddSystems(Sim sim, GameData data)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(data);
        var den = data.Find<PlaceEntry>("den").AsRef;
        sim.Add(setup => new Nesting(setup, den));
        sim.Add(static setup => new Hatchery(setup));
    }
}
