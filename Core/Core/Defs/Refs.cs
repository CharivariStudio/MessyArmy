namespace Messy.Core.Defs;

/// <summary>
/// Baked definitions: what Core reads from GD.yaml, in integer sim units. They are immutable and
/// shared; runtime traits are created per entity from them. Ids are indexes into
/// <see cref="GameDefs"/>, in file order.
/// </summary>
public readonly record struct Id<T>(ushort Index) where T : Def
{
    public override string ToString() => $"{typeof(T).Name}#{Index}";
}

/// <summary>The sections an `is` chain id can come from.</summary>
public enum DefKind : byte
{
    Family,
    Faction,
    Unit,
    Category,
    Resource,
}

/// <summary>An id read from an `is` list: a family, faction, unit, category or resource.</summary>
public readonly record struct ChainRef(DefKind Kind, ushort Index);

/// <summary>A level of a state: the state and the level's position in it.</summary>
public readonly record struct LevelRef(ushort State, byte Level);

/// <summary>A stat path, `trait.field` (needs.hunger, combatant.attack). Bound to a stat at runtime.</summary>
public readonly record struct StatPath(string Trait, string Field)
{
    public bool IsNeed => Trait == "needs";

    public override string ToString() => $"{Trait}.{Field}";
}

/// <summary>A number, or a random value in [Min, Max] (inclusive). Fixed when Min == Max.</summary>
public readonly record struct Amount(long Min, long Max)
{
    public static Amount Fixed(long value) => new(value, value);

    public bool IsFixed => Min == Max;
}

/// <summary>`Amount` once every `EveryTicks` ticks.</summary>
public readonly record struct RateDef(long Amount, int EveryTicks);

/// <summary>A `{ min, max }` range of ticks.</summary>
public readonly record struct TickRange(int Min, int Max);

/// <summary>A resource or a map object (producer outputs, `drop`).</summary>
public readonly record struct ThingRef(bool IsMapObject, ushort Index);

/// <summary>A resource or a category (`deliver` goals).</summary>
public readonly record struct ResourceOrCategory(bool IsCategory, ushort Index);
