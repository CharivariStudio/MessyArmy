using Loum.Core;
using Loum.Presentation;

namespace Loum.TestSupport;

/// <summary>
/// A test's doors to a session whose sim runs on a worker (mode B, decision 517 as amended, #402), for any game: wait
/// for the worker to carry out what was sent, asked and stepped, read the sim on its thread, and count what the worker
/// allocated.
/// </summary>
public static class SimWorkerKit
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Waits until <paramref name="session"/>'s worker has carried out every order and run every tick asked, then takes
    /// its snapshot and answers as a step does.
    /// </summary>
    public static void Settle(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.Settle(Patience);
    }

    /// <summary>
    /// <paramref name="read"/>'s result, read from <paramref name="session"/>'s sim on its own thread, between two ticks:
    /// its checksum, say.
    /// </summary>
    public static T OnSim<T>(SimSession session, Func<Sim, T> read)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(read);
        return session.OnSim(read);
    }

    /// <summary>
    /// Whether <paramref name="session"/>'s worker has carried out every order and run every tick asked, taking
    /// nothing: the next step takes what it gave. A test waits on it where a settle's own take would be in the way.
    /// </summary>
    public static bool CarriedAll(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.CarriedAll();
    }

    /// <summary>The worker's thread, once the session's first step started it; null before.</summary>
    public static Thread? WorkerThread(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.WorkerThread;
    }

    /// <summary>
    /// The managed bytes the worker's thread had allocated as it last gave work back: two readings, each after a
    /// <see cref="Settle"/>, tell what it allocated between.
    /// </summary>
    public static long WorkerAllocated(SimSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.WorkerAllocated;
    }
}
