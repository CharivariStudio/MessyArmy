using Loum.Presentation;

namespace Loum.TestSupport;

/// <summary>
/// A test's doors to a session's snapshot handed between two threads (mode B, decision 517 as amended, #401), for any
/// game: the sim's thread runs a tick and publishes, the presenter's takes the newest buffer at its frame. There is no
/// worker yet (#402): a test drives both sides, from one thread or two.
/// </summary>
public static class SnapshotBuffersKit
{
    /// <summary>
    /// Starts mode B on <paramref name="session"/>, between two ticks on the sim's thread: from then on its snapshot is
    /// published by <see cref="Tick"/> and read after a <see cref="Take"/>, and the session's own steps are refused.
    /// </summary>
    public static void Start(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.Snapshot.StartBuffers();
    }

    /// <summary>
    /// On the sim's thread: runs one tick of <paramref name="session"/>'s sim, its relay's commands first, then
    /// publishes the snapshot, stamped with <paramref name="due"/>, when its tick was due.
    /// </summary>
    public static void Tick(SimSession session, long due = 0)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.PublishTick(due);
    }

    /// <summary>
    /// On the presenter's thread: takes the newest snapshot published, or empties the change lists and moments when
    /// none is new. True when it took one.
    /// </summary>
    public static bool Take(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Snapshot.Take();
    }

    /// <summary>The tick of the snapshot the frame reads.</summary>
    public static long Taken(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Snapshot.Tick;
    }

    /// <summary>When the tick of the snapshot taken was due, as <see cref="Tick"/> was given it.</summary>
    public static long Due(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Snapshot.Due;
    }

    /// <summary>The number of the last command the sim had taken for the session's player at the snapshot taken.</summary>
    public static long Sequence(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Snapshot.Sequence;
    }

    /// <summary>
    /// Has <paramref name="filled"/> called on the sim's thread each time a buffer is filled, before it's handed over:
    /// where a take forces the race the tick stamps are there for. Null for none.
    /// </summary>
    public static void OnFilled(SimSession session, Action? filled)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.Snapshot.Writer.Filled = filled;
    }
}
