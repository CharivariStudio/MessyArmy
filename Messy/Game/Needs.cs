using Loum.Ecs;
using Loum.Values;

namespace Messy.Game;

/// <summary>A unit's value of one need, <c>(NeedValue, hunger)</c>, in basis points (10,000 is 100 %): its own, changing.</summary>
[State]
public struct NeedValue
{
    /// <summary>From <see cref="NeedLimits.Min"/> to <see cref="NeedLimits.Max"/>.</summary>
    public long Value;
}

/// <summary>A need's limits and decay, <c>(NeedLimits, hunger)</c>, from the data: on the unit's prefab, shared by its units.</summary>
[SharedTrait]
public struct NeedLimits
{
    /// <summary>The lowest value, in basis points.</summary>
    public long Min;

    /// <summary>The highest value, in basis points.</summary>
    public long Max;

    /// <summary>How fast the value goes down; <see cref="Rate.Never"/> for a need that doesn't.</summary>
    public Rate Decay;
}
