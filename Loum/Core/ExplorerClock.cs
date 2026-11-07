namespace Loum.Core;

/// <summary>
/// The clock Flecs' statistics' windows and timers turn on while a sim serves the Explorer
/// (decisions 364 and 372). Ticks per second and a tick's time are measured on the wall clock
/// either way; nothing of the sim reads this clock.
/// </summary>
public enum ExplorerClock
{
    /// <summary>Real time: a "1 s" window is a real second, whatever speed the sim runs at.</summary>
    Wall,

    /// <summary>The sim's time: a "1 min" window is a minute of ticks, 1200 at 20 a second.</summary>
    Sim,
}
