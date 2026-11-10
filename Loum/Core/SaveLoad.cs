using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>How closely a load holds a save to the sim it builds (decision 383).</summary>
public enum SaveCheck
{
    /// <summary>
    /// The same build and the same data only, every system matched, the loaded sim's checksum the file's (decision 407):
    /// anything else is refused. The only check until loading across a data edit (s5a) brings its own.
    /// </summary>
    Strict = 1,
}

/// <summary>What <see cref="Sim.Load(string, GameData, SaveCheck, Action{Sim}, int)"/> gives: a whole sim, or a typed reason why not, never both (decision 388).</summary>
public sealed class SimLoad
{
    /// <summary>A load that gave <paramref name="sim"/>.</summary>
    internal SimLoad(Sim sim) => Sim = sim;

    /// <summary>A load refused for <paramref name="refusal"/>, about <paramref name="subject"/> when it's a system's.</summary>
    internal SimLoad(SaveRefusal refusal, string? subject = null)
    {
        Refusal = refusal;
        Subject = subject;
    }

    /// <summary>The sim, on the thread that loaded it, between two ticks; null when refused. Its caller disposes it.</summary>
    public Sim? Sim { get; }

    /// <summary>Why it was refused, null when it wasn't: a typed value, for the presenter to translate.</summary>
    public SaveRefusal? Refusal { get; }

    /// <summary>What a refusal is about, as a key: an <see cref="SaveRefusal.UnmatchedSystem"/>'s system, by its type's name; null otherwise.</summary>
    public string? Subject { get; }
}

public sealed partial class Sim
{
    /// <summary>
    /// A new sim, the save at <paramref name="path"/> continued (decisions 383, 386, 388 and 407): built from
    /// <paramref name="data"/> with nothing spawned and the save's seed, given its systems by
    /// <paramref name="addSystems"/>, the method a new game calls too, then everything the save holds written over
    /// it, so what it holds wins over anything a constructor wrote. Its derived columns are computed again, and its
    /// checksum must be the file's. A bad file never throws: it's a <see cref="SimLoad.Refusal"/>, and whatever was
    /// built on the way is disposed. It blocks, so a game can run it on any thread, then hand the sim to its own with
    /// <see cref="MoveToCurrentThread"/>.
    /// </summary>
    /// <param name="path">The save's file.</param>
    /// <param name="data">The checked data, the same the save was played on: other data is refused.</param>
    /// <param name="check">How closely the save must match: <see cref="SaveCheck.Strict"/>.</param>
    /// <param name="addSystems">Adds the game's systems, in the order a new game adds them: each takes its saved stream and readers' places by its type.</param>
    /// <param name="threads">Threads Loum's passes split over, as <see cref="Sim(ulong, GameData, SimStart, int)"/> takes them: a save doesn't keep it.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is negative, or <paramref name="check"/> isn't one of <see cref="SaveCheck"/>'s.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="addSystems"/> stepped the sim; or what it throws, the sim disposed.</exception>
    /// <remarks>What building a sim of <paramref name="data"/> throws comes out of here too, as it does from a new sim's constructor.</remarks>
    public static SimLoad Load(string path, GameData data, SaveCheck check, Action<Sim> addSystems, int threads = 0) =>
        Load(path, data, check, addSystems, threads, Workers.DefaultRowsPerWorker);

    /// <summary>
    /// A load as <see cref="Load(string, GameData, SaveCheck, Action{Sim}, int)"/> makes it, whose passes split from
    /// <paramref name="rowsPerWorker"/> rows a worker, as <see cref="Sim(ulong, GameData, SimStart, int, int)"/>'s do.
    /// </summary>
    /// <param name="path">The save's file.</param>
    /// <param name="data">The checked data, the same the save was played on.</param>
    /// <param name="check">How closely the save must match: <see cref="SaveCheck.Strict"/>.</param>
    /// <param name="addSystems">Adds the game's systems, in the order a new game adds them.</param>
    /// <param name="threads">Threads Loum's passes split over: a save doesn't keep it.</param>
    /// <param name="rowsPerWorker">The fewest rows a worker gets, 1 or more.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is negative, <paramref name="rowsPerWorker"/> below 1, or <paramref name="check"/> isn't one of <see cref="SaveCheck"/>'s.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="addSystems"/> stepped the sim; or what it throws, the sim disposed.</exception>
    public static SimLoad Load(
        string path,
        GameData data,
        SaveCheck check,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker
    ) => Load(path, data, check, addSystems, threads, rowsPerWorker, memory: null);

