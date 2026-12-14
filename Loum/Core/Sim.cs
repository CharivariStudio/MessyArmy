using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The simulation: one Flecs world, its systems in order, and the tick. A game makes one from the
/// seed, the checked data and the start (decisions 69, 73 and 110), adds its systems, then calls
/// <see cref="Step"/> once per tick (decision 61). Deterministic: the same seed, data, start and
/// commands give the same ticks.
/// </summary>
/// <remarks>
/// <para>
/// One thread at a time (decision 59): the sim remembers the thread that made it, and every entry
/// point refuses any other. The runner hands the sim to its own thread with
/// <see cref="MoveToCurrentThread"/>, between ticks.
/// </para>
/// <para>
/// One operation at a time too: <see cref="Add{T}"/>, <see cref="Step"/>, <see cref="Rebuild()"/>,
/// <see cref="MoveToCurrentThread"/> and <see cref="Dispose"/> each claim the sim from idle with
/// one atomic exchange and give it back when done, so none can start while another runs, from any
/// thread. A system that throws mid-step leaves the tick half done, a rebuild that fails its columns
/// half computed: the sim is then faulted, and refuses everything but Dispose.
/// </para>
/// <para>
/// Dispose it: besides its world, a sim whose passes split holds worker threads (decision 183),
/// which only Dispose stops.
/// </para>
/// </remarks>
public sealed partial class Sim : IDisposable
{
    private const int Idle = 0,
        Busy = 1,
        Faulted = 2,
        Disposed = 3;

    private readonly World _world;
    private readonly ulong _seed;
    private readonly SimContent _content;
#if LOUM_NAMES
    private readonly GameDefinition _game; // its components described when the Explorer first serves (decision 360)
    private bool _described; // S1: reflection is Flecs' state, kept with the world
    private readonly int _tickMicroseconds; // a tick's length, for Flecs' statistics on sim time (decision 372)
#endif
    private readonly SimStateCell _simState; // decision 386: the tick, the SimId counter, what the services remember
    private readonly SpawnSystem _spawning; // decision 507: Loum's, its slots right after the commands and after the game's systems (decision 512)
    private readonly Assigning _assigning; // decision 512: Loum's jobs, its asks applied at SpawnSystem's slots
    private ISystem[] _systems = []; // the game's, in Add order
    private IWatcher[] _watchers = []; // decision 406: after every system, in Watch order; no part of the sim
    private readonly ISystem[] _after; // Loum's, after the game's (decisions 149, 164 and 334): the stats, the new units' first zones, the decay, the zones and the types' own stats, their grants, the stats again, the types' own settled
    private readonly StatsSystem _stats; // _after's first, every stat: a rebuild's too (decision 382)
    private readonly WhileSystem _whiles; // _after's: a rebuild's sums
    private readonly TraitHoldingSystem? _holding; // decision 511: grants and table traits' tags, kept in step with the bits
    private readonly TypeStats? _typeStats; // null when no type holds a stat of its own
    private readonly SimEvents _events; // decision 162
    private readonly CommandQueue _commands = new(); // decision 374: what Send stamped, run first in the next tick
    private readonly QueryBook _queries = new(); // decision 517: who answers each query kind, between two ticks
    private readonly List<Map> _maps = []; // decision 429: what the systems' setups made, freed with the sim
    private readonly List<SimTable> _tables = []; // decision 449: what the systems' setups declared, by row's name
    private Dictionary<string, LoadedRows>? _loadedTables; // decision 449: a load's tables while its systems are set up
    private PathSearches? _searches; // decision 415: what a system's setup made, its workers stopped with the sim
    private IShownMap? _shown; // decision 506: the map a system showed presenters, its facts pushed into a session's door on open
    private readonly int _pathWorkers; // decision 415: how many path workers a system's searches get, a setting
    private readonly Workers _workers; // decisions 182 and 183: Loum's passes split over them
#if LOUM_PROFILE
    private readonly (ulong Location, string Name)[] _loumZones = []; // decision 369: each of Loum's systems' Tracy zones, by its place
    private readonly (ulong Location, string Name)[] _spawningZone = []; // SpawnSystem's, by slot
    private (ulong Location, string Name)[] _gameZones = []; // the game's, as they're added
#endif
    private readonly List<(string System, SimRandom Random)> _streams = []; // in Add order, for the save (Save and load)
    private readonly HashSet<ulong> _streamKeys = [];
    private int _thread = Environment.CurrentManagedThreadId;
    private int _state = Idle;
    private long _faultedTick;
    private bool _faultedRebuilding; // what faulted it, for what it says: a rebuild, not a system's tick
    private SaveData? _lastCapture; // decision 383: one held at a time, a later one waiting for it

    /// <summary>
    /// A sim on the calling thread at tick 0, with none of the game's systems yet: the world with Loum's and the
    /// game's components (decision 111), one prefab per entry of the data with each trait declared
    /// in C# baked on it (decision 104), one entity per key of each keyed trait, and the start
    /// spawned. If anything
    /// fails, nothing is left half-built: the world is freed and the exception goes on.
    /// </summary>
    /// <param name="seed">Every random stream comes from it.</param>
    /// <param name="data">The checked data, loaded with the game's <c>LoumGame.Definition</c>: it brings the game's components.</param>
    /// <param name="start">What exists at tick 0; <see cref="SimStart.Empty"/> for nothing.</param>
    /// <param name="threads">
    /// Threads Loum's passes split over, this one among them (decisions 182 and 187); 0 for the
    /// default, half the cores, 2 to 4; 1 runs every pass on this thread. A sim whose system searches
    /// paths has <see cref="DefaultPathWorkers"/> path workers besides (decision 415), whatever this is. The
    /// result is the same whatever the number: the runner picks it, a save doesn't keep it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> or <paramref name="start"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is negative.</exception>
    /// <exception cref="ArgumentException">The start names an entry from another load of the data (decision 112): checked before any world exists.</exception>
    /// <exception cref="InvalidOperationException">A trait's <c>Bake</c> sets a component the game doesn't register, or a tag.</exception>
    /// <exception cref="Interop.LoumNativeException">The native side refuses a step of the build.</exception>
    /// <remarks>A trait's <c>Bake</c> is the game's code: what it throws comes out of here too, the world freed.</remarks>
    public Sim(ulong seed, GameData data, SimStart start, int threads = 0)
        : this(seed, data, start, threads, Workers.DefaultRowsPerWorker, DefaultPathWorkers) { }

