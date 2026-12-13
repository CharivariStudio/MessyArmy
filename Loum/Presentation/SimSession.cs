using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A presenter's hold on one sim (#104, "Presenter layers" in Docs/Architecture.md): it steps the sim, builds the
/// snapshot after a frame's steps, and hands out what a presenter reads (<see cref="Snapshot"/>, <see cref="Looks"/>,
/// <see cref="Map"/>, decision 506). It owns the sim, which a presenter only passes to it, never uses: the presenter
/// profile refuses <c>Loum.Core</c>'s members. One thread, the sim's.
/// </summary>
/// <example>
/// A session started from a new game, stepped once a frame by a fixed-step clock, its snapshot read after the steps:
/// <code source="Docs/Presenter/Snippets/Session.cs" region="StartAndStep" lang="csharp"/>
/// </example>
public sealed class SimSession : IDisposable, ICommandSink
{
    private readonly Sim _sim;
    private readonly RejectionWatcher _rejections;
    private object? _rejectionTaker; // the one SimCommands taking them, null for none
    private bool _disposed;

    /// <summary>
    /// A session on <paramref name="sim"/>, which it now owns, with the snapshot of its current tick built. If that
    /// fails, the sim is disposed and the exception goes on: it's owned either way. But a sim whose map another session
    /// sees is refused before it's taken, and left to that session (decision 506).
    /// </summary>
    /// <param name="sim">A sim with the game's systems added, before or after its first step.</param>
    /// <param name="player">The player it sends commands as: 0 for the one player of a game on one machine.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sim"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> is negative: the sim is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Another session sees the sim's map (decision 506): the sim is left to it, not disposed. Or the game's map pushed
    /// no whole state when its door opened: the sim is disposed.
    /// </exception>
    public SimSession(Sim sim, int player = 0)
    {
        ArgumentNullException.ThrowIfNull(sim);
        if (sim.MapOpen)
        {
            throw new InvalidOperationException(
                "Another session sees this sim's map: one session sees it at a time (decision 506), so the sim is left to that one."
            );
        }
        _sim = sim;
        Snapshot? snapshot = null;
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegative(player);
            Player = player;
            var data = sim.Content.Data;
            TickLength = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / data.TicksPerSecond);
            Looks = new ContentLooks(data, sim.Content.Prefabs());
            RejectionWatcher? rejections = null;
            sim.Watch(setup => rejections = new RejectionWatcher(setup, player));
            _rejections = rejections!; // !: Watch made it, or threw
            snapshot = new Snapshot(sim, Looks);
            snapshot.Build();
            Map.Apply(snapshot.Map);
            Snapshot = snapshot;
        }
        catch
        {
            snapshot?.Free();
            sim.Dispose();
            throw;
        }
    }

    /// <summary>A tick's real time at the data's speed: a second over its tick rate.</summary>
    public TimeSpan TickLength { get; }

    /// <summary>What the data's entries show: each template's <c>is</c> and colors.</summary>
    public ContentLooks Looks { get; }

    /// <summary>The sim as the last <see cref="Step"/> left it, or as the session found it.</summary>
    public Snapshot Snapshot { get; }

    /// <summary>
    /// The presenter's copy of the game's map (decision 506, "How the map gets there"): made from the first snapshot's
    /// whole map, and updated from each later snapshot's changes right after it's built, so it's the map as
    /// <see cref="Snapshot"/> has it. Every view reads it; the snapshot's map says what changed in the frame. Empty
    /// while the game shows no map.
    /// </summary>
    public ClientMap Map { get; } = new();

    /// <summary>The sim, for Loum's own code beside the session (its command envelope, its tests).</summary>
    internal Sim Sim => _sim;

    /// <summary>
    /// Runs <paramref name="ticks"/> ticks, then builds the snapshot once: its previous values are those of the tick
    /// before the last, its change lists cover every tick run. A frame calls it once, ticks or not: for 0 no tick
    /// runs, the snapshot keeps its values and only its change lists are emptied, since nothing changed in the frame.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The game's map recorded a change its door couldn't take (decision 506): the copy would drift from it, so every
    /// step after says so. The ticks ran as they would with no presenter.
    /// </exception>
    public void Step(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ticks == 0)
        {
            Snapshot.ClearChanges();
            Map.Apply(Snapshot.Map);
            return;
        }
        for (var t = 1; t < ticks; t++)
            _sim.Step();
        if (ticks > 1)
            Snapshot.TakePrevious();
        _sim.Step();
        Snapshot.Build();
        Map.Apply(Snapshot.Map);
    }

    /// <summary>The ticks run so far: 0 before the first. A command sent now runs on the next.</summary>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public long Tick
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _sim.Tick;
        }
    }

    /// <summary>
    /// Moves the commands of <see cref="Player"/>'s the sim refused since the last call into <paramref name="into"/>,
    /// as it refused them (#226): what a console answers its commands from, however many steps ran in between. The
    /// last <see cref="KeptRejections"/> are kept meanwhile, the oldest dropped first.
    /// </summary>
    internal void TakeRejections(List<CommandRejected> into) => _rejections.Take(into);

    /// <summary>
    /// Makes <paramref name="taker"/> the one taking the rejections, a session's <c>SimCommands</c>: a second would take
    /// what the first needs, and say "ran" of a refused command. Null lets another take them.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another takes them.</exception>
    internal void TakeRejectionsAs(object? taker)
    {
        if (taker is not null && _rejectionTaker is not null && !ReferenceEquals(taker, _rejectionTaker))
        {
            throw new InvalidOperationException(
                "This session's commands are in a console already: abandon those (SimCommands.Abandon) before making others"
            );
        }

        _rejectionTaker = taker;
    }

    /// <summary>How many rejections are kept until taken: with no console taking them, no more than this.</summary>
    internal const int KeptRejections = 1024;

    /// <summary>The player this presenter sends commands as: 0, the one player of a game on one machine.</summary>
    public int Player { get; }

    /// <summary>
    /// Sends one of the game's commands (decision 374, #104): the envelope (tick, player, sequence) stamped by the
    /// sim, for the next tick, as <see cref="Player"/>. It runs first in that tick; the sim checks it again then. A
    /// command names an entity by <see cref="Snapshot.IdOf"/> and a point in milli-tiles (<see cref="Space"/>).
    /// </summary>
    /// <returns>The command's sequence number for its player: what a rejection names.</returns>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A move order sent for a unit the snapshot holds, by its slot:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Send" lang="csharp"/>
    /// A rejection is read where the command was typed: the console says it, by the command's refusal.
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Rejection" lang="csharp"/>
    /// </example>
    public long Send<T>(in T command)
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sim.Send(Player, command).Sequence;
    }

