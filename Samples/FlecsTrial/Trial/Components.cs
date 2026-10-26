namespace Messy.FlecsTrial;

// Components are plain data. Stats and modifiers are pairs whose target is a stat entity created
// from GD.yaml at runtime: (StatV, needs.hunger), (Mod, combatant.attack). One C# type, any number
// of data-defined stats.

/// <summary>A stat's current value, owned by each instance (copied from its unit prefab).</summary>
public struct StatV
{
    public long Raw, Min, Max;
    public byte Gauge;
}

/// <summary>The summed flat and percent modifiers a host puts on one stat. Shared through IsA.</summary>
public struct Mod
{
    public long Flat, Percent;
}

/// <summary>Our own stable id: creation order, never recycled. Flecs ids are recycled.</summary>
public struct SimId
{
    public int Value;
}

/// <summary>Which unit def an instance comes from (index into GameDefs.Units).</summary>
public struct UnitRef
{
    public ushort Index;
}

public struct Pos
{
    public int X, Y;
}

/// <summary>Where a unit is walking to.</summary>
public struct Goal
{
    public int X, Y;
}

public struct Food
{
    public int Nutrition;
}

public struct Building
{
}

/// <summary>Relation: (WorksAt, building). Removed from workers when the building is deleted.</summary>
public struct WorksAt
{
}
