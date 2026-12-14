namespace Loum.Presentation;

/// <summary>
/// Which thread a session runs its sim on, chosen as the session starts, the last argument of
/// <see cref="SimSession"/>'s constructor. The views read the same snapshot, send the same commands and ask the same
/// queries either way.
/// </summary>
/// <remarks>
/// Decision 517, amended: run modes A (<see cref="Caller"/>) and B (<see cref="Worker"/>), built in #402, the choice of
/// a constructor parameter its decision B2-3.
/// </remarks>
public enum SimThread
{
    /// <summary>
    /// The sim runs on the thread that made the session, the engine's main thread: each <see cref="SimSession.Step"/>
    /// runs the ticks it's given, the frame waiting for them, and an answer comes in the frame it's asked. The default,
    /// and the simplest while a tick takes a small part of a frame.
    /// </summary>
    Caller,

    /// <summary>
    /// The sim runs on a thread of its own, ticking on its own clock at the data's rate: a frame never waits for a tick
    /// and a tick never waits for a frame, so a tick may take longer than a frame without the game stuttering. The
    /// session's step takes what the sim has published, an answer comes by a later frame, and a command reaches the sim
    /// as soon as it's sent. Choose it for a sim whose ticks take a good part of a frame, a large map's.
    /// </summary>
    Worker,
}
