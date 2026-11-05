using Loum.Ecs;
using Loum.Values;

namespace Loum.Authoring;

/// <summary>
/// A stat (decisions 276, 284, 296 and 297): a number with at most two decimals, starting at
/// <c>start</c>, kept within <c>min</c> (0 unless written) and <c>max</c> (no top unless written),
/// losing <c>decay</c>. Its bounds are fixed unless <c>fixed: false</c>: modifiers move its limits
/// within them only. Loum's own word, keyed by the stat's name: a named trait's <c>stat:</c> is its
/// value under the trait's key, <c>hunger</c>, and a level tuning the trait writes the same,
/// merged field by field (decision 278). Not written by its own key yet: an entry's <c>stats:</c>
/// comes with its first user (decision 296).
/// </summary>
[Word("stats", KeyedBy = "stat", On = [typeof(TraitEntry)])]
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

    /// <summary>The farthest a stat's number goes either way, as written: <see cref="Limits.Bound"/> over 100.</summary>
    internal const long BoundWritten = Limits.Bound / 100;

    /// <summary>The word's shape, for Loum's own code.</summary>
    internal static WordShape Word => Of<StatData>();

    /// <summary>A field's bit in a value's mark of the fields it writes (decision 292), by its member.</summary>
    internal static ulong Bit(string member)
    {
        var fields = Word.Fields;
        for (var f = 0; f < fields.Count; f++)
        {
            if (fields[f].Member == member)
                return 1UL << f;
        }
        throw new ArgumentException($"StatData has no field {member}.", nameof(member));
    }

    private static WordShape<T> Of<T>()
        where T : struct, IWordData<T> => T.Shape;

    // Decision 284: the bounds a stat has unless it writes them, the decay it has unless it decays.
    private static void Bake(in StatData stat, WordBake bake) =>
        bake.SetStat(
            stat.Start,
            new Limits(stat.Min ?? 0, stat.Max ?? Limits.Bound, stat.Decay ?? Rate.Never, stat.Fixed ?? true)
        );
}
