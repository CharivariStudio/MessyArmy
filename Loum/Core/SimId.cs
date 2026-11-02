using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// An entity's stable id (decision 139): given by the sim at spawn, in spawn order, from 1, never
/// reused; the same on every machine, build and save, unlike its Flecs id (D6). What a sort breaks
/// ties by (D5) and what a save writes. Only the sim makes one: a system reads it, never writes it.
/// </summary>
[State]
public readonly record struct SimId : IComparable<SimId>
{
    internal SimId(long value) => Value = value;

    /// <summary>From 1; <c>default</c>, 0, is no entity.</summary>
    public long Value { get; }

    /// <summary>Spawn order: the earlier spawn first.</summary>
    public int CompareTo(SimId other) => Value.CompareTo(other.Value);

    /// <summary>Spawned before.</summary>
    public static bool operator <(SimId left, SimId right) => left.Value < right.Value;

    /// <summary>Spawned before, or the same.</summary>
    public static bool operator <=(SimId left, SimId right) => left.Value <= right.Value;

    /// <summary>Spawned after.</summary>
    public static bool operator >(SimId left, SimId right) => left.Value > right.Value;

    /// <summary>Spawned after, or the same.</summary>
    public static bool operator >=(SimId left, SimId right) => left.Value >= right.Value;
}
