using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>A stat path interned to a number, for fast lookups.</summary>
public readonly record struct StatId(int Value);

/// <summary>Interns stat paths. One per world, so ids are stable for a run.</summary>
public sealed class StatRegistry
{
    private readonly Dictionary<StatPath, StatId> _ids = new();
    private readonly List<StatPath> _paths = new();

    public StatId this[StatPath path]
    {
        get
        {
            if (_ids.TryGetValue(path, out var id)) return id;
            id = new StatId(_paths.Count);
            _ids[path] = id;
            _paths.Add(path);
            return id;
        }
    }

    public StatId this[string trait, string field] => this[new StatPath(trait, field)];

    public StatPath PathOf(StatId id) => _paths[id.Value];
}

public enum ModifierOrigin : byte
{
    /// <summary>Authored in a `modifiers` trait.</summary>
    Def,

    /// <summary>Added by an `add: Modifier` effect; permanent.</summary>
    Effect,

    /// <summary>Granted by a `while` or an `aura`; removed with the grant.</summary>
    Grant,
}

/// <summary>Who added a modifier, so it can be removed without touching the others.</summary>
public readonly record struct ModifierSource(ModifierOrigin Origin, int Id);

public readonly record struct Modifier(StatId Stat, long Flat, int Percent, ModifierSource Source);

/// <summary>
/// The modifiers attached to one host. They apply to the host and to every host below it in the
/// chain: a faction's modifiers reach all its units, present and future.
/// </summary>
public sealed class ModifierSet
{
    private readonly List<Modifier> _items = new();

    public IReadOnlyList<Modifier> Items => _items;

    public void Add(Modifier modifier) => _items.Add(modifier);

    /// <summary>Removes every modifier from `source`; returns how many.</summary>
    public int RemoveFrom(ModifierSource source) => _items.RemoveAll(m => m.Source == source);

    public void Sum(StatId stat, ref long flat, ref long percent)
    {
        foreach (var m in _items)
        {
            if (m.Stat != stat) continue;
            flat += m.Flat;
            percent += m.Percent;
        }
    }
}

/// <summary>The stacking rule from the GD.yaml header.</summary>
public static class Stacking
{
    /// <summary>
    /// (base + sum of flat) * (100 + sum of percent) / 100. Flats and percents are summed first,
    /// so order never matters; the percent sum is clamped to >= -100; the division truncates
    /// toward zero.
    /// </summary>
    public static long Apply(long value, long flat, long percent)
    {
        if (percent < -100) percent = -100;
        return (value + flat) * (100 + percent) / 100;
    }
}

/// <summary>
/// One stat of an entity. `Raw` is the base for an attribute (attack) or the current value for a
/// gauge (needs, health), which moves on its own and stays within [Min, Max].
/// </summary>
public sealed class StatValue
{
    public StatValue(long raw, bool isGauge, long min, long max)
    {
        IsGauge = isGauge;
        Min = min;
        Max = max;
        Raw = isGauge ? Math.Clamp(raw, min, max) : raw;
    }

    public long Raw { get; private set; }
    public bool IsGauge { get; }
    public long Min { get; }
    public long Max { get; }

    public void Set(long value) => Raw = IsGauge ? Math.Clamp(value, Min, Max) : value;

    public void Change(long delta) => Set(Raw + delta);
}
