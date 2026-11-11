using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A presenter's hold on one sim (#104, "Presenter layers" in Docs/Architecture.md): it steps the sim, builds the
/// snapshot after a frame's steps, and hands out what a presenter reads (<see cref="Snapshot"/>, <see cref="Looks"/>).
/// It owns the sim, which a presenter only passes to it, never uses: the presenter profile refuses
/// <c>Loum.Core</c>'s members. One thread, the sim's.
/// </summary>
public sealed class SimSession : IDisposable
{
    private readonly Sim _sim;
    private bool _disposed;

    /// <summary>
    /// A session on <paramref name="sim"/>, which it now owns, with the snapshot of its current tick built. If that
    /// fails, the sim is disposed and the exception goes on: it's owned either way.
    /// </summary>
    /// <param name="sim">A sim with the game's systems added, before or after its first step.</param>
    /// <param name="player">The player it sends commands as: 0 for the one player of a game on one machine.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sim"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> is negative: the sim is disposed.</exception>
    public SimSession(Sim sim, int player = 0)
    {
        ArgumentNullException.ThrowIfNull(sim);
        _sim = sim;
        Snapshot? snapshot = null;
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegative(player);
            Player = player;
            var data = sim.Content.Data;
            TickLength = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / data.TicksPerSecond);
            Looks = new ContentLooks(data, sim.Content.Prefabs());
            snapshot = new Snapshot(sim, Looks);
            snapshot.Build();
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

    /// <summary>The sim, for Loum's own code beside the session (its command envelope, its tests).</summary>
    internal Sim Sim => _sim;

    /// <summary>
    /// Runs <paramref name="ticks"/> ticks, then builds the snapshot once: its previous values are those of the tick
    /// before the last, its change lists cover every tick run. A frame calls it once, ticks or not: for 0 no tick
    /// runs, the snapshot keeps its values and only its change lists are emptied, since nothing changed in the frame.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public void Step(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ticks == 0)
        {
            Snapshot.ClearChanges();
            return;
        }
        for (var t = 1; t < ticks; t++)
            _sim.Step();
        if (ticks > 1)
            Snapshot.TakePrevious();
        _sim.Step();
        Snapshot.Build();
    }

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
#endif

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
