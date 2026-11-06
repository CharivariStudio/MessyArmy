namespace Loum.Authoring;

/// <summary>How a template's average counts what's below it (decisions 313 and 315).</summary>
public enum AverageBy
{
    /// <summary>Each template directly below counts once, a unit type averaging its units: the default.</summary>
    Templates,

    /// <summary>Every unit below counts once.</summary>
    Units,
}

/// <summary>
/// One average (decisions 310, 313 to 315 and 317), a line of Loum's <c>average</c> trait, written
/// in a type's <c>shared</c> block: <c>average: [ happiness.value, { stat: hunger.value, by: units } ]</c>.
/// It gives the type, and every template below it, the stat's average, read and never written
/// (decision 312), its zones the stat's own: <c>has: furious, scope: faction</c>. A level below
/// writing its own line counts its way. In e1-0b it comes from a <c>shared</c> block, fixed at load
/// (decision 328); a stat with no zones waits for its reader (decision 330).
/// </summary>
[TraitData("average", Lines = true, Sharing = Sharing.Yes)]
public partial struct AverageData
{
    /// <summary>The stat averaged, by its value (decision 322).</summary>
    public Stat Stat;

    /// <summary>How it counts: each template below once, unless written <c>by: units</c>.</summary>
    public AverageBy? By;

    /// <summary>The trait's shape, for Loum's own code.</summary>
    internal static TraitShape<AverageData> Trait => Of<AverageData>();

    private static TraitShape<T> Of<T>()
        where T : struct, ITraitData<T> => T.Shape;
}

/// <summary>
/// One source of a template's average (decisions 314, 315, 317 and 328): a line on a level of its
/// chain, <see cref="Level"/>, the template itself or one above. Held from load when
/// <see cref="Trait"/> is -1 and <see cref="Rule"/> null; else while that level's type holds the
/// named trait <see cref="Trait"/> carrying it, or while its <c>while</c> <see cref="Rule"/> holds
/// there (a grant's line). <see cref="By"/> is the line's own way, which counts on its own level only.
/// </summary>
internal readonly record struct AverageSource(
    (Type Section, int Index) Level,
    int Trait,
    WhileRule? Rule,
    AverageBy? By,
    bool Own
)
{
    /// <summary>True for a line held from load.</summary>
    public bool Static => Trait < 0 && Rule is null;
}

/// <summary>
/// A template's average of one stat (decisions 313 to 315): how it counts while its sources are
/// those from load (<see cref="By"/>), and every source, its own level's first, so a source gained
/// in play can say how it counts then.
/// </summary>
internal sealed record AverageEntry(int Stat, AverageBy By, IReadOnlyList<AverageSource> Sources)
{
    /// <summary>True when a source is held from load: the average always is.</summary>
    public bool Static => Sources.AsValueEnumerable().Any(static s => s.Static);
}
