using Loum.Ecs;
using Loum.Values;

namespace Loum.Authoring;

/// <summary>
/// A stat (decisions 276, 284, 296 and 304): a number with at most two decimals, starting at
/// <c>start</c>, kept within <c>min</c> (0 unless written) and <c>max</c> (no top unless written),
/// losing <c>decay</c>. Its bounds are fixed unless <c>fixed: false</c>: modifiers move its limits
/// within them only. Every stat is named, declared by a named trait under <c>stats:</c>, <c>hunger:
/// { stats: { value: { start: 100, max: 100 } } }</c>, keyed <c>hunger.value</c> (decision 304); a
/// level tuning the trait writes the same, <c>hunger: { stats: { value: { decay: ... } } }</c>,
/// merged field by field (decision 278). Its <c>margin</c> and <c>zones</c> split it (decision 286),
/// written in its definition only. An entry's own <c>stats:</c> comes with its first user
/// (decision 296).
/// </summary>
[TraitData("stats", KeyedBy = "stat", On = [typeof(TraitEntry)])]
public partial struct StatData
{
    /// <summary>Where each unit's value starts, within its bounds.</summary>
    [Decimal(Min = -BoundWritten, Max = BoundWritten)]
    public long Start;

    /// <summary>The lowest the value goes: 0 unless written.</summary>
    [Decimal(Min = -BoundWritten, Max = BoundWritten)]
    public long? Min;

    /// <summary>The highest the value goes: no top unless written (as far as a stat holds, decision 151).</summary>
    [Decimal(Min = -BoundWritten, Max = BoundWritten)]
    public long? Max;

    /// <summary>How fast the value goes down, `{ amount, every }`; never without it.</summary>
    [Rate(UnitKind.Decimal, Min = 0, Exclusive = true)]
    public Rate? Decay;

    /// <summary>
    /// False to let modifiers move its <c>min</c> and <c>max</c> freely (a mana pool an item raises);
    /// true unless written, modifiers moving them within the written bounds only (decision 284).
    /// </summary>
    public bool? Fixed;

    /// <summary>
    /// How far below a zone's bound a unit goes back down: up a zone at the bound, down only this
    /// much below it, so a value at a bound doesn't flicker. None without it; written with its zones.
    /// </summary>
    [Decimal(Min = 0, Max = BoundWritten)]
    public long? Margin;

    /// <summary>
    /// Each zone's lower bound, the first at the stat's minimum, each above the one before
    /// (decision 286): what the data set leaves of <c>zones</c> once each zone's trait is an entry
    /// of its own (decision 180). Written in the stat's definition, never in a tune (decision 304).
    /// </summary>
    [Decimal(Min = -BoundWritten, Max = BoundWritten)]
    public NameMap? Zones;

    /// <summary>A zone's bound, beside its trait's block (decision 180): <c>starving: { from: 0, ... }</c>.</summary>
    internal const string From = "from";

    /// <summary>The farthest a stat's number goes either way, as written: <see cref="Limits.Bound"/> over 100.</summary>
    internal const long BoundWritten = Limits.Bound / 100;

    /// <summary>The trait's shape, for Loum's own code.</summary>
    internal static TraitShape Trait => Of<StatData>();

    /// <summary>A field's bit in a value's mark of the fields it writes (decision 292), by its member.</summary>
    internal static ulong Bit(string member)
    {
        var fields = Trait.Fields;
        for (var f = 0; f < fields.Count; f++)
        {
            if (fields[f].Member == member)
                return 1UL << f;
        }
        throw new ArgumentException($"StatData has no field {member}.", nameof(member));
    }

    /// <summary>A field's key in the data, by its member: <c>FieldName(nameof(Zones))</c> is <c>zones</c>.</summary>
    internal static string FieldName(string member) =>
        Trait.Fields.AsValueEnumerable().First(field => field.Member == member).Name;

    private static TraitShape<T> Of<T>()
        where T : struct, ITraitData<T> => T.Shape;

    /// <summary>A stat's limits (decision 284): the bounds it has unless it writes them, the decay it has unless it decays.</summary>
    internal static Limits LimitsOf(in StatData stat) =>
        new(stat.Min ?? 0, stat.Max ?? Limits.Bound, stat.Decay ?? Rate.Never, stat.Fixed ?? true);

    private static void Bake(in StatData stat, TraitBake bake) => bake.SetStat(stat.Start, LimitsOf(stat));
}
