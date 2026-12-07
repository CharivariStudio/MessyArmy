using Microsoft.CodeAnalysis;

namespace Loum.Generators.Data;

/// <summary>
/// The data generator's errors (LOUM1201 and up): each says what's wrong and what to do; listed in
/// AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Data";

    public static readonly DiagnosticDescriptor NotPartial = new(
        "LOUM1201",
        "A data declaration is a partial struct",
        "{0} is a [SectionData], a [TraitData] or a [BlockData]: make it a partial struct (not a record), so the generator can add its field list",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Placement = new(
        "LOUM1202",
        "A data declaration is a top-level, non-generic, public struct",
        "{0} is nested, generic, not public or file-local: declare it public at the top of a namespace, so the baked content in another assembly can name it (decision 114)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Name = new(
        "LOUM1203",
        "A data declaration is named after its key",
        "{0} declares `{1}`: name it {2}, the key in PascalCase and singular plus Entry for a section, Settings for a one-block section, Data for a trait (decision 91)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadKey = new(
        "LOUM1204",
        "A data key is snake_case",
        "`{0}` isn't a data key: write it in snake_case, lowercase letters and digits joined by `_`",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SameKey = new(
        "LOUM1205",
        "A data key is declared once",
        "`{0}` is declared by both {1} and {2}: declare each key once, as a save's table of keys has one line for it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FieldType = new(
        "LOUM1206",
        "A data field has a type the reader knows",
        "{0}.{1}: a data field is a long with [Count], [Percent], [Decimal] or [Speed], a Rate with [Rate], an Amount with [Count], [Percent] or [Decimal], a bool, an Id<…>, an IdList<…>, an IdMap<…, long> or an IdQuota<…> (with [Count] for its counts' bounds, decision 502), a Stat? (required only in a line trait or an effect: elsewhere a stat not implemented yet leaves it unset), a StatPath, a Choice<an enum, long>, an enum (with no unit attribute), a string (a name in snake_case), a TileOffset, a TileRows, a TileGrid or a Shapes (with no unit attribute), a NameMap with [Count], [Percent] or [Decimal], a TraitBlock or a [BlockData] struct (decision 501), each one nullable when optional, with at most one unit attribute",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoUnit = new(
        "LOUM1207",
        "A data number says its unit",
        "{0}.{1} is a number: say its unit with [Count], [Percent], [Decimal] or [Speed] (a Rate with [Rate(UnitKind.…)])",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotASection = new(
        "LOUM1208",
        "An id points to a section of entries",
        "{0} names {1}, which isn't a [SectionData] of entries: an id, an IdList, an IdMap, an IdQuota or a trait's On names a section's Entry type",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ChainOrTraits = new(
        "LOUM1209",
        "Is, Traits and Shared are an entry's chain and blocks",
        "{0}.{1}: the chain is a field named Is of type Id<…>, the traits a field named Traits of type TraitBlock, a type's own block a field named Shared of type TraitBlock beside Traits, all only in a section of entries (decisions 96 and 327)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoSections = new(
        "LOUM1210",
        "A trait names its sections",
        "{0} is a [TraitData] with no section: name where it may appear, On = [typeof(UnitEntry)] (decision 95)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor CheckSignature = new(
        "LOUM1211",
        "A data check has the generator's signature",
        "{0}.Check: an entry of a section checks itself with `static void Check(in {0} entry, Id<{0}> self, DataCheck check)` (decision 94), a one-block section with `static void Check(in {0} block, DataCheck check)`; a trait has none yet",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotAField = new(
        "LOUM1212",
        "Data is held in public fields",
        "{0}.{1} isn't a public, writable field: the reader fills public instance fields that aren't readonly; make it one, or move it out of the data struct",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor KeyTaken = new(
        "LOUM1213",
        "A data field has a key of its own",
        "{0}.{1} would be read from `{2}`, which is {3} key: rename the field",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SingleSpawns = new(
        "LOUM1214",
        "Only a section of entries spawns",
        "{0} is a one-block section: Spawns is for a section of entries that are things in the world (decision 109)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BakeSignature = new(
        "LOUM1215",
        "A trait's Bake has the generator's signature",
        "{0}.Bake: a trait bakes itself with `static void Bake(in {0} data, TraitBake bake)` (decision 104); a section has none",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SpawnsByHand = new(
        "LOUM1216",
        "A section spawns through its attribute",
        "{0} implements ISpawnData itself: write [SectionData(..., Spawns = true)] instead, so whether a section spawns is said in one place (decision 109)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BakedKey = new(
        "LOUM1217",
        "A section leaves the bake its classes' names",
        "{0} declares `{1}`: its handles would be a class {2}, the bake's own (the content, decision 129; the stats' handles, decision 304); pick another key",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ReservedTrait = new(
        "LOUM1219",
        "A trait isn't named include, look, modifiers or while",
        "{0} declares the trait `{1}`: `include` lists a block's named traits, `while` its conditional traits and `look` is an entry's (decisions 167 and 196), and `modifiers` is Loum's own trait (decision 318), so no trait takes these names",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadScope = new(
        "LOUM1220",
        "A section's scope word is a snake_case word of its own",
        "{0} names its scope `{1}`: a scope word is snake_case, not `self`, `type` or `camp` (Loum's, decision 205), and names a section of entries, not a one-block one (decision 208)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TooManyFields = new(
        "LOUM1221",
        "A section or a trait declares at most 64 fields",
        "{0} declares {1} fields: at most 64, each value marking the ones it writes in one 64-bit word so a value written in part merges field by field (decision 292); split it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LinesKeyed = new(
        "LOUM1222",
        "A line trait isn't keyed",
        "{0} is written as lines (Lines = true) and keyed by its keys (KeyedBy): a line trait is a list of values that add up (decision 318), never a map of keys; keep one",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LineFirstField = new(
        "LOUM1223",
        "A line trait's first field takes the short form",
        "{0}.{1}: a line trait's first field is its short form, a line written as a value alone (decision 318): make it a number, a bool, an Id<…>, a Stat or a StatPath, or put such a field first",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ChoiceUnit = new(
        "LOUM1224",
        "Each key of a choice has its unit",
        "{0}: the choice's key {1} has no unit: give each member of its enum [Count], [Percent] or [Decimal], as a field has (decision 324)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ChoiceEmpty = new(
        "LOUM1225",
        "A choice has a key at least",
        "{0}: the choice's enum {1} has no member, so no key to write it with: give it one at least, each with its unit (decision 324)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor EnumEmpty = new(
        "LOUM1227",
        "An enum field has a member at least",
        "{0}: the enum {1} has no member, so no word to write it with: give it one at least (decision 315)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor LineBake = new(
        "LOUM1226",
        "A line trait has no Bake",
        "{0} is written as lines and has a Bake: a Bake runs once on each entry's prefab, where a level's lines would overwrite each other and a zone's or a grant's never land; a line trait's lines reach the sim through the traits a unit holds, built with its first user (decision 326), so remove the Bake",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    public static readonly DiagnosticDescriptor EffectReserved = new(
        "LOUM1228",
        "An effect's fields leave scope and chance to Loum",
        "{0}.{1} is written `{2}`, which every effect takes from Loum (decision 341): name the field otherwise",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotHookEvent = new(
        "LOUM1229",
        "A hook's event implements IHookEvent",
        "{0} is a [HookEvent] but doesn't implement Loum.Authoring.IHookEvent: give it a Subject, the entity its hooks fire on (decision 342)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ZoneEventName = new(
        "LOUM1230",
        "A game's event isn't named as a zone's",
        "{0} is the event `{1}`: `enter_` and `exit_` start Loum's zone events (decision 342), name it otherwise",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ManagedEvent = new(
        "LOUM1231",
        "A hook's event is unmanaged",
        "{0} is a [HookEvent] holding a managed field: an event is published as unmanaged values, as ZoneChanged is (decision 342), so give it numbers, ids and entities only",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TwoMarks = new(
        "LOUM1232",
        "A data struct has one mark",
        "{0} has several marks, {1}: a struct is exactly one of [SectionData], [TraitData], [EffectData] or [BlockData], each writing its shape under its name",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
