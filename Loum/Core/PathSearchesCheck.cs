#if LOUM_NAMES
namespace Loum.Core;

/// <summary>
/// What the Dev check of a map edit found (decision 430): the tables an edit left differ from a fresh build's of
/// the edited map, which they must equal to the bit. A bug of the Mosaic's edit, never of the game's: a dev build
/// warns of it, naming where the two part.
/// </summary>
/// <param name="Tick">The tick the edit ran on.</param>
/// <param name="Kind">The kind of movement whose tables differ, by its place among the map's.</param>
/// <param name="X">The column of the first tile of the first storage tile whose tables differ.</param>
/// <param name="Y">Its row.</param>
public readonly record struct MapEditMismatch(long Tick, int Kind, int X, int Y);

// The Dev check (decision 430), dev builds only: nothing of it is compiled into a release build. Off unless the sim
// turns it on (Sim.CheckMapEdits): then, on the first delivery after an edit, the edited Mosaic's costs and each of
// its storage tiles' hashes are read, on the sim's thread, and a path worker builds a mosaic anew from those costs
// and compares the hashes tile by tile. The worker reads its own copy and its own mosaic, never the sim's map: so
// the sim goes on, edits again, and waits for no check. Each edit tick's check is run, started in the order queued,
// however busy the workers: one a later edit of the same map overtakes before a worker began it waits behind it,
// never dropped for it, since a mismatch the later edit's rebuild happens to cover would go unseen (#150); so a run
// that edits faster than the workers build holds a copy of the costs and hashes for each check waiting, growing with
// them, a dev build's cost alone, which only `run --dev` and `--watch` turn on. Several workers can end their checks
// out of the order they began them, so a take hands back what it found sorted by tick, kind and storage tile: the
// same run to run when it waits for every check; one that doesn't hands back what has ended, a check still running
// coming in a later take, after mismatches of later ticks maybe. Two
// things a dev build pays that a tick without the check never does: the lists below grow under the requests' spin
// lock, which ticks hold for a few moves of memory only; and disposing the sim waits for a check a worker is in the
// middle of, a whole build, as it waits for a search, the checks still queued going unrun, so whoever wants them
// takes the mismatches first (`TakeMismatches`, waiting).
public sealed partial class PathSearches
{
    // One edit tick's check of one map: what was read on the sim's thread, for a worker. What stands on the map too
    // (m5b): its masked tiles alone, each with its mask, so a check waiting holds a few bytes a footprint, not a tile.
    private sealed class EditCheck(
        Mosaic map,
        byte[] costs,
        (ulong[] Masks, MapObject[] Objects) standing,
        ulong[][] expected,
        long tick
    )
    {
        private readonly (int Tile, ulong Mask)[] _masked = Masked(standing.Masks);

        public int Width { get; } = map.Width;
        public int Height { get; } = map.Height;
        public int Kinds { get; } = map.Kinds;
        public byte[] Costs { get; } = costs;
        public MapGround Ground { get; } = map.Ground;
        public MapObject[] Objects { get; } = standing.Objects;
        public ulong[][] Expected { get; } = expected; // by kind: each storage tile's hash as the edit left it
        public long Tick { get; } = tick;

        // Each tile's mask again, row by row; none when no tile has one.
        public ulong[] Masks()
        {
            if (_masked.Length == 0)
                return [];
            var masks = new ulong[(long)Width * Height];
            foreach (var (tile, mask) in _masked)
                masks[tile] = mask;
            return masks;
        }

        private static (int Tile, ulong Mask)[] Masked(ulong[] masks)
        {
            var masked = new List<(int, ulong)>();
            for (var tile = 0; tile < masks.Length; tile++)
            {
                if (masks[tile] != 0)
                    masked.Add((tile, masks[tile]));
            }
            return [.. masked];
        }
    }

