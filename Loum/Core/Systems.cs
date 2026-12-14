using System.Diagnostics.CodeAnalysis;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A system: builds its queries once, in its constructor from a <see cref="SystemSetup"/>, then
/// runs once per tick, in the order the game added it (decision 62). It holds only what it built
/// at setup (queries, ids, its random stream, its event readers): the sim's state lives in Flecs
/// components, and a reader's place is the sim's (decision 162). A field of its that could change
/// between two ticks is a compile error (LOUM2003, decision 394), since a load would lose it, unless
/// <see cref="NotSimStateAttribute"/> says it isn't sim state.
/// </summary>
public interface ISystem
{
    /// <summary>One tick of the system's work: no allocation (CSharpRules X5).</summary>
    void Run(in Tick tick);
}

/// <summary>
/// Says a system's field isn't sim state, so a load losing it loses nothing (decision 394): a buffer,
/// empty between ticks, or a table fixed at setup. What it holds is never read in a later tick as
/// something an earlier one left; if it were, it would belong in a component.
/// </summary>
/// <param name="why">What it holds, for whoever reviews it: <c>scratch</c>, <c>fixed at setup</c>.</param>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
public sealed class NotSimStateAttribute(string why) : Attribute
{
    /// <summary>What it holds.</summary>
    public string Why { get; } = why;
}

/// <summary>The tick being run: made by the sim only.</summary>
public readonly struct Tick
{
    internal Tick(long number) => Number = number;

    /// <summary>The tick's number: 1 for the first <see cref="Sim.Step"/>.</summary>
    public long Number { get; }
}

/// <summary>
/// What a system gets when it's made: the world for its queries, its random stream, the entities
/// of the data's keys and entries, the fixed targets of its queries, and readers of the sim's events.
/// </summary>
/// <remarks>
/// Its world, keys, readers and publishers are the factory's alone (decision 417): once the system is made, they're
/// refused, so a setup kept, or leaked to a watcher, reaches the world no more. Its stream and the names of companions
/// and effects stay readable.
/// </remarks>
public sealed class SystemSetup
{
    private readonly SimContent _content;
    private readonly SimEvents _events;
    private readonly CommandQueue _commands;
    private readonly QueryBook _queries;
    private readonly SpawnSystem _spawning;
    private readonly Assigning _assigning;
    private readonly string _system;
    private readonly World _world;
    private readonly List<object> _handlers = [];
    private readonly List<Map> _maps = [];
    private readonly int _pathWorkers; // decision 415: the sim's setting
    private readonly bool _searching; // a system added before this one searches paths already
    private readonly IReadOnlyDictionary<string, LoadedRows>? _loaded; // decision 449: a load's tables, by row's name
    private readonly List<SimTable> _tables = [];
    private bool _ended;

    internal SystemSetup(
        World world,
        SimRandom random,
        SimContent content,
        SimEvents events,
        string system,
        CommandQueue commands,
        QueryBook queries,
        SpawnSystem spawning,
        Assigning assigning,
        int pathWorkers = 0,
        bool searching = false,
        IReadOnlyDictionary<string, LoadedRows>? loaded = null
    )
    {
        _world = world;
        Random = random;
        _content = content;
        _events = events;
        _system = system;
        _commands = commands;
        _queries = queries;
        _spawning = spawning;
        _assigning = assigning;
        _pathWorkers = pathWorkers;
        _searching = searching;
        _loaded = loaded;
    }

    /// <summary>The command and query handlers the factory registered, each to be the system it made.</summary>
    internal IReadOnlyList<object> Handlers => _handlers;

    /// <summary>The maps the factory made: the sim's to free, or the factory's failure's.</summary>
    internal IReadOnlyList<Map> Maps => _maps;

    /// <summary>The tables the factory declared (decision 449), in the order declared.</summary>
    internal IReadOnlyList<SimTable> Tables => _tables;

    /// <summary>The path searches the factory made, if it did: the sim's to stop, or the factory's failure's.</summary>
    internal PathSearches? Searches { get; private set; }

    /// <summary>The map the factory showed presenters, if it did (<see cref="ShowMap"/>).</summary>
    internal IShownMap? Shown { get; private set; }

