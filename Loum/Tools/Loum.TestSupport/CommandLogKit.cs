using Loum.Core;

namespace Loum.TestSupport;

/// <summary>A test's doors to a sim's command log (decision 414, #304), for any game.</summary>
public static class CommandLogKit
{
    /// <summary>
    /// Makes room in <paramref name="sim"/>'s command log for <paramref name="commands"/> more commands of each kind its
    /// systems handle: so an allocation test's ticks log their commands without the log growing, which is all logging
    /// allocates.
    /// </summary>
    public static void Reserve(Sim sim, int commands)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentOutOfRangeException.ThrowIfNegative(commands);
        sim.CommandLog.Reserve(commands);
    }

    /// <summary>How many commands <paramref name="sim"/>'s log holds that ran.</summary>
    public static int Count(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.CommandLog.Count;
    }

    /// <summary>The tick <paramref name="sim"/>'s history starts after: 0 from its start, a load's tick from a save that held no log.</summary>
    public static long From(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.CommandLog.From;
    }
}