    // What a take sorts its mismatches by: tick, kind, then storage tile row by row, every field, so no tie is left.
    private static readonly Comparer<MapEditMismatch> ByTick = Comparer<MapEditMismatch>.Create(
        static (a, b) => (a.Tick, a.Kind, a.Y, a.X).CompareTo((b.Tick, b.Kind, b.Y, b.X))
    );

    private readonly List<Mosaic> _edited = []; // the maps edited since the last delivery, each once: the sim's thread's
    private readonly List<EditCheck> _checks = []; // waiting for a worker, in the order queued: under the lock
    private readonly List<MapEditMismatch> _mismatches = []; // found and not yet taken: under the lock
    private Exception? _checkError; // what a check threw, for whoever takes the mismatches: under the lock
    private int _checksRunning; // under the lock
    private long _checked; // under the lock
    private bool _checking; // the sim's thread's
    private (int Kind, int Tile)? _miscounted; // a test's, see MiscountNextCheck: the sim's thread's

    /// <summary>How many checks of an edit ran to their end so far: for tests that check one did, or none.</summary>
    internal long Checked
    {
        get
        {
            using (Locked())
                return _checked;
        }
    }

    /// <summary>
    /// Turns the Dev check on (decision 430): from now on each tick that edits a Mosaic has it checked against a
    /// fresh build, on a path worker, or on the sim's thread when it has none.
    /// </summary>
    internal void CheckEdits() => _checking = true;

    /// <summary>
    /// A test's: the next check queued expects of kind <paramref name="kind"/>'s storage tile at place
    /// <paramref name="tile"/> another hash than the edit left, as an edit gone wrong would have left one. So what a
    /// check finds, and the tile it names, are seen without a faulty kernel to show them.
    /// </summary>
    internal void MiscountNextCheck(int kind, int tile) => _miscounted = (kind, tile);

    /// <summary>
    /// Moves what the checks found so far into <paramref name="into"/>, sorted by tick, then kind, then storage tile
    /// (row by row), whichever worker ended first; when <paramref name="wait"/>, once every check queued has run. On
    /// the sim's thread, between ticks.
    /// </summary>
    /// <exception cref="InsufficientMemoryException">A check couldn't have the memory for its fresh build: thrown here, never in a tick.</exception>
    internal void TakeMismatches(List<MapEditMismatch> into, bool wait)
    {
        if (wait)
        {
            CheckEdited(_delivered); // an edit made since the last tick is checked too
            var spinner = new SpinWait();
            while (true)
            {
                if (_threads.Length == 0 && TakeCheck() is { } mine)
                {
                    Run(mine); // no worker to wait for
                    continue;
                }
                using (Locked())
                {
                    if (_checks.Count == 0 && _checksRunning == 0)
                        break;
                }
                spinner.SpinOnce(); // sleeping is fine: no tick runs meanwhile
            }
        }
        Exception? error;
        var taken = into.Count;
        using (Locked())
        {
            into.AddRange(_mismatches);
            _mismatches.Clear();
            (error, _checkError) = (_checkError, null);
        }
        // Sorted out of the lock, which ticks spin on: what this take added alone, the caller's own left as they were.
        into.Sort(taken, into.Count - taken, ByTick);
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }

    // A map edited, noted for the check its tick queues.
    private void Edited(Map map)
    {
        if (_checking && map is Mosaic mosaic && !_edited.Contains(mosaic))
            _edited.Add(mosaic);
    }

    // The maps edited since the last delivery, each read and queued for a worker; with no worker, checked here.
    private void CheckEdited(long tick)
    {
        if (_edited.Count == 0)
            return;
        foreach (var map in _edited)
        {
            var expected = new ulong[map.Kinds][];
            for (var kind = 0; kind < expected.Length; kind++)
                expected[kind] = map.StorageHashes(kind);
            if (_miscounted is { } wrong)
            {
                expected[wrong.Kind][wrong.Tile] ^= 1; // a test's (MiscountNextCheck)
                _miscounted = null;
            }
            var check = new EditCheck(map, map.Costs(), map.Standing(), expected, tick);
            using (Locked())
                _checks.Add(check); // every edit tick's, a later one's queued behind it, never in its place
            if (_threads.Length == 0)
                continue;
            StartThreads();
            _work.Release();
        }
        _edited.Clear();
        while (_threads.Length == 0 && TakeCheck() is { } mine)
            Run(mine);
    }

