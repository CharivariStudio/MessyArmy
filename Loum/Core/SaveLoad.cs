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
    /// anything else is refused. For lockstep, replays and bug reports, which reproduce on the same build alone.
    /// </summary>
    Strict = 1,

    /// <summary>
    /// A player's load (s5a): on the same build and data it's <see cref="Strict"/>; across a data edit or a build's,
    /// what the save holds is matched by name (decisions 376, 378, 388 and 398), what's gone dropped and what's new as a
    /// spawn gives it, each in the <see cref="SimLoad.Report"/>, and the checksum skipped. A template gone and a
    /// component whose meaning changed are refused (decisions 381 and 421).
    /// </summary>
    Tolerant,

#if LOUM_NAMES
    /// <summary>
    /// A dev load (decision 396), in dev builds only: as <see cref="Tolerant"/>, but a unit whose template is gone from
    /// the data is removed, the <see cref="SimLoad.Report"/> naming the template and how many
    /// (<see cref="LoadItem.Template"/>), and the sim carries on. What a hot reload uses (decision 422), and
    /// <c>run --load a.sav --dev</c>, so dev saves stay usable across edits; a rename reads as one gone and one new.
    /// </summary>
    Dev,
#endif
}

/// <summary>What <see cref="Sim.Load(string, GameData, SaveCheck, Action{Sim}, int)"/> gives: a whole sim, or a typed reason why not, never both (decision 388).</summary>
public sealed class SimLoad
{
    /// <summary>A load that gave <paramref name="sim"/>, with what it matched by name.</summary>
    internal SimLoad(Sim sim, IReadOnlyList<LoadNote> report)
    {
        Sim = sim;
        Report = report;
    }

    /// <summary>A load refused for <paramref name="refusal"/>, about <paramref name="subject"/> when it's a system's.</summary>
    internal SimLoad(SaveRefusal refusal, string? subject = null)
    {
        Refusal = refusal;
        Subject = subject;
    }

    /// <summary>A load refused for <paramref name="refusal"/>, with what it's about.</summary>
    internal SimLoad(SaveRefusal refusal, SaveRefusalDetail detail)
        : this(refusal, detail.Subject)
    {
        Field = detail.Field;
        Saved = detail.Saved;
        Built = detail.Built;
    }

    /// <summary>The sim, on the thread that loaded it, between two ticks; null when refused. Its caller disposes it.</summary>
    public Sim? Sim { get; }

    /// <summary>Why it was refused, null when it wasn't: a typed value, for the presenter to translate.</summary>
    public SaveRefusal? Refusal { get; }

    /// <summary>
    /// What a refusal is about, as a key: an <see cref="SaveRefusal.UnmatchedSystem"/>'s system, by its type's name; a
    /// <see cref="SaveRefusal.TemplateRemoved"/>'s template; a <see cref="SaveRefusal.ComponentChanged"/>'s component or
    /// event kind; what an <see cref="SaveRefusal.OtherData"/> of a matching load couldn't match; an
    /// <see cref="SaveRefusal.UnknownCommand"/>'s command kind, by its name in the log; null otherwise.
    /// </summary>
    public string? Subject { get; }

    /// <summary>A <see cref="SaveRefusal.ComponentChanged"/>'s field whose kind changed; null otherwise.</summary>
    public string? Field { get; }

    /// <summary>A <see cref="SaveRefusal.ComponentChanged"/>'s version, kind or mark as the save holds it; null otherwise.</summary>
    public string? Saved { get; }

    /// <summary>A <see cref="SaveRefusal.ComponentChanged"/>'s version, kind or mark as the build has it; null otherwise.</summary>
    public string? Built { get; }

    /// <summary>
    /// What a <see cref="SaveCheck.Tolerant"/> load matched by name, dropped or made new, each once, then what the game's
    /// systems repaired (<see cref="ILoadRepair"/>): empty on the same build and data, and for a refusal.
    /// </summary>
    public IReadOnlyList<LoadNote> Report { get; } = [];
}

/// <summary>What a refusal names: a <see cref="SimLoad"/>'s <see cref="SimLoad.Subject"/>, <see cref="SimLoad.Field"/>, <see cref="SimLoad.Saved"/> and <see cref="SimLoad.Built"/>.</summary>
internal readonly record struct SaveRefusalDetail(
    string Subject,
    string? Field = null,
    string? Saved = null,
    string? Built = null
);

public sealed partial class Sim
{
    /// <summary>
    /// A new sim, the save at <paramref name="path"/> continued (decisions 383, 386, 388 and 407): built from
    /// <paramref name="data"/> with nothing spawned and the save's seed, given its systems by
    /// <paramref name="addSystems"/>, the method a new game calls too, then everything the save holds written over
    /// it, so what it holds wins over anything a constructor wrote. Its derived columns are computed again, and its
    /// checksum must be the file's, on the same build and data. A bad file never throws: it's a
    /// <see cref="SimLoad.Refusal"/>, and whatever was built on the way is disposed. It blocks, so a game can run it on
    /// any thread, then hand the sim to its own with <see cref="MoveToCurrentThread"/>.
    /// </summary>
    /// <param name="path">The save's file.</param>
    /// <param name="data">The checked data: the same the save was played on, or, for a tolerant load, an edit of it.</param>
    /// <param name="check">How closely the save must match: <see cref="SaveCheck.Strict"/> or <see cref="SaveCheck.Tolerant"/>.</param>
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
    ) => Load(path, data, check, addSystems, threads, rowsPerWorker, DefaultPathWorkers);

    /// <summary>
    /// A load as <see cref="Load(string, GameData, SaveCheck, Action{Sim}, int, int)"/> makes it, with
    /// <paramref name="pathWorkers"/> path workers, as <see cref="Sim(ulong, GameData, SimStart, int, int, int)"/>
    /// takes them (decision 415): a save doesn't keep it.
    /// </summary>
    /// <param name="path">The save's file.</param>
    /// <param name="data">The checked data, the same the save was played on.</param>
    /// <param name="check">How closely the save must match: <see cref="SaveCheck.Strict"/>.</param>
    /// <param name="addSystems">Adds the game's systems, in the order a new game adds them.</param>
    /// <param name="threads">Threads Loum's passes split over: a save doesn't keep it.</param>
    /// <param name="rowsPerWorker">The fewest rows a worker gets, 1 or more.</param>
    /// <param name="pathWorkers">Path workers, 0 to <see cref="MostPathWorkers"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> or <paramref name="pathWorkers"/> is out of range, <paramref name="rowsPerWorker"/> below 1, or <paramref name="check"/> isn't one of <see cref="SaveCheck"/>'s.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="addSystems"/> stepped the sim; or what it throws, the sim disposed.</exception>
    public static SimLoad Load(
        string path,
        GameData data,
        SaveCheck check,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker,
        int pathWorkers
    ) => Load(path, data, check, addSystems, threads, rowsPerWorker, pathWorkers, memory: null);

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
        int pathWorkers,
        long? memory
    )
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(addSystems);
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowsPerWorker, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(pathWorkers);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pathWorkers, MostPathWorkers);
        CheckKind(check);
        if (SaveFile.Open(path, out var opened) is { } unopened)
            return new SimLoad(unopened);
        using var file = opened!; // !: no refusal, a file
        return Load(file, data, check, addSystems, threads, rowsPerWorker, pathWorkers, memory);
    }

    // A check a load takes: Strict, Tolerant, and Dev in a dev build (decision 396).
    private static void CheckKind(SaveCheck check)
    {
#if LOUM_NAMES
        if (check is not (SaveCheck.Strict or SaveCheck.Tolerant or SaveCheck.Dev))
            throw new ArgumentOutOfRangeException(nameof(check), check, "A load is Strict, Tolerant or Dev.");
#else
        if (check is not (SaveCheck.Strict or SaveCheck.Tolerant))
            throw new ArgumentOutOfRangeException(nameof(check), check, "A load is Strict or Tolerant.");
#endif
    }

    /// <summary>
    /// The load of a save opened, a file's or a reload's in memory (decision 422): its caller has checked the arguments
    /// as the path's overload does, and keeps <paramref name="file"/>, disposing it. Internal for the rollback benchmark
    /// (#405), which loads a save in memory as a reload does, in Release too.
    /// </summary>
    internal static SimLoad Load(
        SaveFile file,
        GameData data,
        SaveCheck check,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker,
        int pathWorkers,
        long? memory
    )
    {
        var header = file.Header;
        var room = memory ?? SaveFile.MachineMemory;
        // A tolerant load matches by name only what another build or other data wrote: the same, it's Strict.
        var matching = check != SaveCheck.Strict && SameBuildAndData(header, data) is not null;
        var early = matching ? file.VerifyChecksum() ?? SaveFile.Fits(file.Header, room) : Unloadable(file, data, room);
        if (early is not null)
            return new SimLoad(early.Value);
        var sim = new Sim(header.Seed, data, SimStart.Empty, threads, rowsPerWorker, pathWorkers);
        var kept = false;
        try
        {
            var builds = matching ? SimContent.BuildsOf(data) : null;
            // Decision 449: the tables first, so the systems build what they hold once, from them.
            if (sim.ReadTables(file, room, builds, check, out var tableNotes) is { } unread)
                return unread;
            try
            {
                addSystems(sim);
            }
            catch (LoadRefusedException refused)
            {
                return new SimLoad(SaveRefusal.SystemRefused, new SaveRefusalDetail(refused.System, refused.Reason));
            }
            finally
            {
                sim._loadedTables = null;
            }
            if (sim.Tick != 0)
            {
                throw new InvalidOperationException(
                    "AddSystems stepped the sim it was handed: it adds the game's systems only, and the load writes the save over them."
                );
            }
            var loaded = sim.LoadFrom(file, room, builds, check, tableNotes);
            kept = loaded.Sim is not null;
            return loaded;
        }
        finally
        {
            if (!kept)
                sim.Dispose();
        }
    }