    /// <summary>Ends the setup: what only a factory may use is refused from now on.</summary>
    internal void End() => _ended = true;

    private void Open()
    {
        if (_ended)
        {
            throw new InvalidOperationException(
                "A SystemSetup is the system's factory's (decision 417): take its world, keys, readers and publishers there."
            );
        }
    }

    /// <summary>The sim's world, to build the system's queries (<c>NeedsQuery.Build(setup.World)</c>).</summary>
    /// <exception cref="InvalidOperationException">The system is made: setup has ended.</exception>
    public World World
    {
        get
        {
            Open();
            return _world;
        }
    }

    /// <summary>The system's own stream: seeded from the sim's seed and the system's type.</summary>
    public SimRandom Random { get; }

    /// <summary>
    /// The data the sim is built from, for what a system reads of it once, as it's made (decision 513: a need's zones and
    /// what they interrupt, the traits moving them); a tick reads none of it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The system is made: setup has ended.</exception>
    public GameData Data
    {
        get
        {
            Open();
            return _content.Data;
        }
    }

    /// <summary>
    /// The entity of a keyed trait's key (<c>hunger</c>), the target of its pairs: what a query with a
    /// fixed target is built with (decision 46), <c>NeedQuery.Build(setup.World, need: setup.KeyOf(hunger))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public Entity KeyOf<T>(TraitKey<T> key)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        Open();
        return _content.KeyOf(key);
    }

    /// <summary>
    /// The entity of a gauge (decisions 286 and 304), a stat with zones, one of <c>data.Gauges</c>:
    /// the target of its <see cref="GaugeZone"/> pairs, what a zone query is built with,
    /// <c>ZoneQuery.Build(setup.World, gauge: setup.GaugeOf(data.Stat(Stats.Hunger.Value)))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="stat"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    /// <exception cref="ArgumentException">The stat has no zones.</exception>
    public Entity GaugeOf(TraitKey<StatData> stat)
    {
        ArgumentNullException.ThrowIfNull(stat);
        Open();
        return _content.GaugeOf(stat);
    }

    /// <summary>
    /// The companion of an entry units spawn from or inherit (decisions 228 and 244): the entity
    /// holding the template's state in play, its <see cref="TemplateAverage"/>s among them.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data, or its entry has no companion.</exception>
    public Entity CompanionOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        Open();
        return _content.CompanionOf(id);
    }

    /// <summary>The entry a companion is of, as the data names it, <c>factions.skeleton</c>; null for another entity.</summary>
    public string? CompanionName(Entity companion) => _content.CompanionName(companion);

    /// <summary>
    /// An effect as the data writes it, by its number in an <see cref="EffectApplied"/>:
    /// <c>add: { stat: happiness.value, amount: -10 }</c> (decision 325's text).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public string EffectText(EffectRef effect) => _content.EffectText(effect);

    /// <summary>
    /// True for an effect that changes a stat's value by an amount, the one-shot <c>add</c>: its
    /// <see cref="EffectApplied.Amount"/> is what it added. A named traits' <c>add</c> or
    /// <c>remove</c> (decision 249) has none: 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public bool EffectHasAmount(EffectRef effect) => _content.EffectHasAmount(effect);

    /// <summary>
    /// A reader of the sim's events of kind <typeparamref name="T"/> (decision 162), such as
    /// <see cref="ZoneChanged"/>: made at setup, read in <c>Run</c>, it sees what's published from
    /// now on, each event once.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim has no events of that kind.</exception>
    public EventReader<T> Events<T>()
        where T : unmanaged
    {
        Open();
        return _events.Reader<T>(_system);
    }

    /// <summary>
    /// Makes <paramref name="handler"/>, the system being made, the one that runs the game's commands of kind
    /// <typeparamref name="T"/> (decision 374): called in its constructor, <c>setup.Handle&lt;MoveUnit&gt;(this)</c>. Each
    /// tick, before any system runs, it gets that tick's commands of the kind, in (tick, player, sequence) order.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The kind has a handler already, or setup has ended.</exception>
    /// <remarks>The handler must be the system the factory returns: anything else is refused once it's made.</remarks>
    public void Handle<T>(ICommandHandler<T> handler)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(handler);
        Open();
        _commands.Add(handler, _world.SavedCommandOf(typeof(T))); // decision 414: the log writes it by its field list
        _handlers.Add(handler);
        _ = Rejections(); // decision 374: a sim that runs commands can say one was rejected
    }

    /// <summary>
    /// Makes <paramref name="handler"/>, the system being made, the one that answers the game's questions of kind
    /// <typeparamref name="TQuery"/> (decision 517): called in its constructor, <c>setup.Answer&lt;CrewOf,
    /// CrewMember&gt;(this)</c>, beside its <see cref="Handle{T}"/>. Between two ticks, it answers each ask read-only.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The kind has a handler already, or setup has ended.</exception>
    /// <remarks>The handler must be the system the factory returns: anything else is refused once it's made.</remarks>
    public void Answer<TQuery, TAnswer>(IQueryHandler<TQuery, TAnswer> handler)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        ArgumentNullException.ThrowIfNull(handler);
        Open();
        _queries.Add(handler);
        _handlers.Add(handler);
    }

    /// <summary>
    /// The sim's SpawnSystem (decision 507), every system's to share: a command's handler or a system's pass asks it
    /// for an entity of an entry, or for one's removal or change, the <see cref="SimId"/> given at once, the entity made,
    /// removed or changed right after the tick's commands for a handler's ask, after the game's systems for a pass's
    /// (decision 512). Kept in a <c>readonly</c> field, as a service is.
    /// </summary>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    public SpawnSystem SpawnSystem()
    {
        Open();
        return _spawning;
    }

    /// <summary>
    /// The sim's jobs (decision 512), every system's to share, as SpawnSystem is: a job's system registers its
    /// component and assigns, any order of the player's cancels. Kept in a <c>readonly</c> field, as a service is.
    /// </summary>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    public Assigning Assigning()
    {
        Open();
        return _assigning;
    }

    /// <summary>What publishes a <see cref="CommandRejected"/>: made at setup, used in a tick by the system's handler.</summary>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    public CommandRejections Rejections()
    {
        Open();
        return new(_events.Has<CommandRejected>() ? _events.Of<CommandRejected>() : _events.Add<CommandRejected>());
    }

    /// <summary>
    /// A map's routes for each kind of movement (decisions 429 and 433), <paramref name="width"/> by
    /// <paramref name="height"/> tiles, from <paramref name="costs"/>: a kind's tiles after another's, each kind's
    /// row by row, what crossing the tile costs that kind, 1 to <see cref="Loum.Core.Map.MaxCost"/>, or 0 for a tile
    /// it doesn't cross. <paramref name="search"/> says what answers it, the Mosaic unless said: a game passes its
    /// <c>--search</c> switch on. The costs are copied, and the map changes only by an edit the system makes through
    /// its <see cref="Loum.Core.PathSearches.Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> (decision 432); the sim frees it when it's disposed. As many
    /// searches of it run at once as the sim has path workers and one more (decision 415): theirs and its own
    /// thread's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Loum.Core.Map.MaxSide"/>, <paramref name="kinds"/> 1 to <see cref="Loum.Core.Map.MaxKinds"/>, the costs aren't one a tile and kind, or <paramref name="search"/> is no search.</exception>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    /// <exception cref="InsufficientMemoryException">The map's memory can't be had.</exception>
    public Map Map(int width, int height, int kinds, ReadOnlySpan<byte> costs, Search search = Search.Mosaic) =>
        Map(width, height, kinds, costs, MapGround.None, [], [], search);

    /// <summary>
    /// The same, with what stands on the map (m5b, decision 457): <paramref name="ground"/>, what its objects are;
    /// <paramref name="masks"/>, each tile's mask, row by row, the bit <c>N × sy + sx</c> set where a footprint blocks
    /// that sub-tile (decision 445, <c>Loum.Values.TileMasks</c>), or none for a map no footprint touches; and
    /// <paramref name="objects"/>, each placed on the map. The masks are the game's to make from the shapes
    /// (<c>Loum.Values.Footprints.Of</c>). Under the Mosaic a tile with a mask is its sub-tiles, the blocked ones holes,
    /// and no step touches a shape; under JPSW it's crossed by nothing, whole (decision 433). The costs are the
    /// terrain's under both, a masked tile's included.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or the masks aren't none or one a tile with no bit past the sub-tiles squared, or an object is off the map or of no kind of <paramref name="ground"/>'s.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    /// <exception cref="InsufficientMemoryException">The map's memory can't be had.</exception>
    public Map Map(
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects,
        Search search = Search.Mosaic
    )
    {
        Open();
        Map map = search switch
        {
            Search.Mosaic => new Mosaic(width, height, kinds, costs, _pathWorkers + 1, ground, masks, objects),
            Search.Jpsw => new GridMap(width, height, kinds, costs, _pathWorkers + 1, ground, masks, objects),
            _ => throw new ArgumentOutOfRangeException(nameof(search), search, "No such search."),
        };
        _maps.Add(map);
        return map;
    }

    /// <summary>
    /// The same, from each kind of movement's costs once (#228): <paramref name="costs"/>, a kind of movement's tiles
    /// after another's, each row by row, for <paramref name="movements"/> of them; and the route kinds, each its kind
    /// of movement's place in <paramref name="kinds"/> and its radius <paramref name="ground"/>'s, every kind of
    /// movement some route kind's. A route kind crosses each tile at its kind of movement's cost, so an edit gives the
    /// route kinds of one kind of movement the same costs. The Mosaic takes them so (decision 478); JPSW is given each
    /// route kind's, its kind of movement's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or <paramref name="movements"/> isn't 1 to <c>LOUM_MOSAIC_MAX_MOVEMENTS</c> nor the route kinds 1 to <see cref="Loum.Core.Map.MaxKinds"/>, or a route kind's kind of movement is none of them.</exception>
    /// <exception cref="ArgumentException">A kind of movement no route kind moves by.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    /// <exception cref="InsufficientMemoryException">The map's memory can't be had.</exception>
    public Map Map(
        int width,
        int height,
        int movements,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<int> kinds,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects,
        Search search = Search.Mosaic
    )
    {
        Open();
        if (search == Search.Mosaic)
        {
            var mosaic = new Mosaic(width, height, movements, costs, kinds, _pathWorkers + 1, ground, masks, objects);
            _maps.Add(mosaic);
            return mosaic;
        }
        // Refused as the Mosaic refuses them, before anything the size of the map is made.
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(movements, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(movements, Loum.Interop.Native.MosaicMaxMovements);
        ArgumentOutOfRangeException.ThrowIfLessThan(kinds.Length, 1, nameof(kinds));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kinds.Length, Loum.Core.Map.MaxKinds, nameof(kinds));
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height * movements, nameof(costs));
        _ = Mosaic.FirstsOf(movements, kinds);
        var tiles = width * height; // a span's length divided: an int
        var each = new byte[(long)tiles * kinds.Length];
        for (var kind = 0; kind < kinds.Length; kind++)
            costs.Slice(kinds[kind] * tiles, tiles).CopyTo(each.AsSpan(kind * tiles, tiles));
        return Map(width, height, kinds.Length, each, ground, masks, objects, search);
    }

    /// <summary>
    /// The sim's path searches (decision 415): what the system that walks units asks its way on of on one tick and
    /// takes on a later one, searched meanwhile on workers of their own, as many as the sim was made with
    /// (<see cref="Sim.PathWorkers"/>). One system makes them; the one that asks and takes the ways on, which may be
    /// another holding them through it (a map's system that edits the map, and a walk), calls
    /// <see cref="Loum.Core.PathSearches.Deliver"/> first in its tick.
    /// </summary>
    /// <exception cref="InvalidOperationException">Setup has ended, or a system of the sim has them already.</exception>
    public PathSearches PathSearches()
    {
        Open();
        if (_searching || Searches is not null)
        {
            throw new InvalidOperationException(
                "A system of this sim searches paths already: one system asks and takes them, first in its tick (decision 415)."
            );
        }
        return Searches = new PathSearches(_pathWorkers);
    }

    /// <summary>
    /// Makes <paramref name="map"/> the map a presenter's session sees (decision 506, "How the map gets there", amended
    /// by decision 517): when a session's first snapshot opens its door, the sim asks the map to push its fixed facts
    /// into it, then the map records each change there; the session's map queries read its grid and its objects. One
    /// map a sim.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The system showed a map already, or setup has ended.</exception>
    public void ShowMap(IShownMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        Open();
        if (Shown is not null)
            throw new InvalidOperationException("A sim shows one map: this system showed one already.");
        Shown = map;
    }

    /// <summary>
    /// Declares a table the system saves (decision 449): its rows of <typeparamref name="T"/>, a struct marked
    /// <see cref="SavedTableAttribute"/>, which a capture asks <paramref name="table"/> for, and a load gives back
    /// before the system is made (<see cref="Loaded{T}"/>). A map's grid of terrains, the map objects placed on it:
    /// state that isn't entities. Each row type is one system's.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="table"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't marked [SavedTable] in an assembly the game registers, the system declared it already, or setup has ended.</exception>
    public void Table<T>(ISavedTable<T> table)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(table);
        Open();
        var layout = TableLayout<T>();
        foreach (var declared in _tables)
        {
            if (ReferenceEquals(declared.Layout, layout))
                throw new InvalidOperationException($"{typeof(T).Name}'s table is declared already: once a sim.");
        }
        _tables.Add(new SimTable<T>(layout, _system, table));
    }

    /// <summary>
    /// The table of <typeparamref name="T"/> rows the save being loaded holds (decision 449), as this build lays them
    /// out and this data numbers its entries: null on a new sim, and for a save that holds none, one of an earlier
    /// format say, which the system then makes as a new sim would. A <c>Ref</c> whose key is gone from the data is
    /// none, which a <c>SaveCheck.Dev</c> load alone gives: the system says what it becomes.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't marked [SavedTable] in an assembly the game registers, or setup has ended.</exception>
    public LoadedTable<T>? Loaded<T>()
        where T : unmanaged
    {
        Open();
        var layout = TableLayout<T>();
        return _loaded is not null && _loaded.TryGetValue(layout.Name, out var rows) ? rows.As<T>() : null;
    }

    /// <summary>
    /// Refuses the save being loaded (decision 449), for what breaks the system's rules in what it was handed, a table
    /// that can't be its map say: the load gives <see cref="SaveRefusal.SystemRefused"/>, its
    /// <see cref="SimLoad.Subject"/> the system and its <see cref="SimLoad.Field"/> <paramref name="reason"/>, a key
    /// the game's for its presenter to translate, never a sentence. Never returns.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The sim isn't being loaded, or setup has ended.</exception>
    [DoesNotReturn]
    public void RefuseLoad(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        Open();
        if (_loaded is null)
            throw new InvalidOperationException("Only a load's setup refuses a save: a new sim has none.");
        throw new LoadRefusedException($"{_system} refused the save: {reason}.") { System = _system, Reason = reason };
    }

    private SavedLayout TableLayout<T>()
        where T : unmanaged =>
        _world.SavedTableOf(typeof(T))
        ?? throw new InvalidOperationException(
            $"{typeof(T).Name} is no saved table's row: mark it [SavedTable], in an assembly whose LoumComponents the game registers."
        );

    /// <summary>
    /// What raises a declared event (decision 342), <typeparamref name="T"/> marked
    /// <c>[HookEvent]</c>: made at setup, published in <c>Run</c>, its hooks fired on its subject
    /// by the effects pass in the same tick.
    /// </summary>
    /// <exception cref="InvalidOperationException">The event isn't declared in the data's game.</exception>
    public EventPublisher<T> Publisher<T>()
        where T : unmanaged, IHookEvent
    {
        Open();
        return new(_events.Of<T>());
    }
}

/// <summary>Publishes a declared event (decision 342): its hooks fire on its subject this tick.</summary>
public sealed class EventPublisher<T>
    where T : unmanaged, IHookEvent
{
    private readonly Events<T> _stream;

    internal EventPublisher(Events<T> stream) => _stream = stream;

    /// <summary>Raises <paramref name="happened"/>, on the sim's thread.</summary>
    [ChangesSim]
    public void Publish(in T happened) => _stream.Publish(happened);
}
