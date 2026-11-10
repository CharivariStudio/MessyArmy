using System.Globalization;

namespace Loum.Presentation;

/// <summary>
/// A moment of the sim, in presenter units ("Presenter layers", "Presenters" in Docs/Architecture.md): a presenter
/// reads it as a <see cref="TimeSpan"/> or seconds, never as an <c>int</c> of ticks, so it never converts ticks by
/// hand. It has no conversion to or from a number.
/// </summary>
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

    /// <summary>The sim's time since its tick 0.</summary>
    public TimeSpan Elapsed =>
        _perSecond == 0
            ? TimeSpan.Zero
            : TimeSpan.FromTicks((long)((Int128)_ticks * TimeSpan.TicksPerSecond / _perSecond));

    /// <summary>The sim's time since its tick 0, in seconds.</summary>
    public double Seconds => _perSecond == 0 ? 0 : (double)_ticks / _perSecond;

    /// <inheritdoc/>
    public bool Equals(SimTime other) => CompareTo(other) == 0;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SimTime other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Elapsed.GetHashCode();

    /// <summary>Compares the two moments' times, whatever each one's tick rate.</summary>
    public int CompareTo(SimTime other) =>
        ((Int128)_ticks * Math.Max(other._perSecond, 1)).CompareTo((Int128)other._ticks * Math.Max(_perSecond, 1));

    /// <summary>The time, as <see cref="TimeSpan"/> writes it.</summary>
    public override string ToString() => Elapsed.ToString("c", CultureInfo.InvariantCulture);

    /// <summary>The same moment.</summary>
    public static bool operator ==(SimTime left, SimTime right) => left.Equals(right);

    /// <summary>Two moments apart.</summary>
    public static bool operator !=(SimTime left, SimTime right) => !left.Equals(right);

    /// <summary>An earlier moment.</summary>
    public static bool operator <(SimTime left, SimTime right) => left.CompareTo(right) < 0;

    /// <summary>A later moment.</summary>
    public static bool operator >(SimTime left, SimTime right) => left.CompareTo(right) > 0;

    /// <summary>An earlier moment, or the same.</summary>
    public static bool operator <=(SimTime left, SimTime right) => left.CompareTo(right) <= 0;

    /// <summary>A later moment, or the same.</summary>
    public static bool operator >=(SimTime left, SimTime right) => left.CompareTo(right) >= 0;
}
