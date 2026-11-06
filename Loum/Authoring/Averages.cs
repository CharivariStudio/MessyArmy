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