#if LOUM_NAMES
    /// <summary>
    /// A unit's route, for a debug view (#111): dev builds only, absent from a release build, so a release presenter
    /// can't depend on it. <paramref name="waypoints"/> gets the waypoints the unit will walk to from where it stands,
    /// its next first and its goal last, each asked as the walk will ask it (decision 416's <c>next_waypoint</c>, a
    /// pure function), so asking changes nothing; nothing when it stands still. Between two steps, like
    /// <see cref="Send{T}"/>. A search a waypoint, so a few per walker: for a debug view's walkers once a tick, not
    /// every unit every frame.
    /// </summary>
    /// <param name="unit">The unit, by <see cref="Snapshot.IdOf"/>.</param>
    /// <param name="waypoints">Cleared, then filled: the game's point, a <c>Position</c> in milli-tiles for Messy.</param>
    /// <returns>False when the game walks no unit with that id: a unit gone, or one that doesn't move.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="waypoints"/> is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game gives routes of <typeparamref name="TPoint"/>.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public bool Route<TPoint>(SimId unit, List<TPoint> waypoints)
        where TPoint : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sim.Route(unit, waypoints);
    }

    /// <summary>
    /// The structure of the map's routes for the kind of movement at place <paramref name="kind"/>, for a debug view
    /// (decision 434): dev builds only. Read and kept by the view, and read again after the game edited its map
    /// (decision 432): it's the map's as it then is. Between two steps, like <see cref="Send{T}"/>.
    /// </summary>
    /// <returns>Null when the game's walk has no map, or no such kind.</returns>
    /// <exception cref="InvalidOperationException">No system of the game walks units on a map.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public MapStructure? Structure(int kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sim.Mapped(source =>
            source.Routes is { } map && (uint)kind < (uint)map.Kinds ? new MapStructure(map, kind) : null
        );
    }

    /// <summary>
    /// What crossing each tile of the map costs the route kind at place <paramref name="kind"/>, for a debug view of the
    /// costs (#111, decision 506): dev builds only. Read and kept by the view, and read again after the game edited its
    /// map (decision 432): it's the map's as it then is. Between two steps, like <see cref="Send{T}"/>.
    /// </summary>
    /// <returns>Null when the game's walk has no map, or no such kind.</returns>
    /// <exception cref="InvalidOperationException">No system of the game walks units on a map.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public MapCosts? Costs(int kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sim.Mapped(source =>
            source.Routes is { } map && (uint)kind < (uint)map.Kinds
                ? new MapCosts(source, map.Width, map.Height, kind)
                : null
        );
    }

    /// <summary>
    /// A unit's route through <paramref name="structure"/>, into <paramref name="chain"/>, for a debug view
    /// (decision 434): dev builds only. Where it stands, its next waypoint and the whole route from there to its
    /// goal, the portals it crosses or the box it was searched in (decision 447), and which pieces it reaches. A
    /// search and a leg for each piece crossed: for the
    /// selected unit when it moved, not every unit every frame. Asking changes nothing in the sim. Between two
    /// steps, like <see cref="Send{T}"/>.
    /// </summary>
    /// <param name="unit">The unit, by <see cref="Snapshot.IdOf"/>.</param>
    /// <param name="structure">The structure, of the unit's kind of movement or not: what it reaches is said for its own kind's pieces only.</param>
    /// <param name="chain">Cleared, then filled.</param>
    /// <returns>False when the game walks no unit with that id: <paramref name="chain"/> left empty.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game walks units on a map.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public bool Chain(SimId unit, MapStructure structure, MapChain chain)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(chain);
        ObjectDisposedException.ThrowIf(_disposed, this);
        chain.Clear();
        return _sim.Mapped(source =>
        {
            if (
                source.Routes is not { } map
                || !source.Walker(unit, out var kind, out var at, out var next, out var goal)
            )
            {
                return false;
            }
            chain.Points.Add((at.X, at.Y));
            if ((uint)kind >= (uint)map.Kinds || !map.Holds(at) || !map.Holds(next) || !map.Holds(goal))
                return true; // a kind the map hasn't, or off a map a load made smaller: it stands where it is
            if (next != at)
                chain.Points.Add((next.X, next.Y));
            if (next != goal)
            {
                var points = new MapPoint[64];
                var count = map.Route(kind, next, goal, points, out _);
                if (count > points.Length)
                {
                    points = new MapPoint[count];
                    count = map.Route(kind, next, goal, points, out _);
                }
                foreach (var point in points.AsSpan(0, count))
                    chain.Points.Add((point.X, point.Y));
            }
            if (kind != structure.Kind || !structure.Pieced)
                return true;
            // The box of the route drawn from its next waypoint, when that route is the box's search's (decision
            // 447): asked as Route was, so the same answer. None for the leg it walks now alone, whose answer was
            // asked from wherever it last asked, which the walk doesn't keep.
            if (next != goal && map is Mosaic mosaic && mosaic.Box(kind, next, goal) is { } box)
                chain.Box = new MapBox(box.Left, box.Top, box.Right, box.Bottom);
            // A portal is crossed between two turns of two pieces: its two sides are turns whichever way the route
            // goes on (loum_mosaic.h). The box's route crosses none, going from leaf to leaf, from the next waypoint
            // on. The leg walked now, to it, was answered from wherever the unit last asked: it crosses a portal
            // when it's a portal's step, from one of its sides to the other.
            for (var i = 1; i < chain.Points.Count; i++)
            {
                if (PieceAt(structure, chain.Points[i - 1]) == PieceAt(structure, chain.Points[i]))
                    continue;
                var walkedNow = i == 1 && next != at;
                if (chain.Box is null || (walkedNow && IsPortal(structure, chain.Points[0], chain.Points[1])))
                    chain.Crossings.Add(i);
                else if (!walkedNow)
                    break; // the box's route, past the leg walked now
            }
            for (var piece = 0; piece < structure.PieceCount; piece++)
            {
                var (x, y) = structure.Inside(piece);
                chain.Reached.Add(map.Reaches(kind, at, new MapPoint(x, y)));
            }
            return true;
        });
    }

    // True when the leaves of two points in milli-tiles are a portal's two, either way: a tile, or a sub-tile on a
    // tile a footprint cuts (m5b).
    private static bool IsPortal(MapStructure structure, (int X, int Y) one, (int X, int Y) other)
    {
        var (a, b) = (structure.LeafAt(one.X, one.Y), structure.LeafAt(other.X, other.Y));
        foreach (var portal in structure.Portals)
        {
            var (from, to) = (structure.LeafAt(portal.FromX, portal.FromY), structure.LeafAt(portal.ToX, portal.ToY));
            if ((from, to) == (a, b) || (from, to) == (b, a))
                return true;
        }
        return false;
    }

    // The piece of the leaf a point in milli-tiles is on.
    private static int PieceAt(MapStructure structure, (int X, int Y) point) => structure.PieceAt(point.X, point.Y);
#endif

    // The player's rejections until taken, the last KeptRejections: a watcher, so it changes nothing of the sim
    // (decision 406). A sim none of whose systems rejects has none to read.
    private sealed class RejectionWatcher(WatchSetup setup, int player) : IWatcher
    {
        private readonly WatchReader<CommandRejected>? _reader = setup.Publishes<CommandRejected>()
            ? setup.Events<CommandRejected>()
            : null;
        private readonly Queue<CommandRejected> _rejected = new(); // grown once, then reused: no allocation a tick

        public void Take(List<CommandRejected> into)
        {
            while (_rejected.TryDequeue(out var rejected))
                into.Add(rejected);
        }

        public void Watch(in Tick tick)
        {
            if (_reader is null)
                return;
            foreach (var rejected in _reader.Read())
            {
                if (rejected.Player != player)
                    continue;
                if (_rejected.Count == KeptRejections)
                    _rejected.Dequeue();
                _rejected.Enqueue(rejected);
            }
        }
    }

    /// <summary>Frees the snapshot's queries, then the sim.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Snapshot.Free();
        _sim.Dispose();
    }
}
