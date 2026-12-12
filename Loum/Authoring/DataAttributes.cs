namespace Loum.Authoring;

/// <summary>
/// Declares a section of the game data, <c>units:</c>, as the struct its entries are read into
/// (decision 88). The generator writes the struct's field list and adds it to the assembly's
/// <c>LoumData.Shapes</c> (decision 89). The key is the designer's word, written once here; the
/// type is named after it, <c>units</c> → <c>UnitEntry</c> (decision 91). What the section's
/// entries show is the data's own <c>look_schema</c> (decision 97), never a field here.
/// </summary>
/// <param name="key">The section's key in the data, in snake_case.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SectionDataAttribute(string key) : Attribute
{
    /// <summary>The section's key in the data.</summary>
    public string Key { get; } = key;

    /// <summary>
    /// True for a section that is one block across all files (<c>sim:</c>), named
    /// <c>…Settings</c>; false (the default) for entries keyed by id, named <c>…Entry</c>.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The data's word for a one-block section, not the type System.Single."
    )]
    public bool Single { get; set; }

    /// <summary>
    /// True for a section whose entries are things in the world (<c>units:</c>): only those can be
    /// spawned, and the compiler refuses the others (decision 109). Families and factions are
    /// templates in a chain: false, the default. Not on a one-block section.
    /// </summary>
    public bool Spawns { get; set; }

    /// <summary>
    /// The word a <c>scope</c> or a condition's <c>scope</c> names this section's level of a
    /// subject's chain by (decision 208): <c>faction</c> for <c>factions:</c>, so <c>scope: faction</c>
    /// is the faction of the subject. Snake_case, one section each, never <c>self</c>, <c>type</c> or
    /// <c>camp</c> (decision 205); not on a one-block section. Null (the default): no relative scope.
    /// </summary>
    public string? Scope { get; set; }
}

/// <summary>
/// Declares one form of an effect (decision 341), an item of a hook's list (<c>on_enter_starving:
/// [ add: { stat: happiness.value, amount: -10 } ]</c>), as the struct its fields are read into.
/// A verb may have several forms, each a struct of its own: the loader picks the one whose required
/// fields are written. <c>scope</c> and <c>chance</c> are every effect's, Loum's, never a field here.
/// </summary>
/// <param name="verb">The effect's verb in the data, in snake_case: <c>add</c>, <c>drop</c>.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class EffectDataAttribute(string verb) : Attribute
{
    /// <summary>The effect's verb in the data.</summary>
    public string Verb { get; } = verb;
}

