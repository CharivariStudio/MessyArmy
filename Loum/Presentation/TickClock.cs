namespace Loum.Presentation;

/// <summary>
/// A presenter's fixed-step clock: it adds up the frames' real time and says how many ticks to run, at the game's
/// speed. Make one from the session's <see cref="SimSession.TickLength"/>; each frame, pass
/// <see cref="Advance"/>'s ticks to <see cref="SimSession.Step"/>, then draw each value between its previous and
/// current one by <see cref="Alpha"/>. Real time never reaches the sim: it only decides when to step. In Godot, the
/// kit's <c>SimHost</c> keeps one.
/// </summary>
/// <remarks>#104.</remarks>
public sealed class TickClock
{
    private readonly long _tickLength; // in TimeSpan ticks
    private readonly int _most;
    private long _held;

    /// <summary>A clock with nothing held yet: its first ticks come once a tick's real time has passed.</summary>
    /// <param name="tickLength">
    /// A tick's real time: a second over the data's tick rate, the session's <see cref="SimSession.TickLength"/>.
    /// </param>
    /// <param name="most">
    /// The most ticks a frame runs: a frame slower than that many ticks drops the rest, so a slow machine slows the
    /// game down instead of stepping ever more each frame.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="tickLength"/> isn't positive, or <paramref name="most"/> is below 1.
    /// </exception>
    public TickClock(TimeSpan tickLength, int most = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tickLength, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        _tickLength = tickLength.Ticks;
        _most = most;
    }

    /// <summary>
    /// How far the frame is past the last tick, towards the next: 0 on it, nearly 1 just before the next. Draw a value
    /// at <c>Previous + (Current - Previous) * Alpha</c>, from its channel's <see cref="Channel{T}.Previous"/> and
    /// <see cref="Channel{T}.Current"/>.
    /// </summary>
    public float Alpha => (float)_held / _tickLength;

    /// <summary>
    /// Adds a frame's real time, and gives how many ticks to run now, at most the clock's most: 0 when the frame is
    /// shorter than what was left of a tick. Call it once a frame, and pass what it gives to
    /// <see cref="SimSession.Step"/>.
    /// </summary>
    /// <param name="frame">The real time since the last frame: Godot's <c>delta</c>.</param>
    /// <returns>How many ticks to run this frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is negative.</exception>
    public int Advance(TimeSpan frame)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frame, TimeSpan.Zero);
        _held += frame.Ticks;
        var ticks = _held / _tickLength;
        _held -= ticks * _tickLength;
        return (int)Math.Min(ticks, _most);
    }
}
