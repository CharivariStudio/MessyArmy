namespace Loum.Authoring;

/// <summary>
/// A named trait (decisions 154, 165 and 167): a bundle of traits, defined once and used anywhere
/// with <c>include</c>. Loum's own section, written flat: <c>traits: { types: { glutton: { look:
/// {...}, include: [big_appetite], modifiers: [...] } } }</c>, its traits beside its <c>look</c>. A
/// trait declares its stats under <c>stats:</c>, each named (decision 304), <c>hunger: { stats: {
/// value: { start: 100, max: 100, margin: 2, zones: { starving: { from: 0, ... }, fed: { from: 50 }
/// } } } }</c>: a stat's zones (decision 286), each a trait of its own (decision 180), split it, a
/// unit in one zone at a time.
/// </summary>
[SectionData("traits")]
public partial struct TraitEntry
{
    /// <summary>The section's shape, for Loum's own code.</summary>
    internal static SectionShape Section => Of<TraitEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>Its traits, and the traits it includes: read from the entry itself, not from a `traits:` key.</summary>
    public TraitBlock Traits;

    /// <summary>
    /// The most times its modifiers count on an entity (decisions 264, 351 and 353), its types'
    /// stacks included: every source but effects counting once, each stack effects added once more;
    /// each entity keeping that many stacks of its own (decision 354); unbounded when unwritten.
    /// Written beside its <c>look</c>; at most what the sim's caps hold, an <c>int</c>.
    /// </summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long? Stacks;

    /// <summary>A field's key in the data, by its member: <c>FieldName(nameof(Traits))</c> is <c>traits</c>.</summary>
    internal static string FieldName(string member) =>
        Section.Fields.AsValueEnumerable().First(field => field.Member == member).Name;
}

/// <summary>
/// A line of an entry's trait tree (decision 166): a field a level writes (decision 295), or a
/// named trait it includes with its own lines below, each with where it comes from; replaced when
/// a level nearer the unit writes the same field (decisions 165 and 292).
/// </summary>
/// <param name="Text">The field and its value (<c>mobile.speed: 3</c>, <c>hunger.stats.value.start: 80</c>), a value written with no field (<c>needs.joy</c>), or the included trait's key.</param>
/// <param name="Source">Where it comes from: <c>own</c>, <c>included</c>, or an entry up the chain (<c>goblinoid (families)</c>).</param>
/// <param name="Children">An included named trait's own lines and includes; empty for a field's line.</param>
/// <param name="Replaced">True when something nearer the unit writes the same field, so this one isn't used.</param>
public sealed record TraitLine(string Text, string Source, IReadOnlyList<TraitLine> Children, bool Replaced);
