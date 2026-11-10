namespace Loum.Presentation;

/// <summary>
/// A presenter's fixed-step clock (#104): the frame's real time added up, and as many ticks taken from it as it
/// holds, at the data's tick rate. What's left between two ticks is <see cref="Alpha"/>, how far the frame is from
/// the last tick to the next, for interpolation. Real time never reaches the sim: it only decides when to step.
/// </summary>
public sealed class TickClock
{
    private readonly long _tickLength; // in TimeSpan ticks
    private readonly int _most;
    private long _held;

    /// <summary>A clock with nothing held yet: its first ticks come once a tick's real time has passed.</summary>
    /// <param name="tickLength">A tick's real time: a second over the data's tick rate.</param>
    /// <param name="most">
    /// The most ticks a frame runs: a frame slower than that many ticks drops the rest, so a slow machine slows the
    /// game down instead of stepping ever more each frame.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">The length isn't positive, or the most is below 1.</exception>
    public TickClock(TimeSpan tickLength, int most = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tickLength, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        _tickLength = tickLength.Ticks;
        _most = most;
    }

    /// <summary>
    /// How far the frame is past the last tick, towards the next: 0 on it, nearly 1 just before the next. A presenter
    /// draws a value at <c>Previous + (Current - Previous) * Alpha</c>.
    /// </summary>
    public float Alpha => (float)_held / _tickLength;

    /// <summary>Adds a frame's real time, and gives how many ticks to run now, at most the clock's most.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The time is negative.</exception>
    public int Advance(TimeSpan frame)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frame, TimeSpan.Zero);
        _held += frame.Ticks;
        var ticks = _held / _tickLength;
        _held -= ticks * _tickLength;
        return (int)Math.Min(ticks, _most);
    }
}