#if LOUM_NAMES
    /// <summary>
    /// A hot reload (decision 422), in dev builds only: this sim saved to memory, a sim built from <paramref name="data"/>,
    /// an edit of this one's, with the same threads and workers and given its systems by <paramref name="addSystems"/>,
    /// and the save loaded into it with <see cref="SaveCheck.Dev"/>, what it matched by name in the
    /// <see cref="SimLoad.Report"/>: a unit whose template is gone is removed, the report naming the template and how
    /// many (decision 396). Or the refusal, this sim untouched. This sim runs on as it was either way: dispose the one
    /// you no longer run. On this sim's thread, between two ticks; the new sim is on it too.
    /// </summary>
    /// <param name="data">The checked data, an edit of this sim's or the same.</param>
    /// <param name="addSystems">Adds the game's systems, as <see cref="Load(string, GameData, SaveCheck, Action{Sim}, int)"/> takes it.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">This sim is busy, faulted or disposed, or the capture is refused; or what <paramref name="addSystems"/> throws, the new sim disposed.</exception>
    /// <remarks>What building a sim of <paramref name="data"/> throws comes out of here too, as it does from a new sim's constructor.</remarks>
    public SimLoad Reload(GameData data, Action<Sim> addSystems)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(addSystems);
        var stream = new MemoryStream();
        try
        {
            using (var capture = Capture())
                capture.Write(stream);
            if (SaveFile.Open(stream, out var opened) is { } unopened)
                return new SimLoad(unopened);
            using var save = opened!; // !: no refusal, a save; it owns the stream from here
            stream = null;
            return Load(
                save,
                data,
                SaveCheck.Dev,
                addSystems,
                _workers.Count,
                _workers.RowsPerWorker,
                _pathWorkers,
                memory: null
            );
        }
        finally
        {
            stream?.Dispose();
        }
    }
