using System.Globalization;

namespace Loum.Presentation;

/// <summary>
/// A moment of the game, the time its sim has run, as <see cref="Snapshot.Time"/> gives it: read it as a
/// <see cref="TimeSpan"/> (<see cref="Elapsed"/>) or in <see cref="Seconds"/>, to show a clock or time an animation.
/// It has no conversion to or from a number of ticks, so a presenter never converts ticks by hand. Two compare by
/// their time.
/// </summary>
/// <remarks>"Presenter layers" and "Presenters" in Docs/Architecture.md.</remarks>
public readonly struct SimTime : IEquatable<SimTime>, IComparable<SimTime>
{
    private readonly long _ticks;
    private readonly int _perSecond;

    /// <summary>The moment after <paramref name="ticks"/> ticks at <paramref name="perSecond"/> a second: Loum's to make.</summary>
    internal SimTime(long ticks, int perSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perSecond);
        _ticks = ticks;
        _perSecond = perSecond;
    }

    /// <summary>The ticks run, for Loum's own code: a presenter reads <see cref="Elapsed"/>.</summary>
    internal long Ticks => _ticks;

    /// <summary>
    /// The game's time since it started, at the data's speed: the ticks run times a tick's length. Zero for the
    /// default value.
    /// </summary>
    public TimeSpan Elapsed =>
        _perSecond == 0
            ? TimeSpan.Zero
            : TimeSpan.FromTicks((long)((Int128)_ticks * TimeSpan.TicksPerSecond / _perSecond));

    /// <summary>The game's time since it started, in seconds, as <see cref="Elapsed"/> is.</summary>
    public double Seconds => _perSecond == 0 ? 0 : (double)_ticks / _perSecond;

    /// <summary>Whether <paramref name="other"/> is the same moment, whatever each one's tick rate.</summary>
    /// <param name="other">The moment to compare with.</param>
    public bool Equals(SimTime other) => CompareTo(other) == 0;

    /// <summary>Whether <paramref name="obj"/> is a <see cref="SimTime"/> of the same moment.</summary>
    /// <param name="obj">The object to compare with.</param>
    public override bool Equals(object? obj) => obj is SimTime other && Equals(other);

    /// <summary>A hash of the moment's time, the same for two equal moments.</summary>
    public override int GetHashCode() => Elapsed.GetHashCode();

    /// <summary>
    /// Compares the two moments' times, whatever each one's tick rate: below 0 when this one is earlier, 0 when they're
    /// the same, above 0 when it's later.
    /// </summary>
    /// <param name="other">The moment to compare with.</param>
    public int CompareTo(SimTime other) =>
        ((Int128)_ticks * Math.Max(other._perSecond, 1)).CompareTo((Int128)other._ticks * Math.Max(_perSecond, 1));

    /// <summary>The time, as <see cref="TimeSpan"/> writes it in its constant form: <c>00:01:30.5000000</c>.</summary>
    public override string ToString() => Elapsed.ToString("c", CultureInfo.InvariantCulture);

    /// <summary>Whether the two are the same moment.</summary>
    /// <param name="left">One moment.</param>
    /// <param name="right">The other.</param>
    public static bool operator ==(SimTime left, SimTime right) => left.Equals(right);

    /// <summary>Whether the two are different moments.</summary>
    /// <param name="left">One moment.</param>
    /// <param name="right">The other.</param>
    public static bool operator !=(SimTime left, SimTime right) => !left.Equals(right);

    /// <summary>Whether <paramref name="left"/> is earlier than <paramref name="right"/>.</summary>
    /// <param name="left">The moment asked about.</param>
    /// <param name="right">The moment it's compared with.</param>
    public static bool operator <(SimTime left, SimTime right) => left.CompareTo(right) < 0;

    /// <summary>Whether <paramref name="left"/> is later than <paramref name="right"/>.</summary>
    /// <param name="left">The moment asked about.</param>
    /// <param name="right">The moment it's compared with.</param>
    public static bool operator >(SimTime left, SimTime right) => left.CompareTo(right) > 0;

    /// <summary>Whether <paramref name="left"/> is earlier than <paramref name="right"/>, or the same.</summary>
    /// <param name="left">The moment asked about.</param>
    /// <param name="right">The moment it's compared with.</param>
    public static bool operator <=(SimTime left, SimTime right) => left.CompareTo(right) <= 0;

    /// <summary>Whether <paramref name="left"/> is later than <paramref name="right"/>, or the same.</summary>
    /// <param name="left">The moment asked about.</param>
    /// <param name="right">The moment it's compared with.</param>
    public static bool operator >=(SimTime left, SimTime right) => left.CompareTo(right) >= 0;
}