    /// <summary>
    /// A sim as <see cref="Sim(ulong, GameData, SimStart, int)"/> makes it, whose passes split from
    /// <paramref name="rowsPerWorker"/> rows a worker in place of <see cref="DefaultRowsPerWorker"/>: so a small world splits, for a test or a
    /// command line checking that threads change nothing (decision 384). The result is the same whatever the number.
    /// </summary>
    /// <param name="seed">Every random stream comes from it.</param>
    /// <param name="data">The checked data, loaded with the game's <c>LoumGame.Definition</c>.</param>
    /// <param name="start">What exists at tick 0; <see cref="SimStart.Empty"/> for nothing.</param>
    /// <param name="threads">Threads Loum's passes split over, as the other constructor takes them.</param>
    /// <param name="rowsPerWorker">The fewest rows a worker gets, 1 or more.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> or <paramref name="start"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is negative, or <paramref name="rowsPerWorker"/> below 1.</exception>
    /// <remarks>What the other constructor throws comes out of here too.</remarks>
    public Sim(ulong seed, GameData data, SimStart start, int threads, int rowsPerWorker)
        : this(seed, data, start, threads, rowsPerWorker, DefaultPathWorkers) { }

    /// <summary>
    /// A sim as <see cref="Sim(ulong, GameData, SimStart, int, int)"/> makes it, with <paramref name="pathWorkers"/>
    /// path workers in place of <see cref="DefaultPathWorkers"/> (decision 415): the threads its system's path
    /// searches run on between the ticks, 0 for none, the searches then run on this thread when their answers are
    /// due. The result is the same whatever the number: the runner picks it, a save doesn't keep it.
    /// </summary>
    /// <param name="seed">Every random stream comes from it.</param>
    /// <param name="data">The checked data, loaded with the game's <c>LoumGame.Definition</c>.</param>
    /// <param name="start">What exists at tick 0; <see cref="SimStart.Empty"/> for nothing.</param>
    /// <param name="threads">Threads Loum's passes split over, as the other constructors take them.</param>
    /// <param name="rowsPerWorker">The fewest rows a worker gets, 1 or more.</param>
    /// <param name="pathWorkers">Path workers, 0 to <see cref="MostPathWorkers"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> or <paramref name="start"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> or <paramref name="pathWorkers"/> is out of range, or <paramref name="rowsPerWorker"/> below 1.</exception>
    /// <remarks>What the other constructors throw comes out of here too.</remarks>
    public Sim(ulong seed, GameData data, SimStart start, int threads, int rowsPerWorker, int pathWorkers)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowsPerWorker, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(pathWorkers);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pathWorkers, MostPathWorkers);
        SimContent.Check(data, start);
        _seed = seed;
        _pathWorkers = pathWorkers;
#if LOUM_NAMES
        _game = data.Game;
        _tickMicroseconds = 1_000_000 / data.TicksPerSecond;