    /// <summary>
    /// The load above, its room checked against <paramref name="memory"/> bytes, null for the machine's: a test needs
    /// no terabytes.
    /// </summary>
    internal static SimLoad Load(
        string path,
        GameData data,
        SaveCheck check,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker,
        long? memory
    )
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(addSystems);
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowsPerWorker, 1);
        if (check != SaveCheck.Strict)
        {
            throw new ArgumentOutOfRangeException(
                nameof(check),
                check,
                "A load is Strict until loading across a data edit comes (s5a)."
            );
        }
        if (SaveFile.Open(path, out var opened) is { } unopened)
            return new SimLoad(unopened);
        using var file = opened!; // !: no refusal, a file
        var header = file.Header;
        var room = memory ?? SaveFile.MachineMemory;
        if (Unloadable(file, data, room) is { } early)
            return new SimLoad(early);
        var sim = new Sim(header.Seed, data, SimStart.Empty, threads, rowsPerWorker);
        var kept = false;
        try
        {
            addSystems(sim);
            if (sim.Tick != 0)
            {
                throw new InvalidOperationException(
                    "AddSystems stepped the sim it was handed: it adds the game's systems only, and the load writes the save over them."
                );
            }
            var loaded = sim.LoadFrom(file, room);
            kept = loaded.Sim is not null;
            return loaded;
        }
        finally
        {
            if (!kept)
                sim.Dispose();
        }
    }

    /// <summary>
    /// What a load checks before it builds anything (decisions 376 and 408): the whole file against its end checksum, then
    /// the build and the data, then its rows against <paramref name="room"/> bytes. Null when it passes.
    /// </summary>
    internal static SaveRefusal? Unloadable(SaveFile file, GameData data, long room) =>
        file.VerifyChecksum() ?? SameBuildAndData(file.Header, data) ?? SaveFile.Fits(file.Header, room);

    /// <summary>
    /// What <c>save info</c> with data checks (decision 383): what a load checks before it builds anything
    /// (<see cref="Unloadable"/>), then, on a sim built from <paramref name="data"/> with nothing spawned and none of the
    /// game's systems, what it checks before spawning a unit: every name and list the file says is the build's, its
    /// dead count within its cells (decision 400), and the room its units will take from each template against
    /// <paramref name="room"/> bytes (decision 419), the templates as the data builds them, before any system of the
    /// game's touches them. Null when all of it passes. What a load checks after that needs the
    /// game's systems (their streams and readers) or the units themselves (their rows, columns and values, and the
    /// checksum), so a load alone says it.
    /// </summary>
    internal static SaveRefusal? BeforeUnits(SaveFile file, GameData data, long room)
    {
        if (Unloadable(file, data, room) is { } early)
            return early;
        using var sim = new Sim(file.Header.Seed, data, SimStart.Empty, threads: 1);
        try
        {
            return new SaveLoader(
                file,
                sim._world,
                sim._content,
                sim._events,
                sim._streams,
                sim.DescribeSave(),
                sim._simState.Entity,
                room
            ).BeforeUnits();
        }
        catch (OutOfMemoryException)
        {
            return SaveRefusal.TooLarge;
        }
    }

    // Decision 376: Strict loads what this build wrote, on this data.
    private static SaveRefusal? SameBuildAndData(SaveHeader header, GameData data)
    {
        if (!header.Builds.AsValueEnumerable().SequenceEqual(SimContent.BuildsOf(data)))
            return SaveRefusal.OtherBuild;
        return header.ContentHash == SimContent.ContentHashOf(data) ? null : SaveRefusal.OtherData;
    }

    // Steps 4 to 8 of the load (#83), on a sim just built and given its systems, refused when what it will hold doesn't fit
    // in `memory` bytes (decision 419): a refusal leaves it for the caller to dispose.
    private SimLoad LoadFrom(SaveFile file, long memory)
    {
        Claim();
        SaveDescription save;
        try
        {
            save = DescribeSave(); // the build's, not the file's: what it throws is Loum's or the game's to fix
        }
        catch
        {
            Release();
            throw;
        }
        try
        {
            var loader = new SaveLoader(file, _world, _content, _events, _streams, save, _simState.Entity, memory);
            if (loader.Load() is { } refusal)
                return new SimLoad(refusal, loader.Subject);
            var state = _simState.Read();
            // What a header says twice must agree, and the counter must be past every unit's: else a later spawn would
            // take a SimId a unit holds (decision 139).
            if (
                state.Seed != _seed
                || state.Tick != file.Header.Tick
                || state.NextSimId <= loader.HighestSimId
                || state.Spawned < 0
            )
            {
                return new SimLoad(SaveRefusal.BlockCorrupt);
            }
            _world.RestoreSpawned(state.Spawned); // decision 386: the units the load spawned aren't new to anything
            _whiles.RestoreKept();
        }
        catch (OutOfMemoryException) // the machine's, whatever the file is (decision 408)
        {
            return new SimLoad(SaveRefusal.TooLarge);
        }
        catch (Exception error) when (Forged(error))
        {
            return new SimLoad(SaveRefusal.BlockCorrupt);
        }
        finally
        {
            Release();
        }
        try
        {
            // Decision 382: the derived columns from what's saved; then decision 407, the sim checks itself.
            Rebuild();
            return Checksum() == file.Header.ValuesChecksum
                ? new SimLoad(this)
                : new SimLoad(SaveRefusal.ValuesMismatch);
        }
        catch (OutOfMemoryException)
        {
            return new SimLoad(SaveRefusal.TooLarge);
        }
        catch (Exception error) when (Forged(error))
        {
            return new SimLoad(SaveRefusal.BlockCorrupt);
        }
    }

    // The header's hashes hold, but XXH64 proves nothing against a forged file (decision 401): what it says can still be
    // a structure Flecs refuses (a pair looping back), or a value no build writes (a zone past its gauge's, a period of
    // 0) that the rebuild's arithmetic trips on. A bad file never throws, so those are a refusal; anything else, a
    // misuse or a bug of Loum's or the game's, comes out as it is.
    private static bool Forged(Exception error) =>
        error
            is Interop.LoumNativeException
                or IndexOutOfRangeException
                or ArgumentOutOfRangeException
                or DivideByZeroException
                or OverflowException;
}

/// <summary>
/// Writes a save's file over a sim just built from the same data and given its systems (decision 383): the systems'
/// streams and readers matched by their type, units spawned from their template with their saved <see cref="SimId"/>,
/// each group's rows given what it holds and nothing else, then every column, block by block, the sparse ones, the
/// events and the readers' places. Its own checks are the file's; what it can't check, the values, the load's
/// checksum does (decision 407). Every refusal is a typed value: nothing here throws for what a file says.
/// </summary>
internal sealed class SaveLoader
{
    private readonly SaveFile _file;
    private readonly SaveHeader _header;
    private readonly World _world;
    private readonly SimContent _content;
    private readonly SimEvents _events;
    private readonly IReadOnlyList<(string System, SimRandom Random)> _streams;
    private readonly SaveDescription _save;
    private readonly Entity _sim;
    private readonly long _memory; // the bytes the loaded sim must fit in (decision 419)
    private readonly HashSet<Entity> _prefabs; // looked up only (D2)
    private readonly List<(IReaderPlace Place, long Seen)> _readerPlaces = [];
    private readonly HashSet<Entity> _listed = []; // looked up only (D2): the named rows the file's groups list
    private Entity[] _names = []; // by the file's place
    private Entity[] _dead = []; // by number, from 0
    private SavedLayout[] _layouts = []; // by the file's component: this sim's list
    private ulong[] _ids = []; // by the file's component: its id here
    private int[][] _entityFields = []; // by the file's component: where its Entity fields are
    private ulong[] _tags = []; // by the file's tag
    private ulong[] _relationships = []; // by the file's relationship
    private Entity[][] _rows = []; // by group: its rows, in the file's order
    private bool[] _fitted = []; // by group: a unit group spawned as its template gives, for Shape to fit
    private List<int>[] _holding = []; // by column: the groups holding it, in order
    private SimId[] _unitIds = []; // every unit's SimId, ascending
    private Entity[] _units = []; // the unit of each
    private ulong _lowest; // the lowest entity index of a row
    private int[] _groupOf = []; // by entity index from _lowest: its group, -1 for none
    private int[] _rowOf = []; // and its row there

    /// <summary>
    /// A loader of <paramref name="file"/> into the sim these are of, <paramref name="save"/> what the sim's own save
    /// describes; a sim that wouldn't fit in <paramref name="memory"/> bytes is refused before any unit is made.
    /// </summary>
    public SaveLoader(
        SaveFile file,
        World world,
        SimContent content,
        SimEvents events,
        IReadOnlyList<(string System, SimRandom Random)> streams,
        SaveDescription save,
        Entity sim,
        long memory
    )
    {
        _file = file;
        _header = file.Header;
        _world = world;
        _content = content;
        _events = events;
        _streams = streams;
        _save = save;
        _sim = sim;
        _memory = memory;
        _prefabs = [.. content.SavedPrefabs()];
    }

    /// <summary>How many chunk rows this thread's loads looked up in a column: a test sees a column's work go by its rows, not its blocks.</summary>
    // S1: diagnostics, not sim state: a test reads it before and after a load, the sim never does.
    [field: ThreadStatic]
    internal static long RowsLookedUp { get; private set; }

