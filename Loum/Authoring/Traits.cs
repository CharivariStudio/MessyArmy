namespace Loum.Authoring;

/// <summary>
/// A named trait (decisions 154, 165 and 167): a bundle of words, defined once and used anywhere
/// with <c>include</c>. Loum's own section, written flat: <c>traits: { types: { glutton: { look:
/// {...}, include: [big_appetite], modifiers: [...] } } }</c>, its words beside its <c>look</c>. A
/// trait may carry a stat of its own, named like it (decisions 277 and 297), <c>hunger: { stat:
/// { start: 100, max: 100 }, margin: 2, zones: { starving: { from: 0, ... }, fed: { from: 50 } } }</c>:
/// its zones (decision 286), each a trait of its own (decision 180), split it, a unit in one zone
/// at a time.
/// </summary>
[Section("traits")]
public partial struct TraitEntry
{
    /// <summary>The section's shape, for Loum's own code.</summary>
    internal static SectionShape Section => Of<TraitEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>Its words, and the traits it includes: read from the entry itself, not from a `traits:` key.</summary>
    public Words Traits;

    /// <summary>
    /// How far below a zone's bound a unit goes back down: up a zone at the bound, down only this
    /// much below it, so a value at a bound doesn't flicker. None without it.
    /// </summary>
    [Decimal(Min = 0, Max = StatData.BoundWritten)]
    public long? Margin;

    /// <summary>
    /// Each zone's lower bound, the first at the stat's minimum, each above the one before: what
    /// the data set leaves of <c>zones</c> once each zone's trait is an entry of its own (decision 180).
    /// </summary>
    [Decimal(Min = -StatData.BoundWritten, Max = StatData.BoundWritten)]
    public NameMap? Zones;

    /// <summary>The key of a trait's own stat (decision 297): never a word's.</summary>
    internal const string StatKey = "stat";

    /// <summary>A zone's bound, beside its trait's words (decision 180): <c>freezing: { from: 0, ... }</c>.</summary>
    internal const string From = "from";

    /// <summary>A field's key in the data, by its member: <c>FieldName(nameof(Zones))</c> is <c>zones</c>.</summary>
    internal static string FieldName(string member) =>
        Section.Fields.AsValueEnumerable().First(field => field.Member == member).Name;

    // Zones split a stat (decision 286): the first at its minimum, bounds rising, the margin narrower
    // than every zone. Zone names are unique as trait ids are (decision 180): the data set says so.
    private static void Check(in TraitEntry trait, Id<TraitEntry> self, DataCheck check)
    {
        if (trait.Zones is not { } map)
        {
            if (trait.Margin is not null)
                check.Error(nameof(Margin), "A margin is its zones': write `zones` beside it, or no margin.");
            return;
        }
        var zones = map.Items;
        if (StatOf(check.Data, self) is not { } stat)
            return; // zones with no stat: an error at load, its zones never checked

        if (zones.Length == 0)
        {
            check.Error(nameof(Zones), "A stat's zones are at least one.");
            return;
        }
        var min = stat.Min ?? 0;
        if (zones[0].Value != min)
        {
            check.Error(
                nameof(Zones),
                $"The first zone, `{zones[0].Name}`, starts at the stat's minimum: {DesignUnits.Stat(min)}, not {DesignUnits.Stat(zones[0].Value)}."
            );
        }

        // Decision 284: a stat whose bounds aren't fixed may have its max raised in play.
        var max = stat.Max ?? Ecs.Limits.Bound;
        if ((stat.Fixed ?? true) && zones[^1].Value > max)
        {
            check.Error(
                nameof(Zones),
                $"`{zones[^1].Name}` starts at {DesignUnits.Stat(zones[^1].Value)}, above the stat's maximum, {DesignUnits.Stat(max)}: no unit would reach it."
            );
        }

        for (var i = 1; i < zones.Length; i++)
        {
            if (zones[i].Value <= zones[i - 1].Value)
            {
                check.Error(
                    nameof(Zones),
                    $"`{zones[i].Name}` starts at {DesignUnits.Stat(zones[i].Value)}, not above `{zones[i - 1].Name}`: each zone starts above the one before."
                );
            }
            // The margin keeps a unit from flickering inside a zone: as wide as a zone, it would
            // keep a unit from ever going back down into the one below.
            else if (trait.Margin is { } margin && margin >= zones[i].Value - zones[i - 1].Value)
            {
                check.Error(
                    nameof(Margin),
                    $"A margin of {DesignUnits.Stat(margin)} is as wide as `{zones[i - 1].Name}`, {DesignUnits.Stat(zones[i].Value - zones[i - 1].Value)}: a unit that left it would never come back down; make the margin narrower than every zone."
                );
            }
        }
    }

    // The trait's own stat, as its block writes it: its value under its own key.
    private static StatData? StatOf(GameData data, Id<TraitEntry> trait)
    {
        var name = data.Key(trait);
        foreach (var (key, stat) in data.Entry(trait).Traits.Keyed<StatData>())
        {
            if (data.Key(key) == name)
                return stat;
        }

        return null;
    }
}

/// <summary>
/// A line of an entry's trait tree (decision 166): a field a level writes (decision 295), or a
/// named trait it includes with its own lines below, each with where it comes from; replaced when
/// a level nearer the unit writes the same field (decisions 165 and 292).
/// </summary>
/// <param name="Text">The field and its value (<c>mobile.speed: 3</c>, <c>hunger.stat.start: 80</c>), a value written with no field (<c>needs.joy</c>), or the included trait's key.</param>
/// <param name="Source">Where it comes from: <c>own</c>, <c>included</c>, or an entry up the chain (<c>goblinoid (families)</c>).</param>
/// <param name="Children">An included trait's own lines and includes; empty for a word.</param>
/// <param name="Replaced">True when something nearer the unit writes the same field, so this one isn't used.</param>
public sealed record TraitLine(string Text, string Source, IReadOnlyList<TraitLine> Children, bool Replaced);