/// <summary>
/// Declares an event hooks answer (decision 342): a struct the sim publishes, whose subject the
/// hooks of <c>on_&lt;name&gt;</c> fire on. Loum's zone events give <c>enter_&lt;zone&gt;</c> and
/// <c>exit_&lt;zone&gt;</c>; a game declares its own with the system raising them.
/// </summary>
/// <param name="name">The event's name in the data, in snake_case, written <c>on_&lt;name&gt;</c>: <c>die</c>.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class HookEventAttribute(string name) : Attribute
{
    /// <summary>The event's name in the data.</summary>
    public string Name { get; } = name;

    /// <summary>Its save version (decision 376), from 1, as a saved component's.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>
/// Declares a trait, a key under an entry's <c>traits:</c> (<c>needs:</c>), as the struct its value
/// is read into (decision 88), named after it, <c>needs</c> → <c>NeedData</c> (decision 91).
/// </summary>
/// <param name="key">The trait's key in the data, in snake_case.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class TraitDataAttribute(string key) : Attribute
{
    /// <summary>The trait's key in the data.</summary>
    public string Key { get; } = key;

    /// <summary>
    /// Set for a trait holding one value per key the designer picks, <c>needs: { hunger: {...} }</c>:
    /// what a key is, as the designer and the language server read it ("need"). Null for a trait
    /// holding one value.
    /// </summary>
    public string? KeyedBy { get; set; }

    /// <summary>
    /// The sections the trait may appear in, by their entry types (decision 95); anywhere else it's
    /// reported as new. At least one, but for Loum's own traits written in any block (<c>modifiers</c>).
    /// </summary>
    public Type[] On { get; set; } = [];

    /// <summary>
    /// True for a line trait (decisions 317 and 318): a list, each item the struct (a scalar item
    /// the short form of its first field), every level's lines adding up where other traits merge
    /// field by field, <c>modifiers: [ { stat: happiness.value, flat: -20 } ]</c>. Never keyed.
    /// </summary>
    public bool Lines { get; set; }

    /// <summary>
    /// Whether the trait can be written in a type's <c>shared</c> block (decisions 289 and 316):
    /// not said yet (the default, the developer's to-do there), yes, or never.
    /// </summary>
    public Sharing Sharing { get; set; }

    /// <summary>
    /// True for a trait the game's code reads from the data itself (<c>GameData.NamedTrait</c>, decision 513: a need's
    /// zone's <c>interrupts</c>), never baked onto a prefab: it's in the sim with no <c>Bake</c>, and a zone's trait may
    /// hold it, nothing of it coming or going in play. It has no <c>Bake</c>.
    /// </summary>
    public bool ReadByGame { get; set; }
}

/// <summary>
/// Declares a block nested in another struct's data (decision 501), the struct its value is read into: a field of a
/// trait, an effect, a section's entry or another block whose type is it, <c>requires: { families: ..., resources: ... }</c>.
/// It has no key of its own: it's written under its field's. Its fields merge one by one down a chain, as a trait's
/// do (decision 292).
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class BlockDataAttribute : Attribute;

/// <summary>
/// Whether a trait declared in C# can be written in a type's <c>shared</c> block, one for the type
/// (decisions 271, 289 and 316).
/// </summary>
public enum Sharing
{
    /// <summary>Not said yet: in <c>shared</c> it's listed as not implemented yet, the developer's to-do.</summary>
    NotYet,

    /// <summary>Its system handles the type's own side: written in <c>shared</c>, it's the type's.</summary>
    Yes,

    /// <summary>It acts on each unit (<c>mobile</c>): in <c>shared</c> it doesn't bind, a warning saying it belongs in <c>traits</c>.</summary>
    Never,
}

/// <summary>A whole number written as is (counts, health, points): <c>x 1</c>.</summary>
/// <remarks>
/// On an id map, the bounds are its values'. Bounds are in design units (decision 99): <see cref="Min"/>
/// and <see cref="Max"/> are inclusive unless <see cref="Exclusive"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class CountAttribute : Attribute
{
    /// <summary>The smallest value allowed; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest value allowed; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the value must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}

/// <summary>A value in % with at most two decimals, a chance: basis points, <c>x 100</c>.</summary>
/// <remarks>Bounds are in %, as the designer writes them (decision 99).</remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class PercentAttribute : Attribute
{
    /// <summary>The smallest value allowed, in %; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest value allowed, in %; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the value must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}

/// <summary>
/// A number with at most two decimals, shown plain, a stat's (decision 284): x 100. Bounds are as
/// written, in the number's own terms (decision 99).
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class DecimalAttribute : Attribute
{
    /// <summary>The smallest value allowed; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest value allowed; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the value must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}

/// <summary>
/// A distance in tiles, <c>map: { turn_cut_most: 0.4 }</c>: milli-tiles, <c>x 1000</c>, a whole number of them or
/// refused, never rounded.
/// </summary>
/// <remarks>Bounds are in tiles, as the designer writes them (decision 99).</remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class TilesAttribute : Attribute
{
    /// <summary>The smallest value allowed, in tiles; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest value allowed, in tiles; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the value must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}

/// <summary>
/// A speed in tiles per second, <c>mobile: { speed: 2.5 }</c>: milli-tiles per tick, <c>x 1000 / ticks_per_second</c>,
/// a whole number of them or refused, never rounded (2.5 tiles/s at 20 ticks a second is 125).
/// </summary>
/// <remarks>Bounds are in tiles per second, as the designer writes them (decision 99).</remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class SpeedAttribute : Attribute
{
    /// <summary>The smallest value allowed, in tiles per second; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest value allowed, in tiles per second; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the value must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}

/// <summary>
/// A <see cref="Values.Rate"/>, <c>{ amount, every }</c>: <c>amount</c> of <paramref name="kind"/>,
/// <c>every</c> a duration (<c>5s</c>) that is a whole number of ticks.
/// </summary>
/// <param name="kind">The unit of <c>amount</c>.</param>
/// <remarks>The bounds are <c>amount</c>'s, in design units (decision 99).</remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class RateAttribute(UnitKind kind) : Attribute
{
    /// <summary>The unit of <c>amount</c>.</summary>
    public UnitKind Kind { get; } = kind;

    /// <summary>The smallest amount allowed; none by default.</summary>
    public long Min { get; set; } = long.MinValue;

    /// <summary>The largest amount allowed; none by default.</summary>
    public long Max { get; set; } = long.MaxValue;

    /// <summary>True when the amount must be strictly between the bounds.</summary>
    public bool Exclusive { get; set; }
}