#endif
        _world = new World();
        try
        {
            _workers = new Workers(threads == 0 ? Workers.DefaultThreads : threads, rowsPerWorker);
            _events = new SimEvents(_workers.Count);
            LoumComponents.Register(_world); // Loum's own, then the game's
            data.Game.RegisterComponents(_world);
            var bits = SimContent.RegisterBits(_world, data);
            var companions = SimContent.RegisterCompanions(_world, data, bits);
            _world.SealComponents();
            _simState = new SimStateCell(_world);
            _content = SimContent.Build(_world, data, bits, companions);
            var bySimId = new EntitiesBySimId(); // decision 141: the start's written as it spawns, then SpawnSystem's
            _simState.Write(
                new SimState
                {
                    Seed = seed,
                    NextSimId = _content.Spawn(_world, start, FirstSimId, bySimId),
                    Spawned = _world.Spawned,
                }
            );
            _commands.Log.Start = start.Saved(data); // decision 77: what a replay makes its sim from (#304)
            _spawning = new SpawnSystem(_world, _content, _simState, bySimId);
            _assigning = new Assigning(_world, _content, _spawning, _commands, _events, _simState);
            _spawning.Assigning = _assigning;
            var zoneChanges = _events.AddSorted<ZoneChanged, ZoneChangedBySimId>();
            var averageChanges = _events.Add<TemplateZoneChanged>();
            _events.AddSorted<EffectApplied, EffectAppliedBySimId>();
            for (var e = 0; e < data.Events.Count; e++)
                data.Events[e].Accept(new EventStreams(_events), e); // decision 342: each declared event's stream
            var marks = new StatMarks();
            var views = new TemplateViews(_content.Views);
            // Decision 351: the units' and types' stacks, read on the sim's thread.
            var stacks = _content.Hooks is { } stacked ? new StackCounts(_world, stacked) : null;
            var whileService = new WhileSystem(
                _world,
                _content.GaugeInfos,
                _content.Whiles,
                _content.TraitGrants,
                marks,
                _workers,
                bits,
                views,
                (_content.Linked, _content.Starts),
                _content.TypeSide is { } side
                    ? (
                        new TypeWhiles(side, _content.Companions, views.Words, stacks),
                        _content.Companions,
                        _content.PassedStats,
                        _content.OwnableKeys
                    )
                    : null,
                (_content.NamedReach, _content.GivenInPlay, stacks),
                _simState
            );
            var typeStats = _content.TypeStats is { } own
                ? new TypeStats(own, _content.TypeSide!, _content.Companions, _content.GaugeInfos, stacks) // !: own stats and template values come with `shared`
                : null;
            _stats = new StatsSystem(_world, _content.StatKeys, marks, _workers, _content, state: _simState);
            _whiles = whileService;
            // Decision 511: the slot computes a changed unit's grants again, its tags with them; the start's units get theirs now.
            _holding = _content.Held is { } held
                ? new TraitHoldingSystem(_world, bits, held, whileService, marks)
                : null;
            _spawning.Holding = _holding;
            _holding?.GrantAll();
            _typeStats = typeStats;
            _after =
            [
                _stats,
                .. (_holding is null ? (ISystem[])[] : [_holding]), // decision 511: the slot's grants marked, the first pass over
                new ThresholdsSystem(
                    _world,
                    _content.GaugeInfos,
                    zoneChanges,
                    marks,
                    _workers,
                    bits,
                    placing: true,
                    _content.Thresholds,
                    type: _content.Companions.Type,
                    state: _simState
                ), // decision 164: before the decay
                new DecaySystem(_world, _content.StatKeys, _workers, bits, _content.Linked),
                new ThresholdsSystem(
                    _world,
                    _content.GaugeInfos,
                    zoneChanges,
                    marks,
                    _workers,
                    bits,
                    thresholds: _content.Thresholds,
                    averages: _content.Averages,
                    types: _content.Types,
                    averageChanges: averageChanges,
                    type: _content.Companions.Type,
                    companions: _content.Companions,
                    typeStats: typeStats
                ), // and the watched averages (decision 197), the types' own stats (decision 334)
                .. (
                    _content.Hooks is { } hooks
                        ?
                        [
                            new EffectsSystem(
                                _world,
                                hooks,
                                bits,
                                whileService,
                                marks,
                                stacks,
                                _content.Companions,
                                typeStats,
                                _content.GaugeInfos,
                                _content.Linked,
                                seed,
                                _events,
                                data.Events
                            ),
                        ]
                        : (ISystem[])[]
                ), // decisions 248 and 252: the tick's hooks, before the `while`s see what they changed
                whileService, // decisions 173, 175 and 198: the grants of the `while`s holding this tick
                new StatsSystem(_world, whileService.Stats, marks, _workers, _content, marksOnly: true), // only what grants change
                .. (typeStats is null ? (ISystem[])[] : [typeStats.StatsSystem(_world, averageChanges)]), // and the types' own (decision 334)
            ];
            whileService.PassFromLoad();
#if LOUM_PROFILE
            _loumZones = Tracy.Zones(_after);
            _spawningZone = Tracy.Zones([_spawning, _spawning]); // its second slot as `SpawnSystem #2`
#endif
        }
        catch
        {
            _world.Release();
            _workers?.Dispose(); // ?: null when the world was all that was made
            throw;
        }
        _world.OwnBySim();
    }

    // Decision 139: a unit's stable id starts here, 0 being no entity.
    private const long FirstSimId = 1;

    /// <summary>The worker pool Loum's passes split over: for tests that check a split happened.</summary>
    internal Workers Workers => _workers;

    /// <summary>The path searches a system's setup made, null when none did: for tests that check the workers searched, or hold them.</summary>
    internal PathSearches? Searches => _searches;

    /// <summary>The maps the systems' setups made, in that order: what a save holds the tables' hashes of (decision 428), and a game's tests search.</summary>
    internal IReadOnlyList<Map> Maps => _maps;

    /// <summary>The tables the systems declared (decision 449), by their rows' names: what a save holds of them.</summary>
    internal IReadOnlyList<SimTable> Tables => _tables;

    /// <summary>Each command kind the sim's systems handle, by its field list in the command log (decision 414), by name.</summary>
    internal IReadOnlyList<SavedLayout> CommandLayouts => _commands.Layouts();

    /// <summary>The command log (decision 414): for the tests' doors.</summary>
    internal CommandLog CommandLog => _commands.Log;

    /// <summary>The fewest rows a worker gets unless a constructor says otherwise (decision 187).</summary>
    public const int DefaultRowsPerWorker = Workers.DefaultRowsPerWorker;

    /// <summary>
    /// How many path workers a sim has unless told otherwise (decision 415): one, whatever its threads. Enough for a
    /// game at its own pace on a map of Messy's size (#114's measures); a runner on a large map, or one that runs
    /// several ticks a frame, gives more, up to the cores less one.
    /// </summary>
    public const int DefaultPathWorkers = 1;

    /// <summary>The most path workers a sim takes: with its own thread, a map's searches at once.</summary>
    public static int MostPathWorkers => PathSearches.MostWorkers;

    /// <summary>The path workers the sim was made with (decision 415): a setting, no part of a save.</summary>
    public int PathWorkers => _pathWorkers;

    /// <summary>
    /// How many of Loum's passes split over more than one worker so far: a run at several threads sees that they did
    /// (decision 384), since a world under one worker's rows never splits.
    /// </summary>
    public long SplitPasses => _workers.SplitPasses;

    /// <summary>What the sim itself holds (decision 386), for Loum.Core's own services and tests.</summary>
    internal SimStateCell State => _simState;

    /// <summary>The SpawnSystem (decision 507), for the tests' doors (<c>SimUnits</c>).</summary>
    internal SpawnSystem SpawnSystem => _spawning;

    /// <summary>The sim's jobs (decision 512): for the snapshot, which reads each unit's, and tests.</summary>
    internal Assigning Assigning => _assigning;

    /// <summary>The world, for Loum.Core's own services (loading, spawning) and tests.</summary>
    internal World World => _world;

    /// <summary>The prefabs and keys' entities the data was built into, for Loum.Core's own services and tests.</summary>
    internal SimContent Content => _content;

    /// <summary>The streams handed to the systems, in the order they were added, each by its system's type: what a save keeps.</summary>
    internal IReadOnlyList<(string System, SimRandom Random)> Streams => _streams;

    /// <summary>What a save of this sim holds, field by field and name by name (decisions 376, 387, 391 and 392).</summary>
    internal SaveDescription DescribeSave() =>
        new()
        {
            Components = ByName(_world.Saved.AsValueEnumerable().Concat(_content.SavedWords(_world)).ToArray()),
            Events = ByName(
                _events
                    .Kinds.AsValueEnumerable()
                    .Select(kind =>
                        _world.SavedEventOf(kind)
                        ?? throw new InvalidOperationException(
                            $"{kind.Name} is an event kind of this sim with no field list: mark it [HookEvent], in an assembly whose LoumComponents the game registers."
                        )
                    )
                    .ToArray()
            ),
            Streams = [.. _streams.AsValueEnumerable().Select(static s => s.System)],
            Readers =
            [
                .. _events.Readers.AsValueEnumerable().Select(static r => (r.System, SavedLayout.NameOf(r.Kind))),
            ],
            Gauges = _content.SavedGauges(),
            Effects = _content.Hooks?.EffectNames ?? [],
            Keys = _content.SavedKeys(),
            Entities = [(_simState.Entity, SavedText.Of("sim")), .. _content.SavedEntities()], // decision 386's own: no SimId, no key of the data
            Invented = [], // decision 393: nothing invents yet; the first generator fills it
            Written = _content.SavedTwinnable(),
            Tags = [.. _world.Tags.AsValueEnumerable().Select(static t => t.Name).Order(StringComparer.Ordinal)],
            Relationships =
            [
                .. _world
                    .Relationships.AsValueEnumerable()
                    .Select(static r => r.Name)
                    .Where(static name => name.Length > 0)
                    .Order(StringComparer.Ordinal),
            ],
            CodeWords = _content.SavedCodeWords(),
            KeyTable = _content.SavedKeyTable(), // last: every name above has asked for its lines
        };

    /// <summary>
    /// Copies what a save holds (decision 383), between two ticks, changing nothing in the sim: the sim
    /// stops for the copy, and <see cref="SaveData.WriteAsync"/> does the rest from any thread. Only one is
    /// held at a time: this waits for the last one's write.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The sim is stepping, faulted, or on another thread; the last capture was neither written nor
    /// disposed; a row or a value holds a live entity with no <see cref="SimId"/> and no name, or an id no
    /// entity of ours has; a table mixes kinds of row; or a table holds a tag's pair, or a pair of a
    /// relationship made with no name; or the command log holds a command of a kind with no field list, its assembly's
    /// components not the game's (decision 414).
    /// </exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public SaveData Capture() => Capture(SaveBlock.MaxSize);

    /// <summary>A capture whose blocks hold at most <paramref name="maxBlock"/> bytes: a test splits a small column (decision 385).</summary>
    internal SaveData Capture(long maxBlock)
    {
        Claim();
        try
        {
            _lastCapture?.WaitUntilWritten();
            _lastCapture = null;
            var walk = NewWalk();
            var sink = new SaveBlockSink(maxBlock);
            try
            {
                walk.Emit(sink);
                var tables = EmitTables(sink);
                var hashed = sink.All.Count; // decision 402: the checksum covers none of the log's blocks, written last
                var log = _commands.EmitLog(sink, _simState.Read().Tick);
                var capture = new SaveData(Draft(walk, sink.All, tables, hashed, log));
                _lastCapture = capture;
                return capture;
            }
            catch
            {
                sink.Dispose();
                throw;
            }
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// The checksum of what a save holds (decision 384), its values and not the build's stamp: the same
    /// walk as <see cref="Capture()"/>, pointed at a hash, so nothing is held and there's no second list.
    /// Two sims alike give one checksum, whatever their rows' order or their threads, and a load compares
    /// its own with the file's (decision 407). Between two ticks; nothing a watcher reads is in it (decision 406).
    /// </summary>
    /// <exception cref="InvalidOperationException">As for <see cref="Capture()"/>, but for the last capture, which it doesn't wait for.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public ulong Checksum() => Checksum(null);

    // The checksum, with `mapTables` in place of the hashes of the sim's own maps' tables when given: what a dev
    // load onto other tables checks itself against, the save's hashes being the one thing it knows differs
    // (decisions 407 and 428).
    private ulong Checksum(IReadOnlyList<ulong>? mapTables)
    {
        Claim();
        try
        {
            var walk = NewWalk();
            var chain = new ChainHash();
            chain.Add(SaveFormat.Structure(walk.Groups, walk.ColumnDrafts()));
            var hashing = new SaveHashSink(chain);
            walk.Emit(hashing);
            var tables = EmitTables(hashing);
            var (streams, readers, sequences, events) = Places(walk);
            chain.Add(SaveFormat.Places(streams, readers, sequences, events, mapTables ?? MapTables(), Shapes(tables)));
            return chain.Finish();
        }
        finally
        {
            Release();
        }
    }

    // Decision 386: a unit perhaps spawned since the last tick, for a load to give back.
    private SaveWalk NewWalk()
    {
        if (_simState.Read().Spawned != _world.Spawned)
            KeepSpawned();
        return new SaveWalk(_world, _content, _events, DescribeSave(), _simState.Entity);
    }

    // Where each stream, reader and event kind is, and each player's next sequence number, as of now: a capture
    // outlives the tick.
    private (
        SaveStreamEntry[] Streams,
        SaveReaderEntry[] Readers,
        SaveSequenceEntry[] Sequences,
        SaveEventEntry[] Events
    ) Places(SaveWalk walk) =>
        (
            [
                .. _streams
                    .AsValueEnumerable()
                    .Select(static s => new SaveStreamEntry(s.System, s.Random.Position.Block, s.Random.Position.Word)),
            ],
            [
                .. _events
                    .Readers.AsValueEnumerable()
                    .Select(static r => new SaveReaderEntry(r.System, SavedLayout.NameOf(r.Kind), r.Place.Seen)),
            ],
            _commands.Sequences(),
            [
                .. walk
                    .EventPlaces.AsValueEnumerable()
                    .Select(static e => new SaveEventEntry(e.Kind, e.First, e.ThisTick, e.Rows, [])),
            ]
        );

    // Decision 428: the hash of each map's tables, a map's kinds after another's, in the order the systems made
    // the maps. All a save holds of a map's hierarchy, and what a load compares with what it built.
    private ulong[] MapTables()
    {
        var tables = new List<ulong>();
        foreach (var map in _maps)
        {
            for (var kind = 0; kind < map.Kinds; kind++)
                tables.Add(map.TablesHash(kind));
        }
        return [.. tables];
    }

    // Decision 449: each table the systems declared, by its row's name, its rows as they are now, after the columns and
    // the events.
    private SaveTableDraft[] EmitTables(ISaveSink sink)
    {
        var drafts = new SaveTableDraft[_tables.Count];
        for (var i = 0; i < drafts.Length; i++)
        {
            var table = _tables[i];
            var rows = table.Rows();
            var size = table.Layout.Size;
            var blocks = sink.BeginColumn(rows.Length, size);
            sink.Write(rows);
            drafts[i] = new SaveTableDraft(
                table.Layout,
                rows.Length / size,
                table.Width,
                SaveBlock.Hash(rows, 0),
                blocks
            );
        }
        return drafts;
    }

    // What each table is, for the checksum's places.
    private static (string Name, long Rows, int Width)[] Shapes(SaveTableDraft[] tables) =>
        [.. tables.AsValueEnumerable().Select(static t => (t.Layout.Name, t.Rows, t.Width))];

    // All a capture says besides its values, taken on the sim's thread: it outlives the tick.
    private SaveDraft Draft(
        SaveWalk walk,
        List<SaveRawBlock> blocks,
        SaveTableDraft[] tableDrafts,
        int hashed,
        SaveLogDraft log
    )
    {
        var state = _simState.Read();
        var save = walk.Save;
        var (streams, readers, sequences, events) = Places(walk);
        var tables = MapTables();
        var header = new SaveHeader
        {
            Builds = _content.SavedBuilds(),
            ContentHash = _content.SavedContentHash(),
            DataVersion = 0, // decision 379: bumped by the release step, which doesn't exist yet
            Mods = [], // none yet (decision 380)
            Compression = SaveFormat.Compression,
            Seed = state.Seed,
            Tick = state.Tick,
            ValuesChecksum = 0,
            FileLength = 0,
            MapTables = tables,
            Keys = save.KeyTable,
            Tags = save.Tags,
            Relationships = save.Relationships,
            Entities = [.. save.Entities.AsValueEnumerable().Select(static e => e.Name)],
            DeadCount = walk.DeadCount,
            Effects = save.Effects,
            Gauges = save.Gauges,
            RefKeys = save.Keys,
            Invented = save.Invented,
            Components = save.Components,
            EventKinds = save.Events,
            Streams = streams,
            Readers = readers,
            Sequences = sequences,
            Events = events,
            Groups = walk.Groups,
            Templates = walk.Templates,
            Columns = [],
        };
        return new SaveDraft(
            header,
            walk.ColumnDrafts(),
            walk.EventBlocks,
            tableDrafts,
            blocks,
            SaveFormat.Structure(walk.Groups, walk.ColumnDrafts()),
            SaveFormat.Places(streams, readers, sequences, events, tables, Shapes(tableDrafts))
        )
        {
            Hashed = hashed,
            Log = log,
        };
    }

    /// <summary>The ticks run so far: 0 before the first <see cref="Step"/>. Read from the world (decision 386), so on the sim's thread.</summary>
    /// <exception cref="InvalidOperationException">The sim is on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public long Tick
    {
        get
        {
            CheckThread();
            return _simState.Read().Tick;
        }
    }

    // D5: a name is one type's or one word component's, so this order breaks every tie; a save's order
    // never hangs on which assembly registered first.
    private static SavedLayout[] ByName(SavedLayout[] layouts)
    {
        Array.Sort(layouts, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return layouts;
    }

    /// <summary>
    /// Adds a system after those already added: it runs after them every tick. Only before the
    /// first <see cref="Step"/>, so every tick runs the same systems in the same order. Each system
    /// type is added once, and named as itself (not an interface, a base type or a generic type):
    /// its random stream comes from its type's name.
    /// </summary>
    public void Add<T>(Func<SystemSetup, T> create)
        where T : class, ISystem
    {
        ArgumentNullException.ThrowIfNull(create);
        var type = typeof(T);
        if (type.IsInterface || type.IsAbstract || type.IsGenericType)
        {
            throw new ArgumentException(
                $"Add the system as its own concrete, non-generic type, not {type.Name}: its random stream comes from that type's name.",
                nameof(create)
            );
        }

        Claim();
        try
        {
            if (Tick > 0)
            {
                throw new InvalidOperationException(
                    "Systems are added before the first Step: every tick runs the same ones, in the same order."
                );
            }
            // The stream comes from the system's type: adding another system never shifts this one's rolls.
            var key = SimRandom.StreamOf(type.FullName!); // !: a concrete non-generic type has one
            if (_streamKeys.Contains(key))
            {
                throw new InvalidOperationException(
                    $"{type.Name} is already added: each system type runs once, with its own stream."
                );
            }

            var random = new SimRandom(_seed, key);
            var readers = _events.Readers.Count;
            var kinds = _events.Kinds.Count;
            var handlers = _commands.Count;
            var answerers = _queries.Count;
            var registrations = _assigning.Registrations;
            T? system = null;
            var setup = new SystemSetup(
                _world,
                random,
                _content,
                _events,
                type.FullName!, // !: as above
                _commands,
                _queries,
                _spawning,
                _assigning,
                _pathWorkers,
                searching: _searches is not null,
                loaded: _loadedTables
            );
            try
            {
                system = create(setup);
                if (system is null)
                    throw new InvalidOperationException($"The factory for {type.Name} returned null.");
                if (system.GetType() != type)
                {
                    throw new InvalidOperationException(
                        $"The factory for {type.Name} made a {system.GetType().Name}: add it as its own type."
                    );
                }
                foreach (var table in setup.Tables)
                {
                    if (_tables.AsValueEnumerable().Any(t => ReferenceEquals(t.Layout, table.Layout)))
                    {
                        throw new InvalidOperationException(
                            $"{table.Layout.Name}'s table is {_tables.AsValueEnumerable().First(t => ReferenceEquals(t.Layout, table.Layout)).System}'s already: each table is one system's."
                        );
                    }
                }
                if (setup.Shown is not null && _shown is not null)
                {
                    throw new InvalidOperationException(
                        $"{type.Name} shows a map, but another system of this sim does already: a sim shows one map (decision 506)."
                    );
                }
                foreach (var handler in setup.Handlers)
                {
                    if (!ReferenceEquals(handler, system))
                    {
                        // A handler is a system, so it keeps nothing a save would lose (LOUM2003).
                        throw new InvalidOperationException(
                            $"The factory for {type.Name} made a command or query handler that isn't the system: write setup.Handle<...>(this) or setup.Answer<...>(this) in its constructor."
                        );
                    }
                }
            }
            catch
            {
                _events.ForgetReaders(readers); // it's no system of this sim: a save lists none of its
                _events.ForgetKinds(kinds); // nor the stream its setup made, CommandRejected's
                _commands.Forget(handlers); // nor runs a command
                _queries.Forget(answerers); // nor answers a query
                _assigning.Forget(registrations); // nor has a job of its registered (decision 512)
                setup.Searches?.Dispose(); // nor searches: before its maps go, as a worker may be on one
                foreach (var map in setup.Maps)
                    map.Dispose(); // nor keeps a map it made
                throw;
            }
            finally
            {
                setup.End(); // decision 417: a setup kept or leaked reaches the world no more
            }

            _streamKeys.Add(key);
            _streams.Add((type.FullName!, random)); // !: as above
            _systems = [.. _systems, system];
            _maps.AddRange(setup.Maps);
            _tables.AddRange(setup.Tables);
            _tables.Sort(static (a, b) => string.CompareOrdinal(a.Layout.Name, b.Layout.Name)); // D5: by name, whoever declared first
            _searches ??= setup.Searches;
            _shown ??= setup.Shown;
#if LOUM_NAMES
            if (_checkMapEdits)
                _searches?.CheckEdits(); // decision 430: asked for before the system that searches was added
#endif
#if LOUM_PROFILE
            // Decision 369: its zone made now, not in a tick; its type's only one, as each type is added once.
            _gameZones = [.. _gameZones, .. Tracy.Zones([system])];
#endif
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Sends a command (decision 374): stamped for the next tick, by <paramref name="player"/>, with that player's next
    /// sequence number, it runs first in that tick, in (tick, player, sequence) order, by the system that handles its kind.
    /// That system checks it again then, and what no longer holds is a <see cref="CommandRejected"/> naming the stamp
    /// this returns. Between two ticks, on the sim's thread: a presenter's call after a click. A save holds each player's
    /// next sequence number (#108), so a load stamps on from where the save left off, and every command that ran and
    /// those still waiting, which a load runs on their tick (decision 414). A presenter sends through a relay (decision
    /// 517), which keeps a command with an input delay until its tick is the next, and which a save doesn't hold:
    /// <c>Loum.Presentation.CommandRelay</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">No system handles the kind; or the sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public CommandStamp Send<T>(int player, in T command)
        where T : unmanaged => SendNumbered(player, command, 0);

    /// <summary>
    /// Sends a command as <see cref="Send{T}"/> does, with <paramref name="sequence"/>, the number a relay gave it when
    /// it was sent ticks before and kept it until its tick came (decision 517, #384): at least the player's next, which it
    /// moves past. 0 takes the player's next, as <see cref="Send{T}"/> does.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> or <paramref name="sequence"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// No system handles the kind; the sequence is below the player's next; or the sim is stepping, faulted, or on
    /// another thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal CommandStamp SendNumbered<T>(int player, in T command, long sequence)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        Claim();
        try
        {
            return _commands.Send(_simState.Read().Tick + 1, player, command, sequence);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>True when a system of the sim handles command kind <typeparamref name="T"/>: what a relay checks as it keeps one.</summary>
    internal bool Handles<T>()
        where T : unmanaged => _commands.Handles<T>();

    /// <summary>
    /// The sequence number <paramref name="player"/>'s next command gets (#108): what a relay numbers the commands it
    /// keeps from (decision 517, #384).
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal long NextSequence(int player)
    {
        Claim();
        try
        {
            return _commands.Next(player);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>True when a handler answers the query kind <typeparamref name="TQuery"/> (decision 517).</summary>
    internal bool Answers<TQuery>()
        where TQuery : unmanaged => _queries.Answers<TQuery>();

    /// <summary>
    /// Makes <paramref name="handler"/> the one that answers kind <typeparamref name="TQuery"/>, outside any system: Loum
    /// answering its own questions from its services (a crew from the jobs' index), as a session starts.
    /// </summary>
    /// <exception cref="InvalidOperationException">The kind has a handler already.</exception>
    internal void AddAnswer<TQuery, TAnswer>(IQueryHandler<TQuery, TAnswer> handler)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged => _queries.Add(handler);

    /// <summary>
    /// Answers <paramref name="query"/> into <paramref name="answer"/> (decision 517), by its kind's handler, from the
    /// sim as the last tick left it: between two ticks, on the sim's thread. What a handler that throws had added is
    /// taken off again.
    /// </summary>
    /// <returns>The tick the answer was taken at: how many ticks the sim has run.</returns>
    /// <exception cref="InvalidOperationException">No handler answers the kind; or the sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal long Answer<TQuery, TAnswer>(in TQuery query, Answer<TAnswer> answer)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        Claim();
        var count = answer.Count;
        try
        {
            answer.Open();
            _queries.Answer(query, answer);
            return _simState.Read().Tick;
        }
        catch
        {
            answer.Truncate(count);
            throw;
        }
        finally
        {
            answer.Close();
            Release();
        }
    }

    /// <summary>
    /// Adds a watcher after those already added (decision 406): after every tick's systems, Loum's among them, it
    /// reads what the tick left. It has no random stream and publishes nothing, and no save or checksum holds
    /// anything of it, so a sim ticks alike with it or without it, and any build can load the save. Between two
    /// ticks, at any tick: a watcher added after a load starts from there.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="create"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread, the factory returned null, or the watcher is a system too.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public void Watch<T>(Func<WatchSetup, T> create)
        where T : class, IWatcher
    {
        ArgumentNullException.ThrowIfNull(create);
        Claim();
        var setup = new WatchSetup(_world, _content, _events);
        try
        {
            _world.Watching(true); // decision 417: a World handed to the watcher builds nothing
            var watcher =
                create(setup)
                ?? throw new InvalidOperationException($"The factory for {typeof(T).Name} returned null.");
            if (watcher is ISystem)
            {
                // A system holds what its setup gave, the whole world among it: as a watcher too, it would write unseen.
                throw new InvalidOperationException(
                    $"{watcher.GetType().Name} is a system too (decision 417): a watcher is an object of its own, made from its WatchSetup."
                );
            }
            _watchers = [.. _watchers, watcher];
        }
        finally
        {
            _world.Watching(false);
            setup.End(); // decision 417: its view builds nothing more, and a setup kept reaches nothing
            Release();
        }
    }

    /// <summary>
    /// A unit's traits, as an inspector lists them (decision 178): its entry's own traits, its named
    /// traits as a tree and up its <c>is</c> chain (decision 166), then the trait of each zone it's
    /// in (decision 180), each line with its source. Built when asked, from what the sim holds.
    /// </summary>
    /// <exception cref="ArgumentException">The entity isn't alive, or is neither an entry's prefab nor spawned from one in this sim.</exception>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public IReadOnlyList<TraitLine> TraitsOf(Entity entity)
    {
        Claim();
        try
        {
            return _content.TraitsOf(_world, entity);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// A template's traits in play (decision 243): its entry's tree, the live traits its companion
    /// holds and each watched average's zone, each line with its source; null when
    /// <paramref name="section"/> and <paramref name="key"/> (<c>factions</c>, <c>skeleton</c>)
    /// name no unit type, faction or family.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public IReadOnlyList<TraitLine>? TemplateTraitsOf(string section, string key)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(key);
        Claim();
        try
        {
            return _content.TemplateTraitsOf(_world, section, key);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>How often events were looked at to be sorted (decision 405), for a test or a benchmark.</summary>
    internal EventSortCount EventSorts => _events.Sorts;

    /// <summary>
    /// One tick: the events move on first (decision 162), so a reader sees the last tick's and this
    /// one's; then the tick's commands, then <see cref="Core.SpawnSystem"/>'s first slot (decision 507), which
    /// makes, removes and changes what they asked; then every system's <see cref="ISystem.Run"/>, in the order they were
    /// added; then its second slot (decision 512), which applies what their passes asked; then Loum's
    /// own (decisions 149, 159, 164 and 173): the stats system, the new units' first zones, every
    /// stat's decay, every gauge's zones, their grants, and the stats system again for the units
    /// whose grants changed. A game's systems read the stats and zones as the last tick left them.
    /// </summary>
    public void Step()
    {
        Claim();
        // Decision 369: the Profile build's zone of the tick, ended with it. Decisions 358 and 364:
        // while serving, Flecs' statistics around the tick, its frame time the tick's. Both outside
        // the faulting try, as answering is: their error leaves the sim whole. A faulting tick
        // leaves its frame open, which closing the Explorer closes.
        var framed = _world.Serving;
        var zoned = false;
        try
        {
            Tracy.BeginTick();
            zoned = true;
            if (framed)
                _world.BeginFrame();
        }
        catch
        {
            if (zoned)
                Tracy.AbandonTick();
            Release();
            throw;
        }
        var number = 0L; // what a fault says: a world gone can't be asked
        Tick tick = default;
        try
        {
            var state = _simState.Read();
            number = ++state.Tick;
            _simState.Write(state);
            var spawned = state.Spawned; // the rest of it is the systems' to write: not held past them
            tick = new Tick(number);
            _events.NextTick();
            _spawning.OpenForCommands();
            _commands.Run(tick); // decisions 374 and 414: the commands first, in (tick, player, sequence) order
            RunSpawning(tick, second: false); // decision 507: what they asked, made and removed before any system's query
            for (var i = 0; i < _systems.Length; i++)
                Run(_systems[i], tick, i, loum: false);
            RunSpawning(tick, second: true); // decision 512: what the passes asked, before Loum's passes see the units
            for (var i = 0; i < _after.Length; i++)
                Run(_after[i], tick, i, loum: true);
            _spawning.Close();
            if (_world.Spawned != spawned)
                KeepSpawned();
        }
        catch
        {
            _spawning.Close();
            // Earlier systems wrote this tick, later ones didn't: no replay matches this state.
            _faultedTick = number;
            Volatile.Write(ref _state, Faulted);
            Tracy.AbandonTick();
            throw;
        }
        try
        {
            // Decision 406: the tick is whole before any watcher reads it, so one that throws leaves it whole too, and
            // its frame closed, or the next tick couldn't open one.
            try
            {
                _world.Watching(true); // decision 417: a World or its query handed to a watcher loops over nothing
                try
                {
                    for (var i = 0; i < _watchers.Length; i++)
                        _watchers[i].Watch(tick);
                }
                finally
                {
                    _world.Watching(false);
                }
            }
            catch when (framed)
            {
                try
                {
                    _world.EndFrame();
                }
                catch (Interop.LoumNativeException)
                {
                    // B1: the watcher's error is the one to tell; a frame that won't close says so on the next tick.
                }
                throw;
            }
            if (framed)
                _world.EndFrame();
            if (_world.Serving)
                _world.AnswerExplorer(); // decision 357: between this tick and the next; its error leaves the tick whole
        }
        finally
        {
            try
            {
                Tracy.EndTick();
            }
            finally
            {
                Release(); // a Tracy error still leaves the sim claimed by nothing
            }
        }
    }

    /// <summary>
    /// Computes the <see cref="ComponentKind.Derived"/> columns again from what a save holds
    /// (decision 382; only the engine marks one, LOUM1006), with the passes a tick already has:
    /// every unit already computed marked, its own sums, then its stats, then the types' own stats. Between two
    /// ticks, what a load runs. On the same data it leaves every saved column as it was, the
    /// remainders among them, their periods being saved with them. A sim composes what its types
    /// pass down as it's built (<c>PassFromLoad</c>), so a rebuild's composing is its second, its sums
    /// flagged as changed only where they differ from the ones it was built with. A unit still
    /// marked has computed nothing since its spawn: none is rebuilt, and each is left as the save
    /// holds it, still marked, for its first tick to compute, as it would have (decision 451), so
    /// a load's checksum is over the values the saving sim summed. Only the units already computed
    /// are rebuilt.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal void Rebuild() => Rebuild(leaveUnticked: true);

    /// <summary>
    /// As <see cref="Rebuild()"/>, each unit still marked computed too when <paramref name="leaveUnticked"/> is false.
    /// </summary>
    /// <param name="leaveUnticked">
    /// False for a load across a build or a data edit, which compares no checksum and whose marks aren't only a
    /// spawn's: a type gaining its first stat comes marked from its new prefab, with nothing sending the next tick's
    /// first pass to it (decision 451's note).
    /// </param>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal void Rebuild(bool leaveUnticked)
    {
        Claim();
        var number = 0L; // what a fault says: a world gone can't be asked
        try
        {
            number = _simState.Read().Tick;
            if (!leaveUnticked)
            {
                if (_stats.MarkEvery())
                {
                    _whiles.Rebuild();
                    _stats.Run(new Tick(number));
                }
            }
            else
            {
                // Decision 451: the units still marked set aside, the others marked; then each back as it was, computed.
                if (_stats.TurnMarks())
                {
                    _whiles.Rebuild();
                    _stats.Rebuild();
                }
                _ = _stats.TurnMarks();
            }
            _typeStats?.Rebuild(_world);
            KeepSpawned(); // a unit spawned between two ticks: what the next tick's end would write, its first pass having
            // seen it already across a build or a data edit
        }
        catch
        {
            // Half the columns rebuilt: as a tick that threw, no replay matches this state.
            _faultedTick = number;
            _faultedRebuilding = true;
            Volatile.Write(ref _state, Faulted);
            throw;
        }
        Release();
    }

    // Decision 386: what a spawn counted, which the world keeps, for a load to give back.
    private void KeepSpawned()
    {
        var state = _simState.Read();
        state.Spawned = _world.Spawned;
        _simState.Write(state);
    }

    // One of SpawnSystem's slots, the first or the `second`, in its own Tracy zone in the Profile build (decision 369).
    private void RunSpawning(in Tick tick, bool second)
    {
#if LOUM_PROFILE
        Tracy.BeginOwner(_spawningZone[second ? 1 : 0]);
#endif
        try
        {
            if (second)
                _spawning.RunSecond();
            else
                ((ISystem)_spawning).Run(tick);
        }
        finally
        {
            Tracy.EndOwner();
        }
    }

    // A system's tick, in its own Tracy zone in the Profile build (decision 371), by its place in
    // Loum's systems or the game's.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822",
        Justification = "The Profile build reads the sim's zones; every other compiles that out."
    )]
    private void Run(ISystem system, in Tick tick, int place, bool loum)
    {
#if LOUM_PROFILE
        Tracy.BeginOwner(loum ? _loumZones[place] : _gameZones[place]);
#else
        _ = (place, loum);
#endif
        try
        {
            system.Run(tick);
        }
        finally
        {
            Tracy.EndOwner();
        }
    }

    /// <summary>The port the Flecs Explorer looks for first (Flecs' own default).</summary>
    public const int ExplorerPort = 27750;

    /// <summary>
    /// Serves the Flecs Explorer, opened at flecs.dev/explorer, on 127.0.0.1:<paramref name="port"/>
    /// (decisions 261 and 357 to 361): read-only, every component shown field by field and every
    /// bitset by its bits' names. Each <see cref="Step"/> answers its requests at its end, and
    /// <see cref="AnswerExplorer"/> between ticks, while the sim waits. Flecs' statistics' windows
    /// turn on <paramref name="clock"/> (decisions 364 and 372). Dev builds only: a release build
    /// opens no port.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The port isn't 1 to 65535, or the clock isn't one of <see cref="ExplorerClock"/>'s.</exception>
    /// <exception cref="InvalidOperationException">The sim serves already, or the port can't be listened on.</exception>
    /// <exception cref="NotSupportedException">A release build: the Explorer is a dev build's.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822",
        Justification = "The sim's in every build; a release build compiles its body out, leaving nothing of the instance."
    )]
    public void ServeExplorer(int port = ExplorerPort, ExplorerClock clock = ExplorerClock.Wall)
    {
#if LOUM_NAMES
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        var frame = clock switch
        {
            ExplorerClock.Wall => 0, // Flecs measures each frame
            // 0 would be the wall clock: a tick under a microsecond can't be timed (decision 372).
            ExplorerClock.Sim when _tickMicroseconds == 0 => throw new ArgumentOutOfRangeException(
                nameof(clock),
                clock,
                "This data's tick is under a microsecond: sim time can't time Flecs' frames."
            ),
            ExplorerClock.Sim => _tickMicroseconds,
            _ => throw new ArgumentOutOfRangeException(
                nameof(clock),
                clock,
                "The Explorer's clock is the wall's or the sim's."
            ),
        };
        Claim();
        try
        {
            if (_world.Serving)
                throw new InvalidOperationException("This sim serves the Explorer already.");
            if (!_described)
            {
                LoumComponents.Describe(_world); // Loum's own, then the game's, then the bits by name
                _game.DescribeComponents(_world);
                _content.DescribeBits(_world);
                _described = true;
            }
            _world.OpenExplorer(port, frame);
        }
        finally
        {
            Release();
        }
#else
        _ = (port, clock);
        throw new NotSupportedException("The Explorer is a dev build's (decision 357): a release build opens no port.");
#endif
    }

    /// <summary>True while the sim serves the Explorer (<see cref="ServeExplorer"/>).</summary>
    public bool Serving => _world.Serving;

    /// <summary>
    /// Answers the Explorer's requests waiting, between two ticks (decision 357): for a runner
    /// waiting on the clock, or paused. Nothing to do when the sim doesn't serve.
    /// </summary>
    public void AnswerExplorer()
    {
        Claim();
        try
        {
            if (_world.Serving)
                _world.AnswerExplorer();
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Makes the calling thread the sim's: the runner's call when it moves the sim to its own
    /// thread (decision 59). Between ticks: refused while another operation runs. Prepares the calling thread
    /// (<see cref="Wakes.Prepare"/>, decision 482, and Tracy's state in the Profile build, decision 484), so its first
    /// tick there allocates nothing.
    /// </summary>
    public void MoveToCurrentThread()
    {
        Wakes.Prepare(); // its wait state and its count of the workers' bytes now, not in its first tick here
        Tracy.PrepareThread(); // decision 484: its Tracy state too, in the Profile build
        // A faulted sim moves too: whoever holds it next must be able to dispose it.
        var from = ClaimFrom(Idle, Faulted);
        Volatile.Write(ref _thread, Environment.CurrentManagedThreadId);
        Volatile.Write(ref _state, from);
    }

    /// <summary>Frees the world and everything in it, the systems' queries included, their maps too, and stops the workers, the path workers among them. Allowed when faulted; a second call does nothing.</summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _state) == Disposed)
            return;
        var from = ClaimFrom(Idle, Faulted);
        try
        {
            CheckThread();
            _world.Release(); // may refuse (a loop left running): the sim stays as it was
        }
        catch
        {
            Volatile.Write(ref _state, from);
            throw;
        }
        _workers.Dispose(); // after the world: no worker reads it between passes, and the barrier ends each pass
        _searches?.Dispose(); // decision 415: each path worker ends its search before the map it's on goes
        foreach (var map in _maps)
            map.Dispose(); // native memory of its own, not the world's
        Volatile.Write(ref _state, Disposed);
    }

    // Takes the sim from idle for one operation, then checks the thread: a handover can't slip in
    // between the check and the claim.
    private void Claim()
    {
        if (Interlocked.CompareExchange(ref _state, Busy, Idle) != Idle)
            ThrowNotIdle();
        if (Volatile.Read(ref _thread) != Environment.CurrentManagedThreadId)
        {
            Release();
            CheckThread();
        }
    }

    // Takes the sim from one of two states, returning which.
    private int ClaimFrom(int first, int second)
    {
        if (Interlocked.CompareExchange(ref _state, Busy, first) == first)
            return first;
        if (Interlocked.CompareExchange(ref _state, Busy, second) == second)
            return second;
        ThrowNotIdle();
        return Busy; // not reached
    }

    private void Release() => Volatile.Write(ref _state, Idle);

    private void ThrowNotIdle()
    {
        switch (Volatile.Read(ref _state))
        {
            case Disposed:
                throw new ObjectDisposedException(nameof(Sim));
            case Faulted:
                throw new InvalidOperationException(
                    _faultedRebuilding
                        ? $"A rebuild failed at tick {_faultedTick}: the sim's derived columns are half computed, and match no replay. Dispose it and load a save."
                        : $"A system threw during tick {_faultedTick}: the sim's state is half a tick, and matches no replay. Dispose it and load a save."
                );
            default:
                throw new InvalidOperationException(
                    "The sim is busy (Step, Add, Watch, Rebuild, Capture, Checksum or MoveToCurrentThread running): one operation at a time; a system, a watcher or a factory can't step, extend or dispose the sim it runs in."
                );
        }
    }

    private void CheckThread()
    {
        var current = Environment.CurrentManagedThreadId;
        var owner = Volatile.Read(ref _thread);
        if (current != owner)
        {
            throw new InvalidOperationException(
                $"The sim is used from thread {current} but belongs to thread {owner}: one thread at a time (decision 59). "
                    + "The runner hands it over with MoveToCurrentThread, between ticks."
            );
        }
    }

    // Decision 342: a declared event's stream, made through its struct with no reflection.
    private sealed class EventStreams : IHookEventVisitor
    {
        private readonly SimEvents _events;

        public EventStreams(SimEvents events) => _events = events;

        public void Visit<T>(int index)
            where T : unmanaged, IHookEvent => _events.Add<T>();
    }
}
