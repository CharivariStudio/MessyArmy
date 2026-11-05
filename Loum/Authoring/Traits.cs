namespace Loum.Authoring;

/// <summary>
/// A named trait (decisions 154, 165 and 167): a bundle of words, defined once and used anywhere
/// with <c>include</c>. Loum's own section, written flat: <c>traits: { glutton: { look: {...},
/// include: [big_appetite], modifiers: [...] } }</c>, its words beside its <c>look</c>.
/// </summary>
[Section("traits")]
public partial struct TraitEntry
{
    /// <summary>The section's shape, for Loum's own code: its key and its one field, `traits`.</summary>
    internal static SectionShape Section => Of<TraitEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>Its words, and the traits it includes: read from the entry itself, not from a `traits:` key.</summary>
    public Words Traits;
}

/// <summary>
/// A line of an entry's trait tree (decision 166): a field a level writes (decision 295), or a
/// named trait it includes with its own lines below, each with where it comes from; replaced when
/// a level nearer the unit writes the same field (decisions 165 and 292).
/// </summary>
/// <param name="Text">The field and its value (<c>mobile.speed: 3</c>, <c>needs.hunger.start: 80 %</c>), a value written with no field (<c>needs.joy</c>), or the included trait's key.</param>
/// <param name="Source">Where it comes from: <c>own</c>, <c>included</c>, or an entry up the chain (<c>goblinoid (families)</c>).</param>
/// <param name="Children">An included trait's own lines and includes; empty for a word.</param>
/// <param name="Replaced">True when something nearer the unit writes the same field, so this one isn't used.</param>
public sealed record TraitLine(string Text, string Source, IReadOnlyList<TraitLine> Children, bool Replaced);