#endif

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
    /// dead count within its cells (decision 400), and the room its units will take from each template with the SimId
    /// lookup up to its saved counter against <paramref name="room"/> bytes (decisions 419 and 509), the templates as the
    /// data builds them, before any system of the game's touches them. Null when all of it passes. What a load checks
    /// after that needs the game's systems (their streams and readers) or the units themselves (their rows, columns and
    /// values, and the checksum), so a load alone says it.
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

    // Decision 449: the file's tables, read as this build and data have them, kept for the systems' setups; null, or the
    // refusal. `notes` are what matching them said, for the load's report.
    private SimLoad? ReadTables(
        SaveFile file,
        long memory,
        IReadOnlyList<SaveBuild>? builds,
        SaveCheck check,
        out IReadOnlyList<LoadNote> notes
    )
    {
        var loader = new SaveLoader(file, _world, _content, _events, _streams, DescribeSave(), _simState.Entity, memory)
        {
            Builds = builds,
#if LOUM_NAMES
            DropsTemplates = check == SaveCheck.Dev,
#endif
        };
#if !LOUM_NAMES
        _ = check; // a release build has no Dev: a key gone refuses
#endif
        SaveRefusal? refusal;
        Dictionary<string, LoadedRows>? tables = null;
        try
        {
            refusal = loader.Tables(out tables);
        }
        catch (OutOfMemoryException) // the machine's, whatever the file is (decision 408)
        {
            refusal = SaveRefusal.TooLarge;
        }
        catch (Exception error) when (Forged(error))
        {
            refusal = SaveRefusal.BlockCorrupt;
        }
        notes = loader.Report;
        if (refusal is { } refused)
        {
            return loader.Detail is { } detail ? new SimLoad(refused, detail) : new SimLoad(refused, loader.Subject);
        }
        _loadedTables = tables;
        return null;
    }

    // Decision 449: the tables the systems declared against those the file holds. A load of the same refuses any
    // difference as a forged file; a matching one notes a table no system saves as dropped, and one the file lacks as
    // new, its system having made it as a new sim does.
    private SaveRefusal? TablesDeclared(SaveFile file, bool matching, List<LoadNote> notes)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var table in _tables)
            declared.Add(table.Layout.Name);
        var held = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var entry in file.Header.Tables)
        {
            held.Add(entry.Layout.Name);
            if (declared.Contains(entry.Layout.Name))
                continue;
            if (!matching)
                return SaveRefusal.HeaderCorrupt;
            if (_world.SavedTableNamed(entry.Layout.Name) is not null) // else noted as it was read
                notes.Add(new LoadNote(LoadChange.Dropped, LoadItem.Table, entry.Layout.Name, null, entry.Rows));
        }
        foreach (var table in _tables) // by name, as Add sorts them (D5)
        {
            if (held.Contains(table.Layout.Name))
                continue;
            if (!matching)
                return SaveRefusal.HeaderCorrupt;
            notes.Add(new LoadNote(LoadChange.New, LoadItem.Table, table.Layout.Name));
        }
        return null;
    }

    // What the tables' reading noted, then what the rest of the load did, a line said by both once, its counts added.
    private static List<LoadNote> Merged(IReadOnlyList<LoadNote> first, IReadOnlyList<LoadNote> then)
    {
        var merged = new List<LoadNote>(first);
        var at = new Dictionary<(LoadChange, LoadItem, string, string?), int>(); // looked up only (D2)
        for (var i = 0; i < merged.Count; i++)
            at.TryAdd((merged[i].Change, merged[i].Item, merged[i].Key, merged[i].Of), i);
        foreach (var note in then)
        {
            if (at.TryGetValue((note.Change, note.Item, note.Key, note.Of), out var line))
            {
                merged[line] = merged[line] with { Count = merged[line].Count + note.Count };
                continue;
            }
            at.Add((note.Change, note.Item, note.Key, note.Of), merged.Count);
            merged.Add(note);
        }
        return merged;
    }

    // Steps 4 to 8 of the load (#83), on a sim just built and given its systems, refused when what it will hold doesn't fit
    // in `memory` bytes (decision 419): a refusal leaves it for the caller to dispose. `builds` is this build's when the
    // load matches by name what another build or other data wrote (s5a), null for a load of the same; `check` says
    // whether a template gone drops its units (Dev, decision 396).
    private SimLoad LoadFrom(
        SaveFile file,
        long memory,
        IReadOnlyList<SaveBuild>? builds,
        SaveCheck check,
        IReadOnlyList<LoadNote> tableNotes
    )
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
        IReadOnlyList<LoadNote> report;
        var differs = false; // a dev load onto other route tables, which says so and carries on (decision 428)
        var routesKept = false; // every map's route tables the save's, none a search's that keeps none (decision 475)
        try
        {
            // Decision 428: the maps the systems just built, against what the save holds of the ones it was written
            // with. The same build and data must give the same tables: refused. Across an edit they may differ.
            var tables = MapTablesDiffering(file.Header.MapTables);
            routesKept = tables is null && RouteTablesKept();
            if (tables is not null && builds is null && !Dev(check))
                return new SimLoad(SaveRefusal.MapTablesMismatch, tables);
            var loader = new SaveLoader(file, _world, _content, _events, _streams, save, _simState.Entity, memory)
            {
                Builds = builds,
                Handles = name => _commands.Named(name) is not null, // decision 414's amendment: the systems are made
#if LOUM_NAMES
                DropsTemplates = check == SaveCheck.Dev,
#endif
            };
#if !LOUM_NAMES
            _ = check; // a release build has no Dev: Load read all of it
#endif
            if ((loader.Load() ?? loader.ReadLog()) is { } refusal)
            {
                return loader.Detail is { } detail
                    ? new SimLoad(refusal, detail)
                    : new SimLoad(refusal, loader.Subject);
            }
            var notes = Merged(tableNotes, loader.Report);
            if (TablesDeclared(file, builds is not null, notes) is { } undeclared)
                return new SimLoad(undeclared);
            report = notes;
            // Decision 396: on the same build and data a dev load carries on, and says so. Across an edit the map
            // may have changed with the data, a cost or a footprint say: said, never refused (decision 449).
            if (tables is not null && builds is null && Dev(check))
            {
                report = [.. report, new LoadNote(LoadChange.Remapped, LoadItem.MapTables, tables)];
                differs = true; // the checksum covers the tables' hashes: checked with the save's, below
            }
            else if (tables is not null && builds is not null)
            {
                report = [.. report, new LoadNote(LoadChange.New, LoadItem.MapTables, tables)];
            }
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
            _spawning.Fill(loader.HighestSimId); // decision 141: what the loaded units' SimIds say, before any repair reads it
            if (!_assigning.Fill()) // decision 512: the jobs' index derived from their components, never saved
                return new SimLoad(SaveRefusal.BlockCorrupt);
            _world.RestoreSpawned(state.Spawned); // decision 386: the units the load spawned aren't new to anything
            _commands.Restore(file.Header.Sequences); // #108: the next command stamped as the saving run's would be
            // Decision 414 (#304): the history kept, appended to from here, and what was waiting run on its tick; a matching
            // load's history starting again here, what waited of a kind no system handles any more dropped as it was read.
            if (_commands.RestoreLog(loader.Log) is { } unhandled)
                return new SimLoad(SaveRefusal.UnknownCommand, unhandled);
            if (builds is not null)
            {
                // Decision 386: what `while`s hold may have changed, so the first evaluation visits every unit. A stat
                // new to the data, or a zone gone, leaves a unit in no zone, which the next tick's thresholds place by its
                // value, hearing that zone's hooks once (decisions 397 and 398).
                state.VisitEvery = true;
                _simState.Write(state);
            }
            _whiles.RestoreKept();
            _holding?.TagAll(); // decision 511: a table trait's tag derived from the bits, never saved, under the data now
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
        // What the save holds that the game's rules no longer allow, put right by the game's systems: only what another
        // build or other data wrote can break them. Outside the try below: what a game's repair throws is the game's
        // bug, never a forged file.
        if (builds is not null)
            report = Repaired(report, routesKept);
        try
        {
            // Decision 382: the derived columns from what's saved; then decision 407, the sim checks itself, unless its
            // values differ on purpose, another build or other data having written them. Decision 451: on the same build
            // and data a unit not yet ticked is left for its first tick; across them every marked unit is computed.
            Rebuild(leaveUnticked: builds is null);
            var checksum =
                builds is not null ? 0
                : differs ? Checksum(file.Header.MapTables)
                : Checksum();
            return builds is not null || checksum == file.Header.ValuesChecksum
                ? new SimLoad(this, report)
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

    // True for a dev load (decision 396), which a release build has none of.
    private static bool Dev(SaveCheck check)
    {
#if LOUM_NAMES
        return check == SaveCheck.Dev;
#else
        _ = check; // no dev load in a release build
        return false;
#endif
    }

    // Decision 428: where the tables the sim's maps were just built with part from `saved`, the save's, as a line
    // to tell: the first map and kind whose hashes differ, both said; null when every one is the save's.
    private string? MapTablesDiffering(IReadOnlyList<ulong> saved)
    {
        var place = 0;
        for (var map = 0; map < _maps.Count; map++)
        {
            for (var kind = 0; kind < _maps[map].Kinds; kind++, place++)
            {
                var built = _maps[map].TablesHash(kind);
                if (place >= saved.Count)
                {
                    return FormattableString.Invariant(
                        $"map {map}, kind {kind}: the save holds none, built {built:x16}"
                    );
                }
                if (saved[place] == built)
                    continue;
                // A search that keeps no tables hashes to 0 (decision 433): the two were made under different ones.
                return saved[place] == 0 || built == 0
                    ? FormattableString.Invariant(
                        $"map {map}, kind {kind}: saved {saved[place]:x16}, built {built:x16}, under another search"
                    )
                    : FormattableString.Invariant(
                        $"map {map}, kind {kind}: saved {saved[place]:x16}, built {built:x16}"
                    );
            }
        }
        return place < saved.Count
            ? FormattableString.Invariant($"the save holds {saved.Count} tables' hashes, the sim's maps {place}")
            : null;
    }

    // Decision 475: whether every kind of every map keeps tables, none under a search that keeps none (decision 433),
    // so hashes that match the save's say its routes are the save's.
    private bool RouteTablesKept()
    {
        foreach (var map in _maps)
        {
            for (var kind = 0; kind < map.Kinds; kind++)
            {
                if (map.TablesHash(kind) == 0)
                    return false;
            }
        }
        return true;
    }

    // Each system that repairs a load, in the order the game added them, then what they said after the load's own lines;
    // `routesKept`, whether every map's routes are the save's (LoadRepairs.RoutesKept).
    private IReadOnlyList<LoadNote> Repaired(IReadOnlyList<LoadNote> report, bool routesKept)
    {
        var repairs = new LoadRepairs(routesKept);
        Claim();
        try
        {
            foreach (var system in _systems)
            {
                if (system is ILoadRepair repair)
                    repair.Repair(repairs);
            }
        }
        finally
        {
            Release();
        }
        return repairs.Notes.Count == 0 ? report : [.. report, .. repairs.Notes];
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
internal sealed partial class SaveLoader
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
    private readonly List<(IReaderPlace Place, long Seen, string Kind)> _readerPlaces = [];
    private readonly HashSet<Entity> _listed = []; // looked up only (D2): the named rows the file's groups list
    private Entity[] _names = []; // by the file's place
    private Entity[] _dead = []; // by number, from 0
    private SavedLayout?[] _layouts = []; // by the file's component: this sim's list, null for one it hasn't (s5a)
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

    /// <summary>What a refusal names besides its subject, a field and two versions or kinds; null when it names a subject alone.</summary>
    public SaveRefusalDetail? Detail { get; private set; }

    /// <summary>
    /// This build, when the file is another build's or was played on other data, which the load then matches by name
    /// (s5a); null for a load of the same, which refuses any difference as a forged file.
    /// </summary>
    public IReadOnlyList<SaveBuild>? Builds { get; init; }

#if LOUM_NAMES
    /// <summary>
    /// Whether a template the save names and the data no longer makes drops its units, noted
    /// <see cref="LoadItem.Template"/> with how many, instead of refusing the save: a <see cref="SaveCheck.Dev"/> load's
    /// (decision 396), in dev builds only. Only with <see cref="Builds"/>: a load of the same has no template gone.
    /// </summary>
    public bool DropsTemplates { get; init; }
#else
    private static bool DropsTemplates => false; // a release build's load never drops a unit (decision 396)
#endif

    /// <summary>What a matching load matched by name, dropped or made new, each once, in the order met; empty otherwise.</summary>
    public IReadOnlyList<LoadNote> Report => _report;

    // A matching load's, and its whole difference with a forged file: what a load of the same refuses, it matches.
    private bool Matching => Builds is not null;

    /// <summary>The highest <see cref="SimId"/> a unit was given, 0 for none.</summary>
    public long HighestSimId => _unitIds.Length == 0 ? 0 : _unitIds[^1].Value;

    /// <summary>What the load checks before any unit is made, the game's systems aside: null, or why not.</summary>
    public SaveRefusal? BeforeUnits() => Names() ?? Layouts() ?? Room() ?? Tables(out _);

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
        _gone = new bool[_names.Length];
        var taken = new HashSet<Entity>(); // looked up only (D2)
        if (Matching)
            NoteBuilds();
        for (var i = 0; i < _names.Length; i++)
        {
            var name = _header.Entities[i];
            if (!byName.TryGetValue(name.Whole(_header.Keys), out var entity))
            {
                if (!Matching)
                    return SaveRefusal.HeaderCorrupt;
                // Decision 381: a template gone is refused, naming its key; any other entity of the build gone (a stat's
                // key, a gauge, a stack's source) is dropped with what names it. A Dev load drops the template's units
                // instead (decision 396), noted once the groups say how many (Spawn).
                if (TemplateOf(name) is { } template)
                {
                    if (!DropsTemplates)
                        return Refused(SaveRefusal.TemplateRemoved, new SaveRefusalDetail(template));
                    _gone[i] = true;
                    _goneTemplates.Add(i);
                    continue;
                }
                _gone[i] = true;
                Note(LoadChange.Dropped, LoadItem.Name, name.Whole(_header.Keys));
                continue;
            }
            if (!taken.Add(entity))
                return SaveRefusal.HeaderCorrupt;
            _names[i] = entity;
        }
        if (Matching)
        {
            foreach (var (entity, name) in _save.Entities)
            {
                if (!taken.Contains(entity))
                {
                    _new.Add(entity);
                    Note(LoadChange.New, LoadItem.Name, name.Whole(_save.KeyTable));
                }
            }
        }
        // Each number is met in a cell that can name the dead, so a count past them says nothing a file holds.
        return _header.DeadCount > DeadCells(_header) ? SaveRefusal.HeaderCorrupt : null;
    }

    // One dead handle per number (decision 400), once there's room for them.
    private SaveRefusal? Dead()
    {
        // All made, then all deleted: each its own index, so no two compare equal, however many there are. And one for
        // each entity of the build gone, which a value naming it reads as (decision 424).
        _dead = new Entity[_header.DeadCount];
        for (var d = 0; d < _dead.Length; d++)
            _dead[d] = _world.CreateEntity();
        _goneDead = new Entity[_gone.Length];
        for (var place = 0; place < _gone.Length; place++)
        {
            if (_gone[place])
                _goneDead[place] = _world.CreateEntity();
        }
        // Decision 396: a dead handle for each unit a Dev load drops with its template, which a value naming it reads as.
        _droppedDead = new Entity[DroppedRows()];
        for (var d = 0; d < _droppedDead.Length; d++)
            _droppedDead[d] = _world.CreateEntity();
        foreach (var dead in _dead)
            _world.Delete(dead);
        foreach (var dead in _goneDead)
        {
            if (!dead.IsNone)
                _world.Delete(dead);
        }
        foreach (var dead in _droppedDead)
            _world.Delete(dead);
        return null;
    }

    // How many units the groups of a template gone hold, which a Dev load drops (decision 396); 0 on any other load.
    private long DroppedRows()
    {
        var rows = 0L;
        foreach (var group in _header.Groups)
        {
            if (TemplateDropped(group))
                rows += group.Rows;
        }
        return rows;
    }

    // Whether a unit group's template is gone, its units dropped by a Dev load (decision 396).
    private bool TemplateDropped(SaveGroupEntry group) =>
        group.Kind == SaveGroupKind.Unit && group.RowCells.Count == 0 && _goneTemplates.Contains(-group.Template - 1);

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

    /// <summary>What this thread's last load estimated it would add to its sim, in bytes, its units and its SimId lookup (decision 509): a test sets a load's memory by it, a benchmark compares it with the load.</summary>
    // S1: diagnostics, not sim state: a test or a benchmark reads it after a load, the sim never does.
    [field: ThreadStatic]
    internal static long LastNeeded { get; private set; }

    // Decision 419: what the sim will hold once loaded, against the memory it must fit in, before anything the file says
    // is built: the sim holds the build's own entities alone so far. Decision 509: the units' bytes and the SimId
    // lookup's, a slot for every id the saved counter has given: it bounds every id a unit holds (a load refuses a file
    // where it doesn't, before filling the lookup), and the first spawn after the load takes it as its id. So a counter
    // the lookup can't hold as an id (decision 141) is refused here, never at that spawn.
    private SaveRefusal? Room()
    {
        LastNeeded = 0; // none, until it's summed
        if (SavedCounter(out var next) is { } unread)
            return unread;
        if (next > EntitiesBySimId.MostIds)
            return SaveRefusal.TooLarge;
        try
        {
            LastNeeded = checked(Needed() + EntitiesBySimId.BytesFor(next - 1));
            return LastNeeded > _memory ? SaveRefusal.TooLarge : null;
        }
        catch (OverflowException)
        {
            return SaveRefusal.TooLarge; // past a long, past any machine
        }
    }

    // The sim's saved counter, SimState's NextSimId (decision 139), read off its one row by the file's own field list, as
    // a load across a build matches the field by name; 0 when the file holds none, as a build's state without the field.
    // A second SimState column is refused, as Ids refuses a second SimId one: the load would write the last, this the
    // first.
    private SaveRefusal? SavedCounter(out long next)
    {
        next = 0;
        var name = SavedLayout.NameOf(typeof(SimState));
        var place = -1;
        for (var c = 0; c < _header.Columns.Count; c++)
        {
            if (_header.Components[_header.Columns[c].Component].Name != name)
                continue;
            if (place >= 0)
                return SaveRefusal.HeaderCorrupt;
            place = c;
        }
        if (place < 0)
            return null;
        var column = _header.Columns[place];
        var layout = _header.Components[column.Component];
        if (column.Sparse || column.Target != 0 || column.Rows != 1 || column.Blocks.Count != 1)
            return SaveRefusal.HeaderCorrupt; // the sim's one row
        var keys = _header.Keys;
        var field = layout // by the name a load across a build writes it by (FieldName), its text's if it has one
            .Fields.AsValueEnumerable()
            .FirstOrDefault(f => FieldName(f, keys) == nameof(SimState.NextSimId));
        if (field is null)
            return null;
        if (field.Width != sizeof(long) || field.Offset < 0 || field.Offset > layout.Size - sizeof(long))
            return SaveRefusal.HeaderCorrupt;
        if (_file.ReadBlock(column.Blocks[0], out var row) is { } unread)
            return unread;
        if (row.Length != layout.Size)
            return SaveRefusal.HeaderCorrupt;
        next = BinaryPrimitives.ReadInt64LittleEndian(row.AsSpan(field.Offset));
        return null;
    }

    /// <summary>
    /// What the load will add to the sim (decision 419), in bytes, the SimId lookup aside, which the room adds (decision
    /// 509): each unit at its template's <see cref="UnitBytes"/> less the [State] columns its group lost, and each plain
    /// entity at nothing, both with every column their group lists that the template doesn't hold, and
    /// <see cref="FlecsEntityBytes"/>; a unit of a group spawned from its template then moved (#94: its pairs or columns
    /// name a unit) at its template's bytes too, both tables holding it for a moment; each dead reference, and each entity
    /// of the build gone a tolerant load reads as one (decision 424), at <see cref="FlecsEntityBytes"/>; sparse values and
    /// events at their rows' own bytes. A group <c>Spawn</c> refuses counts nothing, as the build's own entities, built
    /// already. A changed group whose shaped spawn the native side refuses is spawned then moved, yet counted once: a pair
    /// at the chain's limit, or a template with children, which no build of ours has.
    /// </summary>
    /// <exception cref="OverflowException">The sum is past a long.</exception>
    internal long Needed()
    {
        // A dead handle for each dead reference, and for each entity of the build gone (decision 424).
        var gone = _gone.AsValueEnumerable().Count(static g => g) + DroppedRows(); // and each unit a Dev load drops
        var bytes = checked((_header.DeadCount + gone) * FlecsEntityBytes);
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
            var raw = 0L;
            foreach (var block in kind.Blocks)
                raw = checked(raw + block.RawSize);
            // s5a: a kind a matching load converts is held at this build's row, which may be wider than the file's.
            bytes = checked(bytes + Math.Max(raw, checked(kind.Rows * BuiltEventSize(kind.Kind))));
        }
        // Decision 449: a table's rows as read, and again as this build's when a matching load writes them anew.
        foreach (var table in _header.Tables)
            bytes = checked(bytes + (2 * table.Rows * table.Layout.Size));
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
        HashSet<(ulong, ulong)>? gave = null; // what a unit's template gave at the save, on a matching load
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
            gave = _gave.TryGetValue(prefab, out var given) ? given.Gave : null;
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
            if (column.Sparse || _dropped[c])
                continue; // sparse values are counted as their own; a column dropped (s5a) isn't loaded
            var key = (_ids[column.Component], NamedTarget(column.Target));
            if (listed.Add(key) && !template.Held.Contains(key))
                bytes += _layouts[column.Component]!.Size; // !: a column kept is of a component this sim has
        }
        foreach (var (first, second, size) in template.States)
        {
            // Lost in play: the load's spawn doesn't make it (#94). On a matching load, only what the template gave at the
            // save and the file can say: what it gives anew stays (decision 423), as does what the file can't say.
            var lost = !Matching || (gave is not null && gave.Contains((first, second)) && Described(first, second));
            if (!listed.Contains((first, second)) && lost)
                bytes -= size;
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
        _layouts = new SavedLayout?[count];
        _maps = new RowMap?[count];
        _ids = new ulong[count];
        _entityFields = new int[count][];
        if (Matching && MatchPositions() is { } unmatched)
            return unmatched;
        var met = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        for (var i = 0; i < count; i++)
        {
            var file = _header.Components[i];
            if (!byName.TryGetValue(file.Name, out var here))
            {
                if (!Matching)
                    return SaveRefusal.HeaderCorrupt;
                Note(LoadChange.Dropped, LoadItem.Component, file.Name); // every field of it gone (decision 376)
                _entityFields[i] = [];
                continue;
            }
            if (!met.Add(file.Name) && Matching)
                return SaveRefusal.HeaderCorrupt; // a list twice: which one a column's values follow is anyone's guess
            if (Matching)
            {
                if (Changed(file, here) is { } changed)
                    return changed;
                _maps[i] = MapOf(file, here);
                if (_twice)
                    return SaveRefusal.HeaderCorrupt; // a bit named twice
            }
            else if (!Alike(file, here))
            {
                return SaveRefusal.HeaderCorrupt;
            }
            _layouts[i] = here;
            _ids[i] = here.IdIn(_world);
            _entityFields[i] = EntityFields(here);
            _described.Add(_ids[i]);
        }
        if (Matching)
        {
            foreach (var layout in _save.Components)
            {
                if (!met.Contains(layout.Name))
                    Note(LoadChange.New, LoadItem.Component, layout.Name);
            }
        }
        var tags = new Dictionary<string, ulong>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var (name, id) in _world.Tags)
            tags.Add(name, id);
        _tags = new ulong[_header.Tags.Count];
        for (var i = 0; i < _tags.Length; i++)
        {
            if (tags.TryGetValue(_header.Tags[i], out _tags[i]))
                _described.Add(_tags[i]);
            else if (Matching)
                Note(LoadChange.Dropped, LoadItem.Component, _header.Tags[i]); // 0: no group's rows get it
            else
                return SaveRefusal.HeaderCorrupt;
        }
        if (Matching)
        {
            foreach (var (name, _) in _world.Tags)
            {
                if (!_header.Tags.AsValueEnumerable().Contains(name))
                    Note(LoadChange.New, LoadItem.Component, name); // no group's rows lose it
            }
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
            if (relationships.TryGetValue(_header.Relationships[i], out _relationships[i]))
                _described.Add(_relationships[i]);
            else if (Matching)
                Note(LoadChange.Dropped, LoadItem.Component, _header.Relationships[i]); // 0: no group's rows get its pairs
            else
                return SaveRefusal.HeaderCorrupt;
        }
        if (Matching)
        {
            foreach (var (name, _) in _world.Relationships)
            {
                if (name.Length > 0 && !_header.Relationships.AsValueEnumerable().Contains(name))
                    Note(LoadChange.New, LoadItem.Component, name); // no group's rows lose its pairs
            }
        }
        _holding = new List<int>[_header.Columns.Count];
        for (var c = 0; c < _holding.Length; c++)
            _holding[c] = [];
        for (var g = 0; g < _header.Groups.Count; g++)
        {
            var group = _header.Groups[g];
            foreach (var column in group.Columns)
                _holding[column].Add(g);
            if (!Matching || TemplateDropped(group))
                continue; // a Dev load's dropped units are in no count but their template's (decision 396)
            // Decision 424's counts: the groups a tag or a pair dropped was on, each row once.
            foreach (var tag in group.Tags)
            {
                if (_tags[tag] == 0)
                    NoteGroup(LoadChange.Dropped, LoadItem.Component, _header.Tags[tag], g);
            }
            foreach (var (relationship, cell) in group.Relationships)
            {
                if (_relationships[relationship] == 0)
                    NoteGroup(LoadChange.Dropped, LoadItem.Component, _header.Relationships[relationship], g);
                else if (Gone(cell) && !GoneTemplate(cell)) // a template gone has its own note (decision 396)
                    NoteGroup(LoadChange.Dropped, LoadItem.Name, FileName(cell), g);
            }
        }
        _dropped = new bool[_header.Columns.Count];
        _skipped = new long[_header.Columns.Count];
        for (var c = 0; c < _dropped.Length; c++)
        {
            var column = _header.Columns[c];
            _dropped[c] = _layouts[column.Component] is null || Gone(column.Target);
            // A sparse column's holders are counted once read (Sparse); its target is its rows', never gone here.
            if (_layouts[column.Component] is null && !column.Sparse)
                NoteColumnRows(LoadItem.Component, _header.Components[column.Component].Name, c);
            else if (Gone(column.Target) && !GoneTemplate(column.Target))
                NoteColumnRows(LoadItem.Name, FileName(column.Target), c);
        }
        return Matching ? TemplatesGave() : null;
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
        var met = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var saved in _header.Streams)
        {
            if (!streams.Remove(saved.System, out var random))
            {
                if (!Matching)
                    return Unmatched(saved.System);
                if (!met.Add(saved.System))
                    return SaveRefusal.HeaderCorrupt; // a stream twice: which place it's at is anyone's guess
                Note(LoadChange.Dropped, LoadItem.System, saved.System); // a system the build no longer has
                continue;
            }
            if (saved.Word >= SimRandom.BlockWords)
                return SaveRefusal.HeaderCorrupt;
            met.Add(saved.System);
            random.Position = (saved.Block, saved.Word);
        }
        foreach (var (system, _) in _streams)
        {
            if (!streams.ContainsKey(system))
                continue;
            if (!Matching)
                return Unmatched(system); // one the save holds nothing of
            Note(LoadChange.New, LoadItem.System, system); // its stream as the build made it, from its name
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
            {
                if (!Matching)
                    return Unmatched(saved.System);
                // Decision 388: a reader the build no longer has, its system's or its system's one more of a kind (the
                // effects pass reads each declared hook's events: a build declaring one fewer has one fewer). A save's
                // reader has no slot but its order, so one listed twice reads the same as one more, and goes the same.
                Note(LoadChange.Dropped, LoadItem.Reader, saved.Kind, saved.System);
                continue;
            }
            _readerPlaces.Add((place, saved.Seen, saved.Kind)); // put back once the events are
        }
        foreach (var (system, kind, _) in _events.Readers)
        {
            var key = (system, SavedLayout.NameOf(kind));
            if (places[key].Count == 0)
                continue;
            if (!Matching)
                return Unmatched(system);
            // Decision 424: a reader the save holds none of starts at its stream's end, once the events are back.
            _newReaders.Add((places[key].Dequeue(), key.Item2));
            Note(LoadChange.New, LoadItem.Reader, key.Item2, system);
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
        _goneRows = new int[_header.Groups.Count];
        var relationships = new HashSet<ulong>(_relationships); // looked up only (D2)
        var instances = new Dictionary<Entity, (ulong First, ulong Second, int Size)[]>(); // looked up only (D2)
        var named = new bool[_names.Length]; // each name a row of one group at most
        for (var g = 0; g < _rows.Length; g++)
        {
            var group = _header.Groups[g];
            if (group.RowCells.Count == 0)
                continue;
            if (group.Kind == SaveGroupKind.Unit || group.Template != 0)
                return SaveRefusal.HeaderCorrupt;
            var rows = new Entity[group.Rows];
            for (var r = 0; r < rows.Length; r++)
            {
                var place = -group.RowCells[r] - 1;
                if (place < 0 || place >= _names.Length || named[place])
                    return SaveRefusal.HeaderCorrupt;
                named[place] = true;
                if (_gone[place])
                {
                    // A template gone is refused by Names: only a plain one goes, and on a Dev load the template's own
                    // prefab and companion, its units dropped with them (decision 396).
                    var template = _goneTemplates.Contains(place);
                    var allowed = template
                        ? group.Kind is SaveGroupKind.Prefab or SaveGroupKind.Companion
                        : group.Kind == SaveGroupKind.Plain;
                    if (!allowed)
                        return SaveRefusal.HeaderCorrupt;
                    if (!template)
                        NoteRow(LoadChange.Dropped, LoadItem.Name, FileName(group.RowCells[r]), null, (g, r));
                    _goneRowOf[group.RowCells[r]] = (g, r);
                    // Decision 381's note: an entity of the build gone (a stat's key, say) is dropped with what it held,
                    // noted as gone by Names. Its row stays none: no column writes it, nothing fits it.
                    _goneRows[g]++;
                    continue;
                }
                if (KindOf(_names[place]) != group.Kind)
                    return SaveRefusal.HeaderCorrupt;
                rows[r] = _names[place];
                _listed.Add(rows[r]);
            }
            _rows[g] = rows;
        }
        if (FitBuild(relationships) is { } unfit)
            return unfit;
        var at = 0;
        for (var g = 0; g < _rows.Length; g++)
        {
            var group = _header.Groups[g];
            if (group.RowCells.Count > 0)
                continue;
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
                case SaveGroupKind.Unit when TemplateDropped(group):
                    // Decision 396: its template gone, a Dev load removes its units, the note naming the template and
                    // counting them; its rows stay none, so no column writes them, as a gone entity's own row.
                    Note(
                        LoadChange.Dropped,
                        LoadItem.Template,
                        TemplateOf(_header.Entities[(int)(-group.Template - 1)])!, // !: a gone template's name
                        null,
                        group.Rows
                    );
                    _goneRows[g] = (int)group.Rows;
                    break;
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
                    var (removed, added) = Changes(instance, wanted, adds, relationships, GivenOf(g));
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
                    // Refused as shaped, nothing spawned: a pair's chain is checked against a named row naming a unit,
                    // which Shape fits once the units are made and may shorten; or the template has children. Spawned,
                    // then moved, as before.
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
        // Decision 396: a unit a Dev load dropped is none here, and its dead handle to whatever names it (Resolve).
        _droppedUnit = new bool[_units.Length];
        var dropped = 0;
        for (var i = 0; i < _units.Length; i++)
        {
            if (!_units[i].IsNone)
                continue;
            _droppedUnit[i] = true;
            _units[i] = _droppedDead[dropped++];
        }
        return null;
    }

    // Whether a cell names a unit a Dev load dropped with its template (decision 396). Only once Units has filled
    // _unitIds: before that (Wanted from FitBuild, say) no unit is known and it says false, which those callers rely on.
    private bool DroppedUnit(long cell)
    {
        if (cell <= 0 || _droppedDead.Length == 0)
            return false;
        var found = Array.BinarySearch(_unitIds, new SimId(cell));
        return found >= 0 && _droppedUnit[found];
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
                if (row.IsNone)
                    continue; // a row of an entity of the build gone (s5a)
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
                if (_rows[g][r].IsNone)
                    continue;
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
            dead = _droppedUnit[found]; // decision 396: one a Dev load dropped reads as a dead reference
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
        // #96: the named rows naming a unit first, which FitBuild left for the units to be made, then the groups of units
        // spawned as their template gives and of plain entities: a unit's pair on a named row is checked against the
        // chain the file gives it.
        foreach (var named in (ReadOnlySpan<bool>)[true, false])
        {
            for (var g = 0; g < _rows.Length; g++)
            {
                var group = _header.Groups[g];
                if (group.Kind == SaveGroupKind.Prefab)
                    continue; // its [SharedState] values alone, set on it below
                var due =
                    group.RowCells.Count > 0
                        ? named && NamesAUnit(group) // the others fitted before any unit was made (FitBuild)
                        : !named && (group.Kind != SaveGroupKind.Unit || _fitted[g]); // a plain entity's, made bare
                if (due && FitGroup(g, relationships) is { } refusal)
                    return refusal;
            }
        }
        return OneKindATable();
    }

    // #96: the build's own entities as the file has them before any unit spawns, so a unit's pair on one is checked
    // against the chain play left it, not the one the build gave it: each named row whose group names no unit, which
    // Shape fits once the units are made, and each entity of the build the file lists in no group.
    private SaveRefusal? FitBuild(HashSet<ulong> relationships)
    {
        for (var g = 0; g < _rows.Length; g++)
        {
            var group = _header.Groups[g];
            if (group.RowCells.Count == 0 || group.Kind == SaveGroupKind.Prefab || NamesAUnit(group))
                continue;
            if (FitGroup(g, relationships) is { } refusal)
                return refusal;
        }
        // An entity of the build the file lists in no group held nothing saved: play took off all the build gave it, so a
        // load takes it off too. A prefab aside: only a [SharedState] is saved of one, play only sets it, and a prefab
        // that has spawned can't lose a component. One the file doesn't name is new to the build, as the build made it.
        var none = new HashSet<(ulong, ulong)>(); // looked up only (D2)
        foreach (var (entity, _) in _save.Entities)
        {
            if (!_listed.Contains(entity) && !_prefabs.Contains(entity) && !_new.Contains(entity))
                Fit([entity], 0, 1, none, [], relationships);
        }
        return null;
    }

    // A group's rows given what it holds and nothing else of what a save says.
    private SaveRefusal? FitGroup(int g, HashSet<ulong> relationships)
    {
        var group = _header.Groups[g];
        if (Wanted(group, out var wanted, out var adds) is { } refusal)
            return refusal;
        // A unit's group is one table, spawned alike: its first row says them all. A named row is its own.
        // A group of no row is still checked above: what it lists reaches the columns' holders.
        var each = group.RowCells.Count > 0;
        var given = GivenOf(g);
        for (var r = 0; r < _rows[g].Length; r++)
        {
            if ((r == 0 || each) && !_rows[g][r].IsNone) // none: an entity of the build gone (s5a)
                Fit(_rows[g], each ? r : 0, each ? 1 : _rows[g].Length, wanted, adds, relationships, given);
        }
        return null;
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
            if (_dropped[c] || ColumnDropped(c))
                continue; // s5a: its component or its pair's target gone from the build, or a unit a Dev load dropped
            var column = _header.Columns[c];
            var layout = _layouts[column.Component]!; // !: a column kept is of a component this sim has
            if (layout.Kind != ComponentKind.State || !Target(column.Target, out var target))
                return SaveRefusal.HeaderCorrupt;
            if (wanted.Add((_ids[column.Component], target.Id)))
                adds.Add((_ids[column.Component], target.Id, layout.Size));
        }
        foreach (var tag in group.Tags)
        {
            if (_tags[tag] == 0)
                continue; // s5a: a tag gone from the build
            if (wanted.Add((_tags[tag], 0)))
                adds.Add((_tags[tag], 0, 0));
        }
        foreach (var (relationship, cell) in group.Relationships)
        {
            if (_relationships[relationship] == 0 || Gone(cell))
                continue; // s5a: a relationship, or the entity of the build its pair is on, gone
            if (DroppedUnit(cell))
                continue; // decision 396: a pair on a unit a Dev load dropped goes with it, counted by its template's note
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
    // hold of a [State], a tag or a relationship's pair that isn't wanted, and each of `adds` they don't hold. A unit
    // group of a matching load goes by what its template gave at the save too (decision 423): what the template gives
    // anew stays, and what it no longer gives isn't added.
    private (ulong[] Removed, (ulong First, ulong Second, int Size)[] Added) Changes(
        ReadOnlySpan<(ulong First, ulong Second, int Size)> type,
        HashSet<(ulong, ulong)> wanted,
        List<(ulong First, ulong Second, int Size)> adds,
        HashSet<ulong> relationships,
        Given? given = null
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
            // s5a: what the file can't say, of a component or on an entity new to the build, stays as the build gives it
            // (decision 397): a stat added to the data, say.
            if (!saved || wanted.Contains((first, second)) || !Described(first, second))
                continue;
            if (given is null || given.Gave.Contains((first, second)))
                removed.Add(_world.PairOf(first, second)); // lost in play
            else
                NoteGiven(LoadChange.New, first, second, given); // new to its template: as the spawn gave it
        }
        var added = new List<(ulong First, ulong Second, int Size)>();
        foreach (var add in adds)
        {
            if (held.Contains((add.First, add.Second)))
                continue;
            if (given is not null && given.Gave.Contains((add.First, add.Second)))
                NoteGiven(LoadChange.Dropped, add.First, add.Second, given); // its template no longer gives it
            else
                added.Add(add); // gained in play
        }
        if (given is not null)
            _givenDone[given.Group] = true;
        return ([.. removed], [.. added]);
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
        HashSet<ulong> relationships,
        Given? given = null
    )
    {
        var (removed, added) = Changes(_world.TypeOf(rows[from]), wanted, adds, relationships, given);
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
        for (var c = 0; c < _header.Columns.Count; c++)
        {
            var column = _header.Columns[c];
            if (column.Sparse && _layouts[column.Component] is null && NoteSparseDropped(c) is { } unread)
                return unread;
            if (!column.Sparse || _dropped[c])
                continue;
            var size = _header.Components[column.Component].Size; // the file's row: the build's, unless matched (s5a)
            var map = _maps[column.Component];
            var built = map is null ? [] : new byte[map.BuildSize];
            var rows = new SaveSparseRows(_file, column);
            foreach (var block in column.Values)
            {
                if (_file.ReadBlock(block, out var values) is { } refusal)
                    return refusal;
                for (var at = 0; at < values.Length; at += size)
                {
                    if (!rows.TryNext(out var targetCell, out var holderCell))
                        return rows.Refusal;
                    if (DroppedUnit(holderCell) || DroppedUnit(targetCell))
                        continue; // decision 396: on or held by a unit a Dev load dropped, gone with it
                    if (Gone(targetCell) || Gone(holderCell))
                    {
                        // s5a: on or held by an entity the build no longer makes (a stack's source), noted as gone; a
                        // template gone has its own note (decision 396).
                        var cell = Gone(targetCell) ? targetCell : holderCell;
                        _ = Resolve(holderCell, out var held, out _);
                        if (!GoneTemplate(cell))
                            NoteRow(LoadChange.Dropped, LoadItem.Name, FileName(cell), null, RowOf(holderCell, held));
                        continue;
                    }
                    if (
                        !Resolve(holderCell, out var holder, out var dead)
                        || dead
                        || !Target(targetCell, out var target)
                    )
                    {
                        return SaveRefusal.BlockCorrupt;
                    }
                    var value = values.AsSpan(at, size);
                    var whose = Matching ? RowOf(holderCell, holder) : default; // a matching load's counts
                    if (map is not null)
                    {
                        built.AsSpan().Clear(); // a field the file doesn't hold: 0, there being no template's (decision 397)
                        if (Convert(map, value, built, FileGaugeOf(target), whose, out _) is { } unconverted)
                            return unconverted;
                        value = built;
                    }
                    else if (Converted(column.Component, value, whose) is { } unconverted)
                    {
                        return unconverted;
                    }
                    _world.SetBytes(holder, _ids[column.Component], target.Id, value);
                }
            }
        }
        return null;
    }

    // Decision 424: a sparse column of a component the build lacks, each holder counted once.
    private SaveRefusal? NoteSparseDropped(int c)
    {
        var column = _header.Columns[c];
        var rows = new SaveSparseRows(_file, column);
        for (var v = 0L; v < column.Rows; v++)
        {
            if (!rows.TryNext(out var targetCell, out var holderCell))
                return rows.Refusal;
            // As a kept value's cells are checked: a holder alive, a target alive or none.
            if (DroppedUnit(holderCell) || DroppedUnit(targetCell))
                continue; // decision 396: gone with the unit, as a kept one would be
            var holder = Entity.None;
            if (!Gone(holderCell) && (!Resolve(holderCell, out holder, out var dead) || dead))
                return SaveRefusal.BlockCorrupt;
            if (!Gone(targetCell) && !Target(targetCell, out _))
                return SaveRefusal.BlockCorrupt;
            NoteRow(
                LoadChange.Dropped,
                LoadItem.Component,
                _header.Components[column.Component].Name,
                null,
                RowOf(holderCell, holder)
            );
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

    // An Entity field's cells as this sim's handles (decision 392), in place: null, or why a cell can't say one. `whose`
    // is the unit, value or event the row is, for a matching load's counts.
    private SaveRefusal? Converted(int component, Span<byte> row, (int, long) whose)
    {
        foreach (var offset in _entityFields[component])
        {
            if (EntityOf(BinaryPrimitives.ReadInt64LittleEndian(row[offset..]), whose, out var entity) is { } refusal)
                return refusal;
            BinaryPrimitives.WriteUInt64LittleEndian(row[offset..], entity.Id);
        }
        return null;
    }

    // The entity an Entity field's cell says: BlockCorrupt for one naming nothing of the file's. One naming an entity of
    // the build gone since (s5a) reads as a dead reference (decisions 400 and 424), noted.
    private SaveRefusal? EntityOf(long cell, (int, long) whose, out Entity entity)
    {
        if (Gone(cell))
        {
            entity = _goneDead[-cell - 1];
            if (!GoneTemplate(cell)) // a template gone has its own note (decision 396)
                NoteRow(LoadChange.Dropped, LoadItem.Name, FileName(cell), null, whose);
            return null;
        }
        return Resolve(cell, out entity, out _) ? null : SaveRefusal.BlockCorrupt;
    }

    // Step 6 of #83: every table's column block by block, so one past 2 GB needs no single span; a prefab's
    // [SharedState] by its value.
    private SaveRefusal? Columns()
    {
        for (var c = 0; c < _header.Columns.Count; c++)
        {
            var column = _header.Columns[c];
            if (column.Sparse || _dropped[c])
                continue;
            if (ColumnDropped(c))
                continue; // decision 396: a pair column on a unit a Dev load dropped goes with it
            if (!Target(column.Target, out var target))
                return SaveRefusal.HeaderCorrupt;
            // Layouts made every column's kind this sim's, a saved one, and Shape refused any but a [State] on a row of a
            // table: a [SharedState] is a prefab group's alone. A prefab listing a [State] is in no query, so its rows go
            // unwritten, which TableColumn's count refuses.
            var refusal =
                _layouts[column.Component]!.Kind == ComponentKind.SharedState // !: a column kept is of a component this sim has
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
        var size = _header.Components[column.Component].Size; // the file's row: the build's, unless matched (s5a)
        var map = _maps[column.Component];
        var built = map is null ? [] : new byte[map.BuildSize];
        var next = 0;
        foreach (var block in column.Blocks)
        {
            if (_file.ReadBlock(block, out var rows) is { } refusal)
                return refusal;
            for (var at = 0; at < rows.Length; at += size, next++)
            {
                var prefab = _rows[_holding[c][next]][0];
                if (prefab.IsNone)
                    continue; // decision 396: a template a Dev load dropped, its shared value with it
                var value = rows.AsSpan(at, size);
                var whose = (_holding[c][next], 0L);
                if (map is not null)
                {
                    // A field the file doesn't hold keeps what the build gave the prefab (decision 397).
                    if (!_world.TryGetBytes(prefab, _ids[column.Component], target.Id, built))
                        built.AsSpan().Clear();
                    if (Convert(map, value, built, FileGaugeOf(target), whose, out _) is { } unconverted)
                        return unconverted;
                    value = built;
                }
                else if (Converted(column.Component, value, whose) is { } unconverted)
                {
                    return unconverted;
                }
                _world.SetBytes(prefab, _ids[column.Component], target.Id, value);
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
        var size = _header.Components[column.Component].Size; // the file's row
        var map = _maps[column.Component]; // s5a: null when the file's rows are this sim's, as they are on the same build
        var built = map?.BuildSize ?? size; // the chunk's row
        var gauge = map is null ? -1 : FileGaugeOf(target);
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
                    if (row < 0 && (_new.Contains(entities[i]) || KeptGiven(entities[i], column.Component, target)))
                    {
                        // s5a: an entity new to the build (a new template's companion), or a unit whose template gives
                        // the column anew (decision 423), holds what the build gave it.
                        i++;
                        continue;
                    }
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
                    var into = set.WritableBytes(chunk, 0, built)
                        .Slice((offset + (int)(from - row)) * built, (int)(to - from) * built);
                    if (map is not null)
                    {
                        // Field by field, onto what the spawn gave: a field the file doesn't hold keeps it (decision 397).
                        var entities = set.Entities(chunk);
                        for (var r = 0; r < to - from; r++)
                        {
                            var each = Convert(
                                map,
                                source.Slice(r * size, size),
                                into.Slice(r * built, built),
                                gauge,
                                PlaceOf(entities[offset + (int)(from - row) + r]),
                                out _
                            );
                            if (each is not null)
                                return each;
                        }
                    }
                    else
                    {
                        source.CopyTo(into);
                        var entities = set.Entities(chunk);
                        for (var r = 0; !straight && r < into.Length; r += size)
                        {
                            // The unit it is, for a matching load's counts: looked up only when one may be noted.
                            var whose = Matching ? PlaceOf(entities[offset + (int)(from - row) + (r / size)]) : default;
                            if (Converted(column.Component, into.Slice(r, size), whose) is { } unconverted)
                                return unconverted;
                        }
                    }
                    written += to - from;
                    if (row + length > end)
                        break; // the rest of it is the next block's
                }
                first = end;
            }
            // A holder its group's rows don't reach is a forged header; a row of an entity of the build gone, dropped (s5a).
            // And the rows of a group whose template no longer gives it (decision 423).
            var gone = _holding[c].AsValueEnumerable().Sum(g => (long)_goneRows[g]) + _skipped[c];
            return written + gone == column.Rows ? null : SaveRefusal.HeaderCorrupt;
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
            if (!kinds.TryGetValue(layout.Name, out var events))
            {
                if (!Matching || !met.Add(layout.Name))
                    return SaveRefusal.HeaderCorrupt;
                Note(LoadChange.Dropped, LoadItem.EventKind, layout.Name); // its readers' systems are gone with it
                continue;
            }
            if (!met.Add(layout.Name))
                return SaveRefusal.HeaderCorrupt;
            var here = _world.SavedEventOf(events.Kind)!; // !: as above
            RowMap? map = null;
            if (Matching)
            {
                if (Changed(layout, here) is { } changed)
                    return changed;
                map = MapOf(layout, here);
                if (_twice)
                    return SaveRefusal.HeaderCorrupt;
            }
            else if (!Alike(layout, here))
            {
                return SaveRefusal.HeaderCorrupt;
            }
            if (entry.First > long.MaxValue - entry.Rows)
                return SaveRefusal.HeaderCorrupt;
            if (entry.Rows * Math.Max(layout.Size, map?.BuildSize ?? 0) > Array.MaxLength)
                return SaveRefusal.TooLarge; // more than a stream holds, whatever the machine, as the file's or this sim's
            var rows = new byte[entry.Rows * layout.Size];
            if (_file.ReadRows(entry.Blocks, rows) is { } refusal)
                return refusal;
            if (map is not null)
            {
                var (kept, thisTick, unconverted) = Remapped(map, entry, layout.Name, rows);
                if (unconverted is not null)
                    return unconverted;
                events.Restore(entry.First, thisTick, kept);
                continue;
            }
            var fields = EntityFields(here);
            for (var at = 0; at < rows.Length; at += layout.Size)
            {
                foreach (var offset in fields)
                {
                    var row = rows.AsSpan(at, layout.Size);
                    var cell = BinaryPrimitives.ReadInt64LittleEndian(row[offset..]);
                    var whose = Matching ? EventRow(entry.Kind, at / layout.Size) : default; // a matching load's counts
                    if (EntityOf(cell, whose, out var entity) is { } unnamed)
                        return unnamed;
                    BinaryPrimitives.WriteUInt64LittleEndian(row[offset..], entity.Id);
                }
            }
            events.Restore(entry.First, (int)entry.ThisTick, rows);
        }
        if (Matching)
        {
            foreach (var events in _events.Saved)
            {
                var name = _world.SavedEventOf(events.Kind)!.Name; // !: as above
                if (!met.Contains(name))
                    Note(LoadChange.New, LoadItem.EventKind, name); // its stream empty, as a new sim's
            }
            return null;
        }
        return met.Count == kinds.Count ? null : SaveRefusal.HeaderCorrupt;
    }

    private SaveRefusal? ReaderPlaces()
    {
        foreach (var (place, seen, kind) in _readerPlaces)
        {
            // s5a: events dropped before where it was are no longer there to have been read.
            if (!place.Restore(seen - DroppedBefore(kind, seen)))
                return SaveRefusal.HeaderCorrupt; // past its stream's last event, or a reader of passes not at it (#88)
        }
        if (!NewReadersAtTheEnd())
            throw new InvalidOperationException("A reader restored at its stream's end refused it: Loum's to fix.");
        Counted();
        return null;
    }
}