    /// <summary>What a refusal is about, a system's name; null otherwise.</summary>
    public string? Subject { get; private set; }

    /// <summary>The highest <see cref="SimId"/> a unit was given, 0 for none.</summary>
    public long HighestSimId => _unitIds.Length == 0 ? 0 : _unitIds[^1].Value;

    /// <summary>What the load checks before any unit is made, the game's systems aside: null, or why not.</summary>
    public SaveRefusal? BeforeUnits() => Names() ?? Layouts() ?? Room();

    /// <summary>Writes the file over the sim: null, or why not, the sim then half written, to dispose.</summary>
    public SaveRefusal? Load() =>
        Names()
        ?? Layouts()
        ?? Room()
        ?? Dead()
        ?? Systems()
        ?? Spawn()
        ?? Shape()
        ?? Sparse()
        ?? Columns()
        ?? Events()
        ?? ReaderPlaces();

    // ---------- what the header names

    // Every name the file's cells say, as this sim's entity, and as many dead references as cells can name (decision 400).
    private SaveRefusal? Names()
    {
        var byName = new Dictionary<string, Entity>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (entity, name) in _save.Entities)
            byName.Add(name.Whole(_save.KeyTable), entity);
        _names = new Entity[_header.Entities.Count];
        var taken = new HashSet<Entity>(); // looked up only (D2)
        for (var i = 0; i < _names.Length; i++)
        {
            if (!byName.TryGetValue(_header.Entities[i].Whole(_header.Keys), out var entity) || !taken.Add(entity))
                return SaveRefusal.HeaderCorrupt;
            _names[i] = entity;
        }
        // Each number is met in a cell that can name the dead, so a count past them says nothing a file holds.
        return _header.DeadCount > DeadCells(_header) ? SaveRefusal.HeaderCorrupt : null;
    }

    // One dead handle per number (decision 400), once there's room for them.
    private SaveRefusal? Dead()
    {
        // All made, then all deleted: each its own index, so no two compare equal, however many there are.
        _dead = new Entity[_header.DeadCount];
        for (var d = 0; d < _dead.Length; d++)
            _dead[d] = _world.CreateEntity();
        foreach (var dead in _dead)
            _world.Delete(dead);
        return null;
    }

    /// <summary>
    /// How many cells of a save can name a dead reference (decision 400): what the writer makes a cell of an entity that
    /// may be gone, a relationship's target, a column's, a sparse row's, and every <c>Entity</c> field of a column, a sparse
    /// value or an event. A group's template and rows name only the living.
    /// </summary>
    internal static long DeadCells(SaveHeader header)
    {
        var cells =
            header.Columns.Count + header.Groups.AsValueEnumerable().Sum(static g => (long)g.Relationships.Count);
        foreach (var column in header.Columns)
        {
            var fields = header
                .Components[column.Component]
                .Fields.AsValueEnumerable()
                .Count(static f => f.Kind == SavedKind.Entity);
            cells += column.Rows * (fields + (column.Sparse ? 1 : 0));
        }
        foreach (var kind in header.Events)
        {
            var fields = header
                .EventKinds[kind.Kind]
                .Fields.AsValueEnumerable()
                .Count(static f => f.Kind == SavedKind.Entity);
            cells += kind.Rows * fields;
        }
        return cells;
    }

    /// <summary>
    /// What Flecs takes for an entity beyond its columns' values (decision 419): its record in the entity index and its
    /// place in its table's list of entities, as a load builds them, in one bulk spawn a group.
    /// </summary>
    /// <remarks>
    /// MEASURED, on Flecs 4.1.6: <c>Loum.Benchmarks entity-cost 1000000</c>, Release, one process under a memory cap.
    /// It builds the save benchmark's sim with nothing spawned, then spawns its two templates 500,000 units each as a
    /// load does, and takes the growth of resident memory less the units' column bytes, over the units: 34.3 to 34.7
    /// bytes a unit over three runs (589 bytes of columns a unit, +594 MB). As many entities made and deleted, as a
    /// load's dead references are, took 32.7 bytes each. Rounded up to the larger.
    /// </remarks>
    internal const long FlecsEntityBytes = 35;

    /// <summary>What this thread's last load estimated it would add to its sim, in bytes: a test sets a load's memory by it, a benchmark compares it with the load.</summary>
    // S1: diagnostics, not sim state: a test or a benchmark reads it after a load, the sim never does.
    [field: ThreadStatic]
    internal static long LastNeeded { get; private set; }

    // Decision 419: what the sim will hold once loaded, against the memory it must fit in, before anything the file says
    // is built: the sim holds the build's own entities alone so far.
    private SaveRefusal? Room()
    {
        LastNeeded = 0; // none, until it's summed
        try
        {
            LastNeeded = Needed();
            return LastNeeded > _memory ? SaveRefusal.TooLarge : null;
        }
        catch (OverflowException)
        {
            return SaveRefusal.TooLarge; // past a long, past any machine
        }
    }

    /// <summary>
    /// What the load will add to the sim (decision 419), in bytes: each unit at its template's <see cref="UnitBytes"/>
    /// less the [State] columns its group lost, and each plain entity at nothing, both with every column their group lists
    /// that the template doesn't hold, and <see cref="FlecsEntityBytes"/>; a unit of a group spawned from its template then
    /// moved (#94: its pairs or columns name a unit) at its template's bytes too, both tables holding it for a moment;
    /// each dead reference at <see cref="FlecsEntityBytes"/>; sparse values and events at their rows' own bytes. A group
    /// <c>Spawn</c> refuses counts nothing, as the build's own entities, built already. A changed group whose shaped spawn
    /// the native side refuses is spawned then moved, yet counted once: a pair at the chain's limit, or a template with
    /// children, which no build of ours has.
    /// </summary>
    /// <exception cref="OverflowException">The sum is past a long.</exception>
    internal long Needed()
    {
        var bytes = checked(_header.DeadCount * FlecsEntityBytes);
        var templates = new Dictionary<Entity, Template>(); // looked up only (D2)
        foreach (var group in _header.Groups)
        {
            if (group.RowCells.Count == 0 && BytesARow(group, templates) is { } each)
                bytes = checked(bytes + (group.Rows * (each + FlecsEntityBytes)));
        }
        foreach (var column in _header.Columns)
        {
            foreach (var block in column.Values)
                bytes = checked(bytes + block.RawSize);
        }
        foreach (var kind in _header.Events)
        {
            foreach (var block in kind.Blocks)
                bytes = checked(bytes + block.RawSize);
        }
        return bytes;
    }

    // What a unit of a template holds: its bytes (UnitBytes), its columns by component and target (HeldBy; looked up
    // only, D2), and those a group may lose, its [State]s with their sizes.
    private sealed record Template(
        long Bytes,
        HashSet<(ulong, ulong)> Held,
        (ulong First, ulong Second, int Size)[] States
    );

    // What a row of a group the load makes takes in its tables: a unit its template's columns less the [State]s its group
    // doesn't list (lost in play), then every column its group lists that the template doesn't hold, which the load adds
    // (a [State] a unit gained in play); a unit of a group spawned then moved, its template's columns again; null for a
    // group Spawn refuses.
    private long? BytesARow(SaveGroupEntry group, Dictionary<Entity, Template> templates)
    {
        Template? template;
        if (group.Kind == SaveGroupKind.Plain)
        {
            if (group.Template != 0)
                return null;
            template = new Template(0, [], []); // a plain entity's: none
        }
        else
        {
            var place = -group.Template - 1;
            if (
                group.Kind != SaveGroupKind.Unit
                || place < 0
                || place >= _names.Length
                || !_prefabs.Contains(_names[place])
            )
            {
                return null;
            }
            var prefab = _names[place];
            if (!templates.TryGetValue(prefab, out template))
            {
                template = new Template(UnitBytes(_world, prefab), HeldBy(prefab), StatesOf(prefab));
                templates.Add(prefab, template);
            }
        }
        var bytes = template.Bytes;
        var listed = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        foreach (var c in group.Columns)
        {
            var column = _header.Columns[c];
            if (column.Sparse)
                continue; // sparse values are counted as their own
            var key = (_ids[column.Component], NamedTarget(column.Target));
            if (listed.Add(key) && !template.Held.Contains(key))
                bytes += _layouts[column.Component].Size;
        }
        foreach (var (first, second, size) in template.States)
        {
            if (!listed.Contains((first, second)))
                bytes -= size; // lost in play: the load's spawn doesn't make it (#94)
        }
        return group.Kind == SaveGroupKind.Unit && NamesAUnit(group) ? bytes + template.Bytes : bytes;
    }

    // The [State] columns a unit of `prefab` holds, its SimId among them, with their sizes.
    private (ulong First, ulong Second, int Size)[] StatesOf(Entity prefab)
    {
        var simId = _world.Id<SimId>();
        var states = new List<(ulong First, ulong Second, int Size)>();
        var held = false;
        foreach (var (first, second, size) in _world.TypeOf(prefab))
        {
            if (_world.KindOfId(first) == ComponentKind.State)
                states.Add((first, second, size));
            held |= first == simId;
        }
        if (!held)
            states.Add((simId, 0, Unsafe.SizeOf<SimId>()));
        return [.. states];
    }

    // The columns a unit of `prefab` holds, by component and target: the prefab's, and the SimId a spawn gives it.
    private HashSet<(ulong, ulong)> HeldBy(Entity prefab)
    {
        var held = new HashSet<(ulong, ulong)> { (_world.Id<SimId>(), 0) }; // looked up only (D2)
        foreach (var (first, second, _) in _world.TypeOf(prefab))
            held.Add((first, second));
        return held;
    }

    // A column's target as an entity id, when it's one of the build's: a unit or a dead one is no template's pair.
    private ulong NamedTarget(long cell)
    {
        var place = -cell - 1;
        return cell == 0 ? 0
            : place >= 0 && place < _names.Length ? _names[place].Id
            : ulong.MaxValue;
    }

    /// <summary>
    /// What a unit of <paramref name="prefab"/> holds in its table, in bytes: every per-unit column of the prefab's own
    /// table, a [State], a [Fixed] or a [Derived], saved or not, which Flecs copies to each instance (a base's included,
    /// copied to the prefab as it derived), and its <see cref="SimId"/>, which a spawn gives it.
    /// </summary>
    internal static long UnitBytes(World world, Entity prefab)
    {
        var simId = world.Id<SimId>();
        var bytes = 0L;
        var held = false;
        foreach (var (first, _, size) in world.TypeOf(prefab))
        {
            if (world.KindOfId(first) is ComponentKind.State or ComponentKind.Fixed or ComponentKind.Derived)
                bytes += size;
            held |= first == simId;
        }
        return held ? bytes : bytes + Unsafe.SizeOf<SimId>();
    }

    // Each list the file holds, as this sim's: the same build gives the same, so another is a forged header.
    private SaveRefusal? Layouts()
    {
        var byName = new Dictionary<string, SavedLayout>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var layout in _save.Components)
            byName.Add(layout.Name, layout);
        var count = _header.Components.Count;
        _layouts = new SavedLayout[count];
        _ids = new ulong[count];
        _entityFields = new int[count][];
        for (var i = 0; i < count; i++)
        {
            if (!byName.TryGetValue(_header.Components[i].Name, out var here) || !Alike(_header.Components[i], here))
                return SaveRefusal.HeaderCorrupt;
            _layouts[i] = here;
            _ids[i] = here.IdIn(_world);
            _entityFields[i] = EntityFields(here);
        }
        var tags = new Dictionary<string, ulong>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (name, id) in _world.Tags)
            tags.Add(name, id);
        _tags = new ulong[_header.Tags.Count];
        for (var i = 0; i < _tags.Length; i++)
        {
            if (!tags.TryGetValue(_header.Tags[i], out _tags[i]))
                return SaveRefusal.HeaderCorrupt;
        }
        var relationships = new Dictionary<string, ulong>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (name, relationship) in _world.Relationships)
        {
            if (name.Length > 0)
                relationships.Add(name, relationship.Entity.Id);
        }
        _relationships = new ulong[_header.Relationships.Count];
        for (var i = 0; i < _relationships.Length; i++)
        {
            if (!relationships.TryGetValue(_header.Relationships[i], out _relationships[i]))
                return SaveRefusal.HeaderCorrupt;
        }
        _holding = new List<int>[_header.Columns.Count];
        for (var c = 0; c < _holding.Length; c++)
            _holding[c] = [];
        for (var g = 0; g < _header.Groups.Count; g++)
        {
            foreach (var column in _header.Groups[g].Columns)
                _holding[column].Add(g);
        }
        return null;
    }

    private static bool Alike(SavedLayout file, SavedLayout here)
    {
        if (
            file.Name != here.Name
            || file.Kind != here.Kind
            || file.Version != here.Version
            || file.Size != here.Size
            || file.Fields.Count != here.Fields.Count
        )
        {
            return false;
        }
        for (var f = 0; f < file.Fields.Count; f++)
        {
            var (a, b) = (file.Fields[f], here.Fields[f]);
            if (
                a.Name != b.Name
                || a.Kind != b.Kind
                || a.Offset != b.Offset
                || a.Width != b.Width
                || a.Target != b.Target
            )
            {
                return false;
            }
        }
        return true;
    }

    private static int[] EntityFields(SavedLayout layout) =>
        [
            .. layout
                .Fields.AsValueEnumerable()
                .Where(static f => f.Kind == SavedKind.Entity)
                .Select(static f => f.Offset),
        ];

    // Decision 388: each saved stream and reader by its system's type, two readers of one kind in a system by the order
    // they were made; Strict refuses one on either side with no match.
    private SaveRefusal? Systems()
    {
        var streams = new Dictionary<string, SimRandom>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (system, random) in _streams)
            streams.Add(system, random);
        foreach (var saved in _header.Streams)
        {
            if (!streams.Remove(saved.System, out var random))
                return Unmatched(saved.System);
            if (saved.Word >= SimRandom.BlockWords)
                return SaveRefusal.HeaderCorrupt;
            random.Position = (saved.Block, saved.Word);
        }
        foreach (var (system, _) in _streams)
        {
            if (streams.ContainsKey(system))
                return Unmatched(system); // one the save holds nothing of
        }
        var places = new Dictionary<(string, string), Queue<IReaderPlace>>(); // looked up only (D2)
        foreach (var (system, kind, place) in _events.Readers)
        {
            var key = (system, SavedLayout.NameOf(kind));
            if (!places.TryGetValue(key, out var made))
                places.Add(key, made = new Queue<IReaderPlace>());
            made.Enqueue(place);
        }
        foreach (var saved in _header.Readers)
        {
            if (!places.TryGetValue((saved.System, saved.Kind), out var made) || !made.TryDequeue(out var place))
                return Unmatched(saved.System);
            _readerPlaces.Add((place, saved.Seen)); // put back once the events are
        }
        foreach (var (system, kind, _) in _events.Readers)
        {
            if (places[(system, SavedLayout.NameOf(kind))].Count > 0)
                return Unmatched(system);
        }
        return null;
    }

    private SaveRefusal Unmatched(string system)
    {
        Subject = system;
        return SaveRefusal.UnmatchedSystem;
    }

    // ---------- the rows

    // Decision 397: each unit from its template, given its SimId as it's made; every other row is an entity the build made.
    // #94: a unit group is spawned in the table it ends in, given what its rows hold that the template's don't and
    // without what they lost, so none moves after, which would leave its row's room taken in the template's table.
    private SaveRefusal? Spawn()
    {
        if (Ids(out var ids, out var idColumn) is { } unread)
            return unread;
        _rows = new Entity[_header.Groups.Count][];
        _fitted = new bool[_header.Groups.Count];
        var relationships = new HashSet<ulong>(_relationships); // looked up only (D2)
        var instances = new Dictionary<Entity, (ulong First, ulong Second, int Size)[]>(); // looked up only (D2)
        var named = new bool[_names.Length]; // each name a row of one group at most
        var at = 0;
        for (var g = 0; g < _rows.Length; g++)
        {
            var group = _header.Groups[g];
            if (group.RowCells.Count > 0)
            {
                if (group.Kind == SaveGroupKind.Unit || group.Template != 0)
                    return SaveRefusal.HeaderCorrupt;
                var rows = new Entity[group.Rows];
                for (var r = 0; r < rows.Length; r++)
                {
                    var place = -group.RowCells[r] - 1;
                    if (place < 0 || place >= _names.Length || named[place] || KindOf(_names[place]) != group.Kind)
                        return SaveRefusal.HeaderCorrupt;
                    named[place] = true;
                    rows[r] = _names[place];
                    _listed.Add(rows[r]);
                }
                _rows[g] = rows;
                continue;
            }
            if (!group.Columns.AsValueEnumerable().Contains(idColumn))
                return SaveRefusal.HeaderCorrupt;
            var own = ids.AsSpan(at, (int)group.Rows);
            for (var r = 0; r < own.Length; r++)
            {
                if (own[r].Value <= 0 || (r > 0 && own[r] <= own[r - 1]))
                    return SaveRefusal.BlockCorrupt; // a unit's from 1, a group's in order (decision 392)
            }
            var made = new Entity[own.Length];
            switch (group.Kind)
            {
                case SaveGroupKind.Unit:
                    var prefab = -group.Template - 1;
                    if (prefab < 0 || prefab >= _names.Length || !_prefabs.Contains(_names[prefab]))
                        return SaveRefusal.HeaderCorrupt;
                    var template = _names[prefab];
                    if (NamesAUnit(group))
                    {
                        _world.Spawn(template, made, own); // a unit it names may not be made yet: Shape fits it
                        _fitted[g] = true;
                        break;
                    }
                    if (Wanted(group, out var wanted, out var adds) is { } refusal)
                        return refusal;
                    if (!instances.TryGetValue(template, out var instance))
                        instances.Add(template, instance = InstanceType(template));
                    var (removed, added) = Changes(instance, wanted, adds, relationships);
                    if (removed.Length == 0 && added.Length == 0)
                    {
                        _world.Spawn(template, made, own); // in its template's table, where it stays: a plain spawn
                        break;
                    }
                    if (_world.TrySpawnShaped(template, made, own, removed, IdsOf(added)))
                    {
                        GroupsShaped++;
                        break;
                    }
                    // Refused as shaped, nothing spawned: a pair's chain is checked against build entities Shape hasn't
                    // fitted yet, which it may shorten; or the template has children. Spawned, then moved, as before.
                    _world.Spawn(template, made, own);
                    _fitted[g] = true;
                    break;
                case SaveGroupKind.Plain when group.Template == 0:
                    for (var r = 0; r < made.Length; r++)
                    {
                        made[r] = _world.CreateEntity();
                        _world.Set(made[r], own[r]);
                    }
                    break;
                default:
                    return SaveRefusal.HeaderCorrupt;
            }
            _rows[g] = made;
            at += own.Length;
        }
        return Units(ids) ?? Places();
    }

    // The SimId column, which says each row of a group with no row cells, whole: null, or why it can't be read.
    private SaveRefusal? Ids(out SimId[] ids, out int place)
    {
        ids = [];
        place = -1;
        var name = SavedLayout.NameOf(typeof(SimId));
        for (var c = 0; c < _header.Columns.Count; c++)
        {
            var column = _header.Columns[c];
            if (_header.Components[column.Component].Name != name)
                continue;
            if (place >= 0 || column.Sparse || column.Target != 0)
                return SaveRefusal.HeaderCorrupt;
            place = c;
        }
        var needed = _header
            .Groups.AsValueEnumerable()
            .Where(static g => g.RowCells.Count == 0)
            .Sum(static g => g.Rows);
        if (needed != (place < 0 ? 0 : _header.Columns[place].Rows))
            return SaveRefusal.HeaderCorrupt; // rows nothing can say
        if (place < 0)
            return null;
        ids = new SimId[needed];
        var at = 0;
        foreach (var block in _header.Columns[place].Blocks)
        {
            var count = (int)(block.RawSize / sizeof(long));
            if (_file.ReadBlock(block, MemoryMarshal.AsBytes(ids.AsSpan(at, count))) is { } refusal)
                return refusal;
            at += count;
        }
        return null;
    }

    // What a row is, as a capture tells it (decision 392).
    private SaveGroupKind KindOf(Entity row) =>
        row == _sim ? SaveGroupKind.Sim
        : _prefabs.Contains(row) ? SaveGroupKind.Prefab
        : _content.CompanionName(row) is not null ? SaveGroupKind.Companion
        : SaveGroupKind.Plain;

    // Every unit by its SimId, for a cell naming one: a SimId is one unit's (decision 139).
    private SaveRefusal? Units(SimId[] ids)
    {
        _units = new Entity[ids.Length];
        var at = 0;
        for (var g = 0; g < _rows.Length; g++)
        {
            if (_header.Groups[g].RowCells.Count > 0)
                continue;
            _rows[g].CopyTo(_units, at);
            at += _rows[g].Length;
        }
        _unitIds = ids;
        Array.Sort(_unitIds, _units); // D5: no two alike, checked next
        for (var i = 1; i < _unitIds.Length; i++)
        {
            if (_unitIds[i] == _unitIds[i - 1])
                return SaveRefusal.BlockCorrupt;
        }
        return null;
    }

    // Each row's group and place in it, by its entity's index: what a chunk's rows are found by.
    private SaveRefusal? Places()
    {
        ulong lowest = ulong.MaxValue,
            highest = 0;
        foreach (var rows in _rows)
        {
            foreach (var row in rows)
            {
                lowest = Math.Min(lowest, Index(row));
                highest = Math.Max(highest, Index(row));
            }
        }
        if (lowest > highest)
            return null; // no row at all
        _lowest = lowest;
        var range = (int)(highest - lowest + 1); // rows of this world: as many indexes as it has entities
        _groupOf = new int[range];
        _rowOf = new int[range];
        _groupOf.AsSpan().Fill(-1);
        for (var g = 0; g < _rows.Length; g++)
        {
            for (var r = 0; r < _rows[g].Length; r++)
            {
                var at = (int)(Index(_rows[g][r]) - lowest);
                _groupOf[at] = g;
                _rowOf[at] = r;
            }
        }
        return null;
    }

    private static ulong Index(Entity entity) => entity.Id & uint.MaxValue; // its generation aside: unique among the living

    // The group and row of a live entity, -1 for one in no group.
    private (int Group, int Row) PlaceOf(Entity entity)
    {
        var at = Index(entity) - _lowest;
        return at < (ulong)_groupOf.Length && _groupOf[at] >= 0 && _rows[_groupOf[at]][_rowOf[at]] == entity
            ? (_groupOf[at], _rowOf[at])
            : (-1, -1);
    }

    /// <summary>The entity a cell says (decisions 392 and 400): false for a cell naming nothing of the file's.</summary>
    private bool Resolve(long cell, out Entity entity, out bool dead)
    {
        entity = Entity.None;
        dead = false;
        if (cell == 0)
            return true;
        if (cell > 0)
        {
            var found = Array.BinarySearch(_unitIds, new SimId(cell));
            if (found < 0)
                return false;
            entity = _units[found];
            return true;
        }
        var place = -cell - 1;
        if (place < _names.Length)
        {
            entity = _names[place];
            return true;
        }
        place -= _names.Length;
        if (place >= _dead.Length)
            return false;
        entity = _dead[place];
        dead = true;
        return true;
    }

    // A pair's target, a relationship's or a column's: an entity alive, or none for no pair.
    private bool Target(long cell, out Entity target) => Resolve(cell, out target, out var dead) && !dead;

    /// <summary>How many rows this thread's loads moved to another table once made (#94): a test sees a group of units changed in play spawned where it ends.</summary>
    // S1: diagnostics, not sim state: a test reads it before and after a load, the sim never does.
    [field: ThreadStatic]
    internal static long RowsMoved { get; private set; }

    /// <summary>How many unit groups this thread's loads spawned shaped (#94): a test sees which spawn a group took.</summary>
    // S1: diagnostics, not sim state: a test reads it before and after a load, the sim never does.
    [field: ThreadStatic]
    internal static long GroupsShaped { get; private set; }

    // Decision 397, and step 5 of #83: each row holds what its group says, tags, relationships and saved columns, and
    // none of those it doesn't, whatever the build or the spawn gave it. A prefab's group says its [SharedState] values
    // only. A unit group Spawn shaped as it made it (#94) holds it already, its lists checked then.
    private SaveRefusal? Shape()
    {
        var relationships = new HashSet<ulong>(_relationships); // looked up only (D2)
        for (var g = 0; g < _rows.Length; g++)
        {
            var group = _header.Groups[g];
            if (group.Kind == SaveGroupKind.Prefab)
                continue; // its [SharedState] values alone, set on it below
            if (group.Kind == SaveGroupKind.Unit && !_fitted[g])
                continue;
            if (Wanted(group, out var wanted, out var adds) is { } refusal)
                return refusal;
            // A unit's group is one table, spawned alike: its first row says them all. A named row is its own.
            // A group of no row is still checked above: what it lists reaches the columns' holders.
            var each = group.RowCells.Count > 0;
            for (var r = 0; r < _rows[g].Length; r++)
            {
                if (r == 0 || each)
                    Fit(_rows[g], each ? r : 0, each ? 1 : _rows[g].Length, wanted, adds, relationships);
            }
        }
        // An entity of the build the file lists in no group held nothing saved: play took off all the build gave it, so a
        // load takes it off too. A prefab aside: only a [SharedState] is saved of one, play only sets it, and a prefab
        // that has spawned can't lose a component.
        var none = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        foreach (var (entity, _) in _save.Entities)
        {
            if (!_listed.Contains(entity) && !_prefabs.Contains(entity))
                Fit([entity], 0, 1, none, [], relationships);
        }
        return OneKindATable();
    }

    // Decision 392: a table's rows are one kind, which a capture asks. Shaped by what a file says, two named entities of
    // different kinds, listed or not, could end up holding the same, in one table (a build dropping names, as a release does, gives
    // every key, gauge and the sim's own entity no other component): that's a file no capture writes.
    private SaveRefusal? OneKindATable()
    {
        // Every entity of the build, listed or fitted to hold nothing: a few dozen, each type compared with the others'.
        var seen = new List<((ulong First, ulong Second, int Size)[] Type, SaveGroupKind Kind)>();
        foreach (var (entity, _) in _save.Entities)
        {
            if (_prefabs.Contains(entity))
                continue; // in no table a capture walks
            var type = _world.TypeOf(entity);
            var kind = KindOf(entity);
            foreach (var (other, otherKind) in seen)
            {
                if (otherKind != kind && type.AsSpan().SequenceEqual(other))
                    return SaveRefusal.HeaderCorrupt;
            }
            seen.Add((type, kind));
        }
        return null;
    }

    // What a group's rows hold of what a save says, by component and target, and the same as a list to add, a column with
    // its size and a tag or a pair with 0: null, or why the file can't say it.
    private SaveRefusal? Wanted(
        SaveGroupEntry group,
        out HashSet<(ulong, ulong)> wanted,
        out List<(ulong First, ulong Second, int Size)> adds
    )
    {
        wanted = []; // looked up only (D2)
        adds = [];
        foreach (var c in group.Columns)
        {
            var column = _header.Columns[c];
            if (_layouts[column.Component].Kind != ComponentKind.State || !Target(column.Target, out var target))
                return SaveRefusal.HeaderCorrupt;
            if (wanted.Add((_ids[column.Component], target.Id)))
                adds.Add((_ids[column.Component], target.Id, _layouts[column.Component].Size));
        }
        foreach (var tag in group.Tags)
        {
            if (wanted.Add((_tags[tag], 0)))
                adds.Add((_tags[tag], 0, 0));
        }
        foreach (var (relationship, cell) in group.Relationships)
        {
            if (!Target(cell, out var target) || target.IsNone)
                return SaveRefusal.HeaderCorrupt;
            if (wanted.Add((_relationships[relationship], target.Id)))
                adds.Add((_relationships[relationship], target.Id, 0));
        }
        return null;
    }

    // Whether a group's pairs or columns name a unit: one the load may not have made yet when it spawns the group.
    private bool NamesAUnit(SaveGroupEntry group)
    {
        foreach (var (_, cell) in group.Relationships)
        {
            if (cell > 0)
                return true;
        }
        foreach (var c in group.Columns)
        {
            if (_header.Columns[c].Target > 0)
                return true;
        }
        return false;
    }

    // What an instance of `prefab` holds once spawned with its SimId, read off the prefab, none spawned: its own table
    // holds every per-unit component and pair Flecs copies to an instance, a base's among them, and a spawn adds the SimId.
    private (ulong First, ulong Second, int Size)[] InstanceType(Entity prefab)
    {
        var type = _world.TypeOf(prefab);
        var simId = _world.Id<SimId>();
        return type.AsValueEnumerable().Any(t => t.First == simId)
            ? type
            : [.. type, (simId, 0, Unsafe.SizeOf<SimId>())];
    }

    // What rows holding `type` lose and are given so they hold exactly what's wanted of what a save says: each id they
    // hold of a [State], a tag or a relationship's pair that isn't wanted, and each of `adds` they don't hold.
    private (ulong[] Removed, (ulong First, ulong Second, int Size)[] Added) Changes(
        ReadOnlySpan<(ulong First, ulong Second, int Size)> type,
        HashSet<(ulong, ulong)> wanted,
        List<(ulong First, ulong Second, int Size)> adds,
        HashSet<ulong> relationships
    )
    {
        var held = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        var removed = new List<ulong>();
        foreach (var (first, second, _) in type)
        {
            held.Add((first, second));
            var kind = _world.KindOfId(first);
            var saved =
                kind == ComponentKind.State
                || (kind == ComponentKind.Tag && second == 0)
                || (kind is null && relationships.Contains(first));
            if (saved && !wanted.Contains((first, second)))
                removed.Add(_world.PairOf(first, second));
        }
        return ([.. removed], [.. adds.AsValueEnumerable().Where(a => !held.Contains((a.First, a.Second)))]);
    }

    // As a list of ids, a pair's made by the world.
    private ulong[] IdsOf((ulong First, ulong Second, int Size)[] added)
    {
        var ids = new ulong[added.Length];
        for (var i = 0; i < ids.Length; i++)
            ids[i] = _world.PairOf(added[i].First, added[i].Second);
        return ids;
    }

    // What `rows`, alike, are given and lose so they hold exactly what's wanted.
    private void Fit(
        Entity[] rows,
        int from,
        int count,
        HashSet<(ulong, ulong)> wanted,
        List<(ulong First, ulong Second, int Size)> adds,
        HashSet<ulong> relationships
    )
    {
        var (removed, added) = Changes(_world.TypeOf(rows[from]), wanted, adds, relationships);
        if (removed.Length == 0 && added.Length == 0)
            return;
        var zeros = Array.Empty<byte>();
        for (var r = from; r < from + count; r++)
        {
            foreach (var id in removed)
                _world.RemoveId(rows[r], id);
            foreach (var (first, second, size) in added)
            {
                if (size == 0)
                {
                    _world.AddId(rows[r], _world.PairOf(first, second));
                    continue;
                }
                if (zeros.Length != size)
                    zeros = new byte[size];
                _world.SetBytes(rows[r], first, second, zeros); // its value is the column's, written below
            }
        }
        RowsMoved += count;
    }

    // ---------- the values

    // Decision 403: a sparse component's every value is the file's; one a spawn copied from its prefab goes.
    private SaveRefusal? Sparse()
    {
        foreach (var (_, id, kind, _) in _world.Registered)
        {
            if (kind != ComponentKind.Sparse)
                continue;
            var size = SizeOf(id);
            foreach (var target in (Entity[])[Entity.None, .. _world.SparseTargets(id)])
            {
                var sparse = _world.SparseId(id, target);
                foreach (var holder in _world.SparseHolders(id, target, size).Holders)
                {
                    if (!_prefabs.Contains(new Entity(holder)))
                        _world.RemoveId(new Entity(holder), sparse);
                }
            }
        }
        foreach (var column in _header.Columns)
        {
            if (!column.Sparse)
                continue;
            var size = _layouts[column.Component].Size;
            var rows = new SaveSparseRows(_file, column);
            foreach (var block in column.Values)
            {
                if (_file.ReadBlock(block, out var values) is { } refusal)
                    return refusal;
                for (var at = 0; at < values.Length; at += size)
                {
                    if (!rows.TryNext(out var targetCell, out var holderCell))
                        return rows.Refusal;
                    if (
                        !Resolve(holderCell, out var holder, out var dead)
                        || dead
                        || !Target(targetCell, out var target)
                        || !Converted(column.Component, values.AsSpan(at, size))
                    )
                    {
                        return SaveRefusal.BlockCorrupt;
                    }
                    _world.SetBytes(holder, _ids[column.Component], target.Id, values.AsSpan(at, size));
                }
            }
        }
        return null;
    }

    private int SizeOf(ulong id)
    {
        foreach (var layout in _save.Components)
        {
            if (layout.IdIn(_world) == id)
                return layout.Size;
        }
        throw new InvalidOperationException(
            "A registered sparse component has no save's list: LoumComponents.Register gives every one."
        );
    }

    // An Entity field's cells as this sim's handles (decision 392), in place: false for a cell naming nothing.
    private bool Converted(int component, Span<byte> row)
    {
        foreach (var offset in _entityFields[component])
        {
            if (!Resolve(BinaryPrimitives.ReadInt64LittleEndian(row[offset..]), out var entity, out _))
                return false;
            BinaryPrimitives.WriteUInt64LittleEndian(row[offset..], entity.Id);
        }
        return true;
    }

    // Step 6 of #83: every table's column block by block, so one past 2 GB needs no single span; a prefab's
    // [SharedState] by its value.
    private SaveRefusal? Columns()
    {
        for (var c = 0; c < _header.Columns.Count; c++)
        {
            var column = _header.Columns[c];
            if (column.Sparse)
                continue;
            if (!Target(column.Target, out var target))
                return SaveRefusal.HeaderCorrupt;
            // Layouts made every column's kind this sim's, a saved one, and Shape refused any but a [State] on a row of a
            // table: a [SharedState] is a prefab group's alone. A prefab listing a [State] is in no query, so its rows go
            // unwritten, which TableColumn's count refuses.
            var refusal =
                _layouts[column.Component].Kind == ComponentKind.SharedState
                    ? SharedColumn(c, target)
                    : TableColumn(c, target);
            if (refusal is not null)
                return refusal;
        }
        return null;
    }

    private SaveRefusal? SharedColumn(int c, Entity target)
    {
        var column = _header.Columns[c];
        var size = _layouts[column.Component].Size;
        var next = 0;
        foreach (var block in column.Blocks)
        {
            if (_file.ReadBlock(block, out var rows) is { } refusal)
                return refusal;
            for (var at = 0; at < rows.Length; at += size, next++)
            {
                if (!Converted(column.Component, rows.AsSpan(at, size)))
                    return SaveRefusal.BlockCorrupt;
                _world.SetBytes(_rows[_holding[c][next]][0], _ids[column.Component], target.Id, rows.AsSpan(at, size));
            }
        }
        return null;
    }

    // A table's column: each chunk's rows found by their entity once, as runs of neighbours (nearly every row follows the
    // one before), then the file's blocks read in order, each run taking its rows from the blocks covering it. So the work
    // goes by the rows and the blocks, never by both: a forged column of a block a row costs a read a row.
    private SaveRefusal? TableColumn(int c, Entity target)
    {
        var column = _header.Columns[c];
        var size = _layouts[column.Component].Size;
        var straight = _entityFields[column.Component].Length == 0;
        var start = new long[_header.Groups.Count]; // each group's first row in the column, -1 for one not holding it
        start.AsSpan().Fill(-1);
        var rows = 0L;
        foreach (var g in _holding[c])
        {
            start[g] = rows;
            rows += _header.Groups[g].Rows;
        }
        using var query = _world.Query().Writing(_ids[column.Component], target).BuildTransient();
        var set = new ChunkSet();
        try
        {
            set.Add(query, 0);
            var runs = new List<Run>();
            for (var k = 0; k < set.Count; k++)
            {
                var entities = set.Entities(k);
                for (var i = 0; i < entities.Length; )
                {
                    var row = RowOf(entities[i], start);
                    if (row < 0)
                        return SaveRefusal.HeaderCorrupt; // a row in no group the file lists with it: a game's, say
                    var run = 1;
                    while (i + run < entities.Length && RowOf(entities[i + run], start) == row + run)
                        run++;
                    runs.Add(new Run(row, k, i, run));
                    i += run;
                }
            }
            runs.Sort(static (x, y) => x.Row.CompareTo(y.Row)); // D5: each row is one entity's, no two runs share one
            var at = 0; // the first run not written whole
            var written = 0L;
            var first = 0L; // the block's first row in the column
            foreach (var block in column.Blocks)
            {
                if (_file.ReadBlock(block, out var bytes) is { } refusal)
                    return refusal;
                var end = first + (bytes.Length / size);
                for (; at < runs.Count && runs[at].Row < end; at++)
                {
                    var (row, chunk, offset, length) = runs[at];
                    var from = Math.Max(row, first);
                    var to = Math.Min(row + length, end);
                    var source = bytes.AsSpan((int)(from - first) * size, (int)(to - from) * size);
                    var into = set.WritableBytes(chunk, 0, size)
                        .Slice((offset + (int)(from - row)) * size, source.Length);
                    source.CopyTo(into);
                    for (var r = 0; !straight && r < into.Length; r += size)
                    {
                        if (!Converted(column.Component, into.Slice(r, size)))
                            return SaveRefusal.BlockCorrupt;
                    }
                    written += to - from;
                    if (row + length > end)
                        break; // the rest of it is the next block's
                }
                first = end;
            }
            return written == column.Rows ? null : SaveRefusal.HeaderCorrupt; // a holder its group's rows don't reach
        }
        finally
        {
            set.Clear();
        }
    }

    // Rows of one chunk that are neighbours in the column too: from row Row, at Offset in chunk Chunk, Length of them.
    private readonly record struct Run(long Row, int Chunk, int Offset, int Length);

    // A chunk row's row in a column, -1 when its group doesn't hold it.
    private long RowOf(Entity entity, long[] start)
    {
        RowsLookedUp++;
        var (group, row) = PlaceOf(entity);
        return group < 0 || start[group] < 0 ? -1 : start[group] + row;
    }

    // Each kind's events (decision 162), as saved: the last tick's, then this one's.
    private SaveRefusal? Events()
    {
        var kinds = new Dictionary<string, ISavedEvents>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var events in _events.Saved)
            kinds.Add(_world.SavedEventOf(events.Kind)!.Name, events); // !: DescribeSave refused a kind with none
        var met = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var entry in _header.Events)
        {
            var layout = _header.EventKinds[entry.Kind];
            if (!kinds.TryGetValue(layout.Name, out var events) || !met.Add(layout.Name))
                return SaveRefusal.HeaderCorrupt;
            var here = _world.SavedEventOf(events.Kind)!; // !: as above
            if (!Alike(layout, here) || entry.First > long.MaxValue - entry.Rows)
                return SaveRefusal.HeaderCorrupt;
            if (entry.Rows * layout.Size > Array.MaxLength)
                return SaveRefusal.TooLarge; // more than a stream holds, whatever the machine
            var rows = new byte[entry.Rows * layout.Size];
            if (_file.ReadRows(entry.Blocks, rows) is { } refusal)
                return refusal;
            var fields = EntityFields(here);
            for (var at = 0; at < rows.Length; at += layout.Size)
            {
                foreach (var offset in fields)
                {
                    var row = rows.AsSpan(at, layout.Size);
                    if (!Resolve(BinaryPrimitives.ReadInt64LittleEndian(row[offset..]), out var entity, out _))
                        return SaveRefusal.BlockCorrupt;
                    BinaryPrimitives.WriteUInt64LittleEndian(row[offset..], entity.Id);
                }
            }
            events.Restore(entry.First, (int)entry.ThisTick, rows);
        }
        return met.Count == kinds.Count ? null : SaveRefusal.HeaderCorrupt;
    }

    private SaveRefusal? ReaderPlaces()
    {
        foreach (var (place, seen) in _readerPlaces)
        {
            if (!place.Restore(seen))
                return SaveRefusal.HeaderCorrupt; // past its stream's last event, or a reader of passes not at it (#88)
        }
        return null;
    }
}