    // The first check waiting, taken; null when there's none.
    private EditCheck? TakeCheck()
    {
        using (Locked())
        {
            if (_checks.Count == 0)
                return null;
            var check = _checks[0];
            _checks.RemoveAt(0);
            _checksRunning++;
            return check;
        }
    }

    // A check, on whichever thread took it: a mosaic made anew from the costs and what stands where the edit left, its storage tiles'
    // hashes against the edited one's, kind by kind; the first that differs is the mismatch. What it throws, the
    // memory for a second mosaic not to be had, is kept for whoever takes the mismatches: a check faults no tick.
    private void Run(EditCheck check)
    {
        MapEditMismatch? found = null;
        Exception? thrown = null;
        try
        {
            using var fresh = new Mosaic(
                check.Width,
                check.Height,
                check.Kinds,
                check.Costs,
                1,
                check.Ground,
                check.Masks(),
                check.Objects
            );
            var columns = (check.Width + Mosaic.StorageSide - 1) / Mosaic.StorageSide;
            for (var kind = 0; kind < check.Kinds && found is null; kind++)
            {
                var built = fresh.StorageHashes(kind);
                var expected = check.Expected[kind];
                for (var tile = 0; tile < built.Length && found is null; tile++)
                {
                    if (tile >= expected.Length || built[tile] != expected[tile])
                    {
                        found = new MapEditMismatch(
                            check.Tick,
                            kind,
                            tile % columns * Mosaic.StorageSide,
                            tile / columns * Mosaic.StorageSide
                        );
                    }
                }
            }
        }
        catch (Exception error)
        {
            thrown = error;
        }
        using (Locked())
        {
            if (found is { } mismatch)
                _mismatches.Add(mismatch);
            _checkError ??= thrown;
            _checksRunning--;
            _checked++;
        }
    }
}

public sealed partial class Sim
{
    private bool _checkMapEdits;

    /// <summary>
    /// Turns on the Dev check of map edits (decision 430), dev builds only: from now on, after each tick that edits
    /// a map searched by the Mosaic, a path worker builds the edited map's tables anew and compares them with what
    /// the edit left, storage tile by storage tile; a difference is a <see cref="MapEditMismatch"/>, read with
    /// <see cref="TakeMapEditMismatches"/>. The sim waits for no check and its ticks are what they'd be without:
    /// a check reads a copy of the costs, and a mosaic of its own. Costly, a whole build an edit tick: what
    /// <c>--dev</c> and <c>--watch</c> turn on, and nothing a release build has. Before or after the game's systems
    /// are added, between two ticks.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public void CheckMapEdits()
    {
        Claim();
        try
        {
            _checkMapEdits = true;
            _searches?.CheckEdits();
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Moves into <paramref name="into"/> what the Dev check found since the last call (decision 430), sorted by tick,
    /// kind and storage tile: nothing while every edit left a fresh build's tables, which is what it's there to prove.
    /// When <paramref name="wait"/>, once every check still running or waiting has ended: for a run's end, since a
    /// check takes a whole build and the sim waits for none. Dev builds only. Between two ticks.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="into"/> is null.</exception>
    /// <exception cref="InsufficientMemoryException">A check couldn't have the memory for its build.</exception>
    /// <exception cref="InvalidOperationException">The sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public void TakeMapEditMismatches(List<MapEditMismatch> into, bool wait = false)
    {
        ArgumentNullException.ThrowIfNull(into);
        Claim();
        try
        {
            _searches?.TakeMismatches(into, wait);
        }
        finally
        {
            Release();
        }
    }
}
#endif
